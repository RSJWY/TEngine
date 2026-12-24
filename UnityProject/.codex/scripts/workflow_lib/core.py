"""Process execution, evidence, paths, and one-attempt approvals."""

from __future__ import annotations

import contextlib
import hashlib
import json
import locale
import os
from pathlib import Path
import re
import shutil
import subprocess
import time
import uuid
import xml.etree.ElementTree as ET
from datetime import datetime, timedelta, timezone


class WorkflowError(Exception):
    def __init__(self, message, status="failed", details=None):
        super().__init__(message)
        self.status = status
        self.details = details


def blocked(message):
    raise WorkflowError(message, "blocked")


def utcnow():
    return datetime.now(timezone.utc).isoformat()


def canonical(value):
    return json.dumps(value, sort_keys=True, ensure_ascii=False, separators=(",", ":"))


def digest(value):
    return hashlib.sha256(canonical(value).encode("utf-8")).hexdigest()


def file_hash(path):
    with Path(path).open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_json(path):
    try:
        return json.loads(Path(path).read_text(encoding="utf-8-sig"))
    except (OSError, ValueError) as exc:
        raise WorkflowError(f"Cannot read JSON {path}: {exc}") from exc


def write_json(path, value):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    os.replace(temporary, path)


SECRET_KEY = re.compile(r"(token|password|authorization|secret|api.?key|cookie)", re.I)
SECRET_TEXT = re.compile(
    r'(?i)(bearer\s+)[A-Za-z0-9._~+/=-]+|'
    r'(["\']?(?:evalToken|access_token|api_key|password|authorization|secret)["\']?\s*[:=]\s*)'
    r'("[^"]*"|\'[^\']*\'|[^\s,}]+)'
)


def redact(value):
    if isinstance(value, dict):
        return {k: "[REDACTED]" if SECRET_KEY.search(k) else redact(v) for k, v in value.items()}
    if isinstance(value, list):
        return [redact(item) for item in value]
    if isinstance(value, str):
        if value.lstrip().startswith(("{", "[")):
            try:
                parsed = json.loads(value)
            except ValueError:
                pass
            else:
                return json.dumps(redact(parsed), ensure_ascii=False)
        return SECRET_TEXT.sub(lambda m: (m.group(1) or m.group(2)) + "[REDACTED]", value)
    return value


def within(path, root):
    path, root = Path(path).resolve(), Path(root).resolve()
    if not path.is_relative_to(root):
        raise WorkflowError(f"Path escapes allowed root: {path}")
    return path


UNITY_VERSION_RE = re.compile(r"^\s*m_EditorVersion:\s*(\S+)", re.M)
RUN_DIR_RE = re.compile(r"^(\d{8}T\d{6}Z)-[0-9a-zA-Z_-]+$")
SVN_IGNORED_PREFIXES = (".codex/runs/", ".codex/runs", "Temp/", "Library/", "Obj/", "Logs/", "UserSettings/")


def detect_repo_mode(project: Path, override: str = "auto") -> str:
    mode = (override or "auto").strip().lower()
    if mode in ("framework", "project"):
        return mode
    if mode != "auto":
        raise WorkflowError(f"Unsupported repo mode: {override}")
    parent = Path(project).resolve().parent
    if (parent / "Books").is_dir() and (parent / "README.md").is_file() and (parent / "AGENTS.md").is_file():
        return "framework"
    return "project"


def detect_unity_version(project: Path) -> str | None:
    version_file = Path(project) / "ProjectSettings" / "ProjectVersion.txt"
    if not version_file.is_file():
        return None
    try:
        text = version_file.read_text(encoding="utf-8-sig")
    except OSError:
        return None
    match = UNITY_VERSION_RE.search(text)
    return match.group(1).strip() if match else None


def unity_major_version(version: str | None) -> int | None:
    if not version:
        return None
    match = re.match(r"^(\d+)", version.strip())
    return int(match.group(1)) if match else None


def detect_vcs(project: Path, repo: Path | None = None) -> tuple[str, Path | None]:
    project = Path(project).resolve()
    candidates = [project, *project.parents]
    for directory in candidates:
        if (directory / ".git").exists():
            return "git", directory
        if (directory / ".svn").is_dir():
            return "svn", directory
    if repo is not None:
        repo = Path(repo).resolve()
        if (repo / ".git").exists():
            return "git", repo
        if (repo / ".svn").is_dir():
            return "svn", repo
    return "none", None


class Context:
    def __init__(self, project=None, repo_mode="auto", unity_exe=None):
        self.project = Path(project or Path(__file__).resolve().parents[3]).resolve()
        for folder in ("Assets", "Packages", "ProjectSettings"):
            if not (self.project / folder).is_dir():
                blocked(f"Not a Unity project: missing {self.project / folder}")
        self.repo = self.project.parent
        self.repo_mode = detect_repo_mode(self.project, repo_mode)
        self.unity_version = detect_unity_version(self.project)
        self.unity_major = unity_major_version(self.unity_version)
        self.vcs_type, self.vcs_root = detect_vcs(self.project, self.repo)
        self.unity_exe_override = Path(unity_exe).resolve() if unity_exe else None
        self.scripts = self.project / ".codex" / "scripts"
        self.runs = self.project / ".codex" / "runs"
        self.cli = self.project / "Tools" / "unity.exe"
        self.solution = self.project / "UnityProject.sln"


class Run:
    def __init__(self, context, command):
        self.context = context
        self.path = context.runs / (datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ") + "-" + uuid.uuid4().hex[:8])
        self.path.mkdir(parents=True)
        self.data = {
            "schemaVersion": 1, "runId": self.path.name, "project": str(context.project),
            "command": command, "startedAt": utcnow(), "finishedAt": None,
            "status": "blocked", "steps": [], "commands": [],
        }
        self.save()

    def save(self):
        write_json(self.path / "report.json", redact(self.data))

    def step(self, name, function, required=True):
        entry = {"name": name, "required": required, "status": "blocked", "startedAt": utcnow()}
        self.data["steps"].append(entry)
        self.save()
        try:
            result = function()
            entry.update(status="passed", result=redact(result))
        except WorkflowError as exc:
            entry.update(status=exc.status, message=str(exc))
            if exc.details is not None:
                entry["result"] = redact(exc.details)
        except Exception as exc:
            entry.update(status="failed", message=f"{type(exc).__name__}: {exc}")
        entry["finishedAt"] = utcnow()
        self.save()
        return entry

    def skip(self, name, reason, required=False):
        self.data["steps"].append({"name": name, "required": required, "status": "skipped", "message": reason})
        self.save()

    def execute(self, args, cwd=None, timeout=60, env=None, mutating=False):
        args = [str(arg) for arg in args]
        cwd = Path(cwd or self.context.project)
        record = {"args": args, "cwd": str(cwd), "startedAt": utcnow(), "mutating": mutating}
        self.data["commands"].append(record)
        self.save()
        try:
            child_env = dict(os.environ if env is None else env)
            child_env["PYTHONUTF8"] = "1"
            completed = subprocess.run(
                args, cwd=cwd, env=child_env, capture_output=True, timeout=timeout, shell=False,
            )
            completed.stdout = decode_output(completed.stdout)
            completed.stderr = decode_output(completed.stderr)
            record.update(exitCode=completed.returncode, stdout=redact(completed.stdout), stderr=redact(completed.stderr))
        except FileNotFoundError as exc:
            record.update(error="executable_not_found")
            blocked(f"Executable not found: {args[0]}")
        except subprocess.TimeoutExpired as exc:
            record.update(error="timeout", stdout=redact(decode_output(exc.stdout or b"")),
                          stderr=redact(decode_output(exc.stderr or b"")))
            suffix = " Mutation outcome is unknown; inspect state, do not replay." if mutating else ""
            blocked(f"Command timed out after {timeout}s.{suffix}")
        finally:
            record["finishedAt"] = utcnow()
            self.save()
        return completed

    def finish(self):
        self.data["finishedAt"] = utcnow()
        self.data["status"] = aggregate(self.data["steps"])
        self.save()
        render_report(self.path, self.data)
        return {"passed": 0, "failed": 1, "blocked": 2}[self.data["status"]]


def aggregate(steps):
    if any(step["status"] == "failed" for step in steps):
        return "failed"
    required = [step for step in steps if step.get("required", True)]
    if not required or any(step["status"] != "passed" for step in required):
        return "blocked"
    return "passed"


def decode_output(value):
    if isinstance(value, str):
        return value
    try:
        return value.decode("utf-8-sig")
    except UnicodeDecodeError:
        return value.decode(locale.getencoding(), errors="replace")


def render_report(path, data=None):
    path = Path(path)
    data = redact(data if data is not None else read_json(path / "report.json"))
    # An interrupted run stays blocked even if its completed steps passed.
    status = aggregate(data["steps"]) if data.get("finishedAt") else "blocked"
    lines = [f"# Workflow {data['runId']}", "", f"- Status: {status}",
             f"- Project: `{data['project']}`", f"- Command: `{data['command']}`", ""]
    for step in data["steps"]:
        lines.append(f"## {step['name']}: {step['status']}")
        lines.append(step.get("message", json.dumps(step.get("result", ""), ensure_ascii=False)))
        lines.append("")
    lines.extend(["## Evidence", "", "See report.json for redacted commands, output, timestamps, and exit codes.", ""])
    (path / "report.md").write_text("\n".join(lines), encoding="utf-8")
    return status


def require_success(completed, description):
    if completed.returncode:
        raise WorkflowError(f"{description} exited with {completed.returncode}; see command evidence.")
    return completed.stdout


@contextlib.contextmanager
def project_lock(context):
    context.runs.mkdir(parents=True, exist_ok=True)
    path = context.runs / "editor.lock"
    try:
        fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    except FileExistsError:
        blocked(f"Project operation already locked: {path}. Inspect the owner; do not delete an active lock.")
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            stream.write(canonical({"pid": os.getpid(), "createdAt": utcnow(), "project": str(context.project)}))
        yield
    finally:
        path.unlink(missing_ok=True)


def _git_fingerprint(root: Path) -> str:
    if not shutil.which("git"):
        blocked("Git is required to bind approval to the current Git worktree.")
    head = subprocess.run(["git", "rev-parse", "HEAD"], cwd=root, capture_output=True)
    files = subprocess.run(
        ["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard"],
        cwd=root, capture_output=True,
    )
    if head.returncode or files.returncode:
        blocked("Cannot fingerprint repository; approval requires an initialized Git worktree.")
    hashes = {}
    for item in sorted(set(files.stdout.split(b"\0"))):
        if not item:
            continue
        name = os.fsdecode(item)
        path = root / name
        # Git-tracked files plus non-ignored inputs; never follow symlinks out of the repository.
        if path.is_symlink():
            hashes[name] = "link:" + os.readlink(path)
        elif path.is_file():
            hashes[name] = file_hash(path)
        else:
            hashes[name] = "missing"
    return digest({"vcs": "git", "head": head.stdout.decode().strip(), "files": hashes})


def _parse_svn_info_xml(xml_text: str) -> tuple[str, str]:
    try:
        tree = ET.fromstring(xml_text)
    except ET.ParseError as exc:
        blocked(f"Cannot parse svn info XML: {exc}")
    entry = tree.find("entry")
    if entry is None:
        blocked("svn info XML did not include an entry element.")
    revision = entry.get("revision", "").strip()
    url_elem = entry.find("url")
    url = (url_elem.text or "").strip() if url_elem is not None else ""
    if not revision:
        blocked("svn info XML is missing revision.")
    return revision, url


def _parse_svn_status_xml(xml_text: str, base_dir: Path) -> dict[str, str]:
    try:
        tree = ET.fromstring(xml_text)
    except ET.ParseError as exc:
        blocked(f"Cannot parse svn status XML: {exc}")
    entries: dict[str, str] = {}
    for entry in tree.findall(".//entry"):
        raw_path = entry.get("path", "").replace("\\", "/")
        if not raw_path:
            continue
        norm = raw_path.lstrip("./")
        if any(norm == p.rstrip("/") or norm.startswith(p) for p in SVN_IGNORED_PREFIXES):
            continue
        wc_status = entry.find("wc-status")
        item_state = wc_status.get("item", "unknown") if wc_status is not None else "unknown"
        props_state = wc_status.get("props", "none") if wc_status is not None else "none"
        target = base_dir / norm
        if target.is_symlink():
            content_sig = "link:" + os.readlink(target)
        elif target.is_file():
            content_sig = file_hash(target)
        elif target.is_dir():
            content_sig = "dir"
        else:
            content_sig = "missing"
        entries[norm] = f"{item_state}:{props_state}:{content_sig}"
    return dict(sorted(entries.items()))


def _svn_fingerprint(root: Path) -> str:
    if not shutil.which("svn"):
        blocked("SVN CLI is required to bind approval to the current SVN worktree.")
    info = subprocess.run(["svn", "info", "--xml"], cwd=root, capture_output=True)
    status = subprocess.run(["svn", "status", "--xml"], cwd=root, capture_output=True)
    if info.returncode or status.returncode:
        blocked("Cannot fingerprint repository; approval requires a valid SVN working copy.")
    revision, url = _parse_svn_info_xml(decode_output(info.stdout))
    changes = _parse_svn_status_xml(decode_output(status.stdout), root)
    return digest({"vcs": "svn", "url": url, "revision": revision, "changes": changes})


def workspace_fingerprint(context):
    vcs_type = getattr(context, "vcs_type", None)
    vcs_root = getattr(context, "vcs_root", None)
    if vcs_type is None:
        vcs_type, vcs_root = detect_vcs(context.project, context.repo)
    if vcs_type == "git":
        return _git_fingerprint(vcs_root or context.repo)
    if vcs_type == "svn":
        return _svn_fingerprint(vcs_root or context.project)
    blocked("Cannot fingerprint repository; approval requires an initialized Git or SVN worktree.")


def _dir_size_bytes(path: Path) -> int:
    total = 0
    for item in path.rglob("*"):
        if item.is_file() and not item.is_symlink():
            try:
                total += item.stat().st_size
            except OSError:
                pass
    return total


def _parse_run_timestamp(run_dir: Path) -> datetime:
    match = RUN_DIR_RE.match(run_dir.name)
    if match:
        try:
            return datetime.strptime(match.group(1), "%Y%m%dT%H%M%SZ").replace(tzinfo=timezone.utc)
        except ValueError:
            pass
    try:
        return datetime.fromtimestamp(run_dir.stat().st_mtime, tz=timezone.utc)
    except OSError:
        return datetime.now(timezone.utc)


def _run_is_passed(run_dir: Path) -> bool:
    report = run_dir / "report.json"
    if not report.is_file():
        return False
    try:
        data = json.loads(report.read_text(encoding="utf-8-sig"))
    except (OSError, ValueError):
        return False
    return bool(data.get("finishedAt")) and data.get("status") == "passed"


def clean_runs(
    context: Context,
    keep_last: int = 30,
    keep_days: int = 14,
    include_failed: bool = False,
    dry_run: bool = False,
    exclude_run_id: str | None = None,
    now: datetime | None = None,
) -> dict:
    if keep_last < 0 or keep_days < 0:
        raise WorkflowError("keep-last and keep-days must be non-negative.")
    runs_dir = context.runs
    approvals_dir = runs_dir / "approvals"
    approvals_count = len(list(approvals_dir.glob("*.used"))) if approvals_dir.is_dir() else 0
    if not runs_dir.is_dir():
        return {
            "dryRun": dry_run,
            "keepLast": keep_last,
            "keepDays": keep_days,
            "includeFailed": include_failed,
            "totalRuns": 0,
            "keptCount": 0,
            "removedCount": 0,
            "removed": [],
            "skippedFailedCount": 0,
            "freedBytes": 0,
            "protectedApprovals": approvals_count,
        }

    now_dt = now or datetime.now(timezone.utc)
    cutoff = now_dt - timedelta(days=keep_days)

    run_dirs = [
        entry for entry in runs_dir.iterdir()
        if entry.is_dir()
        and entry.name != "approvals"
        and (not exclude_run_id or entry.name != exclude_run_id)
        and (RUN_DIR_RE.match(entry.name) or (entry / "report.json").is_file())
    ]
    run_dirs.sort(key=lambda d: (_parse_run_timestamp(d), d.name), reverse=True)

    kept = []
    removed = []
    skipped_failed = 0
    freed_bytes = 0

    for idx, run_dir in enumerate(run_dirs):
        ts = _parse_run_timestamp(run_dir)
        within_last = idx < keep_last
        within_days = ts >= cutoff
        if within_last or within_days:
            kept.append(run_dir.name)
            continue
        if not include_failed and not _run_is_passed(run_dir):
            kept.append(run_dir.name)
            skipped_failed += 1
            continue
        size = _dir_size_bytes(run_dir)
        freed_bytes += size
        removed.append({
            "runId": run_dir.name,
            "timestamp": ts.isoformat(),
            "passed": _run_is_passed(run_dir),
            "bytes": size,
        })
        if not dry_run:
            shutil.rmtree(run_dir)

    return {
        "dryRun": dry_run,
        "keepLast": keep_last,
        "keepDays": keep_days,
        "includeFailed": include_failed,
        "totalRuns": len(run_dirs),
        "keptCount": len(kept),
        "removedCount": len(removed),
        "removed": removed,
        "skippedFailedCount": skipped_failed,
        "freedBytes": freed_bytes,
        "protectedApprovals": approvals_count,
    }


def make_plan(run, kind, command, parameters, high_risk=False, inputs=(), preview=None):
    context = run.context
    bound_inputs = {}
    for filename in inputs:
        path = Path(filename).resolve()
        if not path.is_file():
            blocked(f"Approval input is missing: {path}")
        bound_inputs[str(path)] = file_hash(path)
    plan = {
        "schemaVersion": 1, "kind": kind, "command": command, "parameters": parameters,
        "project": str(context.project), "risk": "high" if high_risk else "normal",
        "createdAt": utcnow(), "expiresAt": time.time() + 3600,
        "worktree": workspace_fingerprint(context), "inputs": bound_inputs,
        "preview": preview, "nonce": uuid.uuid4().hex,
    }
    path = run.path / "preview.json"
    write_json(path, plan)
    return {"plan": str(path), "planHash": digest(plan), "risk": plan["risk"], "preview": preview}


def validate_plan(context, plan):
    if plan.get("schemaVersion") != 1:
        blocked("Unsupported plan schema.")
    if Path(plan.get("project", "")).resolve() != context.project:
        blocked("Approval belongs to a different project.")
    if time.time() >= plan.get("expiresAt", 0):
        blocked("Preview expired; create a new preview.")
    if workspace_fingerprint(context) != plan.get("worktree"):
        blocked("Worktree changed since preview; preview and authorize again.")
    for filename, expected in plan.get("inputs", {}).items():
        if not Path(filename).is_file() or file_hash(filename) != expected:
            blocked(f"Input changed since preview: {filename}")


def approve(run, plan_file, by, reason, high_risk=False):
    plan = read_json(plan_file)
    validate_plan(run.context, plan)
    if not by.strip() or not reason.strip():
        blocked("Approval requires an approver and the actual confirmation reference.")
    if plan["risk"] == "high" and not high_risk:
        blocked("This operation requires separate high-risk confirmation (--high-risk).")
    approval = {
        "schemaVersion": 1, "project": str(run.context.project), "planHash": digest(plan),
        "approvedBy": by, "reason": reason, "approvedAt": utcnow(),
        "expiresAt": plan["expiresAt"], "approvalId": uuid.uuid4().hex,
        "highRisk": high_risk,
    }
    path = run.path / "approval.json"
    write_json(path, approval)
    return {"approval": str(path), "planHash": approval["planHash"]}


def consume_approval(run, plan, approval_file):
    approval = read_json(approval_file)
    validate_plan(run.context, plan)
    if approval.get("schemaVersion") != 1 or approval.get("project") != str(run.context.project):
        blocked("Invalid approval schema or project.")
    if approval.get("planHash") != digest(plan) or time.time() >= approval.get("expiresAt", 0):
        blocked("Approval does not match this preview or has expired.")
    if plan["risk"] == "high" and not approval.get("highRisk"):
        blocked("Missing high-risk approval.")
    # Bind consumption to the preview, including when it is approved twice.
    receipt = run.context.runs / "approvals" / (digest(plan) + ".used")
    receipt.parent.mkdir(parents=True, exist_ok=True)
    try:
        fd = os.open(receipt, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    except FileExistsError:
        blocked("Approval already consumed. Inspect prior outcome before requesting another attempt.")
    with os.fdopen(fd, "w", encoding="utf-8") as stream:
        stream.write(canonical({"runId": run.path.name, "consumedAt": utcnow()}))
    return approval
