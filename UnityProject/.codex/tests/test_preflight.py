"""Unit tests for change-aware preflight routing and commit-check hygiene (P3)."""

from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

SCRIPTS_DIR = Path(__file__).resolve().parents[1] / "scripts"
if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

from workflow_lib import preflight  # noqa: E402
from workflow_lib.core import Context, Run, WorkflowError  # noqa: E402


def _write(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def _make_ctx(base: Path) -> Context:
    proj = base / "Proj"
    for folder in ("Assets", "Packages", "ProjectSettings"):
        (proj / folder).mkdir(parents=True, exist_ok=True)
    _write(proj / "ProjectSettings" / "ProjectVersion.txt", "m_EditorVersion: 2022.3.62f3\n")
    return Context(proj, repo_mode="project")


class PreflightAndCommitCheckTests(unittest.TestCase):
    def test_empty_changes_emit_skipped_never_fake_pass(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(Path(tmp))
            run = Run(ctx, "preflight")
            res = preflight.preflight(run, paths=[])
            self.assertTrue(res["skipped"])
            self.assertEqual(res["executedChecks"], [])
            self.assertEqual(run.data["steps"][0]["status"], "skipped")

    def test_classify_changes_routes_all_categories(self):
        cats = preflight.classify_changes([
            "conversation-summaries/2026-12-20-a.md",
            "repowiki/zh/content/快速开始.md",
            "Assets/GameScripts/HotFix/GameLogic/Foo.cs",
            "Assets/TEngine/Settings/UpdateSetting.asset",
            "Assets/AssetRaw/UI/TestUI.prefab",
            ".codex/scripts/workflow.py",
        ])
        self.assertEqual(len(cats["docs"]), 1)
        self.assertEqual(len(cats["wiki"]), 1)
        self.assertEqual(len(cats["code"]), 1)
        self.assertEqual(len(cats["config"]), 1)
        self.assertEqual(len(cats["assets"]), 1)
        self.assertEqual(len(cats["workflow"]), 1)

    def test_preflight_routes_only_matching_checks_for_wiki_only_change(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(Path(tmp))
            _write(ctx.project / "repowiki/zh/content/index.md", "# Wiki\n- [A](repowiki/zh/content/a.md)\n")
            _write(ctx.project / "repowiki/zh/content/a.md", "# A\n")
            run = Run(ctx, "preflight")
            with mock.patch("workflow_lib.preflight.checks.build") as mock_build:
                res = preflight.preflight(run, paths=["repowiki/zh/content/a.md"])
            self.assertEqual(res["executedChecks"], ["wiki-audit"])
            mock_build.assert_not_called()

    def test_commit_check_detects_bom_crlf_temp_file_machine_path_and_msg(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(Path(tmp))
            # 1. Stray root temporary script
            _write(ctx.project / "_fix_wizard.py", "print(1)\n")
            # 2. .cs with UTF-8 BOM + CRLF
            cs_path = ctx.project / "Assets/GameScripts/HotFix/GameLogic/Bad.cs"
            cs_path.parent.mkdir(parents=True, exist_ok=True)
            cs_path.write_bytes(b"\xef\xbb\xbfpublic class Bad {}\r\n")
            # 3. Markdown with machine path
            _write(ctx.project / "docs/note.md", "See C:\\Users\\alice\\work\n")
            # 4. Bad commit message (wrong assisted-by colon)
            msg_bad = Path(tmp) / "msg_bad.txt"
            _write(msg_bad, "fix: update\n\nassisted-by: claude: fable\n")

            with self.assertRaises(WorkflowError) as err:
                preflight.commit_check(
                    ctx,
                    message_file=msg_bad,
                    paths=[
                        "_fix_wizard.py",
                        "Assets/GameScripts/HotFix/GameLogic/Bad.cs",
                        "docs/note.md",
                    ],
                )
            text = str(err.exception)
            self.assertIn("_fix_wizard.py", text)
            self.assertIn("UTF-8 BOM", text)
            self.assertIn("machine-specific", text)
            self.assertIn("assisted-by", text)

            # Valid clean file + valid Chinese commit message with full-width assisted-by
            clean_cs = ctx.project / "Assets/GameScripts/HotFix/GameLogic/Good.cs"
            clean_cs.write_bytes(b"public class Good {}\n")
            msg_ok = Path(tmp) / "msg_ok.txt"
            _write(msg_ok, "feat(工作流): 新增提交前自检命令\n\nassisted-by：claude-code：Anthropic/Claude-Fable-5\n")
            ok_res = preflight.commit_check(
                ctx,
                message_file=msg_ok,
                paths=["Assets/GameScripts/HotFix/GameLogic/Good.cs"],
                strict=True,
            )
            self.assertEqual(ok_res["errorCount"], 0)
            self.assertEqual(ok_res["warningCount"], 0)


if __name__ == "__main__":
    unittest.main()
