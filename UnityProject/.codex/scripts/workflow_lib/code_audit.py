"""Offline static code audit for TEngine Fork engineering rules (zero external dependencies)."""

from collections import Counter
import json
from pathlib import Path
import re

from .core import Context, WorkflowError


DEFAULT_CODE_ROOTS = ("Assets/GameScripts", "Assets/Editor")
EXCLUDED_DIR_PARTS = {
    "Generated",
    "Plugins",
    "ThirdParty",
    "External",
    "obj",
    "bin",
}
HOTFIX_MODULE_INFRA_ALLOWLIST = (
    "Assets/GameScripts/HotFix/GameLogic/GameModule.cs",
    "Assets/GameScripts/HotFix/GameLogic/SingletonSystem/",
    "Assets/GameScripts/HotFix/GameLogic/Module/UIModule/",
)

IGNORE_LINE_RE = re.compile(r"//\s*workflow-audit-ignore:\s*([a-z0-9_,-]+)(.*)$", re.I)
IGNORE_FILE_RE = re.compile(r"//\s*workflow-audit-ignore-file:\s*([a-z0-9_,-]+)(.*)$", re.I)

BANNED_LEGACY_PATTERNS = (
    ("YOOASSET_LEGACY_API", re.compile(r"\bYOOASSET_LEGACY_API\b")),
    ("BeginDownload(", re.compile(r"\.\s*BeginDownload\s*\(")),
    ("EncryptionType.XXTEA", re.compile(r"\bEncryptionType\.XXTEA\b")),
    ("XXTEAEncryption", re.compile(r"\bXXTEAEncryption\b")),
    ("HybridCLRBridge", re.compile(r"\bHybridCLRBridge\b")),
    ("LoopListView2", re.compile(r"\bLoopListView2\b")),
    ("LoopGridView", re.compile(r"\bLoopGridView\b")),
    ("PlayerPrefs.DeleteAll(", re.compile(r"\bPlayerPrefs\.DeleteAll\s*\(")),
)

OBFUZ_INIT_RE = re.compile(
    r"EncryptionService\s*<[^>]+>\s*\.\s*Encryptor\s*=|\bnew\s+GeneratedEncryptionVirtualMachine\s*\("
)
MODULE_DIRECT_RE = re.compile(r"\bModuleSystem\.GetModule\s*<")
UTILITY_CLASS_RE = re.compile(r"\b(?:public|internal|private|protected)?\s*(?:static\s+|sealed\s+|abstract\s+|partial\s+)*class\s+Utility\b")
NAMESPACE_GAMELOGIC_RE = re.compile(r"^\s*namespace\s+GameLogic(?:\s*[\{;]|$)", re.M)

BUSINESS_DEBUG_LOG_RE = re.compile(r"\b(?:UnityEngine\.)?Debug\.Log(?:Warning|Error|Exception|Assertion)?\s*\(")
BUSINESS_RESOLUTION_RE = re.compile(r"\bScreen\.SetResolution\s*\(")
BUSINESS_INVOKE_RE = re.compile(r"(?<!\.)\bInvoke\s*\(\s*(?:\"|nameof\s*\()|\bInvokeRepeating\s*\(")
BUSINESS_COROUTINE_RE = re.compile(r"\bStartCoroutine\s*\(")

ATTR_CLIENT_SAVEDATA_RE = re.compile(r"\[\s*ClientSaveData(?:Attribute)?\b")
ATTR_NINO_TYPE_RE = re.compile(r"\[\s*NinoType(?:Attribute)?\b")
CLASS_DECL_RE = re.compile(
    r"^\s*(?:public|internal|private|protected)?\s*"
    r"(?:(?:static|sealed|abstract|partial|new)\s+)*"
    r"class\s+([A-Za-z_][A-Za-z0-9_]*)\b"
)
PRIVATE_SET_RE = re.compile(r"\bprivate\s+set\s*;")

META_GUID_RE = re.compile(r"^guid:\s*([0-9a-fA-F]{32})\s*$", re.M)


def _rel_posix(path: Path, root: Path) -> str:
    try:
        return path.resolve().relative_to(root.resolve()).as_posix()
    except ValueError:
        return path.as_posix()


def _is_excluded_path(rel_posix: str) -> bool:
    parts = Path(rel_posix).parts
    if any(part in EXCLUDED_DIR_PARTS or part.endswith("~") for part in parts):
        return True
    if rel_posix.endswith(".g.cs"):
        return True
    return False


def _strip_comments_preserve_lines(source: str) -> list[str]:
    """Strip C# // and /* */ comments while preserving exact line count and string contents masked."""
    out: list[str] = []
    i = 0
    n = len(source)
    in_block = False
    in_line = False
    in_string = False
    in_verbatim = False
    in_char = False

    while i < n:
        ch = source[i]
        nxt = source[i + 1] if i + 1 < n else ""

        if in_line:
            if ch == "\n":
                in_line = False
                out.append("\n")
            i += 1
            continue

        if in_block:
            if ch == "*" and nxt == "/":
                in_block = False
                i += 2
            else:
                if ch == "\n":
                    out.append("\n")
                i += 1
            continue

        if in_verbatim:
            if ch == '"' and nxt == '"':
                out.append("  ")
                i += 2
            elif ch == '"':
                in_verbatim = False
                out.append('"')
                i += 1
            else:
                out.append("\n" if ch == "\n" else " ")
                i += 1
            continue

        if in_string:
            if ch == "\\" and i + 1 < n:
                out.append("  ")
                i += 2
            elif ch == '"':
                in_string = False
                out.append('"')
                i += 1
            else:
                out.append("\n" if ch == "\n" else " ")
                i += 1
            continue

        if in_char:
            if ch == "\\" and i + 1 < n:
                out.append("  ")
                i += 2
            elif ch == "'":
                in_char = False
                out.append("'")
                i += 1
            else:
                out.append(" ")
                i += 1
            continue

        if ch == "/" and nxt == "/":
            in_line = True
            i += 2
            continue
        if ch == "/" and nxt == "*":
            in_block = True
            i += 2
            continue
        if ch == "@" and nxt == '"':
            in_verbatim = True
            out.append('@"')
            i += 2
            continue
        if ch == "$" and nxt == "@" and i + 2 < n and source[i + 2] == '"':
            in_verbatim = True
            out.append('$@"')
            i += 3
            continue
        if ch == "@" and nxt == "$" and i + 2 < n and source[i + 2] == '"':
            in_verbatim = True
            out.append('@$"')
            i += 3
            continue
        if ch == '"':
            in_string = True
            out.append('"')
            i += 1
            continue
        if ch == "'":
            in_char = True
            out.append("'")
            i += 1
            continue

        out.append(ch)
        i += 1

    return "".join(out).splitlines()


def _parse_ignores(raw_lines: list[str]) -> tuple[set[str], dict[int, set[str]]]:
    file_ignores: set[str] = set()
    line_ignores: dict[int, set[str]] = {}
    for idx, line in enumerate(raw_lines, start=1):
        fm = IGNORE_FILE_RE.search(line)
        if fm:
            rules = {r.strip().lower() for r in fm.group(1).split(",") if r.strip()}
            file_ignores.update(rules)
            continue
        lm = IGNORE_LINE_RE.search(line)
        if lm:
            rules = {r.strip().lower() for r in lm.group(1).split(",") if r.strip()}
            line_ignores.setdefault(idx, set()).update(rules)
            line_ignores.setdefault(idx + 1, set()).update(rules)
    return file_ignores, line_ignores


def _is_ignored(rule: str, line_no: int, file_ignores: set[str], line_ignores: dict[int, set[str]]) -> bool:
    key = rule.lower()
    if key in file_ignores or "all" in file_ignores:
        return True
    scoped = line_ignores.get(line_no, set())
    return key in scoped or "all" in scoped


def _iter_target_files(context: Context, paths: list[str] | None) -> tuple[list[Path], list[Path]]:
    cs_files: list[Path] = []
    asmdef_files: list[Path] = []
    seen: set[Path] = set()

    roots: list[Path] = []
    if paths:
        for raw in paths:
            p = Path(raw)
            if not p.is_absolute():
                p = context.project / p
            roots.append(p)
    else:
        for rel in DEFAULT_CODE_ROOTS:
            p = context.project / rel
            if p.exists():
                roots.append(p)

    for root in roots:
        if not root.exists():
            continue
        candidates = [root] if root.is_file() else sorted(root.rglob("*"))
        for path in candidates:
            if not path.is_file():
                continue
            resolved = path.resolve()
            if resolved in seen:
                continue
            rel = _rel_posix(path, context.project)
            if _is_excluded_path(rel):
                continue
            if path.suffix == ".cs":
                seen.add(resolved)
                cs_files.append(path)
            elif path.suffix == ".asmdef":
                seen.add(resolved)
                asmdef_files.append(path)

    return cs_files, asmdef_files


def _index_all_asmdefs(project: Path) -> tuple[dict[str, dict], dict[str, dict]]:
    by_name: dict[str, dict] = {}
    by_guid: dict[str, dict] = {}
    search_roots = [project / "Assets", project / "Packages"]
    for root in search_roots:
        if not root.is_dir():
            continue
        for asmdef in sorted(root.rglob("*.asmdef")):
            try:
                data = json.loads(asmdef.read_text(encoding="utf-8-sig"))
            except (OSError, json.JSONDecodeError):
                continue
            if not isinstance(data, dict):
                continue
            name = str(data.get("name") or asmdef.stem)
            include_platforms = [str(p) for p in (data.get("includePlatforms") or [])]
            is_editor_only = include_platforms == ["Editor"]
            entry = {
                "name": name,
                "path": asmdef,
                "includePlatforms": include_platforms,
                "isEditorOnly": is_editor_only,
                "references": [str(r) for r in (data.get("references") or [])],
            }
            by_name[name] = entry
            meta = Path(f"{asmdef}.meta")
            if meta.is_file():
                try:
                    m = META_GUID_RE.search(meta.read_text(encoding="utf-8-sig", errors="replace"))
                    if m:
                        by_guid[m.group(1).lower()] = entry
                except OSError:
                    pass
    return by_name, by_guid


def _check_asmdefs(
    context: Context,
    asmdefs: list[Path],
    add_finding,
) -> None:
    if not asmdefs:
        return
    by_name, by_guid = _index_all_asmdefs(context.project)
    for asmdef in asmdefs:
        rel = _rel_posix(asmdef, context.project)
        try:
            data = json.loads(asmdef.read_text(encoding="utf-8-sig"))
        except (OSError, json.JSONDecodeError) as exc:
            add_finding("asmdef-editor-ref", "error", rel, 1, f"Invalid .asmdef JSON: {exc}")
            continue
        include_platforms = [str(p) for p in (data.get("includePlatforms") or [])]
        if "Editor" in include_platforms:
            continue
        for ref in data.get("references") or []:
            ref_str = str(ref)
            target = None
            if ref_str.upper().startswith("GUID:"):
                guid = ref_str.split(":", 1)[1].strip().lower()
                target = by_guid.get(guid)
            else:
                target = by_name.get(ref_str)
            if target and target["isEditorOnly"]:
                add_finding(
                    "asmdef-editor-ref",
                    "error",
                    rel,
                    1,
                    f"Runtime asmdef '{data.get('name', asmdef.stem)}' references Editor-only asmdef '{target['name']}' ({ref_str})",
                )


def _check_obfuz_editor_guard(clean_lines: list[str], rel: str, add_finding) -> None:
    # Track active preprocessor stack: each entry is (expr, in_else)
    stack: list[tuple[str, bool]] = []

    def is_guarded_non_editor() -> bool:
        for expr, in_else in stack:
            has_not_editor = bool(re.search(r"!\s*UNITY_EDITOR\b", expr))
            has_pos_editor = bool(re.search(r"(?<!\!)\bUNITY_EDITOR\b", expr)) and not has_not_editor
            if not in_else and has_not_editor:
                return True
            if in_else and has_pos_editor:
                return True
        return False

    for line_no, line in enumerate(clean_lines, start=1):
        stripped = line.strip()
        if stripped.startswith("#if "):
            stack.append((stripped[4:].strip(), False))
            continue
        if stripped.startswith("#elif "):
            if stack:
                stack[-1] = (stripped[6:].strip(), False)
            continue
        if stripped.startswith("#else"):
            if stack:
                stack[-1] = (stack[-1][0], True)
            continue
        if stripped.startswith("#endif"):
            if stack:
                stack.pop()
            continue

        if OBFUZ_INIT_RE.search(line) and not is_guarded_non_editor():
            add_finding(
                "obfuz-editor-guard",
                "error",
                rel,
                line_no,
                "Obfuz secret key initialization must be guarded by '#if !UNITY_EDITOR'",
            )


def _check_nino_savedata_contract(clean_lines: list[str], rel: str, add_finding) -> None:
    # Scan for [ClientSaveData...] attributes attached to class declarations.
    n = len(clean_lines)
    i = 0
    while i < n:
        line = clean_lines[i]
        if not ATTR_CLIENT_SAVEDATA_RE.search(line):
            i += 1
            continue

        # Collect contiguous attribute block around line i (look back & forward until class declaration).
        attr_start = i
        while attr_start > 0 and (
            clean_lines[attr_start - 1].strip().startswith("[")
            or clean_lines[attr_start - 1].strip() == ""
        ):
            attr_start -= 1

        decl_idx = i + 1
        while decl_idx < n and not CLASS_DECL_RE.search(clean_lines[decl_idx]):
            stripped = clean_lines[decl_idx].strip()
            if stripped and not stripped.startswith("[") and not stripped.startswith("#"):
                break
            decl_idx += 1

        if decl_idx >= n or not CLASS_DECL_RE.search(clean_lines[decl_idx]):
            i += 1
            continue

        attr_block = "\n".join(clean_lines[attr_start:decl_idx])
        class_line = clean_lines[decl_idx]
        class_name = CLASS_DECL_RE.search(class_line).group(1)

        if not ATTR_NINO_TYPE_RE.search(attr_block):
            add_finding(
                "nino-savedata-contract",
                "error",
                rel,
                decl_idx + 1,
                f"[ClientSaveData] class '{class_name}' is missing required [NinoType] attribute",
            )
        if not re.search(r"\bpartial\b", class_line):
            add_finding(
                "nino-savedata-contract",
                "error",
                rel,
                decl_idx + 1,
                f"[ClientSaveData] class '{class_name}' must be declared 'partial' for Nino source generator",
            )

        # Scan class body using brace depth to catch 'private set;'
        depth = 0
        body_started = False
        j = decl_idx
        while j < n:
            ln = clean_lines[j]
            opens = ln.count("{")
            closes = ln.count("}")
            if opens:
                body_started = True
            if body_started and PRIVATE_SET_RE.search(ln):
                add_finding(
                    "nino-savedata-contract",
                    "error",
                    rel,
                    j + 1,
                    f"[ClientSaveData] class '{class_name}' uses 'private set;' (use 'internal set;' or 'set;' for Nino compatibility)",
                )
            depth += opens - closes
            if body_started and depth <= 0:
                break
            j += 1

        i = max(decl_idx + 1, j + 1)


def _check_resource_lifecycle(clean_lines: list[str], rel: str, add_finding) -> None:
    if not rel.startswith("Assets/GameScripts/"):
        return
    joined = "\n".join(clean_lines)

    # 1. LoadAsset / LoadAssetAsync without UnloadAsset (exclude known loader/wrapper classes)
    skip_load_paths = (
        "IUIResourceLoader.cs",
        "AssetReference",
        "UIModule.cs",
        "UIBase.cs",
        "UIWindow.cs",
        "SceneLoader",
    )
    if not any(tok in rel for tok in skip_load_paths):
        load_match = re.search(r"\.\s*LoadAsset(?:Async)?\s*(?:<|\()", joined)
        if load_match and not re.search(r"\bUnloadAsset\s*\(", joined):
            line_no = joined[: load_match.start()].count("\n") + 1
            add_finding(
                "resource-lifecycle-hint",
                "warning",
                rel,
                line_no,
                "Calls LoadAsset/LoadAssetAsync without matching UnloadAsset in the same file",
            )

    # 2. CreateAnimPlayable without DestroyAnimPlayable
    anim_match = re.search(r"\bCreateAnimPlayable\s*\(", joined)
    if anim_match and not re.search(r"\bDestroyAnimPlayable\s*\(", joined):
        line_no = joined[: anim_match.start()].count("\n") + 1
        add_finding(
            "resource-lifecycle-hint",
            "warning",
            rel,
            line_no,
            "Calls CreateAnimPlayable without matching DestroyAnimPlayable in the same file",
        )

    # 3. AddEventListener without RemoveEventListener / RemoveAllListeners outside UIWindow/UIWidget
    is_ui_managed = bool(re.search(r":\s*[^{;\n]*\b(?:UIWindow|UIWidget|UIBase)\b", joined))
    if not is_ui_managed:
        evt_match = re.search(r"\bAddEventListener\s*(?:<|\()", joined)
        if evt_match and not re.search(r"\b(?:RemoveEventListener|RemoveAllListeners)\s*(?:<|\()", joined):
            line_no = joined[: evt_match.start()].count("\n") + 1
            add_finding(
                "resource-lifecycle-hint",
                "warning",
                rel,
                line_no,
                "Calls AddEventListener outside UIWindow/UIWidget without RemoveEventListener/RemoveAllListeners",
            )


def _is_hotfix_module_infra(rel: str) -> bool:
    for prefix in HOTFIX_MODULE_INFRA_ALLOWLIST:
        if prefix.endswith("/"):
            if rel.startswith(prefix):
                return True
        elif rel == prefix:
            return True
    return False


def audit(context: Context, paths: list[str] | None = None, strict: bool = False) -> dict:
    cs_files, asmdef_files = _iter_target_files(context, paths)
    errors: list[dict] = []
    warnings: list[dict] = []
    suppressed = 0

    def emit(
        rule: str,
        severity: str,
        rel: str,
        line_no: int,
        message: str,
        file_ignores: set[str] | None = None,
        line_ignores: dict[int, set[str]] | None = None,
    ) -> None:
        nonlocal suppressed
        if file_ignores is not None and line_ignores is not None:
            if _is_ignored(rule, line_no, file_ignores, line_ignores):
                suppressed += 1
                return
        entry = {
            "rule": rule,
            "severity": severity,
            "file": rel,
            "line": line_no,
            "message": message,
        }
        if severity == "error":
            errors.append(entry)
        else:
            warnings.append(entry)

    # 1. Check asmdef references
    _check_asmdefs(
        context,
        asmdef_files,
        lambda rule, sev, rel, ln, msg: emit(rule, sev, rel, ln, msg),
    )

    # 2. Check C# files
    for cs_path in cs_files:
        rel = _rel_posix(cs_path, context.project)
        raw_bytes = cs_path.read_bytes()
        has_bom = raw_bytes.startswith(b"\xef\xbb\xbf")
        has_crlf = b"\r\n" in raw_bytes

        text = raw_bytes.decode("utf-8-sig", errors="replace")
        raw_lines = text.splitlines()
        file_ignores, line_ignores = _parse_ignores(raw_lines)
        clean_lines = _strip_comments_preserve_lines(text)
        clean_joined = "\n".join(clean_lines)

        def add_finding(rule: str, sev: str, file_rel: str, ln: int, msg: str) -> None:
            emit(rule, sev, file_rel, ln, msg, file_ignores, line_ignores)

        # cs-encoding-eol (warning)
        if has_bom or has_crlf:
            issues = []
            if has_bom:
                issues.append("UTF-8 BOM")
            if has_crlf:
                issues.append("CRLF line endings")
            add_finding(
                "cs-encoding-eol",
                "warning",
                rel,
                1,
                f"C# file violates .editorconfig encoding/EOL ({', '.join(issues)}; expected UTF-8 without BOM + LF)",
            )

        is_hotfix = rel.startswith("Assets/GameScripts/HotFix/")
        in_gamelogic_ns = bool(NAMESPACE_GAMELOGIC_RE.search(clean_joined))

        for line_no, line in enumerate(clean_lines, start=1):
            # module-direct-access (error)
            if is_hotfix and not _is_hotfix_module_infra(rel) and MODULE_DIRECT_RE.search(line):
                add_finding(
                    "module-direct-access",
                    "error",
                    rel,
                    line_no,
                    "HotFix business code must access modules via GameModule.XXX instead of ModuleSystem.GetModule<T>()",
                )

            # gamelogic-utility-shadow (error)
            if in_gamelogic_ns and UTILITY_CLASS_RE.search(line):
                add_finding(
                    "gamelogic-utility-shadow",
                    "error",
                    rel,
                    line_no,
                    "Defining 'class Utility' inside namespace GameLogic shadows TEngine.Utility",
                )

            # banned-legacy-api (error)
            for label, pattern in BANNED_LEGACY_PATTERNS:
                if pattern.search(line):
                    add_finding(
                        "banned-legacy-api",
                        "error",
                        rel,
                        line_no,
                        f"Banned legacy API '{label}' detected",
                    )

            # business-api-policy (warning)
            if is_hotfix and not any(tok in rel for tok in ("ErrorLogger/", "LogUI.cs")):
                if BUSINESS_DEBUG_LOG_RE.search(line):
                    add_finding(
                        "business-api-policy",
                        "warning",
                        rel,
                        line_no,
                        "Use TEngine Log.* instead of UnityEngine.Debug.Log* in HotFix business code",
                    )
                if BUSINESS_RESOLUTION_RE.search(line):
                    add_finding(
                        "business-api-policy",
                        "warning",
                        rel,
                        line_no,
                        "Use GameModule.Screen instead of Screen.SetResolution directly",
                    )
                if BUSINESS_INVOKE_RE.search(line):
                    add_finding(
                        "business-api-policy",
                        "warning",
                        rel,
                        line_no,
                        "Use GameModule.Timer or UniTask instead of MonoBehaviour Invoke/InvokeRepeating",
                    )
                if BUSINESS_COROUTINE_RE.search(line):
                    add_finding(
                        "business-api-policy",
                        "warning",
                        rel,
                        line_no,
                        "Prefer UniTask over StartCoroutine in HotFix business code",
                    )

        # obfuz-editor-guard (error)
        _check_obfuz_editor_guard(clean_lines, rel, add_finding)

        # nino-savedata-contract (error)
        _check_nino_savedata_contract(clean_lines, rel, add_finding)

        # resource-lifecycle-hint (warning)
        _check_resource_lifecycle(clean_lines, rel, add_finding)

    counts = Counter(item["rule"] for item in errors + warnings)
    result = {
        "scannedFiles": len(cs_files),
        "scannedAsmdefs": len(asmdef_files),
        "suppressedCount": suppressed,
        "errorCount": len(errors),
        "warningCount": len(warnings),
        "countsByRule": dict(sorted(counts.items())),
        "errors": errors,
        "warnings": warnings,
        "strict": strict,
    }
    if errors:
        raise WorkflowError(
            f"Code audit failed with {len(errors)} error(s) and {len(warnings)} warning(s)",
            details=result,
        )
    if strict and warnings:
        raise WorkflowError(
            f"Code audit strict mode failed with {len(warnings)} warning(s)",
            details=result,
        )
    return result
