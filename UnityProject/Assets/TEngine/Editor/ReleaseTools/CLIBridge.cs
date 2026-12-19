using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using YooAsset;
using YooAsset.Editor;

namespace TEngine
{
    /// <summary>
    /// TEngine 构建工具 CLI 桥。
    /// <remarks>
    /// 供 BuildCLI（Python GUI）以 batchmode 方式调用，是唯一对外 CLI 入口。
    /// 用法：Unity.exe -projectPath &lt;项目&gt; -batchmode -quit -executeMethod TEngine.CLIBridge.Run
    ///       -tengineConfig=&lt;JSON 文件绝对路径&gt; [-tengineResult=&lt;结果 JSON 输出路径&gt;]
    /// 退出码：0 成功；1 失败（Python 端据此判定构建结果）。
    /// </remarks>
    /// </summary>
    public static class CLIBridge
    {
        private const string ConfigArgPrefix = "-tengineConfig=";
        private const string ResultArgPrefix = "-tengineResult=";

        /// <summary>
        /// JSON 反序列化 DTO。字段名与 Python 端 BuildCLI 的 build_config JSON 保持一致。
        /// </summary>
        [Serializable]
        private sealed class BuildRequestDTO
        {
            // 动作：build(AB+可选Player) / buildAb(仅AB) / buildPlayer(仅Player) / publish(仅发布整理)
            // hotfixDll(编译并拷贝热更DLL) / generateAll / syncAotManifest / copyAotDll / switchPlatform(仅切平台)
            // buildInstaller(仅编译 InnoSetup 安装包，需已有 Windows Player 产物)
            public string action = "build";

            // 多动作：同一进程内按顺序执行（Python 端分段合并后下发）。
            // 触发域重载的动作（generateAll / switchPlatform）不会出现在此列表，由 Python 端独立分段。
            // 为空或 null 时退回单 action 行为（向后兼容旧请求）。
            public List<string> actions = new List<string>();

            // 基础设置（对应 BuildConfig）
            public string buildTarget = "StandaloneWindows64";
            public string buildPipeline = "ScriptableBuildPipeline";
            public string compressOption = "LZ4";
            public string packageVersion = "";
            public string packageVersionMode = "Unified";
            public List<PackageVersionEntryDTO> packageVersions = new List<PackageVersionEntryDTO>();
            public string outputRoot = "./Releases/Bundles/";
            // 指定资源包名：为空构建全部启用的包
            public string packageName = "";

            // 发布整理
            public bool enablePublishCopy;
            public string publishRoot = "./Releases/Publish/";
            public bool cleanPublishPackageDirectory = true;

            // 最小包
            public bool minimalPackage;
            public string retainTags = "";

            // 高级
            public bool enableSharePackRule = true;
            public bool enableAssetPathValidation = true;
            public bool useAssetDependencyDB = true;
            public bool clearBuildCache;
            public bool verifyBuildingResult = true;
            public string buildinFileCopyOption = "ClearAndCopyAll";
            public string fileNameStyle = "BundleName_HashName";
            public bool generateCatalogInOutput;

            // 热更 DLL
            public bool buildHotFixDll = true;

            // Player
            public bool buildPlayer;
            // 已废弃：Player 平台统一取 buildTarget；保留字段仅为兼容旧调用方（发送后会被忽略）。
            public string playerPlatform = "StandaloneWindows64";
            public string playerOutputPath = "";
            public string subtarget = "";
            // 构建 Player 前清空输出目录（与 BuildConfig.CleanPlayerOutputDirectory 对应）
            public bool cleanPlayerOutputDirectory = true;

            // InnoSetup 安装包（action=buildInstaller 或 build+buildInstaller 时使用）
            // 安装包版本固定跟随 UpdateSetting.Version，不下发也不可覆盖
            public bool buildInstaller;
            public string isccPath = "";
            public string installerAppName = "";
            public string installerAppEnglishName = "";
            public string installerPublisher = "";
            public string installerPassword = "";
            public string installerWatermark = "";
            // 选中的 InnoSetup 脚本（Releases/Windows/<name>.iss）；空 = setup.iss
            public string issScript = "";
            // 安装包输出根目录（工程根相对或绝对）；空 = 沿用历史 Releases/Windows/setup
            public string installerOutputRoot = "";
            // 是否在输出根目录下按平台分 Windows / Linux 子目录
            public bool installerPlatformSubfolder = true;
            // Linux debkit：选中的 conf 文件名（appConfigs/<name>.conf）；空 = 按包名
            public string debkitConfFile = "";
            // Linux debkit：WSL 发行版；空 = 默认发行版
            public string debkitDistro = "";
        }

        [Serializable]
        private sealed class PackageVersionEntryDTO
        {
            public string packageName = "";
            public string version = "";
        }

        // ============ 结构化结果（与 Python 端 unity_runner 合并读取） ============

        [Serializable]
        private sealed class BuildResultDTO
        {
            public string action = "";
            public bool success;
            public string error = "";
            public long durationSeconds;
            public string playerOutputPath = "";
            public long playerSizeBytes;
            public string installerOutputPath = "";
            public List<PackageRecordDTO> packages = new List<PackageRecordDTO>();
            // 多动作执行时的按步记录（单动作请求也会记录一条，便于统一展示）
            public List<StepRecordDTO> steps = new List<StepRecordDTO>();
            // 失败时已成功的动作前缀（Python 端据此展示"停在第几步"）
            public string executedActions = "";
        }

        [Serializable]
        private sealed class StepRecordDTO
        {
            public string action = "";
            public bool success;
            public string error = "";
            public long durationSeconds;
        }

        [Serializable]
        private sealed class PackageRecordDTO
        {
            public string packageName = "";
            public string packageVersion = "";
            public string outputDirectory = "";
            public long sizeBytes;
        }

        public static void Run()
        {
            int exitCode;
            var result = new BuildResultDTO();
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var request = LoadRequest();
                if (request == null)
                {
                    result.error = "配置文件不存在或未传入 -tengineConfig 参数";
                    exitCode = 1;
                }
                else
                {
                    var actionList = ResolveActionList(request);
                    result.action = string.Join("->", actionList);
                    var executed = new List<string>();
                    bool ok = true;
                    foreach (var action in actionList)
                    {
                        var stepWatch = System.Diagnostics.Stopwatch.StartNew();
                        var step = new StepRecordDTO { action = action };
                        bool stepOk;
                        string stepError = null;
                        try
                        {
                            stepOk = Execute(request, action, result);
                            if (!stepOk && string.IsNullOrEmpty(stepError))
                            {
                                stepError = "详见 Unity 日志";
                            }
                        }
                        catch (Exception e)
                        {
                            Debug.LogException(e);
                            Debug.LogError($"[TEngineCLI] 动作 {action} 异常终止：{e.Message}");
                            stepOk = false;
                            stepError = e.Message;
                        }

                        stepWatch.Stop();
                        step.success = stepOk;
                        step.error = stepError ?? string.Empty;
                        step.durationSeconds = (long)stepWatch.Elapsed.TotalSeconds;
                        result.steps.Add(step);

                        if (stepOk)
                        {
                            executed.Add(action);
                            continue;
                        }

                        // 失败即停：剩余动作不再执行
                        ok = false;
                        result.error = $"动作 {action} 失败" + (string.IsNullOrEmpty(stepError) ? "" : $"：{stepError}");
                        break;
                    }

                    result.success = ok;
                    result.executedActions = string.Join("->", executed);
                    exitCode = ok ? 0 : 1;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                Debug.LogError($"[TEngineCLI] 构建异常终止：{e.Message}");
                result.success = false;
                result.error = e.Message;
                exitCode = 1;
            }

            stopwatch.Stop();
            result.durationSeconds = (long)stopwatch.Elapsed.TotalSeconds;
            WriteResultFile(result);

            if (Application.isBatchMode)
            {
                EditorApplication.Exit(exitCode);
            }
        }

        private static void WriteResultFile(BuildResultDTO result)
        {
            try
            {
                string resultPath = Environment.GetCommandLineArgs()
                    .FirstOrDefault(arg => arg.StartsWith(ResultArgPrefix, StringComparison.OrdinalIgnoreCase))
                    ?.Substring(ResultArgPrefix.Length);
                if (string.IsNullOrWhiteSpace(resultPath))
                {
                    return;
                }

                string directory = Path.GetDirectoryName(resultPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(resultPath, JsonUtility.ToJson(result, true), new UTF8Encoding(false));
                Debug.Log($"[TEngineCLI] 结构化结果已写入：{resultPath}");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[TEngineCLI] 结果文件写入失败（忽略）：{e.Message}");
            }
        }

        private static BuildRequestDTO LoadRequest()
        {
            string configPath = Environment.GetCommandLineArgs()
                .FirstOrDefault(arg => arg.StartsWith(ConfigArgPrefix, StringComparison.OrdinalIgnoreCase))
                ?.Substring(ConfigArgPrefix.Length);

            if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
            {
                Debug.LogError($"[TEngineCLI] 配置文件不存在或未传入 -tengineConfig 参数：{configPath ?? "<null>"}");
                return null;
            }

            string json = File.ReadAllText(configPath);
            var request = JsonUtility.FromJson<BuildRequestDTO>(json);
            if (request == null)
            {
                Debug.LogError($"[TEngineCLI] 配置 JSON 解析失败：{configPath}");
                return null;
            }

            Debug.Log($"[TEngineCLI] 已加载构建配置：{configPath}\n{json}");
            return request;
        }

        /// <summary>
        /// 解析要执行的动作列表：优先 actions[]（多动作合并请求），退回单 action。
        /// 空列表 / 非法动作兜底为单 action，由 Execute 报"未知 action"。
        /// </summary>
        private static List<string> ResolveActionList(BuildRequestDTO request)
        {
            var list = request.actions?
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Select(a => a.Trim())
                .ToList() ?? new List<string>();
            if (list.Count == 0)
            {
                list.Add(string.IsNullOrWhiteSpace(request.action) ? "build" : request.action.Trim());
            }

            return list;
        }

        private static bool Execute(BuildRequestDTO request, string action, BuildResultDTO result)
        {
            Debug.Log($"[TEngineCLI] ========== 开始执行 action={action} ==========");
            switch (action)
            {
                case "build":
                case "buildAb":
                {
                    var config = ToBuildConfig(request);
                    bool withPlayer = action == "build" && request.buildPlayer;
                    if (string.IsNullOrWhiteSpace(request.packageVersion) &&
                        request.packageVersionMode == "Unified")
                    {
                        config.PackageVersion = BuildConfig.GetDefaultPackageVersion();
                        Debug.Log($"[TEngineCLI] 统一版本号为空，自动生成：{config.PackageVersion}");
                    }

                    bool ok = ReleaseTools.BuildWithConfig(config, withPlayer, NullIfEmpty(request.packageName));
                    FillPackageRecords(config, result);
                    if (ok && withPlayer)
                    {
                        FillPlayerRecord(config, result);
                    }

                    // AB 成功后串联安装包（与 GUI 窗口“串联构建”语义一致）
                    if (ok && action == "build" && request.buildInstaller)
                    {
                        ok = ExecuteInstaller(request, result);
                    }

                    Debug.Log(ok
                        ? "[TEngineCLI] ========== 构建完成 =========="
                        : "[TEngineCLI] ========== 构建失败 ==========");
                    return ok;
                }
                case "buildPlayer":
                {
                    var config = ToBuildConfig(request);
                    var playerTarget = ParseBuildTarget(request.buildTarget);
                    if (!ReleaseTools.BuildImp(
                            BuildConfig.GetBuildTargetGroup(playerTarget),
                            playerTarget,
                            request.playerOutputPath,
                            config.subtarget,
                            request.cleanPlayerOutputDirectory))
                    {
                        Debug.LogError("[TEngineCLI] Player 构建失败。");
                        return false;
                    }

                    FillPlayerRecord(config, result);
                    Debug.Log("[TEngineCLI] ========== Player 构建完成 ==========");
                    return true;
                }
                case "buildInstaller":
                    return ExecuteInstaller(request, result);
                case "buildLinuxInstaller":
                    return ExecuteLinuxInstaller(request, result);
                case "publish":
                {
                    var config = ToBuildConfig(request);
                    if (!ReleaseTools.PublishFromExistingBuild(config, request.packageVersion))
                    {
                        Debug.LogError("[TEngineCLI] 发布整理失败。");
                        return false;
                    }

                    Debug.Log("[TEngineCLI] ========== 发布整理完成 ==========");
                    return true;
                }
                case "hotfixDll":
                {
                    BuildDLLCommand.BuildAndCopyDlls(ParseBuildTarget(request.buildTarget));
                    Debug.Log("[TEngineCLI] ========== 热更 DLL 编译拷贝完成 ==========");
                    return true;
                }
                case "generateAll":
                {
                    BuildDLLCommand.GenerateAllForTarget(ParseBuildTarget(request.buildTarget));
                    Debug.Log("[TEngineCLI] ========== GenerateAll 完成 ==========");
                    return true;
                }
                case "syncAotManifest":
                {
                    BuildDLLCommand.SyncAOTMetadataManifest();
                    Debug.Log("[TEngineCLI] ========== AOT 元数据清单同步完成 ==========");
                    return true;
                }
                case "copyAotDll":
                {
                    BuildDLLCommand.CopyAOTAssembliesToAssetPath(ParseBuildTarget(request.buildTarget));
                    Debug.Log("[TEngineCLI] ========== AOT 元数据 DLL 拷贝完成 ==========");
                    return true;
                }
                case "switchPlatform":
                {
                    var target = ParseBuildTarget(request.buildTarget);
                    BuildDLLCommand.ActivateBuildTarget(target);
                    AssetDatabase.SaveAssets();
                    Debug.Log($"[TEngineCLI] ========== 平台已切换到 {target} ==========");
                    return true;
                }
                default:
                    Debug.LogError($"[TEngineCLI] 未知 action：{action}");
                    result.error = $"未知 action：{action}";
                    return false;
            }
        }

        private static bool ExecuteInstaller(BuildRequestDTO request, BuildResultDTO result)
        {
            try
            {
                var exeName = Path.GetFileName(BuildConfig.GetDefaultPlayerOutputPath(BuildTarget.StandaloneWindows64));
                var watermark = string.IsNullOrWhiteSpace(request.installerWatermark)
                    ? request.installerPublisher
                    : request.installerWatermark;
                var issConfig = new IssInstallerConfig
                {
                    AppName = request.installerAppName,
                    AppEnglishName = request.installerAppEnglishName,
                    Publisher = request.installerPublisher,
                    ExeName = exeName,
                    Password = request.installerPassword,
                    Watermark = watermark,
                };

                Debug.Log("[TEngineCLI] ========== 开始编译 InnoSetup 安装包 ==========");
                // 安装包输出目录由请求下发；为空时 ResolveInstallerOutputDir 回退历史 Releases/Windows/setup
                var buildConfig = new BuildConfig
                {
                    InstallerPlatform = BuildTarget.StandaloneWindows64,
                    InstallerOutputRoot = request.installerOutputRoot ?? string.Empty,
                    InstallerPlatformSubfolder = request.installerPlatformSubfolder,
                };
                InnoSetupBuilder.BuildInstaller(issConfig, NullIfEmpty(request.isccPath), NullIfEmpty(request.issScript), buildConfig);
                result.installerOutputPath = InnoSetupBuilder.ResolveInstallerOutputDir(buildConfig);
                Debug.Log($"[TEngineCLI] ========== 安装包构建完成：{result.installerOutputPath} ==========");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"[TEngineCLI] 安装包构建失败：{e.Message}");
                result.error = $"安装包构建失败：{e.Message}";
                return false;
            }
        }

        /// <summary>
        /// Linux debkit 安装包：用所选 conf 在 WSL 里执行 debkit.sh，与打包窗口的 debkit 按钮同一条命令。
        /// 需已有 Linux Player 产物；产物落在 Releases/Linux/output。
        /// </summary>
        private static bool ExecuteLinuxInstaller(BuildRequestDTO request, BuildResultDTO result)
        {
            try
            {
                if (!DebkitConfig.ScriptExists)
                {
                    throw new FileNotFoundException($"未找到 debkit 打包脚本：{DebkitConfig.ScriptPath}");
                }

                var confFile = NullIfEmpty(request.debkitConfFile);
                var arguments = DebkitConfig.BuildWslProcessArguments(string.Empty, request.debkitDistro, confFile);
                Debug.Log($"[TEngineCLI] ========== 开始构建 Linux 安装包：wsl.exe {arguments} ==========");

                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "wsl.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8,
                };

                using (var process = System.Diagnostics.Process.Start(startInfo))
                {
                    var stdout = process.StandardOutput.ReadToEnd();
                    var stderr = process.StandardError.ReadToEnd();
                    process.WaitForExit();

                    if (!string.IsNullOrEmpty(stdout)) Debug.Log("[debkit][stdout]\n" + stdout);
                    if (!string.IsNullOrEmpty(stderr)) Debug.LogWarning("[debkit][stderr]\n" + stderr);
                    if (process.ExitCode != 0)
                    {
                        throw new Exception($"debkit 退出码 {process.ExitCode}\nstderr:\n{stderr}");
                    }
                }

                result.installerOutputPath = DebkitConfig.OutputDir;
                Debug.Log($"[TEngineCLI] ========== Linux 安装包构建完成：{result.installerOutputPath} ==========");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"[TEngineCLI] Linux 安装包构建失败：{e.Message}");
                result.error = $"Linux 安装包构建失败：{e.Message}";
                return false;
            }
        }

        private static void FillPackageRecords(BuildConfig config, BuildResultDTO result)
        {
            foreach (var record in config.PackageRecords)
            {
                result.packages.Add(new PackageRecordDTO
                {
                    packageName = record.PackageName,
                    packageVersion = record.PackageVersion,
                    outputDirectory = record.OutputDirectory,
                    sizeBytes = record.OutputSizeBytes,
                });
            }
        }

        private static void FillPlayerRecord(BuildConfig config, BuildResultDTO result)
        {
            var outputPath = string.IsNullOrWhiteSpace(config.PlayerOutputPath)
                ? BuildConfig.GetDefaultPlayerOutputPath(config.BuildTarget, config.subtarget)
                : config.PlayerOutputPath;
            if (!Path.IsPathRooted(outputPath))
            {
                outputPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", outputPath));
            }

            result.playerOutputPath = outputPath;
            try
            {
                if (Directory.Exists(outputPath))
                {
                    result.playerSizeBytes = Directory.GetFiles(outputPath, "*", SearchOption.AllDirectories)
                        .Sum(file => new FileInfo(file).Length);
                }
                else if (File.Exists(outputPath))
                {
                    result.playerSizeBytes = new FileInfo(outputPath).Length;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[TEngineCLI] 统计 Player 体积失败（忽略）：{e.Message}");
            }
        }

        private static BuildConfig ToBuildConfig(BuildRequestDTO request)
        {
            var config = new BuildConfig
            {
                BuildTarget = ParseBuildTarget(request.buildTarget),
                BuildPipeline = ParseEnum(request.buildPipeline, EBuildPipeline.ScriptableBuildPipeline),
                CompressOption = ParseEnum(request.compressOption, ECompressOption.LZ4),
                PackageVersion = request.packageVersion ?? string.Empty,
                PackageVersionMode = request.packageVersionMode == "PerPackage"
                    ? PackageVersionMode.PerPackage
                    : PackageVersionMode.Unified,
                OutputRoot = string.IsNullOrWhiteSpace(request.outputRoot) ? "./Releases/Bundles/" : request.outputRoot,
                EnablePublishCopy = request.enablePublishCopy,
                PublishRoot = string.IsNullOrWhiteSpace(request.publishRoot) ? "./Releases/Publish/" : request.publishRoot,
                CleanPublishPackageDirectory = request.cleanPublishPackageDirectory,
                MinimalPackage = request.minimalPackage,
                RetainTags = request.retainTags ?? string.Empty,
                EnableSharePackRule = request.enableSharePackRule,
                EnableAssetPathValidation = request.enableAssetPathValidation,
                UseAssetDependencyDB = request.useAssetDependencyDB,
                ClearBuildCache = request.clearBuildCache,
                VerifyBuildingResult = request.verifyBuildingResult,
                BuildinFileCopyOption = ParseEnum(request.buildinFileCopyOption, EBundledCopyOption.ClearAndCopyAll),
                FileNameStyle = ParseEnum(request.fileNameStyle, EFileNameStyle.BundleName_HashName),
                GenerateCatalogInOutput = request.generateCatalogInOutput,
                BuildHotFixDll = request.buildHotFixDll,
                BuildPlayer = request.buildPlayer,
                PlayerOutputPath = request.playerOutputPath ?? string.Empty,
                CleanPlayerOutputDirectory = request.cleanPlayerOutputDirectory,
                HeadlessMode = Application.isBatchMode,
                subtarget = request.subtarget ?? string.Empty,
            };

            if (config.PackageVersionMode == PackageVersionMode.PerPackage && request.packageVersions != null)
            {
                foreach (var entry in request.packageVersions)
                {
                    if (string.IsNullOrWhiteSpace(entry.packageName))
                    {
                        continue;
                    }

                    config.PackageVersionMap[entry.packageName] = entry.version ?? string.Empty;
                }
            }

            return config;
        }

        private static string NullIfEmpty(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        private static BuildTarget ParseBuildTarget(string value)
        {
            return Enum.TryParse(value, out BuildTarget target) && target != BuildTarget.NoTarget
                ? target
                : BuildTarget.StandaloneWindows64;
        }

        private static T ParseEnum<T>(string value, T fallback) where T : struct
        {
            return Enum.TryParse(value, out T result) ? result : fallback;
        }
    }
}
