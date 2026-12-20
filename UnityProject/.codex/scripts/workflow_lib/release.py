"""Controlled release preflight, CLIBridge orchestration, and artifact size diff."""

import json
import os
from pathlib import Path
import re
import shutil
import sys

from . import asset_audit, checks, code_audit, config_audit
from .core import WorkflowError, blocked, consume_approval, make_plan, read_json, write_json
from .unity import UnityBatchmode


VALID_CLI_ACTIONS = {
    "build",
    "buildAb",
    "buildPlayer",
    "publish",
    "hotfixDll",
    "generateAll",
    "syncAotManifest",
    "copyAotDll",
    "switchPlatform",
    "buildInstaller",
    "buildLinuxInstaller",
}
APP_ID_DEFINE_RE = re.compile(r'^\s*#define\s+MyAppId\s+"([^"]*)"', re.M)


def _find_iscc() -> Path | None:
    which = shutil.which("ISCC") or shutil.which("ISCC.exe")
    if which:
        return Path(which)
    candidates = [
        Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Inno Setup 6" / "ISCC.exe",
        Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "Inno Setup 6" / "ISCC.exe",
        Path(os.environ.get("LOCALAPPDATA", "")) / "Programs" / "Inno Setup 6" / "ISCC.exe",
    ]
    for candidate in candidates:
        if candidate.is_file():
            return candidate
    return None


def _check_windows_packaging(project: Path) -> dict:
    errors: list[str] = []
    warnings: list[str] = []
    iss = project / "Releases" / "Windows" / "setup.iss"
    app_id = None
    if not iss.is_file():
        errors.append(f"Missing Windows InnoSetup script: {iss}")
    else:
        text = iss.read_text(encoding="utf-8-sig", errors="replace")
        m = APP_ID_DEFINE_RE.search(text)
        if not m:
            errors.append("Releases/Windows/setup.iss is missing #define MyAppId")
        else:
            app_id = m.group(1).strip()
            if not app_id or app_id.lower() in ("myappid", "placeholder", "todo", "{{myappid}}"):
                errors.append(
                    f"Releases/Windows/setup.iss MyAppId is still placeholder '{app_id}'; replace with a real GUID before release"
                )

    iscc = _find_iscc()
    if iscc is None:
        warnings.append("ISCC.exe (Inno Setup Compiler) not found in PATH or default install directories")

    payload = {
        "target": "StandaloneWindows64",
        "setupIss": str(iss),
        "appId": app_id,
        "isccExe": str(iscc) if iscc else None,
        "errors": errors,
        "warnings": warnings,
    }
    if errors:
        raise WorkflowError("; ".join(errors), details=payload)
    return payload


def _check_linux_packaging(project: Path) -> dict:
    errors: list[str] = []
    warnings: list[str] = []
    linux_dir = project / "Releases" / "Linux"
    debkit = linux_dir / "debkit.sh"
    if not debkit.is_file():
        errors.append(f"Missing Linux debkit script: {debkit}")

    conf_dir = linux_dir / "appConfigs"
    confs = sorted(p.name for p in conf_dir.glob("*.conf")) if conf_dir.is_dir() else []
    if not confs:
        warnings.append(f"No .conf files found under {conf_dir}")

    wsl = shutil.which("wsl") if sys.platform == "win32" else None
    dpkg = shutil.which("dpkg-deb") if sys.platform != "win32" else None
    if sys.platform == "win32" and not wsl:
        warnings.append("wsl.exe not found; required on Windows to run Releases/Linux/debkit.sh")
    elif sys.platform != "win32" and not dpkg:
        warnings.append("dpkg-deb not found; required to build .deb packages")

    payload = {
        "target": "StandaloneLinux64",
        "debkit": str(debkit),
        "appConfigs": confs,
        "wsl": wsl,
        "dpkgDeb": dpkg,
        "errors": errors,
        "warnings": warnings,
    }
    if errors:
        raise WorkflowError("; ".join(errors), details=payload)
    return payload


def preflight(run, target: str = "StandaloneWindows64", run_build: bool = True) -> dict:
    """Run all offline release readiness gates before authorizing a real Unity build."""
    run.step("code-audit", lambda: code_audit.audit(run.context))
    run.step("config-audit-release", lambda: config_audit.audit(run.context, release_check=True))
    run.step("asset-audit", lambda: asset_audit.audit(run.context))
    if run_build:
        run.step("solution-build", lambda: checks.build(run))
    else:
        run.skip("solution-build", "Skipped by caller.")

    norm_target = (target or "StandaloneWindows64").strip()
    lower = norm_target.lower()
    if "windows" in lower or lower == "win64":
        run.step("windows-packaging-preflight", lambda: _check_windows_packaging(run.context.project))
    elif "linux" in lower:
        run.step("linux-packaging-preflight", lambda: _check_linux_packaging(run.context.project))
    else:
        run.skip("platform-packaging-preflight", f"No platform-specific installer gate for target '{norm_target}'.")

    return {"target": norm_target}


def validate_request(request: dict) -> dict:
    if not isinstance(request, dict):
        raise WorkflowError("Release request config must be a JSON object.")
    actions = request.get("actions")
    action = request.get("action")
    if actions:
        if not isinstance(actions, list) or not all(isinstance(a, str) for a in actions):
            raise WorkflowError("Request 'actions' must be a list of strings.")
        unknown = [a for a in actions if a not in VALID_CLI_ACTIONS]
        if unknown:
            raise WorkflowError(f"Unsupported CLIBridge action(s): {', '.join(unknown)}")
        effective_actions = list(actions)
    else:
        act = str(action or "build")
        if act not in VALID_CLI_ACTIONS:
            raise WorkflowError(f"Unsupported CLIBridge action: {act}")
        effective_actions = [act]

    return {
        "actions": effective_actions,
        "buildTarget": str(request.get("buildTarget") or "StandaloneWindows64"),
        "packageName": str(request.get("packageName") or "(all enabled)"),
        "packageVersion": str(request.get("packageVersion") or "(auto)"),
        "buildPlayer": bool(request.get("buildPlayer", False)),
        "buildInstaller": bool(request.get("buildInstaller", False)),
        "buildLinuxInstaller": "buildLinuxInstaller" in effective_actions,
        "enablePublishCopy": bool(request.get("enablePublishCopy", False)),
        "issScript": str(request.get("issScript") or request.get("installerIssScript") or "(default)"),
        "installerOutputRoot": str(request.get("installerOutputRoot") or "(Unity default)"),
        "installerPlatformSubfolder": bool(request.get("installerPlatformSubfolder", True)),
        "debkitConfFile": str(request.get("debkitConfFile") or "(package default)"),
        "debkitDistro": str(request.get("debkitDistro") or "(WSL default)"),
    }


def preview(run, config_path: Path) -> dict:
    config_file = Path(config_path).resolve()
    if not config_file.is_file():
        blocked(f"Release request config does not exist: {config_file}")
    request = read_json(config_file)
    summary = validate_request(request)
    return make_plan(
        run,
        kind="release-apply",
        command="TEngine.CLIBridge.Run",
        parameters={"configPath": str(config_file), "summary": summary},
        high_risk=True,
        inputs=[config_file],
        preview={
            "method": "TEngine.CLIBridge.Run",
            "configPath": str(config_file),
            **summary,
        },
    )


def build_clibridge_args(config_path: Path, result_path: Path) -> list[str]:
    return [
        f"-tengineConfig={Path(config_path).resolve()}",
        f"-tengineResult={Path(result_path).resolve()}",
    ]


def parse_build_result(result_path: Path) -> dict:
    path = Path(result_path)
    if not path.is_file():
        raise WorkflowError(f"CLIBridge did not produce build result JSON: {path}")
    dto = read_json(path)
    if not isinstance(dto, dict):
        raise WorkflowError(f"Invalid CLIBridge result JSON format: {path}")
    return {
        "action": dto.get("action", ""),
        "success": bool(dto.get("success", False)),
        "error": dto.get("error", ""),
        "durationSeconds": int(dto.get("durationSeconds", 0) or 0),
        "playerOutputPath": dto.get("playerOutputPath", ""),
        "playerSizeBytes": int(dto.get("playerSizeBytes", 0) or 0),
        "installerOutputPath": dto.get("installerOutputPath", ""),
        "packages": list(dto.get("packages") or []),
        "steps": list(dto.get("steps") or []),
        "executedActions": dto.get("executedActions", ""),
        "resultFile": str(path),
    }


def apply(run, plan: dict, approval_path: Path, timeout: int = 1800) -> dict:
    if plan.get("kind") != "release-apply":
        blocked("Plan is not a release-apply plan.")
    consume_approval(run, plan, approval_path)

    config_path = Path(plan["parameters"]["configPath"]).resolve()
    # Freeze request copy inside the run directory for audit trail
    frozen_config = run.path / "release-request.json"
    write_json(frozen_config, read_json(config_path))
    result_path = run.path / "build-result.json"

    batch = UnityBatchmode(run)
    extra_args = build_clibridge_args(frozen_config, result_path)
    exec_info = batch.execute_method("TEngine.CLIBridge.Run", extra_args=extra_args, timeout=timeout)

    dto = parse_build_result(result_path)
    dto["unityExitCode"] = exec_info["exitCode"]
    dto["unityLog"] = exec_info["logFile"]

    if exec_info["exitCode"] != 0 or not dto["success"]:
        msg = dto["error"] or f"TEngine.CLIBridge.Run failed with exit code {exec_info['exitCode']}"
        raise WorkflowError(msg, details=dto)
    return dto


def _collect_bundle_sizes(directory: Path) -> dict[str, int]:
    bundles: dict[str, int] = {}
    if not directory.is_dir():
        return bundles
    for p in sorted(directory.rglob("*")):
        if not p.is_file():
            continue
        if p.suffix.lower() in (".bundle", ".rawfile", ".bytes", ".hash"):
            rel = p.relative_to(directory).as_posix()
            bundles[rel] = p.stat().st_size
    return bundles


def _snapshot_from_source(source: Path) -> dict:
    """Load release size snapshot from a run dir, build-result.json, or artifact directory."""
    src = Path(source).resolve()
    result_json: Path | None = None
    if src.is_file() and src.suffix.lower() == ".json":
        result_json = src
    elif src.is_dir() and (src / "build-result.json").is_file():
        result_json = src / "build-result.json"

    packages: dict[str, dict] = {}
    bundles: dict[str, int] = {}
    player_size = 0

    if result_json is not None:
        dto = parse_build_result(result_json)
        player_size = dto["playerSizeBytes"]
        for pkg in dto["packages"]:
            name = str(pkg.get("packageName") or "")
            if not name:
                continue
            size = int(pkg.get("sizeBytes", 0) or 0)
            out_dir = pkg.get("outputDirectory") or ""
            pkg_bundles: dict[str, int] = {}
            if out_dir and Path(out_dir).is_dir():
                pkg_bundles = _collect_bundle_sizes(Path(out_dir))
                if size == 0:
                    size = sum(pkg_bundles.values())
                for b_rel, b_sz in pkg_bundles.items():
                    bundles[f"{name}/{b_rel}"] = b_sz
            packages[name] = {
                "packageVersion": str(pkg.get("packageVersion") or ""),
                "sizeBytes": size,
            }
        return {
            "source": str(result_json),
            "mode": "build-result",
            "playerSizeBytes": player_size,
            "packages": packages,
            "bundles": bundles,
        }

    if not src.is_dir():
        raise WorkflowError(f"Release diff source does not exist: {src}")

    # Treat subdirectories as packages (e.g. Releases/Bundles/<Target>/<Package> or Publish/<Package>)
    subdirs = sorted(d for d in src.iterdir() if d.is_dir())
    if subdirs:
        for d in subdirs:
            total = 0
            for f in d.rglob("*"):
                if f.is_file():
                    sz = f.stat().st_size
                    total += sz
                    if f.suffix.lower() in (".bundle", ".rawfile"):
                        bundles[f"{d.name}/{f.relative_to(d).as_posix()}"] = sz
            packages[d.name] = {"packageVersion": "", "sizeBytes": total}
    else:
        total = 0
        for f in src.iterdir():
            if f.is_file():
                sz = f.stat().st_size
                total += sz
                if f.suffix.lower() in (".bundle", ".rawfile"):
                    bundles[f.name] = sz
        packages[src.name] = {"packageVersion": "", "sizeBytes": total}

    return {
        "source": str(src),
        "mode": "directory",
        "playerSizeBytes": player_size,
        "packages": packages,
        "bundles": bundles,
    }


def _to_mb(num_bytes: int) -> float:
    return round(num_bytes / (1024 * 1024), 3)


def diff(base_path: Path, head_path: Path, max_growth_mb: float = 20.0, strict: bool = False) -> dict:
    base = _snapshot_from_source(base_path)
    head = _snapshot_from_source(head_path)
    threshold_bytes = int(max_growth_mb * 1024 * 1024)
    warnings: list[str] = []

    all_pkgs = sorted(set(base["packages"]) | set(head["packages"]))
    package_diffs: list[dict] = []
    total_base = 0
    total_head = 0
    for name in all_pkgs:
        b_sz = base["packages"].get(name, {}).get("sizeBytes", 0)
        h_sz = head["packages"].get(name, {}).get("sizeBytes", 0)
        delta = h_sz - b_sz
        total_base += b_sz
        total_head += h_sz
        entry = {
            "packageName": name,
            "baseBytes": b_sz,
            "headBytes": h_sz,
            "deltaBytes": delta,
            "deltaMb": _to_mb(delta),
        }
        package_diffs.append(entry)
        if delta > threshold_bytes:
            warnings.append(
                f"Package '{name}' grew by {_to_mb(delta)} MB (exceeds threshold {max_growth_mb} MB)"
            )

    player_delta = head["playerSizeBytes"] - base["playerSizeBytes"]
    if player_delta > threshold_bytes:
        warnings.append(
            f"Player grew by {_to_mb(player_delta)} MB (exceeds threshold {max_growth_mb} MB)"
        )

    total_delta = total_head - total_base
    if total_delta > threshold_bytes:
        warnings.append(
            f"Total package size grew by {_to_mb(total_delta)} MB (exceeds threshold {max_growth_mb} MB)"
        )

    base_b = base["bundles"]
    head_b = head["bundles"]
    added_bundles = sorted(set(head_b) - set(base_b))
    removed_bundles = sorted(set(base_b) - set(head_b))
    changed_bundles = sorted(
        k for k in (set(base_b) & set(head_b)) if base_b[k] != head_b[k]
    )

    result = {
        "base": base["source"],
        "head": head["source"],
        "maxGrowthMb": max_growth_mb,
        "packages": package_diffs,
        "totalBaseBytes": total_base,
        "totalHeadBytes": total_head,
        "totalDeltaBytes": total_delta,
        "totalDeltaMb": _to_mb(total_delta),
        "playerBaseBytes": base["playerSizeBytes"],
        "playerHeadBytes": head["playerSizeBytes"],
        "playerDeltaBytes": player_delta,
        "playerDeltaMb": _to_mb(player_delta),
        "addedBundles": added_bundles,
        "removedBundles": removed_bundles,
        "changedBundles": changed_bundles,
        "warningCount": len(warnings),
        "warnings": warnings,
    }
    if strict and warnings:
        raise WorkflowError(
            f"Release diff exceeded growth threshold ({len(warnings)} warning(s))",
            details=result,
        )
    return result
