"""Unit tests for UnityBatchmode lockfile guard, NUnit XML validation, and command builder."""

from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

SCRIPTS_DIR = Path(__file__).resolve().parents[1] / "scripts"
if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

from workflow_lib.core import Context, Run, WorkflowError  # noqa: E402
from workflow_lib.unity import UnityBatchmode, parse_nunit_xml  # noqa: E402


def _make_project(base: Path) -> tuple[Context, Path]:
    proj = base / "Proj"
    for folder in ("Assets", "Packages", "ProjectSettings"):
        (proj / folder).mkdir(parents=True, exist_ok=True)
    (proj / "ProjectSettings" / "ProjectVersion.txt").write_text("m_EditorVersion: 2022.3.62f3\n", encoding="utf-8")
    fake_exe = base / "Unity.exe"
    fake_exe.write_text("stub", encoding="utf-8")
    return Context(proj, repo_mode="project", unity_exe=fake_exe), fake_exe


class UnityBatchmodeTests(unittest.TestCase):
    def test_lockfile_blocks_batchmode_execution(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx, _ = _make_project(Path(tmp))
            lockfile = ctx.project / "Temp" / "UnityLockfile"
            lockfile.parent.mkdir(parents=True, exist_ok=True)
            lockfile.write_text("", encoding="utf-8")

            run = Run(ctx, "batch-test")
            batch = UnityBatchmode(run)
            with self.assertRaises(WorkflowError) as err:
                batch.ensure_ready()
            self.assertEqual(err.exception.status, "blocked")
            self.assertIn("UnityLockfile", str(err.exception))

    def test_command_construction_execute_method_and_tests(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx, fake_exe = _make_project(Path(tmp))
            run = Run(ctx, "batch-cmd")
            batch = UnityBatchmode(run)

            cmd = batch.build_command(
                ["-executeMethod", "TEngine.CLIBridge.Run", "-tengineConfig=a.json"],
                log_file=run.path / "unity.log",
                include_quit=True,
            )
            self.assertEqual(cmd[0], str(fake_exe.resolve()))
            self.assertIn("-batchmode", cmd)
            self.assertIn("-nographics", cmd)
            self.assertIn("-quit", cmd)
            self.assertIn("-projectPath", cmd)
            self.assertIn("-executeMethod", cmd)

            test_cmd = batch.build_command(
                ["-runTests", "-testPlatform", "EditMode"],
                log_file=run.path / "test.log",
                include_quit=False,
            )
            self.assertNotIn("-quit", test_cmd)
            self.assertIn("-runTests", test_cmd)

    def test_nunit_xml_strict_validation(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)

            # 1. Valid passing XML (total matches actual test-case elements)
            ok_xml = base / "ok.xml"
            ok_xml.write_text(
                '<test-run total="2" passed="2" failed="0" inconclusive="0" skipped="0" result="Passed">'
                '<test-case fullname="My.T1" result="Passed" />'
                '<test-case fullname="My.T2" result="Passed" />'
                "</test-run>",
                encoding="utf-8",
            )
            parsed = parse_nunit_xml(ok_xml)
            self.assertEqual(parsed["summary"]["total"], 2)
            self.assertEqual(parsed["summary"]["passed"], 2)

            # 2. Zero tests rejected
            zero_xml = base / "zero.xml"
            zero_xml.write_text(
                '<test-run total="0" passed="0" failed="0" inconclusive="0" skipped="0" result="Passed" />',
                encoding="utf-8",
            )
            with self.assertRaises(WorkflowError) as err0:
                parse_nunit_xml(zero_xml)
            self.assertIn("zero", str(err0.exception).lower())

            # 3. Skipped test rejected
            skip_xml = base / "skip.xml"
            skip_xml.write_text(
                '<test-run total="2" passed="1" failed="0" inconclusive="0" skipped="1" result="Skipped">'
                '<test-case fullname="My.T1" result="Passed" />'
                '<test-case fullname="My.T2" result="Skipped" />'
                "</test-run>",
                encoding="utf-8",
            )
            with self.assertRaises(WorkflowError) as err_skip:
                parse_nunit_xml(skip_xml)
            self.assertIn("skip", str(err_skip.exception).lower())

            # 4. Failed test rejected
            fail_xml = base / "fail.xml"
            fail_xml.write_text(
                '<test-run total="2" passed="1" failed="1" inconclusive="0" skipped="0" result="Failed">'
                '<test-case fullname="My.Test.Ok" result="Passed" />'
                '<test-case fullname="My.Test.Bad" result="Failed"><failure><message>boom</message></failure></test-case>'
                "</test-run>",
                encoding="utf-8",
            )
            with self.assertRaises(WorkflowError) as err_fail:
                parse_nunit_xml(fail_xml)
            self.assertIn("My.Test.Bad", str(err_fail.exception))

            # 5. Inconclusive rejected
            inc_xml = base / "inc.xml"
            inc_xml.write_text(
                '<test-run total="1" passed="0" failed="0" inconclusive="1" skipped="0" result="Inconclusive">'
                '<test-case fullname="My.Inc" result="Inconclusive" />'
                "</test-run>",
                encoding="utf-8",
            )
            with self.assertRaises(WorkflowError):
                parse_nunit_xml(inc_xml)

    def test_run_tests_uses_parse_nunit_xml(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx, _ = _make_project(Path(tmp))
            run = Run(ctx, "run-tests")
            batch = UnityBatchmode(run)

            def fake_execute(args, cwd=None, timeout=60, env=None, mutating=False):
                # Write expected NUnit XML to the -testResults path
                idx = args.index("-testResults")
                xml_path = Path(args[idx + 1])
                xml_path.write_text(
                    '<test-run total="2" passed="2" failed="0" inconclusive="0" skipped="0" result="Passed">'
                    '<test-case fullname="A.T1" result="Passed" />'
                    '<test-case fullname="A.T2" result="Passed" />'
                    "</test-run>",
                    encoding="utf-8",
                )
                return mock.Mock(returncode=0, stdout="", stderr="")

            with mock.patch.object(run, "execute", side_effect=fake_execute):
                res = batch.run_tests("EditMode", "TEngine.Workflow", "assembly", 120)
            self.assertEqual(res["summary"]["passed"], 2)
            self.assertEqual(res["platform"], "EditMode")


if __name__ == "__main__":
    unittest.main()
