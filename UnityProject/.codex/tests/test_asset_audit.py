"""Unit tests for asset_audit.py covering meta, GUID, Missing Script, and UI prefab health."""

from pathlib import Path
import sys
import tempfile
import unittest

SCRIPTS_DIR = Path(__file__).resolve().parents[1] / "scripts"
if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

from workflow_lib import asset_audit  # noqa: E402
from workflow_lib.core import Context, WorkflowError  # noqa: E402


def _write(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def _add_asset_with_meta(root: Path, rel: str, content: str, guid: str) -> None:
    p = root / rel
    _write(p, content)
    _write(Path(f"{p}.meta"), f"fileFormatVersion: 2\nguid: {guid}\n")
    # Ensure parent directories under Assets also have .meta
    cur = p.parent
    assets = root / "Assets"
    while cur != assets and assets in cur.parents:
        meta = cur.parent / f"{cur.name}.meta"
        if not meta.exists():
            # Deterministic unique folder guid from path
            h = f"{abs(hash(cur.as_posix())):032x}"[:32]
            _write(meta, f"fileFormatVersion: 2\nguid: {h}\nfolderAsset: yes\n")
        cur = cur.parent


def _make_ctx(tmp: str) -> Context:
    root = Path(tmp) / "Proj"
    for folder in ("Assets", "Packages", "ProjectSettings"):
        (root / folder).mkdir(parents=True, exist_ok=True)
    return Context(root, repo_mode="project")


class AssetAuditTests(unittest.TestCase):
    def test_clean_assets_pass_strict(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(tmp)
            script_guid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            font_guid = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
            _add_asset_with_meta(ctx.project, "Assets/Scripts/MyComp.cs", "public class MyComp {}", script_guid)
            _add_asset_with_meta(ctx.project, "Assets/AssetRaw/Fonts/Main.asset", "%YAML 1.1\n", font_guid)
            prefab = (
                "%YAML 1.1\n--- !u!114 &1\nMonoBehaviour:\n"
                f"  m_Script: {{fileID: 11500000, guid: {script_guid}, type: 3}}\n"
                f"  m_fontAsset: {{fileID: 11400000, guid: {font_guid}, type: 2}}\n"
            )
            _add_asset_with_meta(ctx.project, "Assets/AssetRaw/UI/Panel.prefab", prefab, "cccccccccccccccccccccccccccccccc")

            res = asset_audit.audit(ctx, strict=True)
            self.assertEqual(res["errorCount"], 0)
            self.assertEqual(res["warningCount"], 0)

    def test_meta_orphan_missing_and_duplicate_guid_caught(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(tmp)
            _add_asset_with_meta(ctx.project, "Assets/A.txt", "a", "11111111111111111111111111111111")
            _add_asset_with_meta(ctx.project, "Assets/B.txt", "b", "11111111111111111111111111111111")
            _write(ctx.project / "Assets/NoMeta.txt", "missing meta")
            _write(ctx.project / "Assets/Ghost.txt.meta", "fileFormatVersion: 2\nguid: 22222222222222222222222222222222\n")

            with self.assertRaises(WorkflowError) as err:
                asset_audit.audit(ctx)
            rules = {e["rule"] for e in err.exception.details["errors"]}
            self.assertIn("meta-orphan", rules)
            self.assertIn("meta-missing", rules)
            self.assertIn("guid-duplicate", rules)

    def test_missing_script_offline_caught(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(tmp)
            prefab = (
                "%YAML 1.1\n"
                "--- !u!114 &1\nMonoBehaviour:\n"
                "  m_Script: {fileID: 11500000, guid: deadbeefdeadbeefdeadbeefdeadbeef, type: 3}\n"
                "--- !u!114 &2\nMonoBehaviour:\n"
                "  m_Script: {fileID: 0}\n"
            )
            _add_asset_with_meta(ctx.project, "Assets/Broken.prefab", prefab, "33333333333333333333333333333333")

            with self.assertRaises(WorkflowError) as err:
                asset_audit.audit(ctx)
            missing = [e for e in err.exception.details["errors"] if e["rule"] == "missing-script-offline"]
            self.assertEqual(len(missing), 2)

    def test_ui_prefab_health_warnings(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_ctx(tmp)
            script_guid = "44444444444444444444444444444444"
            _add_asset_with_meta(ctx.project, "Assets/Scripts/TextComp.cs", "class TextComp {}", script_guid)
            prefab = (
                "%YAML 1.1\n--- !u!114 &1\nMonoBehaviour:\n"
                f"  m_Script: {{fileID: 11500000, guid: {script_guid}, type: 3}}\n"
                "  m_fontAsset: {fileID: 0}\n"
                "  m_Sprite: {fileID: 21300000, guid: 99999999999999999999999999999999, type: 3}\n"
            )
            _add_asset_with_meta(ctx.project, "Assets/AssetRaw/UI/BadPanel.prefab", prefab, "55555555555555555555555555555555")

            res = asset_audit.audit(ctx, strict=False)
            self.assertEqual(res["errorCount"], 0)
            self.assertEqual(res["warningCount"], 2)
            with self.assertRaises(WorkflowError):
                asset_audit.audit(ctx, strict=True)


if __name__ == "__main__":
    unittest.main()
