"""Offline configuration and generated-code consistency audit (zero external dependencies)."""

from collections import Counter
import json
from pathlib import Path
import re
import tomllib

from .core import Context, WorkflowError


VALID_ENCRYPTION_TYPES = {0, 1, 2, 3}  # None=0, FileOffSet=1, FileStream=2, ChaCha20=3
BUILTIN_BUILD_PIPELINE = 2
ARCHIVE_BUILD_PIPELINE = 4

LOCALHOST_RE = re.compile(r"https?://(?:127\.0\.0\.1|localhost|0\.0\.0\.0)(?::\d+)?(?:/|$)", re.I)
DATA_BINDING_MODEL_RE = re.compile(
    r"\[\s*DataBindingModel(?:Attribute)?\b[^\]]*\](?:\s*\[[^\]]+\])*\s*"
    r"(?:public|internal|private|protected)?\s*(?:(?:sealed|abstract|partial)\s+)*class\s+([A-Za-z_][A-Za-z0-9_]*)",
    re.S,
)


def _rel_posix(path: Path, root: Path) -> str:
    try:
        return path.resolve().relative_to(root.resolve()).as_posix()
    except ValueError:
        return path.as_posix()


def _parse_update_setting(path: Path) -> dict:
    """Parse key fields of Assets/TEngine/Settings/UpdateSetting.asset without PyYAML."""
    lines = path.read_text(encoding="utf-8-sig").splitlines()
    data: dict = {
        "GeneratePdb": 0,
        "HotUpdateAssemblies": [],
        "AssemblyPackageName": "CodePackage",
        "RuntimePackages": [],
        "ResDownLoadPath": "",
        "FallbackResDownLoadPath": "",
    }
    section: str | None = None
    current_pkg: dict | None = None

    for line in lines:
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        indent = len(line) - len(line.lstrip(" "))
        stripped = line.strip()

        if indent == 2 and not stripped.startswith("- "):
            current_pkg = None
            section = None
            if ":" not in stripped:
                continue
            key, _, val = stripped.partition(":")
            key = key.strip()
            val = val.strip().strip('"').strip("'")
            if key in ("HotUpdateAssemblies", "RuntimePackages"):
                section = key
            elif key == "GeneratePdb":
                try:
                    data["GeneratePdb"] = int(val)
                except ValueError:
                    data["GeneratePdb"] = 0
            elif key in ("AssemblyPackageName", "ResDownLoadPath", "FallbackResDownLoadPath"):
                data[key] = val
            continue

        if section == "HotUpdateAssemblies" and indent == 2 and stripped.startswith("- "):
            item = stripped[2:].strip().strip('"').strip("'")
            if item:
                data["HotUpdateAssemblies"].append(item)
            continue

        if section == "RuntimePackages":
            if indent == 2 and stripped.startswith("- "):
                current_pkg = {}
                data["RuntimePackages"].append(current_pkg)
                rest = stripped[2:].strip()
                if ":" in rest:
                    k, _, v = rest.partition(":")
                    current_pkg[k.strip()] = _coerce_scalar(v.strip())
            elif indent >= 4 and current_pkg is not None and ":" in stripped:
                k, _, v = stripped.partition(":")
                current_pkg[k.strip()] = _coerce_scalar(v.strip())

    return data


def _coerce_scalar(raw: str):
    val = raw.strip().strip('"').strip("'")
    if re.fullmatch(r"-?\d+", val):
        return int(val)
    return val


def _parse_collector_setting(path: Path) -> dict[str, dict]:
    """Parse Packages and their Groups (with ActiveRuleName) from AssetBundleCollectorSetting.asset."""
    lines = path.read_text(encoding="utf-8-sig").splitlines()
    packages: dict[str, dict] = {}
    in_packages = False
    in_groups = False
    cur_pkg: dict | None = None
    cur_group: dict | None = None

    for line in lines:
        if not line.strip():
            continue
        indent = len(line) - len(line.lstrip(" "))
        stripped = line.strip()

        if indent == 2 and not stripped.startswith("- "):
            in_packages = stripped.startswith("Packages:")
            in_groups = False
            cur_pkg = None
            cur_group = None
            continue

        if not in_packages:
            continue

        if indent == 2 and stripped.startswith("- "):
            in_groups = False
            cur_group = None
            rest = stripped[2:].strip()
            pkg_name = ""
            if rest.startswith("PackageName:"):
                pkg_name = rest.partition(":")[2].strip().strip('"').strip("'")
            cur_pkg = {"PackageName": pkg_name, "Groups": []}
            if pkg_name:
                packages[pkg_name] = cur_pkg
            continue

        if cur_pkg is None:
            continue

        if indent == 4 and not stripped.startswith("- "):
            if stripped.startswith("PackageName:"):
                pkg_name = stripped.partition(":")[2].strip().strip('"').strip("'")
                cur_pkg["PackageName"] = pkg_name
                if pkg_name:
                    packages[pkg_name] = cur_pkg
                in_groups = False
                cur_group = None
            elif stripped.startswith("Groups:"):
                in_groups = True
                cur_group = None
            else:
                in_groups = False
            continue

        if in_groups and indent == 4 and stripped.startswith("- "):
            cur_group = {"GroupName": "", "ActiveRuleName": ""}
            cur_pkg["Groups"].append(cur_group)
            rest = stripped[2:].strip()
            if ":" in rest:
                k, _, v = rest.partition(":")
                cur_group[k.strip()] = v.strip().strip('"').strip("'")
            continue

        if in_groups and cur_group is not None and indent == 6 and not stripped.startswith("- "):
            if ":" in stripped:
                k, _, v = stripped.partition(":")
                k = k.strip()
                if k in ("GroupName", "ActiveRuleName"):
                    cur_group[k] = v.strip().strip('"').strip("'")

    return packages


def _parse_scripting_defines(project_settings: Path) -> dict[str, set[str]]:
    if not project_settings.is_file():
        return {}
    lines = project_settings.read_text(encoding="utf-8-sig", errors="replace").splitlines()
    defines: dict[str, set[str]] = {}
    in_section = False
    for line in lines:
        if not line.strip():
            continue
        indent = len(line) - len(line.lstrip(" "))
        stripped = line.strip()
        if indent == 2:
            in_section = stripped == "scriptingDefineSymbols:"
            continue
        if in_section and indent == 4 and ":" in stripped:
            target, _, val = stripped.partition(":")
            symbols = {s.strip() for s in val.strip().split(";") if s.strip()}
            defines[target.strip()] = symbols
    return defines


def audit(context: Context, release_check: bool = False, strict: bool = False) -> dict:
    errors: list[dict] = []
    warnings: list[dict] = []

    def emit(rule: str, severity: str, rel: str, message: str) -> None:
        item = {"rule": rule, "severity": severity, "file": rel, "message": message}
        if severity == "error":
            errors.append(item)
        else:
            warnings.append(item)

    update_path = context.project / "Assets" / "TEngine" / "Settings" / "UpdateSetting.asset"
    collector_path = (
        context.project / "Assets" / "Editor" / "AssetBundleCollector" / "AssetBundleCollectorSetting.asset"
    )
    update_data: dict | None = None
    collector_data: dict[str, dict] | None = None

    if update_path.is_file():
        update_data = _parse_update_setting(update_path)
    else:
        emit("package-collector-sync", "error", _rel_posix(update_path, context.project), "Missing UpdateSetting.asset")

    if collector_path.is_file():
        collector_data = _parse_collector_setting(collector_path)
    else:
        emit(
            "package-collector-sync",
            "error",
            _rel_posix(collector_path, context.project),
            "Missing AssetBundleCollectorSetting.asset",
        )

    # 1. package-collector-sync & 2. codepackage-policy
    if update_data is not None:
        rel_update = _rel_posix(update_path, context.project)
        asm_pkg_name = update_data.get("AssemblyPackageName") or "CodePackage"
        asm_pkg_found = False

        for pkg in update_data.get("RuntimePackages", []):
            name = str(pkg.get("PackageName") or "")
            enabled = int(pkg.get("Enable", 0) or 0) == 1
            pipeline = int(pkg.get("BuildPipeline", 0) or 0)
            encryption = int(pkg.get("EncryptionType", 0) or 0)

            if enabled and collector_data is not None:
                c_pkg = collector_data.get(name)
                if not c_pkg:
                    emit(
                        "package-collector-sync",
                        "error",
                        rel_update,
                        f"Enabled RuntimePackage '{name}' is missing in AssetBundleCollectorSetting.asset",
                    )
                else:
                    enabled_groups = [
                        g for g in c_pkg.get("Groups", []) if g.get("ActiveRuleName") == "EnableGroup"
                    ]
                    if not enabled_groups:
                        emit(
                            "package-collector-sync",
                            "error",
                            _rel_posix(collector_path, context.project),
                            f"Collector package '{name}' has no enabled group (ActiveRuleName: EnableGroup)",
                        )

            if enabled and pipeline == BUILTIN_BUILD_PIPELINE:
                emit(
                    "codepackage-policy",
                    "error",
                    rel_update,
                    f"Package '{name}' uses prohibited BuiltinBuildPipeline (2); migrate to Scriptable/RawFile/ArchiveFile pipeline",
                )

            if enabled and encryption not in VALID_ENCRYPTION_TYPES:
                emit(
                    "codepackage-policy",
                    "error",
                    rel_update,
                    f"Package '{name}' uses invalid/deprecated EncryptionType ({encryption})",
                )

            if name == asm_pkg_name:
                asm_pkg_found = True
                if pipeline != ARCHIVE_BUILD_PIPELINE:
                    emit(
                        "codepackage-policy",
                        "error",
                        rel_update,
                        f"AssemblyPackage '{asm_pkg_name}' must use ArchiveFileBuildPipeline (4), got {pipeline}",
                    )

        if not asm_pkg_found:
            emit(
                "codepackage-policy",
                "error",
                rel_update,
                f"AssemblyPackageName '{asm_pkg_name}' is not listed in RuntimePackages",
            )

        # 3. hotfix-asmdef-sync
        hotfix_dir = context.project / "Assets" / "GameScripts" / "HotFix"
        if hotfix_dir.is_dir():
            asmdef_names: set[str] = set()
            for asmdef in sorted(hotfix_dir.rglob("*.asmdef")):
                try:
                    adata = json.loads(asmdef.read_text(encoding="utf-8-sig"))
                    asmdef_names.add(str(adata.get("name") or asmdef.stem))
                except (OSError, json.JSONDecodeError):
                    asmdef_names.add(asmdef.stem)
            configured_names = {
                a[:-4] if a.lower().endswith(".dll") else a
                for a in update_data.get("HotUpdateAssemblies", [])
            }
            missing_in_setting = sorted(asmdef_names - configured_names)
            missing_on_disk = sorted(configured_names - asmdef_names)
            if missing_in_setting:
                emit(
                    "hotfix-asmdef-sync",
                    "error",
                    rel_update,
                    f"HotFix .asmdef not registered in UpdateSetting.HotUpdateAssemblies: {', '.join(missing_in_setting)}",
                )
            if missing_on_disk:
                emit(
                    "hotfix-asmdef-sync",
                    "error",
                    rel_update,
                    f"UpdateSetting.HotUpdateAssemblies missing matching .asmdef under Assets/GameScripts/HotFix: {', '.join(missing_on_disk)}",
                )

    # 4. runtime-config-manifest
    _audit_runtime_config_manifest(context, emit)

    # 5. streaming-assets-stale
    stale_sev = "error" if release_check else "warning"
    _audit_streaming_assets_stale(context, stale_sev, emit)

    # 6. codegen-drift
    _audit_codegen_drift(context, emit)

    # 7. release-endpoint-guard
    if update_data is not None:
        _audit_release_endpoints(context, update_data, update_path, release_check, emit)

    counts = Counter(item["rule"] for item in errors + warnings)
    result = {
        "releaseCheck": release_check,
        "strict": strict,
        "errorCount": len(errors),
        "warningCount": len(warnings),
        "countsByRule": dict(sorted(counts.items())),
        "errors": errors,
        "warnings": warnings,
    }
    if errors:
        raise WorkflowError(
            f"Config audit failed with {len(errors)} error(s) and {len(warnings)} warning(s)",
            details=result,
        )
    if strict and warnings:
        raise WorkflowError(
            f"Config audit strict mode failed with {len(warnings)} warning(s)",
            details=result,
        )
    return result


def _audit_runtime_config_manifest(context: Context, emit) -> None:
    cfg_dir = context.project / "Assets" / "StreamingAssets" / "Configs"
    manifest = cfg_dir / "config_manifest.toml"
    rel_manifest = _rel_posix(manifest, context.project)
    if not manifest.is_file():
        if cfg_dir.is_dir():
            emit("runtime-config-manifest", "error", rel_manifest, "Missing config_manifest.toml in Assets/StreamingAssets/Configs")
        return

    try:
        parsed = tomllib.loads(manifest.read_text(encoding="utf-8-sig"))
    except tomllib.TOMLDecodeError as exc:
        emit("runtime-config-manifest", "error", rel_manifest, f"Invalid TOML syntax in config_manifest.toml: {exc}")
        return

    files = parsed.get("files")
    if not isinstance(files, list):
        emit("runtime-config-manifest", "error", rel_manifest, "config_manifest.toml must define a 'files' list")
        return

    registered: set[str] = set()
    for entry in files:
        if not isinstance(entry, str) or not entry.strip():
            emit("runtime-config-manifest", "error", rel_manifest, f"Invalid entry in config_manifest.toml files: {entry!r}")
            continue
        norm = entry.replace("\\", "/").lstrip("/")
        registered.add(norm)
        target = cfg_dir / norm
        rel_target = _rel_posix(target, context.project)
        if not target.is_file():
            emit("runtime-config-manifest", "error", rel_manifest, f"Manifest references missing config file: {norm}")
            continue
        suffix = target.suffix.lower()
        try:
            content = target.read_text(encoding="utf-8-sig")
            if suffix == ".toml":
                tomllib.loads(content)
            elif suffix == ".json":
                json.loads(content)
        except (OSError, tomllib.TOMLDecodeError, json.JSONDecodeError) as exc:
            emit("runtime-config-manifest", "error", rel_target, f"Invalid {suffix} config syntax: {exc}")

    # Warn on unindexed .toml / .json files in Configs/
    for candidate in sorted(cfg_dir.rglob("*")):
        if not candidate.is_file():
            continue
        if candidate.name == "config_manifest.toml" or candidate.suffix == ".meta":
            continue
        if candidate.suffix.lower() not in (".toml", ".json"):
            continue
        rel_under = candidate.relative_to(cfg_dir).as_posix()
        if rel_under not in registered:
            emit(
                "runtime-config-manifest",
                "warning",
                _rel_posix(candidate, context.project),
                f"Config file '{rel_under}' is not listed in config_manifest.toml",
            )


def _audit_streaming_assets_stale(context: Context, severity: str, emit) -> None:
    appdata = context.project / "Assets" / "StreamingAssets" / "appdata"
    if not appdata.is_dir():
        return

    for pkg_dir in sorted(p for p in appdata.iterdir() if p.is_dir()):
        pkg_name = pkg_dir.name
        rel_pkg = _rel_posix(pkg_dir, context.project)
        catalog_path = pkg_dir / "BuiltinCatalog.json"
        active_version: str | None = None
        referenced_bundles: set[str] | None = None

        if catalog_path.is_file():
            try:
                catalog = json.loads(catalog_path.read_text(encoding="utf-8-sig"))
                active_version = catalog.get("PackageVersion")
                entries = catalog.get("Entries") or []
                referenced_bundles = {str(e.get("FileName")) for e in entries if isinstance(e, dict) and e.get("FileName")}
            except (OSError, json.JSONDecodeError) as exc:
                emit(
                    "streaming-assets-stale",
                    "error",
                    _rel_posix(catalog_path, context.project),
                    f"Corrupt BuiltinCatalog.json: {exc}",
                )

        # Check multi-version manifests (<PackageName>_<version>.bytes / .hash)
        prefix = f"{pkg_name}_"
        versions: set[str] = set()
        for f in pkg_dir.iterdir():
            if not f.is_file():
                continue
            if f.suffix in (".bytes", ".hash") and f.name.startswith(prefix):
                versions.add(f.stem[len(prefix) :])

        if len(versions) > 1:
            stale = sorted(v for v in versions if v != active_version) if active_version else sorted(versions)
            emit(
                "streaming-assets-stale",
                severity,
                rel_pkg,
                f"Multiple manifest versions found in {pkg_name} (active={active_version or 'unknown'}, stale={', '.join(stale)}); review and clean stale built-in files manually",
            )

        # Check orphan .bundle files not referenced by BuiltinCatalog.json
        if referenced_bundles is not None:
            orphan_bundles = sorted(
                f.name
                for f in pkg_dir.iterdir()
                if f.is_file() and f.suffix == ".bundle" and f.name not in referenced_bundles
            )
            if orphan_bundles:
                preview = ", ".join(orphan_bundles[:5])
                suffix = f" (+{len(orphan_bundles) - 5} more)" if len(orphan_bundles) > 5 else ""
                emit(
                    "streaming-assets-stale",
                    severity,
                    rel_pkg,
                    f"{len(orphan_bundles)} orphan .bundle file(s) not referenced by BuiltinCatalog.json: {preview}{suffix}",
                )


def _audit_codegen_drift(context: Context, emit) -> None:
    # 1. SceneEnum sync check
    scenes_dir = context.project / "Assets" / "AssetRaw" / "Scenes"
    scene_gen_dir = (
        context.project / "Assets" / "GameScripts" / "HotFix" / "GameLogic" / "Module" / "GameScene" / "Generated"
    )
    scene_type_file = scene_gen_dir / "SceneType.g.cs"
    scene_map_file = scene_gen_dir / "SceneTypeMapping.g.cs"

    if scenes_dir.is_dir():
        scene_stems = sorted(p.stem for p in scenes_dir.rglob("*.unity") if p.is_file())
        if scene_stems:
            for gen_file in (scene_type_file, scene_map_file):
                if not gen_file.is_file():
                    emit(
                        "codegen-drift",
                        "warning",
                        _rel_posix(gen_file, context.project),
                        f"Missing generated scene enum file '{gen_file.name}'",
                    )
                    continue
                content = gen_file.read_text(encoding="utf-8-sig", errors="replace")
                if "<auto-generated>" not in content:
                    emit(
                        "codegen-drift",
                        "warning",
                        _rel_posix(gen_file, context.project),
                        f"Generated file '{gen_file.name}' is missing '<auto-generated>' header",
                    )
                for stem in scene_stems:
                    if not re.search(rf"\b{re.escape(stem)}\b", content):
                        emit(
                            "codegen-drift",
                            "warning",
                            _rel_posix(gen_file, context.project),
                            f"Scene '{stem}' in Assets/AssetRaw/Scenes is missing from {gen_file.name} (run codegen --target scene-enum)",
                        )

    # 2. DataBindingModel -> Generated/DataBinding/*Binder*.cs check
    scripts_dir = context.project / "Assets" / "GameScripts"
    db_gen_dir = context.project / "Assets" / "GameScripts" / "HotFix" / "GameLogic" / "Generated" / "DataBinding"
    if scripts_dir.is_dir():
        existing_binders: dict[str, Path] = {}
        if db_gen_dir.is_dir():
            for bf in db_gen_dir.rglob("*.cs"):
                existing_binders[bf.name.lower()] = bf
                content = bf.read_text(encoding="utf-8-sig", errors="replace")
                if "<auto-generated>" not in content:
                    emit(
                        "codegen-drift",
                        "warning",
                        _rel_posix(bf, context.project),
                        f"Generated DataBinding file '{bf.name}' is missing '<auto-generated>' header",
                    )

        for cs_file in sorted(scripts_dir.rglob("*.cs")):
            if "Generated" in cs_file.parts or cs_file.name.endswith(".g.cs"):
                continue
            text = cs_file.read_text(encoding="utf-8-sig", errors="replace")
            if "DataBindingModel" not in text:
                continue
            for m in DATA_BINDING_MODEL_RE.finditer(text):
                model_name = m.group(1)
                expected_candidates = (
                    f"{model_name}binder.cs".lower(),
                    f"{model_name}binder.g.cs".lower(),
                )
                if not any(c in existing_binders for c in expected_candidates):
                    emit(
                        "codegen-drift",
                        "warning",
                        _rel_posix(cs_file, context.project),
                        f"[DataBindingModel] class '{model_name}' has no generated binder under Generated/DataBinding/ (run codegen --target databinding)",
                    )


def _audit_release_endpoints(
    context: Context,
    update_data: dict,
    update_path: Path,
    release_check: bool,
    emit,
) -> None:
    sev = "error" if release_check else "warning"
    rel_update = _rel_posix(update_path, context.project)

    for key in ("ResDownLoadPath", "FallbackResDownLoadPath"):
        url = str(update_data.get(key) or "")
        if url and LOCALHOST_RE.search(url):
            emit(
                "release-endpoint-guard",
                sev,
                rel_update,
                f"{key} points to loopback address '{url}' (must be replaced with production CDN URL before release)",
            )

    # ENABLE_RELEASE + GeneratePdb: 1 conflict check
    defines = _parse_scripting_defines(context.project / "ProjectSettings" / "ProjectSettings.asset")
    release_targets = sorted(t for t, syms in defines.items() if "ENABLE_RELEASE" in syms)
    if release_targets and int(update_data.get("GeneratePdb", 0) or 0) == 1:
        emit(
            "release-endpoint-guard",
            sev,
            rel_update,
            f"GeneratePdb is enabled (1) while ENABLE_RELEASE is defined on target(s): {', '.join(release_targets)}",
        )

    # Encryption key config existence check (supports both Fork Editor CryptoKeys path and legacy Resources/EncryptConfigs path)
    needs_bundle_enc = any(
        int(p.get("Enable", 0) or 0) == 1 and int(p.get("EncryptionType", 0) or 0) != 0
        for p in update_data.get("RuntimePackages", [])
    )
    needs_manifest_enc = any(
        int(p.get("Enable", 0) or 0) == 1 and int(p.get("ManifestEncrypted", 0) or 0) == 1
        for p in update_data.get("RuntimePackages", [])
    )
    if needs_bundle_enc or needs_manifest_enc:
        key_dirs = [
            context.project / "Assets" / "TEngine" / "Editor" / "CryptoKeys" / "EncryptConfigs",
            context.project / "Assets" / "Resources" / "EncryptConfigs",
        ]
        existing_assets = [
            f
            for d in key_dirs
            if d.is_dir()
            for f in d.glob("*.asset")
            if f.is_file()
        ]
        if not existing_assets:
            emit(
                "release-endpoint-guard",
                sev,
                rel_update,
                "Package/manifest encryption is enabled, but no encryption key config .asset was found in Assets/TEngine/Editor/CryptoKeys/EncryptConfigs/ or Assets/Resources/EncryptConfigs/",
            )

    obfuz_targets = sorted(t for t, syms in defines.items() if "ENABLE_OBFUZ" in syms)
    if obfuz_targets:
        static_key = context.project / "Assets" / "Resources" / "Obfuz" / "defaultStaticSecretKey.bytes"
        if not static_key.is_file():
            emit(
                "release-endpoint-guard",
                sev,
                _rel_posix(static_key, context.project),
                f"ENABLE_OBFUZ is defined on {', '.join(obfuz_targets)} but defaultStaticSecretKey.bytes is missing",
            )
