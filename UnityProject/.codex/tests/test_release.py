"""Unit tests for release.py (preflight, CLIBridge preview/apply, diff) and codegen.py."""

import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

SCRIPTS_DIR = Path(__file__).resolve().parents[1] / "scripts"
if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

from workflow_lib import codegen, release  # noqa: E402
from workflow_lib.core import Context, Run, WorkflowError, approve, read_json  # noqa: E402


def _write(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def _make_ctx(base: Path) -> Context:
    proj = base / "Proj"
    for folder in ("Assets", "Packages", "ProjectSettings"):
        (proj / folder).mkdir(parents=True, exist_ok=True)
    _write(proj / "ProjectSettings" / "ProjectVersion.txt", "m_EditorVersion: 2022.3.62f3\n")
    fake_exe = base / "Unity.exe"
    fake_exe.write_text("stub", encoding="utf-8")
    return Context(proj, repo_mode="project", unity_exe=fake_exe)


class ReleaseAndCodegenTests(unittest.TestCase):
    def test_windows_and_linux_packaging_preflight(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(Path(tmp))
            iss = ctx.project / "Releases/Windows/setup.iss"
            _write(iss, '#define MyAppId "MyAppId"\n')
            with self.assertRaises(WorkflowError) as err:
                release._check_windows_packaging(ctx.project)
            self.assertIn("placeholder", str(err.exception))

            _write(iss, '#define MyAppId "{{12345678-1234-1234-1234-1234567890AB}}"\n')
            ok = release._check_windows_packaging(ctx.project)
            self.assertEqual(ok["target"], "StandaloneWindows64")

            # Linux missing debkit fails, present passes
            with self.assertRaises(WorkflowError):
                release._check_linux_packaging(ctx.project)
            _write(ctx.project / "Releases/Linux/debkit.sh", "#!/usr/bin/env bash\n")
            _write(ctx.project / "Releases/Linux/appConfigs/demo.conf", "APP=demo\n")
            linux_ok = release._check_linux_packaging(ctx.project)
            self.assertEqual(linux_ok["appConfigs"], ["demo.conf"])

    def test_release_preview_approve_apply_and_single_use_replay_block(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            ctx = _make_ctx(base)
            req_path = base / "req.json"
            _write(
                req_path,
                json.dumps({
                    "action": "buildAb",
                    "buildTarget": "StandaloneWindows64",
                    "packageName": "CodePackage",
                    "packageVersion": "2026-12-20-001",
                }),
            )

            with mock.patch("workflow_lib.core.workspace_fingerprint", return_value="fp-test-1"):
                # 1. Preview
                prev_run = Run(ctx, "release preview")
                prev = release.preview(prev_run, req_path)
                self.assertEqual(prev["risk"], "high")
                plan_path = Path(prev["plan"])

                # 2. Approve without --high-risk must block
                bad_appr_run = Run(ctx, "approve")
                with self.assertRaises(WorkflowError) as err_hr:
                    approve(bad_appr_run, plan_path, "reviewer", "ok", high_risk=False)
                self.assertEqual(err_hr.exception.status, "blocked")

                # 3. Approve with --high-risk succeeds
                appr_run = Run(ctx, "approve --high-risk")
                appr = approve(appr_run, plan_path, "reviewer", "release-ticket-1", high_risk=True)
                appr_path = Path(appr["approval"])

                # 4. Apply invokes TEngine.CLIBridge.Run with -tengineConfig & -tengineResult
                captured_args: list[str] = []

                def fake_exec(self_batch, method, extra_args=None, timeout=1800):
                    self.assertEqual(method, "TEngine.CLIBridge.Run")
                    captured_args.extend(extra_args or [])
                    res_arg = next(a for a in captured_args if a.startswith("-tengineResult="))
                    res_file = Path(res_arg.split("=", 1)[1])
                    _write(
                        res_file,
                        json.dumps({
                            "action": "buildAb",
                            "success": True,
                            "error": "",
                            "durationSeconds": 12,
                            "playerOutputPath": "",
                            "playerSizeBytes": 0,
                            "installerOutputPath": "",
                            "packages": [
                                {
                                    "packageName": "CodePackage",
                                    "packageVersion": "2026-12-20-001",
                                    "outputDirectory": "",
                                    "sizeBytes": 1024 * 1024,
                                }
                            ],
                            "steps": [{"action": "buildAb", "success": True, "error": "", "durationSeconds": 12}],
                            "executedActions": "buildAb",
                        }),
                    )
                    return {"exitCode": 0, "logFile": str(res_file.parent / "unity.log")}

                apply_run = Run(ctx, "release apply")
                with mock.patch("workflow_lib.release.UnityBatchmode.execute_method", new=fake_exec):
                    res = release.apply(apply_run, read_json(plan_path), appr_path)
                self.assertTrue(res["success"])
                self.assertEqual(res["packages"][0]["packageName"], "CodePackage")
                self.assertTrue(any(a.startswith("-tengineConfig=") for a in captured_args))

                # 5. Reusing the same approval must be blocked
                replay_run = Run(ctx, "release apply replay")
                with self.assertRaises(WorkflowError) as err_replay:
                    release.apply(replay_run, read_json(plan_path), appr_path)
                self.assertEqual(err_replay.exception.status, "blocked")

    def test_release_diff_detects_growth_and_bundle_changes(self):
        with tempfile.TemporaryDirectory() as tmp:
            base_dir = Path(tmp) / "base"
            head_dir = Path(tmp) / "head"
            (base_dir / "DefaultPackage").mkdir(parents=True)
            (head_dir / "DefaultPackage").mkdir(parents=True)
            (base_dir / "DefaultPackage" / "a.bundle").write_bytes(b"x" * (1 * 1024 * 1024))
            (base_dir / "DefaultPackage" / "old.bundle").write_bytes(b"x" * 100)
            (head_dir / "DefaultPackage" / "a.bundle").write_bytes(b"x" * (1 * 1024 * 1024))
            (head_dir / "DefaultPackage" / "new.bundle").write_bytes(b"x" * (5 * 1024 * 1024))

            res = release.diff(base_dir, head_dir, max_growth_mb=2.0, strict=False)
            self.assertIn("DefaultPackage/new.bundle", res["addedBundles"])
            self.assertIn("DefaultPackage/old.bundle", res["removedBundles"])
            self.assertGreater(res["warningCount"], 0)

            with self.assertRaises(WorkflowError):
                release.diff(base_dir, head_dir, max_growth_mb=2.0, strict=True)

    def test_codegen_preview_approve_apply(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(Path(tmp))
            with mock.patch("workflow_lib.core.workspace_fingerprint", return_value="fp-test-2"):
                prev_run = Run(ctx, "codegen preview")
                prev = codegen.preview(prev_run, "scene-enum")
                plan_path = Path(prev["plan"])

                appr_run = Run(ctx, "approve")
                appr = approve(appr_run, plan_path, "reviewer", "regen scenes", high_risk=False)
                appr_path = Path(appr["approval"])

                def fake_exec(self_batch, method, extra_args=None, timeout=600):
                    self.assertEqual(method, codegen.BRIDGE_METHOD)
                    self.assertIn("-workflowTarget=scene-enum", extra_args)
                    res_arg = next(a for a in extra_args if a.startswith("-workflowResult="))
                    _write(
                        Path(res_arg.split("=", 1)[1]),
                        json.dumps({
                            "target": "scene-enum",
                            "success": True,
                            "message": "SceneEnum synced and generated.",
                            "outputPath": "Assets/GameScripts/HotFix/GameLogic/Module/GameScene/Generated",
                            "durationSeconds": 2,
                        }),
                    )
                    return {"exitCode": 0, "logFile": "unity.log"}

                apply_run = Run(ctx, "codegen apply")
                with mock.patch("workflow_lib.codegen.UnityBatchmode.execute_method", new=fake_exec):
                    res = codegen.apply(apply_run, read_json(plan_path), appr_path, verify_build=False)
                self.assertTrue(res["success"])
                self.assertEqual(res["target"], "scene-enum")


if __name__ == "__main__":
    unittest.main()
