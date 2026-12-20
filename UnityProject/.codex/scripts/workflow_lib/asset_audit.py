"""Offline Unity asset integrity audit (.meta, GUID, Missing Script, UI Prefab health)."""

from collections import Counter
import os
from pathlib import Path
import re

from .core import Context, WorkflowError
from .unity import find_unity_executable


META_GUID_RE = re.compile(r"^guid:\s*([0-9a-fA-F]{32})\s*$", re.M)
SCRIPT_REF_RE = re.compile(
    r"^\s*m_Script:\s*\{fileID:\s*(-?\d+)(?:,\s*guid:\s*([0-9a-fA-F]{32}),\s*type:\s*\d+)?\s*\}",
    re.M,
)
ASSET_REF_RE = re.compile(
    r"^\s*(m_[fF]ontAsset|m_Material|m_sharedMaterial|m_Sprite):\s*\{fileID:\s*(-?\d+)(?:,\s*guid:\s*([0-9a-fA-F]{32}),\s*type:\s*(\d+))?\s*\}",
)
BUILTIN_GUID_PREFIXES = ("0000000000000000",)
IGNORED_FILENAMES = {".DS_Store", "Thumbs.db", "desktop.ini"}
IGNORED_SUFFIXES = (".tmp", ".orig", ".bak")


def _rel_posix(path: Path, root: Path) -> str:
    try:
        return path.resolve().relative_to(root.resolve()).as_posix()
    except ValueError:
        return path.as_posix()


def _is_unity_ignored(name: str) -> bool:
    if name in IGNORED_FILENAMES:
        return True
    if name.startswith("."):
        return True
    if name.endswith("~"):
        return True
    if any(name.endswith(s) for s in IGNORED_SUFFIXES):
        return True
    return False


def _extract_meta_guid(meta_path: Path) -> str | None:
    try:
        # Read first 1KB — Unity writes guid on line 2 of .meta
        with meta_path.open("rb") as fh:
            head = fh.read(1024).decode("utf-8-sig", errors="replace")
        m = META_GUID_RE.search(head)
        return m.group(1).lower() if m else None
    except OSError:
        return None


def _builtin_package_roots(context: Context) -> list[Path]:
    roots: list[Path] = []
    unity_exe = find_unity_executable(context)
    if unity_exe and unity_exe.is_file():
        # Windows: <ver>/Editor/Unity.exe -> <ver>/Editor/Data/Resources/PackageManager/BuiltInPackages
        editor_dir = unity_exe.parent
        candidates = [
            editor_dir / "Data" / "Resources" / "PackageManager" / "BuiltInPackages",
            editor_dir / "Data" / "Resources" / "PackageManager" / "Editor",
            editor_dir.parent / "Resources" / "PackageManager" / "BuiltInPackages",
        ]
        for c in candidates:
            if c.is_dir():
                roots.append(c)
    return roots


def _scan_assets_meta_and_guids(
    context: Context,
    emit,
) -> tuple[dict[str, Path], dict[str, Path]]:
    """Walk Assets/ for meta-orphan, meta-missing, guid-duplicate, and build GUID indexes."""
    assets_dir = context.project / "Assets"
    all_guids: dict[str, Path] = {}
    script_guids: dict[str, Path] = {}
    guid_locations: dict[str, list[str]] = {}

    if not assets_dir.is_dir():
        return all_guids, script_guids

    for dirpath, dirnames, filenames in os.walk(assets_dir):
        current = Path(dirpath)
        # Prune Unity-ignored folders (e.g. .git, Documentation~) before descending
        kept_dirs: list[str] = []
        for d in sorted(dirnames):
            if _is_unity_ignored(d):
                continue
            kept_dirs.append(d)
            d_path = current / d
            meta_path = current / f"{d}.meta"
            if not meta_path.is_file():
                emit("meta-missing", "error", _rel_posix(d_path, context.project), 0, f"Directory missing .meta file: {d}")
        dirnames[:] = kept_dirs

        file_set = set(filenames)
        dir_set = set(kept_dirs)

        for fname in sorted(filenames):
            fpath = current / fname
            if fname.endswith(".meta"):
                target_name = fname[:-5]
                if not target_name or _is_unity_ignored(target_name):
                    continue
                if target_name not in file_set and target_name not in dir_set:
                    emit(
                        "meta-orphan",
                        "error",
                        _rel_posix(fpath, context.project),
                        0,
                        f"Orphan .meta file without matching asset or directory '{target_name}'",
                    )
                guid = _extract_meta_guid(fpath)
                if guid:
                    rel_meta = _rel_posix(fpath, context.project)
                    guid_locations.setdefault(guid, []).append(rel_meta)
                    all_guids.setdefault(guid, fpath)
                    lower_target = target_name.lower()
                    if lower_target.endswith(".cs") or lower_target.endswith(".dll"):
                        script_guids.setdefault(guid, fpath)
            else:
                if _is_unity_ignored(fname):
                    continue
                if f"{fname}.meta" not in file_set:
                    emit(
                        "meta-missing",
                        "error",
                        _rel_posix(fpath, context.project),
                        0,
                        f"Asset missing .meta file: {fname}",
                    )

    for guid, locations in sorted(guid_locations.items()):
        if len(locations) > 1:
            emit(
                "guid-duplicate",
                "error",
                locations[0],
                0,
                f"Duplicate GUID '{guid}' shared by: {', '.join(locations)}",
            )

    # Supplement GUID index from Packages/, Library/PackageCache/, and Unity BuiltInPackages
    extra_roots = [
        context.project / "Packages",
        context.project / "Library" / "PackageCache",
        *_builtin_package_roots(context),
    ]
    for root in extra_roots:
        if not root.is_dir():
            continue
        for dirpath, dirnames, filenames in os.walk(root):
            dirnames[:] = [d for d in dirnames if not d.startswith(".")]
            cur = Path(dirpath)
            for fname in filenames:
                if not fname.endswith(".meta"):
                    continue
                fpath = cur / fname
                guid = _extract_meta_guid(fpath)
                if not guid:
                    continue
                all_guids.setdefault(guid, fpath)
                target_lower = fname[:-5].lower()
                if target_lower.endswith(".cs") or target_lower.endswith(".dll"):
                    script_guids.setdefault(guid, fpath)

    return all_guids, script_guids


def _iter_yaml_asset_targets(context: Context, paths: list[str] | None) -> tuple[list[Path], list[Path]]:
    prefab_and_scenes: list[Path] = []
    ui_prefabs: list[Path] = []
    seen: set[Path] = set()

    if paths:
        roots = [Path(p) if Path(p).is_absolute() else (context.project / p) for p in paths]
    else:
        assets_dir = context.project / "Assets"
        roots = [assets_dir] if assets_dir.is_dir() else []

    ui_root = (context.project / "Assets" / "AssetRaw" / "UI").resolve()

    for root in roots:
        if not root.exists():
            continue
        candidates = [root] if root.is_file() else sorted(root.rglob("*"))
        for path in candidates:
            if not path.is_file():
                continue
            suffix = path.suffix.lower()
            if suffix not in (".prefab", ".unity"):
                continue
            resolved = path.resolve()
            if resolved in seen:
                continue
            seen.add(resolved)
            prefab_and_scenes.append(path)
            if suffix == ".prefab":
                try:
                    resolved.relative_to(ui_root)
                    ui_prefabs.append(path)
                except ValueError:
                    pass

    return prefab_and_scenes, ui_prefabs


def _is_builtin_guid(guid: str) -> bool:
    return any(guid.startswith(prefix) for prefix in BUILTIN_GUID_PREFIXES)


def _check_missing_scripts(
    context: Context,
    targets: list[Path],
    all_guids: dict[str, Path],
    script_guids: dict[str, Path],
    emit,
) -> None:
    has_package_cache = (context.project / "Library" / "PackageCache").is_dir()
    has_builtin_pkgs = bool(_builtin_package_roots(context))

    for asset_path in targets:
        rel = _rel_posix(asset_path, context.project)
        try:
            text = asset_path.read_text(encoding="utf-8-sig", errors="replace")
        except OSError:
            continue
        # Quick check: binary scenes/prefabs don't start with %YAML
        if not text.lstrip().startswith("%YAML"):
            continue

        lines = text.splitlines()
        in_monobehaviour = False
        for line_no, line in enumerate(lines, start=1):
            if line.startswith("--- "):
                in_monobehaviour = False
                continue
            if line == "MonoBehaviour:":
                in_monobehaviour = True
                continue
            if not in_monobehaviour:
                continue
            m = SCRIPT_REF_RE.match(line)
            if not m:
                continue
            file_id = m.group(1)
            guid = (m.group(2) or "").lower()
            if file_id == "0":
                emit(
                    "missing-script-offline",
                    "error",
                    rel,
                    line_no,
                    "MonoBehaviour has null m_Script ({fileID: 0}) — Missing Script component",
                )
                continue
            if not guid or _is_builtin_guid(guid):
                continue
            if guid in script_guids or guid in all_guids:
                continue
            # If we have full project/package GUID visibility (Assets + PackageCache + BuiltInPackages, or synthetic test with Assets only),
            # unresolved script GUID is a missing script.
            if file_id == "11500000":
                note = "" if (has_package_cache and has_builtin_pkgs) else " (check Packages/BuiltInPackages if third-party)"
                emit(
                    "missing-script-offline",
                    "error",
                    rel,
                    line_no,
                    f"Unresolved script GUID '{guid}' in m_Script (fileID: 11500000){note}",
                )


def _check_ui_prefab_health(
    context: Context,
    ui_prefabs: list[Path],
    all_guids: dict[str, Path],
    emit,
) -> None:
    for prefab in ui_prefabs:
        rel = _rel_posix(prefab, context.project)
        try:
            text = prefab.read_text(encoding="utf-8-sig", errors="replace")
        except OSError:
            continue
        if not text.lstrip().startswith("%YAML"):
            continue

        for line_no, line in enumerate(text.splitlines(), start=1):
            m = ASSET_REF_RE.match(line)
            if not m:
                continue
            field, file_id, guid, ref_type = m.group(1), m.group(2), (m.group(3) or "").lower(), m.group(4)
            if field.lower() == "m_fontasset" and file_id == "0":
                emit(
                    "ui-prefab-health",
                    "warning",
                    rel,
                    line_no,
                    "TMP component has empty m_fontAsset ({fileID: 0})",
                )
                continue
            if guid and not _is_builtin_guid(guid) and ref_type in ("2", "3"):
                if guid not in all_guids:
                    emit(
                        "ui-prefab-health",
                        "warning",
                        rel,
                        line_no,
                        f"UI prefab {field} references missing asset GUID '{guid}'",
                    )


def audit(context: Context, paths: list[str] | None = None, strict: bool = False) -> dict:
    errors: list[dict] = []
    warnings: list[dict] = []

    def emit(rule: str, severity: str, rel: str, line_no: int, message: str) -> None:
        item = {"rule": rule, "severity": severity, "file": rel, "line": line_no, "message": message}
        if severity == "error":
            errors.append(item)
        else:
            warnings.append(item)

    all_guids, script_guids = _scan_assets_meta_and_guids(context, emit)
    targets, ui_prefabs = _iter_yaml_asset_targets(context, paths)
    _check_missing_scripts(context, targets, all_guids, script_guids, emit)
    _check_ui_prefab_health(context, ui_prefabs, all_guids, emit)

    counts = Counter(item["rule"] for item in errors + warnings)
    result = {
        "indexedGuids": len(all_guids),
        "indexedScriptGuids": len(script_guids),
        "scannedYamlAssets": len(targets),
        "scannedUiPrefabs": len(ui_prefabs),
        "errorCount": len(errors),
        "warningCount": len(warnings),
        "countsByRule": dict(sorted(counts.items())),
        "errors": errors,
        "warnings": warnings,
        "strict": strict,
    }
    if errors:
        raise WorkflowError(
            f"Asset audit failed with {len(errors)} error(s) and {len(warnings)} warning(s)",
            details=result,
        )
    if strict and warnings:
        raise WorkflowError(
            f"Asset audit strict mode failed with {len(warnings)} warning(s)",
            details=result,
        )
    return result
