"""Unit tests for framework/project skill split, doctor backend detection, and Luban opt-in."""

import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

SCRIPTS_DIR = Path(__file__).resolve().parents[1] / "scripts"
if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

from workflow_lib import checks  # noqa: E402
from workflow_lib.core import Context, Run, WorkflowError  # noqa: E402


def _write(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def _build_synthetic_project(
    base: Path,
    *,
    with_parent_framework: bool = False,
    with_fork_docs: bool = False,
    fork_docs_openai_yaml: bool = False,
    unity_version: str = "2022.3.62f3",
) -> Path:
    proj = base / "UnityProject"
    for folder in ("Assets", "Packages", "ProjectSettings"):
        (proj / folder).mkdir(parents=True, exist_ok=True)
    _write(proj / "ProjectSettings" / "ProjectVersion.txt", f"m_EditorVersion: {unity_version}\n")
    _write(proj / "UnityProject.sln", 'Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Assembly-CSharp", "Assembly-CSharp.csproj", "{1}"\nEndProject\n')
    _write(proj / "Assembly-CSharp.csproj", "<Project></Project>\n")
    _write(proj / "AGENTS.md", "# Project AGENTS\n")

    for skill in checks.CORE_SKILLS:
        sdir = proj / ".codex" / "skills" / skill
        _write(sdir / "SKILL.md", f"---\nname: {skill}\ndescription: Skill {skill} description\n---\n\n# {skill}\n")
        _write(
            sdir / "agents" / "openai.yaml",
            f'interface:\n  display_name: "{skill}"\n  short_description: "Valid short description for {skill} skill"\n  default_prompt: "Use ${skill} to execute."\n',
        )

    if with_fork_docs:
        fdir = proj / ".codex" / "skills" / "fork-docs"
        _write(fdir / "SKILL.md", "---\nname: fork-docs\ndescription: Fork docs maintenance skill\n---\n\n# Fork Docs\n")
        if fork_docs_openai_yaml:
            _write(
                fdir / "agents" / "openai.yaml",
                'interface:\n  display_name: "Fork Docs"\n  short_description: "Maintain fork documentation and changelog entries"\n  default_prompt: "Use $fork-docs to maintain fork docs."\n',
            )

    _write(
        proj / ".codex" / "evals" / "scenarios.json",
        json.dumps({"schemaVersion": 1, "cases": [{"id": "s1", "skills": ["tengine-dev"], "checks": ["ok"]}]}),
    )

    if with_parent_framework:
        _write(base / "AGENTS.md", "# Repo AGENTS\n")
        _write(base / "Books" / "AI-Development-Workflow.md", "# Workflow\n")
        _write(base / "README.md", "# TEngine\n\n## AI Workflow\nSee [AGENTS.md](./AGENTS.md)\n")

    return proj


class ChecksSplitTests(unittest.TestCase):
    def test_framework_mode_passes_without_fork_docs_openai_yaml(self):
        with tempfile.TemporaryDirectory() as tmp:
            proj = _build_synthetic_project(
                Path(tmp),
                with_parent_framework=True,
                with_fork_docs=True,
                fork_docs_openai_yaml=False,
            )
            ctx = Context(proj, repo_mode="auto")
            self.assertEqual(ctx.repo_mode, "framework")
            result = checks.structure(ctx)
            self.assertEqual(result["repoMode"], "framework")
            self.assertIn("fork-docs", result["skills"])
            self.assertTrue(any("fork-docs" in w for w in result["warnings"]))

    def test_project_mode_passes_without_parent_docs_or_fork_docs(self):
        with tempfile.TemporaryDirectory() as tmp:
            proj = _build_synthetic_project(
                Path(tmp),
                with_parent_framework=False,
                with_fork_docs=False,
            )
            ctx = Context(proj, repo_mode="auto")
            self.assertEqual(ctx.repo_mode, "project")
            result = checks.structure(ctx)
            self.assertEqual(result["repoMode"], "project")
            self.assertEqual(result["warnings"], [])

    def test_project_mode_warns_non_blocking_if_fork_docs_remains(self):
        with tempfile.TemporaryDirectory() as tmp:
            proj = _build_synthetic_project(
                Path(tmp),
                with_parent_framework=False,
                with_fork_docs=True,
            )
            ctx = Context(proj, repo_mode="auto")
            result = checks.structure(ctx)
            self.assertEqual(result["repoMode"], "project")
            self.assertTrue(any("fork-docs" in w for w in result["warnings"]))

    def test_missing_core_skill_raises(self):
        with tempfile.TemporaryDirectory() as tmp:
            proj = _build_synthetic_project(Path(tmp), with_parent_framework=False, with_fork_docs=False)
            (proj / ".codex" / "skills" / "tengine-dev" / "SKILL.md").unlink()
            ctx = Context(proj, repo_mode="project")
            with self.assertRaises(WorkflowError) as ctx_err:
                checks.structure(ctx)
            self.assertIn("Missing core skills", str(ctx_err.exception))

    def test_doctor_detects_batchmode_for_unity_2022(self):
        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            proj = _build_synthetic_project(base, unity_version="2022.3.62f3")
            fake_unity = base / "Unity.exe"
            fake_unity.write_text("stub", encoding="utf-8")
            ctx = Context(proj, repo_mode="project", unity_exe=fake_unity)
            run = Run(ctx, "doctor")
            checks.doctor(run)
            code = run.finish()
            self.assertEqual(code, 0)
            env_step = next(s for s in run.data["steps"] if s["name"] == "environment")
            self.assertEqual(env_step["result"]["backend"], "batchmode")
            self.assertEqual(env_step["result"]["unityVersion"], "2022.3.62f3")
            ready_step = next(s for s in run.data["steps"] if s["name"] == "batchmode-readiness")
            self.assertTrue(ready_step["result"]["readyForBatchmode"])

    def test_verify_full_skips_luban_by_default(self):
        with tempfile.TemporaryDirectory() as tmp:
            proj = _build_synthetic_project(Path(tmp), unity_version="2022.3.62f3")
            ctx = Context(proj, repo_mode="project")
            run = Run(ctx, "verify --profile full")
            with mock.patch.object(checks, "summary_docs", return_value={"ok": True}), \
                 mock.patch.object(checks, "structure", return_value={"ok": True}), \
                 mock.patch.object(checks, "unit_tests", return_value={"tests": 1}), \
                 mock.patch.object(checks, "build", return_value={"ok": True}), \
                 mock.patch("workflow_lib.regression.browser", return_value={"ok": True}), \
                 mock.patch("workflow_lib.checks.UnityBatchmode.ensure_ready", side_effect=WorkflowError("no unity", "blocked")):
                checks.verify(run, "full", "TEngine.Workflow", "assembly", 60, [], with_luban=False)
            steps = {s["name"]: s for s in run.data["steps"]}
            self.assertEqual(steps["luban-regression"]["status"], "skipped")
            self.assertEqual(steps["project-config-validation"]["status"], "skipped")
            self.assertIn("Luban disabled by default", steps["luban-regression"]["message"])


if __name__ == "__main__":
    unittest.main()
