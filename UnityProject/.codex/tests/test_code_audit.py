"""Unit tests for code_audit.py covering all 9 static rules and ignore comments."""

import json
from pathlib import Path
import sys
import tempfile
import unittest

SCRIPTS_DIR = Path(__file__).resolve().parents[1] / "scripts"
if str(SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPTS_DIR))

from workflow_lib import code_audit  # noqa: E402
from workflow_lib.core import Context, WorkflowError  # noqa: E402


def _make_project(tmp: str) -> Context:
    root = Path(tmp) / "Proj"
    for folder in ("Assets", "Packages", "ProjectSettings"):
        (root / folder).mkdir(parents=True, exist_ok=True)
    return Context(root, repo_mode="project")


def _write_lf(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(text.encode("utf-8"))


class CodeAuditTests(unittest.TestCase):
    def test_clean_business_code_passes_strict(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_project(tmp)
            _write_lf(
                ctx.project / "Assets/GameScripts/HotFix/GameLogic/Demo/GoodSave.cs",
                (
                    "using Nino.Core;\n"
                    "namespace GameLogic\n{\n"
                    "    [NinoType]\n"
                    "    [ClientSaveData(\"Good\")]\n"
                    "    public partial class GoodSave : BaseClientSaveData\n"
                    "    {\n"
                    "        public int Value { get; internal set; }\n"
                    "        public void Run()\n"
                    "        {\n"
                    "            var ui = GameModule.UI;\n"
                    "            Log.Info(\"ok\");\n"
                    "        }\n"
                    "    }\n"
                    "}\n"
                ),
            )
            _write_lf(
                ctx.project / "Assets/GameScripts/ObfuzInit.cs",
                (
                    "namespace TEngine\n{\n"
                    "    public static class ObfuzInit\n    {\n"
                    "#if ENABLE_OBFUZ && !UNITY_EDITOR\n"
                    "        public static void Init(byte[] b)\n"
                    "        {\n"
                    "            EncryptionService<Scope>.Encryptor = new GeneratedEncryptionVirtualMachine(b);\n"
                    "        }\n"
                    "#endif\n"
                    "    }\n"
                    "}\n"
                ),
            )
            res = code_audit.audit(ctx, strict=True)
            self.assertEqual(res["errorCount"], 0)
            self.assertEqual(res["warningCount"], 0)

    def test_error_rules_caught(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_project(tmp)
            # 1. module-direct-access + gamelogic-utility-shadow + banned-legacy-api + nino-savedata-contract + obfuz-editor-guard
            _write_lf(
                ctx.project / "Assets/GameScripts/HotFix/GameLogic/Bad/BadCode.cs",
                (
                    "namespace GameLogic\n{\n"
                    "    public static class Utility { }\n"
                    "    [ClientSaveData(\"Bad\")]\n"
                    "    public class BadSave\n"
                    "    {\n"
                    "        public int Score { get; private set; }\n"
                    "        void Test(object d)\n"
                    "        {\n"
                    "            var m = ModuleSystem.GetModule<IResourceModule>();\n"
                    "            downloader.BeginDownload();\n"
                    "            var x = EncryptionType.XXTEA;\n"
                    "            PlayerPrefs.DeleteAll();\n"
                    "            EncryptionService<S>.Encryptor = new GeneratedEncryptionVirtualMachine(null);\n"
                    "        }\n"
                    "    }\n"
                    "}\n"
                ),
            )
            # 2. asmdef-editor-ref via GUID
            ed_asmdef = ctx.project / "Assets/Editor/MyEditor.asmdef"
            _write_lf(ed_asmdef, json.dumps({"name": "MyEditor", "includePlatforms": ["Editor"]}))
            _write_lf(Path(f"{ed_asmdef}.meta"), "fileFormatVersion: 2\nguid: 11112222333344445555666677778888\n")
            rt_asmdef = ctx.project / "Assets/GameScripts/HotFix/GameLogic/GameLogic.asmdef"
            _write_lf(
                rt_asmdef,
                json.dumps({
                    "name": "GameLogic",
                    "includePlatforms": [],
                    "references": ["GUID:11112222333344445555666677778888"],
                }),
            )

            with self.assertRaises(WorkflowError) as err:
                code_audit.audit(ctx)
            rules = {e["rule"] for e in err.exception.details["errors"]}
            self.assertIn("module-direct-access", rules)
            self.assertIn("gamelogic-utility-shadow", rules)
            self.assertIn("banned-legacy-api", rules)
            self.assertIn("nino-savedata-contract", rules)
            self.assertIn("obfuz-editor-guard", rules)
            self.assertIn("asmdef-editor-ref", rules)

    def test_warning_rules_and_strict_mode(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_project(tmp)
            bad_path = ctx.project / "Assets/GameScripts/HotFix/GameLogic/Warn/WarnCode.cs"
            bad_path.parent.mkdir(parents=True, exist_ok=True)
            # Write with UTF-8 BOM + CRLF
            content = (
                "namespace GameLogic\r\n{\r\n"
                "    public class WarnCode\r\n    {\r\n"
                "        void Run()\r\n        {\r\n"
                "            Debug.Log(\"hi\");\r\n"
                "            Screen.SetResolution(1280, 720, false);\r\n"
                "            Invoke(\"Later\", 1f);\r\n"
                "            StartCoroutine(null);\r\n"
                "            GameModule.Resource.LoadAsset<object>(\"a\");\r\n"
                "            AddEventListener(1, null);\r\n"
                "        }\r\n"
                "    }\r\n}\r\n"
            )
            bad_path.write_bytes(b"\xef\xbb\xbf" + content.encode("utf-8"))

            res = code_audit.audit(ctx, strict=False)
            self.assertEqual(res["errorCount"], 0)
            warn_rules = {w["rule"] for w in res["warnings"]}
            self.assertIn("business-api-policy", warn_rules)
            self.assertIn("resource-lifecycle-hint", warn_rules)
            self.assertIn("cs-encoding-eol", warn_rules)

            with self.assertRaises(WorkflowError):
                code_audit.audit(ctx, strict=True)

    def test_unity_hidden_directories_are_excluded(self):
        self.assertTrue(code_audit._is_excluded_path("Packages/com.tuyoogame.yooasset/Samples~/Tests/Runtime/YooAsset.Tests.asmdef"))
        self.assertTrue(code_audit._is_excluded_path("Assets/GameScripts/Hidden~/Demo.cs"))
        self.assertFalse(code_audit._is_excluded_path("Assets/GameScripts/Demo.cs"))

    def test_ignore_comments_suppress_targeted_rule(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_project(tmp)
            _write_lf(
                ctx.project / "Assets/GameScripts/HotFix/GameLogic/Ignored/Ok.cs",
                (
                    "namespace GameLogic\n{\n"
                    "    public class Ok\n    {\n"
                    "        void Test()\n        {\n"
                    "            // workflow-audit-ignore: module-direct-access intentional test\n"
                    "            var m = ModuleSystem.GetModule<IResourceModule>();\n"
                    "            Debug.Log(\"x\"); // workflow-audit-ignore: business-api-policy debug tool\n"
                    "        }\n"
                    "    }\n}\n"
                ),
            )
            res = code_audit.audit(ctx, strict=True)
            self.assertEqual(res["errorCount"], 0)
            self.assertEqual(res["warningCount"], 0)
            self.assertEqual(res["suppressedCount"], 2)

    def test_comments_and_strings_do_not_false_positive(self):
        with tempfile.TemporaryDirectory() as tmp:
            ctx = _make_project(tmp)
            _write_lf(
                ctx.project / "Assets/GameScripts/HotFix/GameLogic/DocsOnly.cs",
                (
                    "namespace GameLogic\n{\n"
                    "    /// <summary>Do not use EncryptionType.XXTEA or ModuleSystem.GetModule&lt;T&gt;()</summary>\n"
                    "    public class DocsOnly\n    {\n"
                    "        // PlayerPrefs.DeleteAll();\n"
                    "        private const string Note = \"LoopListView2 HybridCLRBridge\";\n"
                    "        private Action _cb;\n"
                    "        public void Fire() => _cb?.Invoke();\n"
                    "    }\n}\n"
                ),
            )
            res = code_audit.audit(ctx, strict=True)
            self.assertEqual(res["errorCount"], 0)
            self.assertEqual(res["warningCount"], 0)


if __name__ == "__main__":
    unittest.main()
