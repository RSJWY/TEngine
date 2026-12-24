"""Unit tests for clean-runs retention and approval receipt protection."""

from datetime import datetime, timezone
import json
from pathlib import Path
import sys
import tempfile
import unittest

SCRIPTS_DIR = Path(__file__).resolve().parents[1] / "scripts"
if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

from workflow_lib.core import Context, clean_runs  # noqa: E402


def _make_run(runs_dir: Path, run_id: str, *, status: str = "passed", finished: bool = True) -> Path:
    rdir = runs_dir / run_id
    rdir.mkdir(parents=True, exist_ok=True)
    payload = {
        "schemaVersion": 1,
        "runId": run_id,
        "status": status,
        "finishedAt": "2026-01-01T00:00:00+00:00" if finished else None,
        "steps": [],
    }
    (rdir / "report.json").write_text(json.dumps(payload), encoding="utf-8")
    return rdir


def _make_ctx(root: Path) -> Context:
    for folder in ("Assets", "Packages", "ProjectSettings"):
        (root / folder).mkdir(parents=True, exist_ok=True)
    return Context(root, repo_mode="project")


class CleanRunsTests(unittest.TestCase):
    def test_dry_run_and_protects_approvals_and_failed(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(Path(tmp) / "Proj")
            now = datetime(2026, 12, 20, 12, 0, 0, tzinfo=timezone.utc)
            _make_run(ctx.runs, "20261219T120000Z-aaaa1111", status="passed")   # 1 day old (keep)
            _make_run(ctx.runs, "20261101T120000Z-bbbb2222", status="passed")   # 49 days old (prune)
            _make_run(ctx.runs, "20261001T120000Z-cccc3333", status="failed")   # old failed (skip by default)
            _make_run(ctx.runs, "20260901T120000Z-dddd4444", status="blocked", finished=False)  # unfinished
            receipt = ctx.runs / "approvals" / "abc123.used"
            receipt.parent.mkdir(parents=True, exist_ok=True)
            receipt.write_text('{"runId":"old"}', encoding="utf-8")

            dry = clean_runs(ctx, keep_last=1, keep_days=14, include_failed=False, dry_run=True, now=now)
            self.assertEqual(dry["removedCount"], 1)
            self.assertEqual(dry["removed"][0]["runId"], "20261101T120000Z-bbbb2222")
            self.assertEqual(dry["skippedFailedCount"], 2)
            self.assertEqual(dry["protectedApprovals"], 1)
            self.assertTrue((ctx.runs / "20261101T120000Z-bbbb2222").exists())

            real = clean_runs(ctx, keep_last=1, keep_days=14, include_failed=False, dry_run=False, now=now)
            self.assertEqual(real["removedCount"], 1)
            self.assertFalse((ctx.runs / "20261101T120000Z-bbbb2222").exists())
            self.assertTrue((ctx.runs / "20261219T120000Z-aaaa1111").exists())
            self.assertTrue((ctx.runs / "20261001T120000Z-cccc3333").exists())
            self.assertTrue((ctx.runs / "20260901T120000Z-dddd4444").exists())
            self.assertTrue(receipt.is_file())

    def test_include_failed_and_exclude_active_run(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(Path(tmp) / "Proj")
            now = datetime(2026, 12, 20, 12, 0, 0, tzinfo=timezone.utc)
            _make_run(ctx.runs, "20261220T120000Z-active01", status="blocked", finished=False)
            _make_run(ctx.runs, "20261001T120000Z-oldfail1", status="failed")

            res = clean_runs(
                ctx,
                keep_last=0,
                keep_days=14,
                include_failed=True,
                dry_run=False,
                exclude_run_id="20261220T120000Z-active01",
                now=now,
            )
            self.assertEqual(res["removedCount"], 1)
            self.assertEqual(res["removed"][0]["runId"], "20261001T120000Z-oldfail1")
            self.assertTrue((ctx.runs / "20261220T120000Z-active01").exists())
            self.assertFalse((ctx.runs / "20261001T120000Z-oldfail1").exists())


if __name__ == "__main__":
    unittest.main()
