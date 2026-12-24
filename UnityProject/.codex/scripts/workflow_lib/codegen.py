"""Headless code generation via WorkflowBatchBridge with preview -> approve -> apply."""

from pathlib import Path

from . import checks
from .core import WorkflowError, blocked, consume_approval, make_plan, read_json
from .unity import UnityBatchmode


VALID_TARGETS = ("databinding", "scene-enum", "aot", "hotfix-dll")
BRIDGE_METHOD = "TEngine.Editor.Tools.WorkflowBatchBridge.Run"


def validate_target(target: str) -> str:
    norm = (target or "").strip().lower()
    if norm not in VALID_TARGETS:
        raise WorkflowError(
            f"Unsupported codegen target '{target}'. Expected one of: {', '.join(VALID_TARGETS)}"
        )
    return norm


def build_bridge_args(
    target: str,
    result_path: Path,
    output_dir: str | None = None,
    build_target: str | None = None,
) -> list[str]:
    norm = validate_target(target)
    args = [
        f"-workflowTarget={norm}",
        f"-workflowResult={Path(result_path).resolve()}",
    ]
    if output_dir:
        args.append(f"-workflowOutputDir={output_dir}")
    if build_target:
        args.append(f"-workflowBuildTarget={build_target}")
    return args


def preview(
    run,
    target: str,
    output_dir: str | None = None,
    build_target: str | None = None,
) -> dict:
    norm = validate_target(target)
    params = {
        "target": norm,
        "outputDir": output_dir or "",
        "buildTarget": build_target or "",
    }
    return make_plan(
        run,
        kind="codegen-apply",
        command=BRIDGE_METHOD,
        parameters=params,
        high_risk=(norm == "hotfix-dll"),
        inputs=[],
        preview={
            "method": BRIDGE_METHOD,
            "target": norm,
            "outputDir": output_dir or "(default)",
            "buildTarget": build_target or "(activeBuildTarget)",
        },
    )


def apply(
    run,
    plan: dict,
    approval_path: Path,
    verify_build: bool = False,
    timeout: int = 600,
) -> dict:
    if plan.get("kind") != "codegen-apply":
        blocked("Plan is not a codegen-apply plan.")
    consume_approval(run, plan, approval_path)

    params = plan.get("parameters") or {}
    target = validate_target(params.get("target", ""))
    result_path = run.path / "codegen-result.json"

    batch = UnityBatchmode(run)
    extra_args = build_bridge_args(
        target,
        result_path,
        output_dir=params.get("outputDir") or None,
        build_target=params.get("buildTarget") or None,
    )
    exec_info = batch.execute_method(BRIDGE_METHOD, extra_args=extra_args, timeout=timeout)

    if not result_path.is_file():
        raise WorkflowError(
            f"WorkflowBatchBridge did not produce result JSON (exit={exec_info['exitCode']}): {result_path}",
            details=exec_info,
        )
    dto = read_json(result_path)
    dto["unityExitCode"] = exec_info["exitCode"]
    dto["unityLog"] = exec_info["logFile"]
    dto["resultFile"] = str(result_path)

    if exec_info["exitCode"] != 0 or not dto.get("success"):
        msg = dto.get("message") or f"WorkflowBatchBridge failed with exit code {exec_info['exitCode']}"
        raise WorkflowError(msg, details=dto)

    if verify_build:
        build_step = run.step("solution-build", lambda: checks.build(run))
        dto["verifyBuild"] = build_step["status"]

    return dto
