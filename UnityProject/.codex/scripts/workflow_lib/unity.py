"""Known command policies and Unity Pipeline response validation."""

from __future__ import annotations

import json
import os
from pathlib import Path
import shutil
import time
import xml.etree.ElementTree as ET

from .core import WorkflowError, blocked, consume_approval, digest, make_plan


READ_ONLY = frozenset({
    "editor_status", "list_open_scenes", "get_scene_hierarchy", "get_build_settings",
    "list_build_targets", "list_build_profiles", "list_tests", "test_status", "recompile_status",
    "get_player_settings", "get_audio_settings", "get_graphics_settings", "get_input_settings",
    "get_physics_settings", "get_quality_settings", "get_tags_layers", "get_time_settings",
    "get_console_logs", "get_performance_stats", "get_authoring_root", "get_selection",
    "find_assets", "find_gameobjects", "get_component_properties", "get_serialized_fields",
    "get_import_settings", "get_material_properties", "list_shaders", "get_shader_properties",
    "get_animation_clip", "get_animator_controller", "get_timeline", "get_lighting_settings",
    "get_navmesh_settings", "build_status", "switch_build_target_status", "package_list",
    "package_status", "lighting_bake_status", "navmesh_bake_status", "occlusion_bake_status",
    "tengine_validate_assets",
})

# Explicit catalog, not a prefix heuristic. Only implemented return/poll contracts are admitted.
MUTATIONS = {
    "tengine_bake_ugui": {"dry_run": True, "confirm": True, "poll": None},
    "delete_asset": {"dry_run": True, "confirm": True, "poll": None},
    "set_player_settings": {"dry_run": True, "confirm": True, "poll": None},
    "set_build_settings": {"dry_run": True, "confirm": True, "poll": None},
    "build": {"dry_run": True, "confirm": True, "poll": "build_status"},
}

RESERVED = {"project-path", "project_path", "runtime", "runtime-path", "runtime_path",
            "format", "json", "confirm", "dry_run", "dry-run", "non-interactive", "timeout"}

STATUS_QUERIES = frozenset({
    "editor_status", "test_status", "recompile_status", "build_status", "switch_build_target_status",
    "package_status", "lighting_bake_status", "navmesh_bake_status", "occlusion_bake_status",
    "get_console_logs",
})


def validate_parameters(parameters):
    if not isinstance(parameters, dict):
        raise WorkflowError("Parameters must be a JSON object.")
    for key in parameters:
        if not key or key.startswith("-") or key in RESERVED or not key.replace("_", "").isalnum():
            raise WorkflowError(f"Reserved or invalid parameter: {key}")
    return parameters


def decode_response(text):
    try:
        current = json.loads(text.lstrip("\ufeff"))
    except (ValueError, AttributeError) as exc:
        raise WorkflowError("CLI did not return a JSON response; inspect command evidence.") from exc
    # CLI envelope -> Pipeline envelope -> JSON-string status. Never search arbitrary asset data.
    for _ in range(6):
        if isinstance(current, str):
            try:
                parsed = json.loads(current)
            except ValueError:
                return current
            current = parsed
            continue
        if not isinstance(current, dict):
            return current
        if current.get("success") is False or current.get("Success") is False:
            raise WorkflowError("Command/business failure: " + json.dumps(current, ensure_ascii=False))
        if current.get("status") in ("error", "failed", "cancelled", "busy"):
            raise WorkflowError("Operation did not succeed: " + json.dumps(current, ensure_ascii=False))
        if current.get("errors"):
            raise WorkflowError("Command returned errors: " + json.dumps(current["errors"], ensure_ascii=False))
        if "data" in current and ("success" in current or "command" in current):
            current = current["data"]
        elif ("result" in current and ("command" in current or "executionTimeMs" in current)
              and not any(key in current for key in ("summary", "Summary", "statusPath", "StatusPath", "tests", "Tests"))):
            current = current["result"]
        else:
            return current
    raise WorkflowError("Unexpectedly deep response envelope.")


def parse_instances(text, project, require_ready=True):
    data = decode_response(text)
    if not isinstance(data, dict) or not isinstance(data.get("instances"), list):
        blocked("Unknown CLI status schema; do not guess the selected project.")
    instances = data["instances"]
    if len(instances) != 1 or data.get("count", len(instances)) != 1:
        blocked(f"Expected exactly one project instance; received {len(instances)}.")
    instance = instances[0]
    actual = instance.get("projectPath")
    if not actual and isinstance(instance.get("project"), dict):
        actual = instance["project"].get("path")
    if not actual and isinstance(instance.get("project"), str):
        actual = instance["project"]
    if not actual or Path(actual).resolve() != Path(project).resolve():
        blocked("CLI instance project does not match the requested absolute project path.")
    state = instance.get("state", instance.get("status"))
    if isinstance(state, dict):
        state = state.get("status")
    if not state or (require_ready and state != "ready"):
        blocked(f"Editor is not ready ({state!r}); wait for compilation/import/testing to finish.")
    return instance


def command_names(value):
    if isinstance(value, dict):
        for key in ("commands", "tools"):
            if isinstance(value.get(key), list):
                return {item.get("name") or item.get("command") for item in value[key] if isinstance(item, dict)}
        if "result" in value:
            return command_names(value["result"])
    if isinstance(value, list):
        return {item.get("name") or item.get("command") for item in value if isinstance(item, dict)}
    blocked("Unrecognized command discovery schema; inspect the registered capabilities.")


def test_listing(value, mode, query, filter_type):
    if not isinstance(value, dict):
        raise WorkflowError("Invalid test listing.")
    tests = value.get("tests", value.get("Tests"))
    if not isinstance(tests, list):
        raise WorkflowError("Test listing lacks individual test identities.")
    expected_mode = {"editor": "EditMode", "playmode": "PlayMode"}[mode]
    names = []
    for test in tests:
        name = test.get("fullName", test.get("FullName", ""))
        test_mode = test.get("mode", test.get("Mode", ""))
        explicit = test.get("explicit", test.get("Explicit", False))
        categories = test.get("categories", test.get("Categories", [])) or []
        value = {"testName": name, "assembly": test.get("assembly", test.get("Assembly", "")),
                 "category": ""}[filter_type]
        matches = (any(query.lower() == category.lower() for category in categories) if filter_type == "category"
                   else query.lower() in value.lower())
        if not explicit and test_mode.lower() == expected_mode.lower() and matches:
            names.append(name)
    if not names:
        blocked(f"No runnable {mode} tests match {filter_type}={query!r}.")
    return set(names)


def validate_test_result(value, expected_names):
    if not isinstance(value, dict) or value.get("status") != "completed":
        raise WorkflowError("Tests have not reached a completed state.")
    summary = value.get("summary", {})
    fields = ("total", "passed", "failed", "skipped", "inconclusive")
    if any(not isinstance(summary.get(key), int) or summary[key] < 0 for key in fields):
        raise WorkflowError("Invalid test summary.")
    if summary["total"] == 0 or summary["passed"] == 0:
        raise WorkflowError("Zero executed/passed tests, or all tests skipped.")
    if summary["failed"] or summary["inconclusive"]:
        raise WorkflowError("Tests failed or were inconclusive.")
    if summary["total"] != sum(summary[key] for key in fields[1:]):
        raise WorkflowError("Test summary counts are inconsistent.")
    results = value.get("results", [])
    if not isinstance(results, list) or len(results) != summary["total"]:
        raise WorkflowError("Test result list/count mismatch.")
    actual_counts = {"passed": 0, "failed": 0, "skipped": 0, "inconclusive": 0}
    for item in results:
        status = str(item.get("status", item.get("Status", ""))).lower()
        if status not in actual_counts:
            raise WorkflowError("Unknown individual test outcome.")
        actual_counts[status] += 1
    if any(summary[key] != count for key, count in actual_counts.items()):
        raise WorkflowError("Individual test outcomes disagree with the summary.")
    names = {item.get("fullName", item.get("FullName", item.get("name", item.get("Name"))))
             for item in results if isinstance(item, dict)}
    if names != expected_names or summary["total"] != len(expected_names):
        raise WorkflowError("Test identities/count differ from the selected discovery set; stale or changed result.")
    return summary


class Unity:
    def __init__(self, run):
        self.run = run
        self.context = run.context
        self.capabilities = None

    def raw(self, arguments, timeout=45, mutating=False):
        if not self.context.cli.is_file():
            blocked(f"Unity CLI is missing: {self.context.cli}")
        result = self.run.execute(
            [self.context.cli, *arguments, "--format", "json", "--non-interactive", "--no-log-proxy"],
            timeout=timeout, mutating=mutating,
        )
        if result.returncode:
            # Connection errors are blockers, never a successful validation.
            if any(code in result.stdout + result.stderr for code in ("NO_INSTANCES", "UNREACHABLE", "CONNECTION", "ECONNREFUSED", "TIMEOUT",
                                                      "502 Bad Gateway", "503 Service Unavailable")):
                blocked("Unity CLI connection unavailable; see command evidence.")
            raise WorkflowError(f"Unity CLI exited with {result.returncode}; see command evidence.")
        return result.stdout

    def ready(self, require_ready=True):
        return parse_instances(self.raw(["status", "--project-path", str(self.context.project)]),
                               self.context.project, require_ready)

    def discover(self, require_ready=True):
        self.ready(require_ready)
        value = decode_response(self.raw(["command", "--project-path", str(self.context.project)]))
        self.capabilities = command_names(value)
        return sorted(name for name in self.capabilities if name)

    def call(self, command, parameters=None, timeout=45, mutating=False):
        if self.capabilities is None:
            self.discover()
        if command not in self.capabilities:
            blocked(f"Command is not registered in this project: {command}")
        arguments = ["command", "--project-path", str(self.context.project),
                     "--timeout", str(timeout), command]
        for key, value in (parameters or {}).items():
            arguments.extend(["--" + key, json.dumps(value, ensure_ascii=False) if not isinstance(value, str) else value])
        return decode_response(self.raw(arguments, timeout=timeout + 5, mutating=mutating))

    def query(self, command, parameters):
        validate_parameters(parameters)
        if command not in READ_ONLY:
            blocked(f"Not an audited read-only command: {command}")
        status_query = command in STATUS_QUERIES
        self.ready(require_ready=not status_query)
        if self.capabilities is None:
            self.discover(require_ready=not status_query)
        return self.call(command, parameters)

    def poll(self, command, terminal, timeout=300, interval=1):
        deadline = time.monotonic() + timeout
        errors = 0
        while time.monotonic() < deadline:
            try:
                # Domain reload may reconnect to a restarted/other instance; rebind every observation.
                self.ready(require_ready=False)
                value = self.call(command, timeout=min(15, max(1, int(deadline - time.monotonic()))))
                errors = 0
            except WorkflowError as exc:
                if exc.status != "blocked":
                    raise
                errors += 1
                if errors > 5:
                    raise
                time.sleep(interval)
                continue
            if isinstance(value, dict) and value.get("status") in terminal:
                return value
            time.sleep(interval)
        blocked(f"Timed out polling {command}. Operation may still be active; do not replay it.")

    def recompile(self, timeout):
        self.ready()
        started = self.call("recompile", mutating=True)
        if not isinstance(started, dict) or started.get("status") not in ("compiling", "up_to_date"):
            blocked("Compilation start not acknowledged; retained results cannot establish success.")
        try:
            value = self.poll("recompile_status", {"completed", "up_to_date"}, timeout)
        except WorkflowError:
            # Import/asmdef errors can prevent compilation callbacks entirely.
            # Collect the read-only console without hiding the original incomplete operation.
            try:
                self.call("get_console_logs")
            except WorkflowError:
                pass
            raise
        if value.get("success") is False or value.get("failed") or value.get("hasErrors") or value.get("errorCount", 0):
            raise WorkflowError("Editor compilation reported errors.")
        self.ready()
        self.discover()
        logs = self.call("get_console_logs")
        return {"compilation": value, "console": logs}

    def tests(self, mode, query, filter_type, timeout):
        self.ready()
        expected = test_listing(self.call("list_tests", {"mode": mode}), mode, query, filter_type)
        before = self.call("test_status")
        if isinstance(before, dict) and before.get("status") == "running":
            blocked("Another test run is active.")
        # The package synchronously clears prior status before acknowledging the start.
        # An unacknowledged start is ambiguous; never fall back to a retained completed result.
        started = self.call("run_tests", {"mode": mode, "filter": query, "filter_type": filter_type,
                                        "async_tests": True}, mutating=True)
        if not isinstance(started, dict) or started.get("result", started.get("Result")) != "running":
            blocked("Async test start was not acknowledged; do not accept the last retained result.")
        value = self.poll("test_status", {"completed"}, timeout)
        summary = validate_test_result(value, expected)
        return {"mode": mode, "filter": query, "summary": summary, "results": value["results"]}

    def preview(self, command, parameters, inputs=()):
        validate_parameters(parameters)
        if command not in MUTATIONS:
            blocked(f"Mutation policy/return contract not implemented: {command}")
        self.ready()
        policy = MUTATIONS[command]
        preview = self.call(command, {**parameters, "dry_run": True}) if policy["dry_run"] else {"staticOnly": True}
        return make_plan(self.run, "unity", command, parameters, high_risk=True, inputs=inputs, preview=preview)

    def apply(self, plan, approval_file):
        if plan.get("kind") != "unity" or plan.get("command") not in MUTATIONS:
            blocked("Unsupported Unity mutation plan.")
        validate_parameters(plan["parameters"])
        self.ready()
        self.discover()
        command = plan["command"]
        if command not in self.capabilities:
            blocked(f"Missing capability: {command}")
        current_preview = self.call(command, {**plan["parameters"], "dry_run": True})
        if digest(current_preview) != digest(plan.get("preview")):
            blocked("Editor preview changed since authorization; inspect the new state and authorize a fresh preview.")
        consume_approval(self.run, plan, approval_file)
        result = self.call(command, {**plan["parameters"], "confirm": True, "dry_run": False}, mutating=True)
        poll = MUTATIONS[command]["poll"]
        if poll:
            if not isinstance(result, dict) or result.get("status") != "queued":
                raise WorkflowError("Build was not queued.")
            final = self.poll(poll, {"completed"}, 1800)
            if final.get("buildId") != result.get("buildId") or not final.get("buildId"):
                raise WorkflowError("Build result does not match the submitted operation.")
            if final.get("result") != "Succeeded":
                raise WorkflowError("Player build did not succeed.")
            return final
        return result


def has_unity_lockfile(project: Path) -> bool:
    return (Path(project) / "Temp" / "UnityLockfile").exists()


def detect_unity_backend(context) -> str:
    major = getattr(context, "unity_major", None)
    pkg = context.project / "Packages" / "com.unity.pipeline" / "package.json"
    if major is not None and major >= 6000 and context.cli.is_file() and pkg.is_file():
        return "pipeline"
    return "batchmode"


def _unity_hub_candidates(version: str | None) -> list[Path]:
    candidates: list[Path] = []
    if os.name == "nt":
        appdata = os.environ.get("APPDATA")
        if appdata:
            hub_dir = Path(appdata) / "UnityHub"
            editors_v2 = hub_dir / "editors-v2.json"
            if editors_v2.is_file():
                try:
                    data = json.loads(editors_v2.read_text(encoding="utf-8-sig"))
                    for item in data.get("data", []):
                        if not isinstance(item, dict):
                            continue
                        if version and item.get("version") != version:
                            continue
                        locs = item.get("location") or []
                        if isinstance(locs, str):
                            locs = [locs]
                        for loc in locs:
                            candidates.append(Path(loc))
                except (OSError, ValueError):
                    pass
            secondary = hub_dir / "secondaryInstallPath.json"
            if secondary.is_file() and version:
                try:
                    base = json.loads(secondary.read_text(encoding="utf-8-sig"))
                    if isinstance(base, str) and base.strip():
                        candidates.append(Path(base) / version / "Editor" / "Unity.exe")
                except (OSError, ValueError):
                    pass
        if version:
            for root in (
                Path("C:/Program Files/Unity/Hub/Editor"),
                Path("D:/Program Files/Unity/Hub/Editor"),
                Path("E:/Program Files/Unity/Hub/Editor"),
                Path("C:/Unity/Hub/Editor"),
                Path("D:/Unity/Hub/Editor"),
                Path("E:/Unity/Hub/Editor"),
                Path("E:/Unity/Editor"),
            ):
                candidates.append(root / version / "Editor" / "Unity.exe")
        candidates.append(Path("C:/Program Files/Unity/Editor/Unity.exe"))
    else:
        if version:
            candidates.append(Path("/Applications/Unity/Hub/Editor") / version / "Unity.app/Contents/MacOS/Unity")
            candidates.append(Path.home() / "Unity/Hub/Editor" / version / "Editor/Unity")
            candidates.append(Path("/opt/unity/editor") / version / "Editor/Unity")
    return candidates


def find_unity_executable(context) -> Path | None:
    override = getattr(context, "unity_exe_override", None)
    if override is not None:
        override_path = Path(override)
        if not override_path.is_file():
            blocked(f"Explicit --unity-exe does not exist: {override_path}")
        return override_path

    env_exe = os.environ.get("UNITY_EDITOR_EXE", "").strip()
    if env_exe:
        env_path = Path(env_exe)
        if env_path.is_file():
            return env_path

    version = getattr(context, "unity_version", None)
    for candidate in _unity_hub_candidates(version):
        if candidate.is_file():
            return candidate

    for name in ("Unity.exe", "Unity"):
        found = shutil.which(name)
        if found:
            return Path(found)
    return None


def parse_nunit_xml(xml_path: Path) -> dict:
    xml_path = Path(xml_path)
    if not xml_path.is_file():
        raise WorkflowError(f"NUnit test results XML not found: {xml_path}")
    try:
        root = ET.parse(xml_path).getroot()
    except (OSError, ET.ParseError) as exc:
        raise WorkflowError(f"Cannot parse NUnit XML {xml_path}: {exc}") from exc

    results = []
    counts = {"passed": 0, "failed": 0, "skipped": 0, "inconclusive": 0}
    status_map = {
        "passed": "passed",
        "failed": "failed",
        "skipped": "skipped",
        "inconclusive": "inconclusive",
    }

    for case in root.iter("test-case"):
        full_name = case.get("fullname") or case.get("name") or ""
        raw_result = (case.get("result") or "").strip().lower()
        status = status_map.get(raw_result)
        if status is None:
            raise WorkflowError(f"Unknown NUnit test-case outcome {raw_result!r} for {full_name!r}.")
        counts[status] += 1
        message = ""
        failure_msg = case.find("./failure/message")
        reason_msg = case.find("./reason/message")
        if failure_msg is not None and failure_msg.text:
            message = failure_msg.text.strip()
        elif reason_msg is not None and reason_msg.text:
            message = reason_msg.text.strip()
        results.append({
            "fullName": full_name,
            "status": status,
            "duration": case.get("duration", ""),
            "message": message,
        })

    total = len(results)
    summary = {"total": total, **counts}

    root_total_attr = root.get("total")
    if root_total_attr is not None:
        try:
            root_total = int(root_total_attr)
        except ValueError as exc:
            raise WorkflowError(f"Invalid NUnit test-run total attribute: {root_total_attr!r}") from exc
        if root_total != total:
            raise WorkflowError(
                f"NUnit test-run total ({root_total}) disagrees with parsed test-case count ({total})."
            )

    if total == 0 or summary["passed"] == 0:
        raise WorkflowError("Zero executed/passed tests, or all tests skipped.")
    if summary["skipped"] > 0:
        raise WorkflowError(f"Test run contains {summary['skipped']} skipped test(s); silent skips are rejected.")
    if summary["failed"] > 0 or summary["inconclusive"] > 0:
        failed_names = [item["fullName"] for item in results if item["status"] in ("failed", "inconclusive")]
        raise WorkflowError(
            f"Tests failed ({summary['failed']}) or inconclusive ({summary['inconclusive']}): "
            + ", ".join(failed_names[:10])
        )

    return {"status": "completed", "summary": summary, "results": results}


def _tail_log(log_file: Path, max_lines: int = 30) -> str:
    if not log_file.is_file():
        return ""
    try:
        lines = log_file.read_text(encoding="utf-8", errors="replace").splitlines()
    except OSError:
        return ""
    return "\n".join(lines[-max_lines:])


class UnityBatchmode:
    def __init__(self, run, unity_exe: Path | None = None):
        self.run = run
        self.context = run.context
        self._explicit_exe = Path(unity_exe) if unity_exe else None

    def resolve_executable(self) -> Path:
        exe = self._explicit_exe or find_unity_executable(self.context)
        if exe is None or not exe.is_file():
            blocked(
                f"Matching Unity Editor executable not found (project version: {self.context.unity_version or 'unknown'}). "
                "Pass --unity-exe or set UNITY_EDITOR_EXE."
            )
        return exe

    def ensure_ready(self) -> Path:
        lockfile = self.context.project / "Temp" / "UnityLockfile"
        if lockfile.exists():
            blocked(
                f"Unity Editor lockfile detected ({lockfile}). Close the active Unity Editor for this project "
                "before running batchmode; never force-kill or launch a conflicting second Editor."
            )
        return self.resolve_executable()

    def build_command(
        self,
        extra_args: list[str] | tuple[str, ...],
        log_file: Path,
        *,
        nographics: bool = True,
        include_quit: bool = True,
        unity_exe: Path | None = None,
    ) -> list[str]:
        exe = unity_exe or self.resolve_executable()
        args = [str(exe), "-batchmode"]
        if nographics:
            args.append("-nographics")
        if include_quit:
            args.append("-quit")
        args.extend(["-projectPath", str(self.context.project), "-logFile", str(log_file)])
        args.extend(str(a) for a in extra_args)
        return args

    def execute_method(
        self,
        method_name: str,
        extra_args: list[str] | tuple[str, ...] = (),
        *,
        timeout: int = 1800,
        log_name: str = "unity-batchmode.log",
        mutating: bool = True,
        nographics: bool = True,
    ) -> dict:
        exe = self.ensure_ready()
        log_file = self.run.path / log_name
        cmd = self.build_command(
            ["-executeMethod", method_name, *extra_args],
            log_file,
            nographics=nographics,
            include_quit=True,
            unity_exe=exe,
        )
        completed = self.run.execute(cmd, timeout=timeout, mutating=mutating)
        if completed.returncode != 0:
            tail = _tail_log(log_file)
            suffix = f"\n--- Unity log tail ---\n{tail}" if tail else ""
            raise WorkflowError(
                f"Unity batchmode {method_name} exited with {completed.returncode} (log: {log_file}).{suffix}"
            )
        return {"backend": "batchmode", "method": method_name, "exitCode": 0, "logFile": str(log_file)}

    def run_tests(
        self,
        mode: str,
        query: str,
        filter_type: str = "assembly",
        timeout: int = 600,
    ) -> dict:
        exe = self.ensure_ready()
        platform_map = {
            "editor": "EditMode",
            "editmode": "EditMode",
            "playmode": "PlayMode",
        }
        platform = platform_map.get(mode.lower())
        if not platform:
            raise WorkflowError(f"Unsupported test mode: {mode}")
        if not query or not query.strip():
            raise WorkflowError("Test filter query must be non-empty.")

        xml_file = self.run.path / f"test-results-{platform}.xml"
        log_file = self.run.path / f"unity-tests-{platform}.log"
        extra = ["-runTests", "-testPlatform", platform, "-testResults", str(xml_file)]
        if filter_type == "assembly":
            extra.extend(["-assemblyNames", query])
        elif filter_type == "testName":
            extra.extend(["-testFilter", query])
        elif filter_type == "category":
            extra.extend(["-testCategory", query])
        else:
            raise WorkflowError(f"Unsupported test filter type: {filter_type}")

        # Unity exits automatically on -runTests; passing -quit alongside -runTests can exit prematurely.
        cmd = self.build_command(extra, log_file, nographics=True, include_quit=False, unity_exe=exe)
        completed = self.run.execute(cmd, timeout=timeout, mutating=False)
        if not xml_file.is_file():
            tail = _tail_log(log_file)
            suffix = f"\n--- Unity log tail ---\n{tail}" if tail else ""
            raise WorkflowError(
                f"Unity batchmode tests exited with {completed.returncode} without writing {xml_file}.{suffix}"
            )
        parsed = parse_nunit_xml(xml_file)
        if completed.returncode != 0:
            raise WorkflowError(
                f"Unity batchmode tests exited with {completed.returncode} (log: {log_file})."
            )
        return {
            "backend": "batchmode",
            "mode": mode,
            "platform": platform,
            "filter": query,
            "filterType": filter_type,
            "logFile": str(log_file),
            "resultsXml": str(xml_file),
            "summary": parsed["summary"],
            "results": parsed["results"],
        }
