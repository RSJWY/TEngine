"""Zero-dependency health and budget audit for conversation-summaries and code-research."""

from __future__ import annotations

from collections import deque
from dataclasses import dataclass
from pathlib import Path
import re
import subprocess
from urllib.parse import unquote, urlsplit

from .core import WorkflowError, detect_repo_mode, detect_vcs


INDEX_MAX_ENTRIES = 100
INDEX_MAX_BYTES = 15 * 1024
ENTRY_MAX_KEYWORDS = 10
ENTRY_MAX_CONCLUSION_CHARS = 45
DOC_MAX_LINES = 300
DOC_MAX_BYTES = 32 * 1024

ALLOWED_FRONTMATTER_STATUS = frozenset({"active", "pending-verify", "settled", "superseded"})
ARCHIVABLE_STATUS = frozenset({"settled", "superseded"})

MACHINE_PATH_RE = re.compile(r"(?:[A-Za-z]:[\\/](?:Users|WorkSpace)[\\/]|/Users/[^/]+/)")
CREDENTIAL_RE = re.compile(r"\bsk-[A-Za-z0-9_-]{20,}")
LINK_RE = re.compile(r"!?\[(?:[^\[\]]|\[[^\[\]]*\])*\]\(([^)]+)\)")
ENTRY_LINK_RE = re.compile(r"^\s*-\s+\[((?:[^\[\]]|\[[^\[\]]*\])*)\]\(([^)]+)\)")
KEYWORDS_RE = re.compile(r"^\s*-\s*关键词[：:]\s*(.+?)\s*$")
CONCLUSION_RE = re.compile(r"^\s*-\s*结论[：:]\s*(.+?)\s*$")
FENCE_RE = re.compile(r"^\s*```")


@dataclass(frozen=True)
class AreaSpec:
    name: str
    rel_dir: str
    filename_pattern: re.Pattern[str]
    expected_naming: str


AREAS = (
    AreaSpec(
        name="summaries",
        rel_dir="conversation-summaries",
        filename_pattern=re.compile(r"^\d{4}-\d{2}-\d{2}-[a-z0-9]+(?:-[a-z0-9]+)*-summary\.md$"),
        expected_naming="YYYY-MM-DD-<kebab-slug>-summary.md",
    ),
    AreaSpec(
        name="code-research",
        rel_dir="conversation-summaries/code-research",
        filename_pattern=re.compile(r"^\d{4}-\d{2}-\d{2}-[a-z0-9]+(?:-[a-z0-9]+)*-research\.md$"),
        expected_naming="YYYY-MM-DD-<kebab-slug>-research.md",
    ),
)


def parse_frontmatter(text: str) -> dict[str, str] | None:
    """Parse minimal flat key: value YAML frontmatter at top of markdown."""
    lines = text.splitlines()
    if not lines or lines[0].strip() != "---":
        return None
    end_idx = None
    for idx in range(1, min(len(lines), 40)):
        if lines[idx].strip() == "---":
            end_idx = idx
            break
    if end_idx is None:
        return None
    meta: dict[str, str] = {}
    for line in lines[1:end_idx]:
        stripped = line.split("#", 1)[0].strip()
        if not stripped or ":" not in stripped:
            continue
        key, value = stripped.split(":", 1)
        meta[key.strip()] = value.strip().strip("'\"")
    return meta


def iter_markdown_links(text: str):
    """Yield (line_no, raw_target) for markdown links outside fenced code blocks."""
    in_fence = False
    for line_no, line in enumerate(text.splitlines(), start=1):
        if FENCE_RE.match(line):
            in_fence = not in_fence
            continue
        if in_fence:
            continue
        # Remove inline code spans before scanning markdown links.
        cleaned = re.sub(r"`[^`]*`", "", line)
        for match in LINK_RE.finditer(cleaned):
            yield line_no, match.group(1).strip()


def resolve_local_link(source_file: Path, raw_target: str) -> Path | None:
    """Return resolved local path if link targets a local file, else None."""
    target = raw_target.split()[0].strip("<>")
    parts = urlsplit(target)
    if parts.scheme or target.startswith("#") or not parts.path:
        return None
    return (source_file.parent / unquote(parts.path)).resolve()


def _rel(path: Path, project_root: Path) -> str:
    try:
        return path.resolve().relative_to(project_root.resolve()).as_posix()
    except ValueError:
        return path.as_posix()


def _check_relative_links(
    doc_path: Path, text: str, project_root: Path, errors: list[str]
) -> None:
    repo_root = project_root.parent.resolve()
    for line_no, raw_target in iter_markdown_links(text):
        dest = resolve_local_link(doc_path, raw_target)
        if dest is None:
            continue
        # Links outside project_root (e.g. parent framework repo Books/) are only checked
        # if that parent directory actually looks like the framework repo.
        try:
            dest.relative_to(project_root.resolve())
            in_project = True
        except ValueError:
            in_project = False
        if not in_project:
            if not (repo_root / "Books").is_dir():
                continue
        if not dest.exists():
            errors.append(f"{_rel(doc_path, project_root)}:{line_no}: broken link -> {raw_target}")


def _audit_area(project_root: Path, spec: AreaSpec) -> dict:
    area_dir = (project_root / spec.rel_dir).resolve()
    index_path = area_dir / "INDEX.md"
    archive_dir = area_dir / "archive"

    errors: list[str] = []
    warnings: list[str] = []
    archive_candidates: list[str] = []

    if not area_dir.is_dir():
        return {
            "area": spec.name,
            "present": False,
            "activeFiles": 0,
            "archivedFiles": 0,
            "indexEntries": 0,
            "indexBytes": 0,
            "errors": [],
            "warnings": [],
            "archiveCandidates": [],
        }

    active_files = sorted(p for p in area_dir.glob("*.md") if p.name != "INDEX.md")
    active_by_name = {p.name: p for p in active_files}
    archived_files = sorted(archive_dir.rglob("*.md")) if archive_dir.is_dir() else []

    if not index_path.is_file():
        errors.append(f"{spec.rel_dir}: missing INDEX.md")
        return {
            "area": spec.name,
            "present": True,
            "activeFiles": len(active_files),
            "archivedFiles": len(archived_files),
            "indexEntries": 0,
            "indexBytes": 0,
            "errors": errors,
            "warnings": warnings,
            "archiveCandidates": archive_candidates,
        }

    index_text = index_path.read_text(encoding="utf-8-sig")
    index_bytes = index_path.stat().st_size
    index_rel = _rel(index_path, project_root)

    if MACHINE_PATH_RE.search(index_text) or CREDENTIAL_RE.search(index_text):
        errors.append(f"{index_rel}: contains machine-specific path or suspected credential")

    _check_relative_links(index_path, index_text, project_root, errors)

    seen_active: dict[str, int] = {}
    active_entry_count = 0
    current_entry_label: str | None = None
    in_archive_section = False

    for line_no, line in enumerate(index_text.splitlines(), start=1):
        if re.match(r"^##\s+.*归档", line):
            in_archive_section = True
            current_entry_label = None
            continue
        if re.match(r"^##\s+", line):
            in_archive_section = False
            current_entry_label = None
            continue

        entry_match = ENTRY_LINK_RE.match(line)
        if entry_match:
            title, raw_target = entry_match.group(1), entry_match.group(2).strip()
            dest = resolve_local_link(index_path, raw_target)
            current_entry_label = None
            if dest is not None and not in_archive_section:
                if dest.parent == area_dir and dest.name != "INDEX.md":
                    active_entry_count += 1
                    current_entry_label = dest.name
                    if dest.name in seen_active:
                        errors.append(
                            f"{index_rel}:{line_no}: duplicate index entry for {dest.name} "
                            f"(first at line {seen_active[dest.name]})"
                        )
                    else:
                        seen_active[dest.name] = line_no
                    if "[已替代]" in title or "[已落地]" in title:
                        archive_candidates.append(
                            f"{spec.rel_dir}/{dest.name} (index title marked {title})"
                        )
            continue

        if current_entry_label is None:
            continue

        kw_match = KEYWORDS_RE.match(line)
        if kw_match:
            keywords = [k.strip() for k in re.split(r"[、,，]+", kw_match.group(1)) if k.strip()]
            if len(keywords) > ENTRY_MAX_KEYWORDS:
                warnings.append(
                    f"{index_rel}:{line_no}: {current_entry_label} has {len(keywords)} keywords "
                    f"(limit {ENTRY_MAX_KEYWORDS})"
                )
            continue

        concl_match = CONCLUSION_RE.match(line)
        if concl_match:
            conclusion = concl_match.group(1).strip()
            if len(conclusion) > ENTRY_MAX_CONCLUSION_CHARS:
                warnings.append(
                    f"{index_rel}:{line_no}: {current_entry_label} conclusion is {len(conclusion)} chars "
                    f"(limit {ENTRY_MAX_CONCLUSION_CHARS})"
                )
            continue

    for name in active_by_name:
        if name not in seen_active:
            errors.append(f"{spec.rel_dir}/{name}: active document is not listed in {index_rel}")

    if active_entry_count > INDEX_MAX_ENTRIES:
        warnings.append(
            f"{index_rel}: {active_entry_count} active entries exceed budget ({INDEX_MAX_ENTRIES})"
        )
    if index_bytes > INDEX_MAX_BYTES:
        warnings.append(
            f"{index_rel}: {index_bytes} bytes exceed budget ({INDEX_MAX_BYTES} bytes)"
        )

    topics: dict[str, list[str]] = {}
    for doc_path in active_files:
        doc_rel = _rel(doc_path, project_root)
        doc_text = doc_path.read_text(encoding="utf-8-sig")
        line_count = len(doc_text.splitlines())
        byte_count = doc_path.stat().st_size

        if MACHINE_PATH_RE.search(doc_text) or CREDENTIAL_RE.search(doc_text):
            errors.append(f"{doc_rel}: contains machine-specific path or suspected credential")

        _check_relative_links(doc_path, doc_text, project_root, errors)

        if not spec.filename_pattern.match(doc_path.name):
            warnings.append(
                f"{doc_rel}: filename does not match {spec.expected_naming}"
            )
        if line_count > DOC_MAX_LINES or byte_count > DOC_MAX_BYTES:
            warnings.append(
                f"{doc_rel}: {line_count} lines / {byte_count} bytes exceed budget "
                f"({DOC_MAX_LINES} lines / {DOC_MAX_BYTES} bytes)"
            )

        meta = parse_frontmatter(doc_text)
        if meta is not None:
            status = meta.get("status", "")
            if status and status not in ALLOWED_FRONTMATTER_STATUS:
                warnings.append(f"{doc_rel}: unknown frontmatter status '{status}'")
            if status in ARCHIVABLE_STATUS:
                archive_candidates.append(f"{doc_rel} (frontmatter status={status})")
            topic = meta.get("topic", "")
            if topic:
                topics.setdefault(topic, []).append(doc_path.name)

    for topic, names in sorted(topics.items()):
        if len(names) > 1:
            warnings.append(
                f"{spec.rel_dir}: multiple active docs share topic '{topic}': {', '.join(names)}"
            )

    return {
        "area": spec.name,
        "present": True,
        "activeFiles": len(active_files),
        "archivedFiles": len(archived_files),
        "indexEntries": active_entry_count,
        "indexBytes": index_bytes,
        "errors": errors,
        "warnings": warnings,
        "archiveCandidates": sorted(set(archive_candidates)),
    }


def _suggest_archive_target(spec: AreaSpec, filename: str) -> str:
    m = re.match(r"^(\d{4}-\d{2})-\d{2}-", filename)
    bucket = m.group(1) if m else "misc"
    return f"{spec.rel_dir}/archive/{bucket}/{filename}"


def _audit_wiki_resolve_link(doc_path: Path, raw_target: str, project_root: Path) -> Path | None:
    target = raw_target.split()[0].strip("<>")
    parts = urlsplit(target)
    if parts.scheme or target.startswith("#") or not parts.path:
        return None
    decoded = unquote(parts.path)
    if decoded.startswith("repowiki/"):
        return (project_root / decoded).resolve()
    return (doc_path.parent / decoded).resolve()


def audit_wiki(project_root: Path, strict: bool = False) -> dict:
    """Audit repowiki/ for broken relative links, orphan pages, and sensitive paths."""
    project_root = Path(project_root).resolve()
    wiki_root = project_root / "repowiki" / "zh" / "content"
    if not wiki_root.is_dir():
        wiki_root = project_root / "repowiki"
    if not wiki_root.is_dir():
        return {
            "present": False,
            "pageCount": 0,
            "entryFile": None,
            "reachableCount": 0,
            "orphanPages": [],
            "errors": [],
            "warnings": [],
        }

    pages = sorted(p.resolve() for p in wiki_root.rglob("*.md") if p.is_file())
    page_set = set(pages)

    entry_file = None
    for candidate in (wiki_root / "index.md", wiki_root / "README.md", project_root / "repowiki" / "index.md"):
        if candidate.is_file():
            entry_file = candidate.resolve()
            break

    errors: list[str] = []
    warnings: list[str] = []
    adjacency: dict[Path, set[Path]] = {p: set() for p in pages}

    for page in pages:
        rel = _rel(page, project_root)
        text = page.read_text(encoding="utf-8-sig", errors="replace")
        if MACHINE_PATH_RE.search(text) or CREDENTIAL_RE.search(text):
            errors.append(f"{rel}: contains machine-specific path or suspected credential")

        for line_no, raw_target in iter_markdown_links(text):
            dest = _audit_wiki_resolve_link(page, raw_target, project_root)
            if dest is None:
                continue
            if not dest.exists():
                warnings.append(f"{rel}:{line_no}: broken relative link -> {raw_target}")
                continue
            if dest.is_file() and dest in page_set:
                adjacency[page].add(dest)
            elif dest.is_dir():
                for child in dest.rglob("*.md"):
                    rc = child.resolve()
                    if rc in page_set:
                        adjacency[page].add(rc)

    reachable: set[Path] = set()
    if entry_file and entry_file in page_set:
        queue: deque[Path] = deque([entry_file])
        reachable.add(entry_file)
        while queue:
            cur = queue.popleft()
            for nxt in adjacency.get(cur, ()):
                if nxt not in reachable:
                    reachable.add(nxt)
                    queue.append(nxt)
        orphans = sorted(_rel(p, project_root) for p in pages if p not in reachable)
        for orphan in orphans:
            warnings.append(f"{orphan}: orphan wiki page unreachable from {_rel(entry_file, project_root)}")
    else:
        orphans = []
        warnings.append(f"{_rel(wiki_root, project_root)}: missing entry page (index.md or README.md)")

    result = {
        "present": True,
        "pageCount": len(pages),
        "entryFile": _rel(entry_file, project_root) if entry_file else None,
        "reachableCount": len(reachable),
        "orphanPages": orphans,
        "errorCount": len(errors),
        "warningCount": len(warnings),
        "errors": errors,
        "warnings": warnings,
    }
    if errors:
        raise WorkflowError("Wiki audit failed:\n- " + "\n- ".join(errors), details=result)
    if strict and warnings:
        raise WorkflowError(
            "Wiki audit failed in strict mode (warnings present):\n- " + "\n- ".join(warnings[:20]),
            details=result,
        )
    return result


def collect_archive_candidates(project_root: Path) -> list[dict]:
    """Read-only structured list of settled/superseded docs with suggested archive paths."""
    project_root = Path(project_root).resolve()
    items: list[dict] = []
    seen: set[tuple[str, str]] = set()

    for spec in AREAS:
        area_dir = (project_root / spec.rel_dir).resolve()
        if not area_dir.is_dir():
            continue
        index_path = area_dir / "INDEX.md"
        if index_path.is_file():
            in_archive = False
            for line in index_path.read_text(encoding="utf-8-sig").splitlines():
                if re.match(r"^##\s+.*归档", line):
                    in_archive = True
                    continue
                if re.match(r"^##\s+", line):
                    in_archive = False
                    continue
                if in_archive:
                    continue
                m = ENTRY_LINK_RE.match(line)
                if not m:
                    continue
                title, raw_target = m.group(1), m.group(2).strip()
                dest = resolve_local_link(index_path, raw_target)
                if dest and dest.parent == area_dir and dest.name != "INDEX.md":
                    if "[已替代]" in title or "[已落地]" in title:
                        rel_doc = f"{spec.rel_dir}/{dest.name}"
                        key = (spec.name, rel_doc)
                        if key not in seen:
                            seen.add(key)
                            items.append({
                                "area": spec.name,
                                "file": rel_doc,
                                "reason": f"index title marked {title}",
                                "suggestedTarget": _suggest_archive_target(spec, dest.name),
                            })

        for doc_path in sorted(p for p in area_dir.glob("*.md") if p.name != "INDEX.md"):
            meta = parse_frontmatter(doc_path.read_text(encoding="utf-8-sig"))
            if meta and meta.get("status", "") in ARCHIVABLE_STATUS:
                rel_doc = _rel(doc_path, project_root)
                key = (spec.name, rel_doc)
                if key not in seen:
                    seen.add(key)
                    items.append({
                        "area": spec.name,
                        "file": rel_doc,
                        "reason": f"frontmatter status={meta['status']}",
                        "suggestedTarget": _suggest_archive_target(spec, doc_path.name),
                    })

    return items


def framework_sync_reminders(project_root: Path, repo_mode: str = "auto") -> list[str]:
    """In framework mode, remind to sync Books/Fork and repowiki when Assets/TEngine/ is modified."""
    project_root = Path(project_root).resolve()
    resolved_mode = detect_repo_mode(project_root, repo_mode)
    if resolved_mode != "framework":
        return []
    vcs, _vcs_root = detect_vcs(project_root)
    changed: list[str] = []
    try:
        if vcs == "git":
            proc = subprocess.run(
                ["git", "-c", "core.quotepath=false", "status", "--porcelain", "--", "Assets/TEngine"],
                cwd=project_root,
                capture_output=True,
                text=True,
                encoding="utf-8",
                errors="replace",
                timeout=10,
            )
            if proc.returncode == 0:
                changed = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
        elif vcs == "svn":
            proc = subprocess.run(
                ["svn", "status", "Assets/TEngine"],
                cwd=project_root,
                capture_output=True,
                text=True,
                encoding="utf-8",
                errors="replace",
                timeout=10,
            )
            if proc.returncode == 0:
                changed = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
    except (OSError, subprocess.SubprocessError):
        return []

    if not changed:
        return []
    return [
        f"Framework core Assets/TEngine/ has {len(changed)} modified item(s); verify sync with ../Books/Fork/, ../Books/Fork/CHANGELOG.md, and repowiki/."
    ]


def audit(
    project_root: Path,
    strict: bool = False,
    *,
    include_wiki: bool = False,
    archive_candidates_only: bool = False,
    repo_mode: str = "auto",
) -> dict:
    """Audit conversation-summaries and code-research. Raises WorkflowError on hard errors."""
    project_root = Path(project_root).resolve()
    if archive_candidates_only:
        candidates = collect_archive_candidates(project_root)
        return {
            "mode": "archive-candidates",
            "count": len(candidates),
            "candidates": candidates,
        }

    area_reports = [_audit_area(project_root, spec) for spec in AREAS]
    all_errors = [err for rep in area_reports for err in rep["errors"]]
    all_warnings = [warn for rep in area_reports for warn in rep["warnings"]]
    all_candidates = [cand for rep in area_reports for cand in rep["archiveCandidates"]]
    candidate_details = collect_archive_candidates(project_root)
    reminders = framework_sync_reminders(project_root, repo_mode=repo_mode)

    wiki_report = None
    if include_wiki:
        try:
            wiki_report = audit_wiki(project_root, strict=False)
        except WorkflowError as exc:
            wiki_report = exc.details or {"errors": [str(exc)], "warnings": []}
            all_errors.extend(wiki_report.get("errors", []))
        if wiki_report:
            all_warnings.extend(wiki_report.get("warnings", []))

    summary = {
        "areas": {
            rep["area"]: {
                "activeFiles": rep["activeFiles"],
                "archivedFiles": rep["archivedFiles"],
                "indexEntries": rep["indexEntries"],
                "indexBytes": rep["indexBytes"],
                "errorCount": len(rep["errors"]),
                "warningCount": len(rep["warnings"]),
            }
            for rep in area_reports
        },
        "errors": all_errors,
        "warnings": all_warnings,
        "archiveCandidates": all_candidates,
        "archiveCandidateDetails": candidate_details,
        "frameworkSyncReminders": reminders,
    }
    if wiki_report is not None:
        summary["wiki"] = {
            "pageCount": wiki_report.get("pageCount", 0),
            "reachableCount": wiki_report.get("reachableCount", 0),
            "orphanCount": len(wiki_report.get("orphanPages", [])),
            "errorCount": len(wiki_report.get("errors", [])),
            "warningCount": len(wiki_report.get("warnings", [])),
        }

    if all_errors:
        raise WorkflowError("Summary docs audit failed:\n- " + "\n- ".join(all_errors), details=summary)
    if strict and all_warnings:
        raise WorkflowError(
            "Summary docs audit failed in strict mode (warnings present):\n- "
            + "\n- ".join(all_warnings),
            details=summary,
        )
    return summary
