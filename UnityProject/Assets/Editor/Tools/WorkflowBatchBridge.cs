using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using TEngine.Editor.Tools.DataBinding;
using TEngine.SceneTools;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace TEngine.Editor.Tools
{
    /// <summary>
    /// 无头批处理代码生成桥接入口（供 .codex/scripts/workflow.py codegen 调用）。
    /// 仅做命令行参数解析、向现有生成器转发调用与结果 JSON 落盘，不复制生成逻辑。
    /// </summary>
    public static class WorkflowBatchBridge
    {
        private const string TargetArgPrefix = "-workflowTarget=";
        private const string ResultArgPrefix = "-workflowResult=";
        private const string OutputDirArgPrefix = "-workflowOutputDir=";
        private const string BuildTargetArgPrefix = "-workflowBuildTarget=";

        [Serializable]
        private sealed class BatchResultDTO
        {
            public string target = string.Empty;
            public bool success;
            public string message = string.Empty;
            public string outputPath = string.Empty;
            public long durationSeconds;
        }

        public static void Run()
        {
            string target = GetArgValue(TargetArgPrefix);
            string resultPath = GetArgValue(ResultArgPrefix);
            string outputDir = GetArgValue(OutputDirArgPrefix);
            string buildTargetName = GetArgValue(BuildTargetArgPrefix);

            var dto = new BatchResultDTO
            {
                target = target ?? string.Empty
            };
            var sw = Stopwatch.StartNew();
            int exitCode = 1;

            try
            {
                if (string.IsNullOrWhiteSpace(target))
                {
                    dto.message = "Missing required -workflowTarget=<databinding|scene-enum|aot|hotfix-dll> argument.";
                }
                else
                {
                    ExecuteTarget(target.Trim().ToLowerInvariant(), outputDir, buildTargetName, dto);
                    exitCode = dto.success ? 0 : 1;
                }
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                dto.success = false;
                dto.message = $"{ex.GetType().Name}: {ex.Message}";
                exitCode = 1;
            }
            finally
            {
                sw.Stop();
                dto.durationSeconds = (long)sw.Elapsed.TotalSeconds;
                WriteResult(resultPath, dto);
            }

            if (Application.isBatchMode)
            {
                EditorApplication.Exit(exitCode);
            }
        }

        private static void ExecuteTarget(string target, string outputDir, string buildTargetName, BatchResultDTO dto)
        {
            switch (target)
            {
                case "databinding":
                {
                    string resolvedDir = string.IsNullOrWhiteSpace(outputDir)
                        ? DataBindingGenerator.DefaultOutputDirectory
                        : outputDir.Trim();
                    var res = DataBindingGenerator.GenerateAll(resolvedDir, refreshAssetDatabase: true);
                    dto.success = true;
                    dto.outputPath = res.OutputDirectory;
                    dto.message = $"Models={res.ModelCount}, Generated={res.GeneratedCount}, Changed={res.ChangedCount}, Skipped={res.SkippedCount}";
                    break;
                }
                case "scene-enum":
                {
                    var config = SceneEnumConfig.LoadOrCreate();
                    SceneEnumSyncUtil.SyncScenes(config);
                    SceneEnumCodeGenerator.Generate(config);
                    AssetDatabase.SaveAssets();
                    AssetDatabase.Refresh();
                    dto.success = true;
                    dto.outputPath = config != null ? config.OutputFolder : string.Empty;
                    dto.message = "SceneEnum synced and generated.";
                    break;
                }
                case "aot":
                {
                    global::BuildDLLCommand.SyncAOTMetadataManifest();
                    AssetDatabase.SaveAssets();
                    AssetDatabase.Refresh();
                    dto.success = true;
                    dto.outputPath = "Assets/TEngine/Settings/UpdateSetting.asset";
                    dto.message = "AOT metadata manifest synchronized.";
                    break;
                }
                case "hotfix-dll":
                {
                    BuildTarget buildTarget = EditorUserBuildSettings.activeBuildTarget;
                    if (!string.IsNullOrWhiteSpace(buildTargetName))
                    {
                        if (!Enum.TryParse(buildTargetName.Trim(), ignoreCase: true, out buildTarget))
                        {
                            dto.success = false;
                            dto.message = $"Invalid BuildTarget '{buildTargetName}'.";
                            return;
                        }
                    }

                    global::BuildDLLCommand.BuildAndCopyDlls(buildTarget);
                    AssetDatabase.SaveAssets();
                    AssetDatabase.Refresh();
                    dto.success = true;
                    dto.outputPath = $"BuildTarget={buildTarget}";
                    dto.message = $"HotFix DLLs compiled and copied for {buildTarget}.";
                    break;
                }
                default:
                    dto.success = false;
                    dto.message = $"Unsupported workflowTarget '{target}'. Expected: databinding, scene-enum, aot, hotfix-dll.";
                    break;
            }
        }

        private static string GetArgValue(string prefix)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] != null && args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i].Substring(prefix.Length);
                }
            }
            return string.Empty;
        }

        private static void WriteResult(string resultPath, BatchResultDTO dto)
        {
            if (string.IsNullOrWhiteSpace(resultPath))
            {
                return;
            }
            try
            {
                string dir = Path.GetDirectoryName(resultPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string json = JsonUtility.ToJson(dto, prettyPrint: true);
                File.WriteAllText(resultPath, json + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (Exception ex)
            {
                Debug.LogError($"[WorkflowBatchBridge] Failed to write result JSON '{resultPath}': {ex.Message}");
            }
        }
    }
}
