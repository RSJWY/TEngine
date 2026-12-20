"""Unit tests for conversation-summaries and code-research docs audit."""

from pathlib import Path
import sys
import tempfile
import unittest

SCRIPTS_DIR = Path(__file__).resolve().parents[1] / "scripts"
if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

from workflow_lib import docs_audit  # noqa: E402
from workflow_lib.core import WorkflowError  # noqa: E402


def _write(path: Path, content: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8")


class DocsAuditTests(unittest.TestCase):
    def _make_clean_project(self, root: Path) -> None:
        _write(
            root / "conversation-summaries" / "2026-12-20-sample-feature-summary.md",
            "---\nstatus: active\ntopic: sample-feature\nupdated: 2026-12-20\n---\n\n# Sample\n\nClean body.\n",
        )
        _write(
            root / "conversation-summaries" / "archive" / "2026" / "2026-06-01-old-summary.md",
            "# Old\n",
        )
        _write(
            root / "conversation-summaries" / "INDEX.md",
            "# 会话总结索引\n\n"
            "## 2026-12-20\n"
            "- [示例特性 [进行中]](./2026-12-20-sample-feature-summary.md)\n"
            "  - 关键词：SampleModule、FeatureA、HotFix、UniTask、YooAsset\n"
            "  - 结论：完成示例核心逻辑，待真机回归验证。\n\n"
            "## 年度归档\n"
            "- [2026 归档目录](./archive/2026/)\n",
        )
        _write(
            root / "conversation-summaries" / "code-research" / "2026-12-20-sample-research.md",
            "---\nstatus: pending-verify\ntopic: sample-topic\nupdated: 2026-12-20\n---\n\n# Research\n",
        )
        _write(
            root / "conversation-summaries" / "code-research" / "INDEX.md",
            "# 代码研究索引\n\n"
            "## 2026-12-20\n"
            "- [示例研究 [待验]](./2026-12-20-sample-research.md)\n"
            "  - 关键词：AudioModule、AudioAgent、UniTask、CancellationToken、ResourceModule\n"
            "  - 结论：已确认异步取消边界并补齐测试，Unity待验。\n",
        )

    def test_clean_project_passes_strict(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self._make_clean_project(root)
            result = docs_audit.audit(root, strict=True)
            self.assertEqual(result["errors"], [])
            self.assertEqual(result["warnings"], [])
            self.assertEqual(result["areas"]["summaries"]["activeFiles"], 1)
            self.assertEqual(result["areas"]["summaries"]["archivedFiles"], 1)
            self.assertEqual(result["areas"]["code-research"]["activeFiles"], 1)

    def test_unindexed_file_raises(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self._make_clean_project(root)
            _write(root / "conversation-summaries" / "2026-12-20-orphan-summary.md", "# Orphan\n")
            with self.assertRaises(WorkflowError) as ctx:
                docs_audit.audit(root)
            self.assertIn("2026-12-20-orphan-summary.md", str(ctx.exception))

    def test_broken_link_in_index_raises(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self._make_clean_project(root)
            idx = root / "conversation-summaries" / "INDEX.md"
            idx.write_text(
                idx.read_text(encoding="utf-8") + "\n- [Missing](./2026-12-20-missing-summary.md)\n",
                encoding="utf-8",
            )
            with self.assertRaises(WorkflowError) as ctx:
                docs_audit.audit(root)
            self.assertIn("broken link", str(ctx.exception))

    def test_duplicate_index_entry_raises(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self._make_clean_project(root)
            idx = root / "conversation-summaries" / "INDEX.md"
            idx.write_text(
                idx.read_text(encoding="utf-8")
                + "\n## 2026-12-19\n- [重复](./2026-12-20-sample-feature-summary.md)\n",
                encoding="utf-8",
            )
            with self.assertRaises(WorkflowError) as ctx:
                docs_audit.audit(root)
            self.assertIn("duplicate index entry", str(ctx.exception))

    def test_machine_path_raises(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self._make_clean_project(root)
            doc = root / "conversation-summaries" / "2026-12-20-sample-feature-summary.md"
            doc.write_text(
                doc.read_text(encoding="utf-8") + "\nLocal path: C:\\Users\\alice\\secret.txt\n",
                encoding="utf-8",
            )
            with self.assertRaises(WorkflowError) as ctx:
                docs_audit.audit(root)
            self.assertIn("machine-specific path", str(ctx.exception))

    def test_budget_warnings_and_strict_mode(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self._make_clean_project(root)
            idx = root / "conversation-summaries" / "INDEX.md"
            idx.write_text(
                "# 会话总结索引\n\n## 2026-12-20\n"
                "- [示例特性 [已落地]](./2026-12-20-sample-feature-summary.md)\n"
                "  - 关键词：K1、K2、K3、K4、K5、K6、K7、K8、K9、K10、K11\n"
                "  - 结论：" + "字" * 50 + "\n",
                encoding="utf-8",
            )
            result = docs_audit.audit(root, strict=False)
            self.assertEqual(len(result["warnings"]), 2)
            self.assertEqual(len(result["archiveCandidates"]), 1)
            with self.assertRaises(WorkflowError):
                docs_audit.audit(root, strict=True)

    def test_frontmatter_settled_and_duplicate_topic_warnings(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self._make_clean_project(root)
            _write(
                root / "conversation-summaries" / "2026-12-19-second-summary.md",
                "---\nstatus: settled\ntopic: sample-feature\nupdated: 2026-12-19\n---\n\n# Second\n",
            )
            idx = root / "conversation-summaries" / "INDEX.md"
            idx.write_text(
                idx.read_text(encoding="utf-8")
                + "\n## 2026-12-19\n- [第二篇](./2026-12-19-second-summary.md)\n"
                "  - 关键词：A、B、C、D、E\n"
                "  - 结论：已完成。\n",
                encoding="utf-8",
            )
            result = docs_audit.audit(root, strict=False)
            self.assertTrue(any("share topic 'sample-feature'" in w for w in result["warnings"]))
            self.assertTrue(any("2026-12-19-second-summary.md" in c for c in result["archiveCandidates"]))

    def test_wiki_audit_detects_broken_links_orphans_and_machine_paths(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            wiki = root / "repowiki" / "zh" / "content"
            _write(wiki / "index.md", "# Wiki\n- [快速开始](repowiki/zh/content/快速开始.md)\n- [断链](repowiki/zh/content/missing.md)\n")
            _write(wiki / "快速开始.md", "# 快速开始\nClean page.\n")
            _write(wiki / "孤儿页.md", "# 孤儿页\nNot linked from index.\n")

            res = docs_audit.audit_wiki(root, strict=False)
            self.assertEqual(res["pageCount"], 3)
            self.assertEqual(res["reachableCount"], 2)
            self.assertIn("repowiki/zh/content/孤儿页.md", res["orphanPages"])
            self.assertTrue(any("broken relative link" in w for w in res["warnings"]))

            with self.assertRaises(WorkflowError):
                docs_audit.audit_wiki(root, strict=True)

            # Machine path is a hard error even in non-strict mode
            _write(wiki / "快速开始.md", "# 快速开始\nC:\\Users\\bob\\dev\\secret\n")
            with self.assertRaises(WorkflowError) as err:
                docs_audit.audit_wiki(root, strict=False)
            self.assertIn("machine-specific path", str(err.exception))

    def test_archive_candidates_mode_returns_suggested_targets(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self._make_clean_project(root)
            _write(
                root / "conversation-summaries" / "2026-11-15-done-summary.md",
                "---\nstatus: settled\ntopic: old-topic\nupdated: 2026-11-15\n---\n\n# Done\n",
            )
            res = docs_audit.audit(root, archive_candidates_only=True)
            self.assertEqual(res["mode"], "archive-candidates")
            self.assertEqual(res["count"], 1)
            self.assertEqual(
                res["candidates"][0]["suggestedTarget"],
                "conversation-summaries/archive/2026-11/2026-11-15-done-summary.md",
            )


if __name__ == "__main__":
    unittest.main()
