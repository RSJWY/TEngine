"""Unit tests for repo_mode, Unity version detection, VCS detection, and SVN fingerprinting."""

from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

SCRIPTS_DIR = Path(__file__).resolve().parents[1] / "scripts"
if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

from workflow_lib import core  # noqa: E402
from workflow_lib.core import Context, WorkflowError, detect_repo_mode, detect_unity_version, detect_vcs, unity_major_version, workspace_fingerprint  # noqa: E402


def _make_unity_project(root: Path, version: str = "2022.3.62f3") -> Path:
    for folder in ("Assets", "Packages", "ProjectSettings"):
        (root / folder).mkdir(parents=True, exist_ok=True)
    (root / "ProjectSettings" / "ProjectVersion.txt").write_text(
        f"m_EditorVersion: {version}\nm_EditorVersionWithRevision: {version} (deadbeef)\n",
        encoding="utf-8",
    )
    return root


class CoreModesTests(unittest.TestCase):
    def test_detect_repo_mode_auto_framework_vs_project(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            proj = _make_unity_project(base / "UnityProject")
            self.assertEqual(detect_repo_mode(proj, "auto"), "project")
            self.assertEqual(detect_repo_mode(proj, "framework"), "framework")

            (base / "Books").mkdir()
            (base / "README.md").write_text("# Root\n", encoding="utf-8")
            (base / "AGENTS.md").write_text("# Agents\n", encoding="utf-8")
            self.assertEqual(detect_repo_mode(proj, "auto"), "framework")
            self.assertEqual(detect_repo_mode(proj, "project"), "project")

            with self.assertRaises(WorkflowError):
                detect_repo_mode(proj, "invalid")

    def test_detect_unity_version_and_major(self):
        with tempfile.TemporaryDirectory() as tmp:
            proj = _make_unity_project(Path(tmp) / "Proj", version="2022.3.62f3")
            self.assertEqual(detect_unity_version(proj), "2022.3.62f3")
            self.assertEqual(unity_major_version("2022.3.62f3"), 2022)
            self.assertEqual(unity_major_version("6000.0.20f1"), 6000)
            self.assertIsNone(unity_major_version(None))

    def test_detect_vcs_git_svn_none(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            proj_git = _make_unity_project(base / "g" / "UnityProject")
            (base / "g" / ".git").mkdir()
            vcs, root = detect_vcs(proj_git)
            self.assertEqual(vcs, "git")
            self.assertEqual(root, (base / "g").resolve())

            proj_svn = _make_unity_project(base / "s" / "UnityProject")
            (proj_svn / ".svn").mkdir()
            vcs, root = detect_vcs(proj_svn)
            self.assertEqual(vcs, "svn")
            self.assertEqual(root, proj_svn.resolve())

    def test_svn_workspace_fingerprint(self):
        with tempfile.TemporaryDirectory() as tmp:
            proj = _make_unity_project(Path(tmp) / "UnityProject")
            (proj / ".svn").mkdir()
            src = proj / "Assets" / "Sample.cs"
            src.write_text("class A {}\n", encoding="utf-8")
            ignored_run = proj / ".codex" / "runs" / "r1" / "report.json"
            ignored_run.parent.mkdir(parents=True, exist_ok=True)
            ignored_run.write_text("{}", encoding="utf-8")

            info_xml = (
                '<?xml version="1.0" encoding="UTF-8"?>'
                '<info><entry revision="42"><url>https://svn.example.com/trunk/UnityProject</url></entry></info>'
            ).encode("utf-8")
            status_xml = (
                '<?xml version="1.0" encoding="UTF-8"?>'
                '<status><target path=".">'
                '<entry path="Assets/Sample.cs"><wc-status item="modified" props="none"/></entry>'
                '<entry path=".codex/runs/r1/report.json"><wc-status item="unversioned" props="none"/></entry>'
                '</target></status>'
            ).encode("utf-8")

            def fake_run(cmd, cwd=None, capture_output=True):
                if cmd[:2] == ["svn", "info"]:
                    return subprocess.CompletedProcess(cmd, 0, stdout=info_xml, stderr=b"")
                if cmd[:2] == ["svn", "status"]:
                    return subprocess.CompletedProcess(cmd, 0, stdout=status_xml, stderr=b"")
                raise AssertionError(f"Unexpected command: {cmd}")

            ctx = Context(proj, repo_mode="project")
            self.assertEqual(ctx.vcs_type, "svn")
            with mock.patch("shutil.which", return_value="/usr/bin/svn"), \
                 mock.patch("subprocess.run", side_effect=fake_run):
                fp1 = workspace_fingerprint(ctx)
                # Changing ignored run file must not alter fingerprint
                ignored_run.write_text('{"changed": true}', encoding="utf-8")
                fp2 = workspace_fingerprint(ctx)
                self.assertEqual(fp1, fp2)

                # Changing tracked/modified asset must alter fingerprint
                src.write_text("class B {}\n", encoding="utf-8")
                fp3 = workspace_fingerprint(ctx)
                self.assertNotEqual(fp1, fp3)


if __name__ == "__main__":
    unittest.main()
