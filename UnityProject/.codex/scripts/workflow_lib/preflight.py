"""Change-aware preflight routing and pre-commit hygiene checks (P3)."""

from pathlib import Path
import re
import subprocess

from . import asset_audit, checks, code_audit, config_audit, docs_audit
from .core import WorkflowError, detect_vcs


GENERATED_PREFIXES = (
    "Assets/GameScripts/HotFix/GameLogic/Module/GameScene/Generated/",
    "Assets/GameScripts/HotFix/GameLogic/DataBinding/Generated/",
    "Assets/GameScripts/HotFix/GameProto/GameConfig/",
)

TEXT_SCAN_EXTS = {
    ".md", ".cs", ".py", ".json", ".toml", ".yaml", ".yml",
    ".txt", ".sh", ".bat", ".ps1", ".iss", ".asmdef",
}

SENSITIVE_SCAN_SKIP_PREFIXES = (
    ".codex/tests/",
    ".codex/scripts/workflow_lib/checks.py",
    ".codex/scripts/workflow_lib/docs_audit.py",
    ".codex/scripts/workflow_lib/preflight.py",
)

ROOT_TEMP_RE = re.compile(r"^(?:_.*\.py|.*\.tmp|.*\.bak|CON)$", re.IGNORECASE)
CJK_RE = re.compile(r"[\u4e00-\u9fff]")
ASSISTED_BY_LINE_RE = re.compile(r"^assisted-by[:：]", re.IGNORECASE)
ASSISTED_BY_VALID_RE = re.compile(r"^assisted-by：[^：\s]+：[^\s]+$")


def _normalize_git_paths(project: Path, raw_paths: list[str], git_top: Path | None) -> list[str]:
    project_res = project.resolve()
    result: list[str] = []
    seen: set[str] = set()
    for raw in raw_paths:
        p = raw.strip().strip('"')
        if not p:
            continue
        if " -> " in p:
            p = p.split(" -> ", 1)[1].strip().strip('"')
        full = (git_top / p).resolve() if git_top else (project_res / p).resolve()
        try:
            rel = full.relative_to(project_res).as_posix()
        except ValueError:
            # Outside UnityProject (e.g. parent Books/Fork or README.md)
            try:
                rel = "../" + full.relative_to(project_res.parent).as_posix()
            except ValueError:
                continue
        if rel not in seen:
            seen.add(rel)
            result.append(rel)
    return sorted(result)


def changed_files(context, staged: bool = False, base_ref: str | None = None) -> list[str]:
    """Return project-relative POSIX paths of changed files from Git or SVN."""
    project = context.project.resolve()
    vcs, vcs_root = detect_vcs(project)
    if vcs == "git":
        top_proc = subprocess.run(
            ["git", "rev-parse", "--show-toplevel"],
            cwd=project,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=10,
        )
        git_top = Path(top_proc.stdout.strip()).resolve() if top_proc.returncode == 0 and top_proc.stdout.strip() else vcs_root

        if staged:
            cmd = ["git", "-c", "core.quotepath=false", "diff", "--name-only", "--cached", "--", "."]
            proc = subprocess.run(cmd, cwd=project, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=15)
            if proc.returncode != 0:
                raise WorkflowError(f"git diff --cached failed: {proc.stderr.strip()}")
            return _normalize_git_paths(project, proc.stdout.splitlines(), git_top)

        if base_ref:
            cmd = ["git", "-c", "core.quotepath=false", "diff", "--name-only", f"{base_ref}...HEAD", "--", "."]
            proc = subprocess.run(cmd, cwd=project, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=15)
            if proc.returncode != 0:
                raise WorkflowError(f"git diff {base_ref}...HEAD failed: {proc.stderr.strip()}")
            return _normalize_git_paths(project, proc.stdout.splitlines(), git_top)

        proc = subprocess.run(
            ["git", "-c", "core.quotepath=false", "status", "--porcelain", "-uall", "--", "."],
            cwd=project,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=15,
        )
        if proc.returncode != 0:
            raise WorkflowError(f"git status failed: {proc.stderr.strip()}")
        raw: list[str] = []
        for line in proc.stdout.splitlines():
            if len(line) >= 4:
                raw.append(line[3:])
        return _normalize_git_paths(project, raw, git_top)

    if vcs == "svn":
        proc = subprocess.run(
            ["svn", "status"],
            cwd=project,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=15,
        )
        if proc.returncode != 0:
            raise WorkflowError(f"svn status failed: {proc.stderr.strip()}")
        raw = []
        for line in proc.stdout.splitlines():
            if len(line) > 8 and line[0] in "MADRC?!~":
                raw.append(line[8:].strip().replace("\\", "/"))
        return _normalize_git_paths(project, raw, project)

    return []


def classify_changes(files: list[str]) -> dict[str, list[str]]:
    cats: dict[str, list[str]] = {
        "docs": [],
        "wiki": [],
        "code": [],
        "config": [],
        "assets": [],
        "workflow": [],
        "other": [],
    }
    for rel in files:
        norm = rel.replace("\\", "/")
        low = norm.lower()
        matched = False

        if norm.startswith("repowiki/"):
            cats["wiki"].append(norm)
            matched = True
        elif (
            norm.startswith("conversation-summaries/")
            or norm.startswith("code-research/")
            or norm.startswith(".codex/skills/")
            or norm.startswith(".codex/commands/")
            or norm.startswith(".codex/agents/")
            or norm in ("AGENTS.md", "CLAUDE.md", "README.md")
            or norm.startswith("../Books/")
            or low.endswith(".md")
        ):
            cats["docs"].append(norm)
            matched = True

        if norm.startswith(".codex/scripts/") or norm.startswith(".codex/tests/"):
            cats["workflow"].append(norm)
            matched = True

        if low.endswith(".cs") or low.endswith(".asmdef"):
            cats["code"].append(norm)
            matched = True

        if (
            norm.startswith("Assets/TEngine/Settings/")
            or norm.startswith("Assets/Editor/AssetBundleCollector/")
            or norm.startswith("Assets/AssetRaw/Configs/")
            or norm.startswith("Assets/StreamingAssets/")
            or norm.startswith("ProjectSettings/")
            or norm.startswith("Releases/")
        ):
            cats["config"].append(norm)
            matched = True

        if low.endswith((".prefab", ".unity", ".meta", ".mat", ".fontsettings")):
            cats["assets"].append(norm)
            matched = True

        if not matched:
            cats["other"].append(norm)

    return cats


def preflight(
    run,
    staged: bool = False,
    base_ref: str | None = None,
    paths: list[str] | None = None,
    skip_build: bool = False,
) -> dict:
    """Change-aware minimal check routing. Never reports fake pass on empty change sets."""
    ctx = run.context
    files = sorted({p.replace("\\", "/") for p in paths}) if paths is not None else changed_files(
        ctx, staged=staged, base_ref=base_ref
    )

    if not files:
        run.data["steps"].append({
            "name": "preflight-scope",
            "status": "skipped",
            "required": False,
            "message": "No changed files detected; preflight skipped (use verify --profile for full checks).",
            "result": {"changedCount": 0, "files": []},
        })
        return {"changedCount": 0, "skipped": True, "executedChecks": []}

    cats = classify_changes(files)
    executed: list[str] = []

    run.step("preflight-scope", lambda: {
        "changedCount": len(files),
        "categories": {k: len(v) for k, v in cats.items() if v},
        "sampleFiles": files[:30],
    })

    if cats["docs"]:
        executed.extend(["docs-audit", "structure"])
        run.step("docs-audit", lambda: checks.summary_docs(ctx))
        run.step("skill-and-document-structure", lambda: checks.structure(ctx))

    if cats["wiki"]:
        executed.append("wiki-audit")
        run.step("wiki-audit", lambda: docs_audit.audit_wiki(ctx.project))

    if cats["workflow"]:
        executed.append("workflow-unit-tests")
        run.step("workflow-unit-tests", lambda: checks.unit_tests(run))

    if cats["code"]:
        existing_code = [
            p for p in cats["code"]
            if not p.startswith("../") and (ctx.project / p).exists()
        ]
        if existing_code:
            executed.append("code-audit")
            run.step("code-audit", lambda: code_audit.audit(ctx, paths=existing_code))
        if not skip_build:
            executed.append("solution-build")
            run.step("solution-build", lambda: checks.build(run))

    if cats["config"] or cats["code"]:
        executed.append("config-audit")
        run.step("config-audit", lambda: config_audit.audit(ctx))

    if cats["assets"]:
        asset_targets = [
            p for p in cats["assets"]
            if not p.startswith("../") and p.lower().endswith((".prefab", ".unity")) and (ctx.project / p).exists()
        ]
        executed.append("asset-audit")
        run.step(
            "asset-audit",
            lambda: asset_audit.audit(ctx, paths=asset_targets if asset_targets else None),
        )

    return {
        "changedCount": len(files),
        "skipped": False,
        "categories": {k: len(v) for k, v in cats.items() if v},
        "executedChecks": executed,
    }


def validate_commit_message(message_text: str) -> tuple[list[str], list[str]]:
    """Validate commit message format per repository rules. Returns (errors, warnings)."""
    errors: list[str] = []
    warnings: list[str] = []

    lines = [ln.rstrip("\r") for ln in message_text.splitlines() if not ln.lstrip().startswith("#")]
    non_empty = [ln for ln in lines if ln.strip()]
    if not non_empty:
        errors.append("Commit message is empty.")
        return errors, warnings

    subject = non_empty[0].strip()
    if len(subject) > 100:
        warnings.append(f"Commit subject is long ({len(subject)} chars > 100).")
    if not CJK_RE.search(subject):
        warnings.append("Commit subject has no Chinese text; repo convention prefers Chinese primary descriptions.")

    for idx, line in enumerate(lines, start=1):
        stripped = line.strip()
        if ASSISTED_BY_LINE_RE.match(stripped):
            if not ASSISTED_BY_VALID_RE.match(stripped):
                errors.append(
                    f"Line {idx}: invalid AI attribution format '{stripped}'. "
                    "Expected 'assisted-by：{agent}：{model}' with full-width colons (：)."
                )

    return errors, warnings


def commit_check(
    context,
    message_file: Path | None = None,
    staged: bool = False,
    paths: list[str] | None = None,
    strict: bool = False,
) -> dict:
    """Pre-commit hygiene check for sensitive leaks, root temp files, .cs CRLF/BOM, and message format."""
    project = context.project.resolve()
    files = sorted({p.replace("\\", "/") for p in paths}) if paths is not None else changed_files(
        context, staged=staged
    )

    errors: list[str] = []
    warnings: list[str] = []

    generated_touched: list[str] = []
    non_generated_code_or_config = False

    for rel in files:
        if rel.startswith("../"):
            continue
        full = project / rel

        # 1. Stray root temporary files
        if "/" not in rel and ROOT_TEMP_RE.match(rel):
            errors.append(f"{rel}: stray root temporary script/file should not be committed.")

        if not full.is_file():
            continue

        # 2. .cs UTF-8 BOM / CRLF check
        if rel.lower().endswith(".cs"):
            raw_bytes = full.read_bytes()
            if raw_bytes.startswith(b"\xef\xbb\xbf"):
                errors.append(f"{rel}: .cs file contains UTF-8 BOM (project standard is UTF-8 without BOM).")
            if b"\r\n" in raw_bytes:
                warnings.append(f"{rel}: .cs file uses CRLF line endings (.editorconfig expects LF).")

        # 3. Sensitive path / credential scan
        skip_sensitive = any(rel == p or rel.startswith(p) for p in SENSITIVE_SCAN_SKIP_PREFIXES)
        if not skip_sensitive and full.suffix.lower() in TEXT_SCAN_EXTS:
            text = full.read_text(encoding="utf-8-sig", errors="replace")
            if docs_audit.MACHINE_PATH_RE.search(text):
                errors.append(f"{rel}: contains machine-specific absolute path (e.g. C:\\Users\\...).")
            if docs_audit.CREDENTIAL_RE.search(text):
                errors.append(f"{rel}: contains suspected secret or credential.")

        # 4. Generated files modified without source edits
        if any(rel.startswith(prefix) for prefix in GENERATED_PREFIXES):
            generated_touched.append(rel)
        elif rel.lower().endswith((".cs", ".unity", ".prefab", ".xlsx", ".csv", ".xml")):
            non_generated_code_or_config = True

    if generated_touched and not non_generated_code_or_config:
        warnings.append(
            f"Generated files modified without corresponding source changes ({len(generated_touched)} file(s)): "
            + ", ".join(generated_touched[:5])
        )

    # 5. Optional commit message validation
    message_checked = False
    if message_file is not None:
        msg_path = Path(message_file)
        if not msg_path.is_file():
            raise WorkflowError(f"Commit message file not found: {msg_path}")
        message_checked = True
        msg_errors, msg_warnings = validate_commit_message(msg_path.read_text(encoding="utf-8-sig"))
        errors.extend(msg_errors)
        warnings.extend(msg_warnings)

    result = {
        "checkedFiles": len(files),
        "messageChecked": message_checked,
        "errorCount": len(errors),
        "warningCount": len(warnings),
        "errors": errors,
        "warnings": warnings,
    }

    if errors:
        raise WorkflowError("Commit check failed:\n- " + "\n- ".join(errors), details=result)
    if strict and warnings:
        raise WorkflowError("Commit check failed in strict mode:\n- " + "\n- ".join(warnings), details=result)
    return result
