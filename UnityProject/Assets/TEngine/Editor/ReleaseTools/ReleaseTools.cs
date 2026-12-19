using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using YooAsset;
using YooAsset.Editor;
using BuildResult = UnityEditor.Build.Reporting.BuildResult;
using Debug = UnityEngine.Debug;

namespace TEngine
{
    /// <summary>
    /// 打包工具类。
    /// <remarks>通过CommandLineReader可以不前台开启Unity实现静默打包以及CLI工作流，详见CommandLineReader.cs example1</remarks>
    /// </summary>
    public static class ReleaseTools
    {
        #region CLI 入口

        public static void BuildDll()
        {
            string platform = CommandLineReader.GetCustomArgument("platform");
            if (string.IsNullOrEmpty(platform))
            {
                Debug.LogError($"Build Asset Bundle Error！platform is null");
                return;
            }

            BuildTarget target = GetBuildTarget(platform);

            // BuildDLLCommand.BuildAndCopyDlls(target);
        }

        public static void BuildAssetBundle()
        {
            string outputRoot = CommandLineReader.GetCustomArgument("outputRoot");
            if (string.IsNullOrEmpty(outputRoot))
            {
                Debug.LogError($"Build Asset Bundle Error！outputRoot is null");
                return;
            }

            string packageVersion = CommandLineReader.GetCustomArgument("packageVersion");
            if (string.IsNullOrEmpty(packageVersion))
            {
                Debug.LogError($"Build Asset Bundle Error！packageVersion is null");
                return;
            }

            string platform = CommandLineReader.GetCustomArgument("platform");
            if (string.IsNullOrEmpty(platform))
            {
                Debug.LogError($"Build Asset Bundle Error！platform is null");
                return;
            }

            BuildTarget target = GetBuildTarget(platform);
            BuildInternal(target, outputRoot, packageVersion);
            Debug.LogWarning($"Start BuildPackage BuildTarget:{target} outputPath:{outputRoot}");
        }

        #endregion

        #region MenuItem 入口（兼容原有菜单）

        [MenuItem("TEngine/Build/一键打包AssetBundle _F8")]
        public static void BuildCurrentPlatformAB()
        {
            var config = BuildConfig.CreateDefault();
            config.BuildHotFixDll = true;
            BuildWithConfig(config, buildPlayer: false);
        }

        [MenuItem("TEngine/Build/一键打包Window", false, 30)]
        public static void AutomationBuild()
        {
            var config = BuildConfig.CreateDefault();
            config.BuildTarget = BuildTarget.StandaloneWindows64;
            config.OutputRoot = Application.dataPath + "/../Releases/Bundles";
            config.BuildPlayer = true;
            config.PlayerOutputPath = BuildConfig.GetDefaultPlayerOutputPath(BuildTarget.StandaloneWindows64);
            BuildWithConfig(config, buildPlayer: true);
        }

        [MenuItem("TEngine/Build/一键打包Android", false, 30)]
        public static void AutomationBuildAndroid()
        {
            var config = BuildConfig.CreateDefault();
            config.BuildTarget = BuildTarget.Android;
            config.OutputRoot = Application.dataPath + "/../Releases/Bundles";
            config.BuildPlayer = true;
            config.PlayerOutputPath = BuildConfig.GetDefaultPlayerOutputPath(BuildTarget.Android);
            BuildWithConfig(config, buildPlayer: true);
        }

        [MenuItem("TEngine/Build/一键打包IOS", false, 30)]
        public static void AutomationBuildIOS()
        {
            var config = BuildConfig.CreateDefault();
            config.BuildTarget = BuildTarget.iOS;
            config.OutputRoot = Application.dataPath + "/../Releases/Bundles";
            config.BuildPlayer = true;
            config.PlayerOutputPath = BuildConfig.GetDefaultPlayerOutputPath(BuildTarget.iOS);
            BuildWithConfig(config, buildPlayer: true);
        }

        #endregion

        #region 参数化构建入口

        /// <summary>
        /// 通过 BuildConfig 执行完整构建流程
        /// </summary>
        public static bool BuildWithConfig(BuildConfig config, bool buildPlayer, string packageName = null)
        {
            var runtimePackages = GetBuildPackages(packageName);
            if (runtimePackages.Count <= 0)
            {
                Debug.LogError($"[BuildWithConfig] 未找到可构建的资源包: {packageName}");
                return false;
            }

            if (config.BuildHotFixDll && runtimePackages.Any(runtimePackage => IsAssemblyPackage(runtimePackage.PackageName)))
            {
                BuildDLLCommand.ActivateBuildTarget(config.BuildTarget);
            }

            AssetDatabase.Refresh();

            YooAsset.Editor.BuildResult firstBuildResult = null;
            var hotFixDllBuilt = false;
            foreach (var runtimePackage in runtimePackages)
            {
                if (config.BuildHotFixDll && !hotFixDllBuilt && IsAssemblyPackage(runtimePackage.PackageName))
                {
                    Debug.Log($"[BuildWithConfig] 构建 {runtimePackage.PackageName} 前同步AOT元数据清单并编译热更DLL...");
                    BuildDLLCommand.BuildAndCopyDlls(config.BuildTarget);
                    AssetDatabase.Refresh();
                    hotFixDllBuilt = true;
                }

                var buildResult = BuildInternalWithConfig(config, runtimePackage, firstBuildResult != null);
                if (!buildResult.Success)
                {
                    Debug.LogError($"[BuildWithConfig] AssetBundle构建失败: {runtimePackage.PackageName} - {buildResult.ErrorInfo}");
                    return false;
                }

                firstBuildResult ??= buildResult;
                Debug.Log($"[BuildWithConfig] AssetBundle构建成功: {runtimePackage.PackageName} => {buildResult.OutputPackageDirectory}");
                RecordPackageBuild(config, runtimePackage.PackageName, ResolvePackageVersion(config, runtimePackage.PackageName), buildResult.OutputPackageDirectory);

                if (config.EnablePublishCopy)
                {
                    var publishVersion = ResolvePackageVersion(config, runtimePackage.PackageName);
                    var publishDirectory = PublishBuiltPackage(config, runtimePackage.PackageName, buildResult.OutputPackageDirectory, publishVersion);
                    RecordPublishDirectory(config, runtimePackage.PackageName, publishVersion, publishDirectory);
                }
            }

            if (config.MinimalPackage && firstBuildResult != null)
            {
                var minimalVersion = config.PackageVersionMode == PackageVersionMode.PerPackage
                    ? ResolvePackageVersion(config, runtimePackages[0].PackageName)
                    : config.PackageVersion;
                ProcessMinimalPackage(runtimePackages.Select(x => x.PackageName).ToList(), minimalVersion,
                    config.RetainTags, firstBuildResult.OutputPackageDirectory);
            }

            AssetDatabase.Refresh();

            // 资源包阶段完成后先输出摘要：即使后续 Player 构建失败，也能看到本次更新包的版本、体积与上传目标。
            LogBuildSummary(config);

            if (buildPlayer || config.BuildPlayer)
            {
                return BuildImp(
                    BuildConfig.GetBuildTargetGroup(config.BuildTarget),
                    config.BuildTarget,
                    config.PlayerOutputPath,
                    config.subtarget,
                    config.CleanPlayerOutputDirectory
                );
            }

            return true;
        }

        #endregion

        #region AssetBundle 构建

        private static YooAsset.Editor.BuildResult BuildInternalWithConfig(BuildConfig config, RuntimePackageEntry runtimePackage, bool appendBuildinFiles)
        {
            // pdb 残留检测（当前配置不生成 pdb 且构建 CodePackage 时检查：release 模式，或 dev 但 pdb 开关关闭）
            bool pdbDisabled = !Settings.UpdateSetting.WillGeneratePdb;
            bool isCodePackage = IsAssemblyPackage(runtimePackage.PackageName);
                if (pdbDisabled && isCodePackage)
                {
                    string pdbDir = Settings.UpdateSetting.GetPdbAssemblyAssetPath();
                    if (Directory.Exists(pdbDir))
                    {
                        var pdbFiles = Directory.GetFiles(pdbDir, "*.pdb.bytes", SearchOption.TopDirectoryOnly);
                        if (pdbFiles.Length > 0)
                        {
                            string pdbList = string.Join("\n", pdbFiles.Select(Path.GetFileName));
                            bool shouldContinue;
                            if (config.HeadlessMode)
                            {
                                // batchmode 下 DisplayDialog 不可见且默认取消，直接自动清理继续
                                Debug.LogWarning($"[Headless] 检测到 pdb 残留文件（{pdbFiles.Length} 个），已自动清理：\n{pdbList}");
                                shouldContinue = true;
                            }
                            else
                            {
                                shouldContinue = EditorUtility.DisplayDialog(
                                    "检测到 pdb 调试符号文件",
                                    $"当前构建配置不会生成 pdb（release 模式或 pdb 开关已关闭），但在 PDB 目录检测到以下 pdb 残留文件：\n\n{pdbList}\n\npdb 文件会增大包体并泄露符号信息，不应打入此包。\n\n是否清理这些文件并继续打包？",
                                    "清理并继续",
                                    "取消打包");
                            }

                            if (!shouldContinue)
                            {
                                Debug.LogWarning("[打包中止] 用户取消打包以手动处理 pdb 文件。");
                                return new YooAsset.Editor.BuildResult { Success = false };
                            }

                        // 清理 pdb
                        foreach (var pdbFile in pdbFiles)
                        {
                            File.Delete(pdbFile);
                            string metaFile = pdbFile + ".meta";
                            if (File.Exists(metaFile))
                            {
                                File.Delete(metaFile);
                            }
                            Debug.Log($"[pdb清理] 已删除：{pdbFile}");
                        }
                        AssetDatabase.Refresh();
                    }
                }
            }

            var buildPipeline = ResolveBuildPipeline(config, runtimePackage);
            string packageVersion = ResolvePackageVersion(config, runtimePackage.PackageName);
            Debug.Log($"开始构建 : {config.BuildTarget} - {runtimePackage.PackageName} - {buildPipeline} - 版本:{packageVersion}");

            IBuildPipeline pipeline;
            BuildParameters buildParameters;

            switch (buildPipeline)
            {
                case EBuildPipeline.RawFileBuildPipeline:
                {
                    pipeline = new RawFileBuildPipeline();
                    buildParameters = new RawFileBuildParameters();
                    break;
                }
                case EBuildPipeline.ArchiveFileBuildPipeline:
                {
                    pipeline = new ArchiveFileBuildPipeline();
                    buildParameters = new ArchiveFileBuildParameters
                    {
                        FileAlignment = 4,
                    };
                    break;
                }
                default:
                {
                    var scriptableBuildParameters = new ScriptableBuildParameters();
                    pipeline = new ScriptableBuildPipeline();
                    buildParameters = scriptableBuildParameters;
                    scriptableBuildParameters.CompressOption = config.CompressOption;
                    scriptableBuildParameters.BuiltinShadersBundleName = GetBuiltinShaderBundleName(runtimePackage.PackageName);
                    scriptableBuildParameters.ReplaceAssetPathWithAddress = Settings.UpdateSetting.GetReplaceAssetPathWithAddress();
                    break;
                }
            }

            string outputRoot = config.OutputRoot;
            if (!Path.IsPathRooted(outputRoot))
            {
                outputRoot = Path.Combine(Application.dataPath + "/../", outputRoot);
                outputRoot = Path.GetFullPath(outputRoot).Replace('\\', '/');
            }

            buildParameters.BuildOutputRoot = outputRoot;
            buildParameters.BundledFileRoot = BundleBuilderHelper.GetStreamingAssetsRoot();
            buildParameters.BuildPipeline = buildPipeline.ToString();
            buildParameters.BuildTarget = config.BuildTarget;
            buildParameters.BuildBundleType = GetBuildBundleType(buildPipeline);
            buildParameters.PackageName = runtimePackage.PackageName;
            buildParameters.PackageVersion = packageVersion;
            // 清单绑定 App 版本线：把产出这份清单的安装包版本写进 PackageNote，
            // 运行时据此拒绝跨 exe 基础包使用清单（配合远端路径与沙盒目录的版本线隔离）。
            buildParameters.PackageNote = JsonUtility.ToJson(new PackageMetadata
            {
                mode = Settings.UpdateSetting.BuildMode,
                appVersionLine = Settings.UpdateSetting.GetAppVersionLine(),
                buildTime = DateTime.UtcNow.ToString("o"),
            });
            buildParameters.VerifyBuildingResult = config.VerifyBuildingResult;
            buildParameters.EnableSharePackRule = config.EnableSharePackRule;
            buildParameters.EnableAssetPathValidation = config.EnableAssetPathValidation;
            buildParameters.FileNameStyle = config.FileNameStyle;
            buildParameters.BundledCopyOption = GetBundledFileCopyOption(config.BuildinFileCopyOption, appendBuildinFiles);
            buildParameters.BundledCopyParams = string.Empty;
            buildParameters.BundleEncryptor = GetEncryptionFromType(runtimePackage.EncryptionType);
            if (runtimePackage.ManifestEncrypted)
            {
                buildParameters.ManifestEncryptor = new ManifestChaCha20Encryptor();
                // 构建期 TaskCreateCatalog 会反序列化刚加密的清单生成 Catalog，
                // 必须同时提供解密器，否则 Catalog 生成时 FileMagic 校验失败。
                buildParameters.ManifestDecryptor = new ManifestChaCha20Decryptor();
            }
            buildParameters.ClearBuildCacheFiles = config.ClearBuildCache;
            buildParameters.UseAssetDependencyDB = config.UseAssetDependencyDB;

            var buildResult = pipeline.Run(buildParameters, true);

            if (buildResult.Success && config.GenerateCatalogInOutput)
            {
                var decryptor = runtimePackage.ManifestEncrypted ? new ManifestChaCha20Decryptor() : null;
                CatalogOutputHelper.GenerateCatalog(decryptor, runtimePackage.PackageName, buildResult.OutputPackageDirectory);
            }

            return buildResult;
        }

        /// <summary>
        /// 旧版 BuildInternal，供 CLI 入口兼容
        /// </summary>
        private static void BuildInternal(BuildTarget buildTarget, string outputRoot, string packageVersion = "1.0",
            EBuildPipeline buildPipeline = EBuildPipeline.ScriptableBuildPipeline)
        {
            var config = BuildConfig.CreateDefault();
            config.BuildTarget = buildTarget;
            config.OutputRoot = outputRoot;
            config.PackageVersion = packageVersion;
            config.BuildPipeline = buildPipeline;
            config.BuildPlayer = false;
            config.BuildHotFixDll = false;

            var runtimePackages = GetBuildPackages();
            for (var i = 0; i < runtimePackages.Count; i++)
            {
                var runtimePackage = runtimePackages[i];
                var buildResult = BuildInternalWithConfig(config, runtimePackage, i > 0);
                if (buildResult.Success)
                {
                    Debug.Log($"构建成功 : {runtimePackage.PackageName} => {buildResult.OutputPackageDirectory}");
                }
                else
                {
                    Debug.LogError($"构建失败 : {runtimePackage.PackageName} => {buildResult.ErrorInfo}");
                    break;
                }
            }
        }

        #endregion

        #region 发布整理

        public static string GetResolvedOutputRoot(BuildConfig config)
        {
            var outputRoot = string.IsNullOrWhiteSpace(config.OutputRoot) ? "./Releases/Bundles/" : config.OutputRoot;
            if (!Path.IsPathRooted(outputRoot))
            {
                outputRoot = Path.Combine(Application.dataPath + "/../", outputRoot);
            }

            return Path.GetFullPath(outputRoot).Replace('\\', '/');
        }

        public static string GetBuildPlatformOutputRoot(BuildConfig config)
        {
            var outputRoot = GetResolvedOutputRoot(config);
            return Path.Combine(outputRoot, GetRemotePlatformName(config.BuildTarget)).Replace('\\', '/');
        }

        /// <summary>
        /// 解析安装包输出根目录（绝对路径）：配置为空时回退历史默认 Releases/Windows/setup 的父级语义，
        /// 由调用方决定是否再拼平台子目录。
        /// </summary>
        public static string GetResolvedInstallerOutputRoot(BuildConfig config)
        {
            var root = config == null ? string.Empty : config.InstallerOutputRoot;
            if (string.IsNullOrWhiteSpace(root))
            {
                // 兼容历史配置：未填写时沿用 Releases/Windows/setup，不做平台化拆分
                return Path.GetFullPath(Path.Combine(Application.dataPath + "/../", "./Releases/Windows/setup")).Replace('\\', '/');
            }

            if (!Path.IsPathRooted(root))
            {
                root = Path.Combine(Application.dataPath + "/../", root);
            }

            return Path.GetFullPath(root).Replace('\\', '/');
        }

        /// <summary>
        /// 解析某个安装包平台最终的产物目录（绝对路径）。
        /// <para>InstallerPlatformSubfolder 开启时在输出根下拼 Installer/Windows、Installer/Linux 之类的平台文件夹。</para>
        /// </summary>
        /// <param name="config">构建配置。</param>
        /// <param name="installerPlatform">安装包目标平台（Windows / Linux）。</param>
        public static string GetInstallerPlatformOutputRoot(BuildConfig config, BuildTarget installerPlatform)
        {
            var root = GetResolvedInstallerOutputRoot(config);
            if (config != null && !string.IsNullOrWhiteSpace(config.InstallerOutputRoot) && config.InstallerPlatformSubfolder)
            {
                root = Path.Combine(root, GetInstallerPlatformFolderName(installerPlatform));
            }

            return root.Replace('\\', '/');
        }

        /// <summary>安装包平台子目录名。</summary>
        public static string GetInstallerPlatformFolderName(BuildTarget installerPlatform)
        {
            return installerPlatform switch
            {
                BuildTarget.StandaloneWindows64 or BuildTarget.StandaloneWindows => "Windows",
                BuildTarget.StandaloneLinux64 => "Linux",
                _ => installerPlatform.ToString(),
            };
        }

        public static string GetPublishOutputRoot(BuildConfig config)
        {
            var publishRoot = string.IsNullOrWhiteSpace(config.PublishRoot) ? "./Releases/Publish/" : config.PublishRoot;
            if (!Path.IsPathRooted(publishRoot))
            {
                publishRoot = Path.Combine(Application.dataPath + "/../", publishRoot);
            }

            return Path.GetFullPath(publishRoot).Replace('\\', '/');
        }

        /// <summary>
        /// 发布整理的目标目录，严格对齐运行时远端目录结构：
        /// {PublishRoot}/{项目名}/{平台}/{App版本线}/{App版本号}/{资源包名}/
        /// 与 UpdateSetting.GetPackageHostServerURL 拼出的
        /// {ResDownloadPath}/{项目名}/{平台}/{AppVersionLine}/{版本号}/{资源包名}/ 一一对应，可整目录上传。
        /// </summary>
        public static string GetPublishPackageDirectory(BuildConfig config, string packageName, string packageVersion)
        {
            var targetDirectory = Path.Combine(
                GetPublishOutputRoot(config),
                GetPublishProjectName(),
                GetRemotePlatformName(config.BuildTarget),
                GetPublishAppVersionLine(),
                packageVersion ?? string.Empty,
                packageName);
            return Path.GetFullPath(targetDirectory).Replace('\\', '/');
        }

        /// <summary>远端路径里的项目名段，与 UpdateSetting.GetProjectName() 保持一致。</summary>
        public static string GetPublishProjectName()
        {
            var updateSetting = Settings.UpdateSetting;
            if (updateSetting != null)
            {
                return updateSetting.GetProjectName();
            }

            var productName = PlayerSettings.productName;
            return string.IsNullOrWhiteSpace(productName) ? "Demo" : productName.Trim();
        }

        /// <summary>远端路径里的 App 版本线段，与 UpdateSetting.GetAppVersionLine() 保持一致；为空时不产生该层目录。</summary>
        public static string GetPublishAppVersionLine()
        {
            var updateSetting = Settings.UpdateSetting;
            var versionLine = updateSetting != null ? updateSetting.GetAppVersionLine() : string.Empty;
            return string.IsNullOrWhiteSpace(versionLine) ? string.Empty : versionLine.Trim();
        }

        public static string GetRemotePlatformName(BuildTarget target)
        {
            return target switch
            {
                BuildTarget.StandaloneWindows64 => "Windows64",
                BuildTarget.StandaloneOSX => "MacOS",
                BuildTarget.StandaloneLinux64 => "Linux",
                BuildTarget.Android => "Android",
                BuildTarget.iOS => "IOS",
                BuildTarget.WebGL => "WebGL",
                BuildTarget.PS5 => "PS5",
                _ => target.ToString()
            };
        }

        public static List<string> GetPublishableVersions(BuildConfig config)
        {
            var runtimePackages = GetBuildPackages();
            if (runtimePackages.Count <= 0)
            {
                return new List<string>();
            }

            // PerPackage 模式：返回每包各自版本的并集，不要求公共版本。
            if (config.PackageVersionMode == PackageVersionMode.PerPackage)
            {
                var versionTimes = new Dictionary<string, DateTime>(StringComparer.Ordinal);
                foreach (var runtimePackage in runtimePackages)
                {
                    var packageVersions = GetPackageVersionDirectories(config, runtimePackage.PackageName);
                    foreach (var pair in packageVersions)
                    {
                        if (versionTimes.TryGetValue(pair.Key, out var existing))
                        {
                            versionTimes[pair.Key] = existing > pair.Value ? existing : pair.Value;
                        }
                        else
                        {
                            versionTimes[pair.Key] = pair.Value;
                        }
                    }
                }

                return versionTimes
                    .OrderByDescending(kv => kv.Value)
                    .ThenByDescending(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => kv.Key)
                    .ToList();
            }

            // Unified 模式：返回所有包公共版本（交集）。
            var candidateVersions = new HashSet<string>(StringComparer.Ordinal);
            var sharedVersionTimes = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            var isFirstPackage = true;

            foreach (var runtimePackage in runtimePackages)
            {
                var packageVersions = GetPackageVersionDirectories(config, runtimePackage.PackageName);
                if (isFirstPackage)
                {
                    foreach (var packageVersion in packageVersions)
                    {
                        candidateVersions.Add(packageVersion.Key);
                        sharedVersionTimes[packageVersion.Key] = packageVersion.Value;
                    }

                    isFirstPackage = false;
                    continue;
                }

                candidateVersions.IntersectWith(packageVersions.Keys);
                foreach (var version in candidateVersions.ToArray())
                {
                    if (packageVersions.TryGetValue(version, out var lastWriteTimeUtc) && sharedVersionTimes.TryGetValue(version, out var existingTime))
                    {
                        sharedVersionTimes[version] = existingTime > lastWriteTimeUtc ? existingTime : lastWriteTimeUtc;
                    }
                }
            }

            return candidateVersions
                .OrderByDescending(version => sharedVersionTimes.TryGetValue(version, out var lastWriteTimeUtc)
                    ? lastWriteTimeUtc
                    : DateTime.MinValue)
                .ThenByDescending(version => version, StringComparer.Ordinal)
                .ToList();
        }

        public static bool PublishFromExistingBuild(BuildConfig config, string packageVersion)
        {
            var isPerPackage = config.PackageVersionMode == PackageVersionMode.PerPackage;
            if (!isPerPackage && string.IsNullOrWhiteSpace(packageVersion))
            {
                Debug.LogError("[Publish] 发布整理失败：版本号为空。");
                return false;
            }

            var runtimePackages = GetBuildPackages();
            var packageDirectories = new List<(string PackageName, string SourceDirectory, string Version)>();
            var missingPackages = new List<string>();

            foreach (var runtimePackage in runtimePackages)
            {
                var effectiveVersion = isPerPackage
                    ? ResolvePackageVersion(config, runtimePackage.PackageName)
                    : packageVersion;

                var sourceDirectory = GetPackageVersionDirectory(config, runtimePackage.PackageName, effectiveVersion);
                if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
                {
                    missingPackages.Add($"{runtimePackage.PackageName}/{effectiveVersion}");
                    continue;
                }

                packageDirectories.Add((runtimePackage.PackageName, sourceDirectory, effectiveVersion));
            }

            if (packageDirectories.Count <= 0)
            {
                Debug.LogError($"[Publish] 发布整理失败：未找到任何版本目录。\n缺失：{string.Join("\n  ", missingPackages)}");
                return false;
            }

            foreach (var missing in missingPackages)
            {
                Debug.LogWarning($"[Publish] 跳过缺失版本目录：{missing}");
            }

            foreach (var entry in packageDirectories)
            {
                PublishBuiltPackage(config, entry.PackageName, entry.SourceDirectory, entry.Version);
            }

            if (isPerPackage)
            {
                var versionSummary = string.Join(", ", packageDirectories.Select(x => $"{x.PackageName}={x.Version}"));
                Debug.Log($"[Publish] 已按包版本整理完成：{versionSummary} => {GetPublishOutputRoot(config)}");
            }
            else
            {
                Debug.Log($"[Publish] 已按版本整理完成：{packageVersion} => {GetPublishOutputRoot(config)}");
            }

            return true;
        }

        private static string PublishBuiltPackage(BuildConfig config, string packageName, string outputPackageDirectory)
        {
            return PublishBuiltPackage(config, packageName, outputPackageDirectory, config.PackageVersion);
        }

        /// <summary>
        /// 把构建输出整目录拷到发布目录，返回发布目标目录（未拷贝时返回空串）。
        /// 目标结构见 <see cref="GetPublishPackageDirectory"/>，与运行时远端 URL 同构。
        /// </summary>
        private static string PublishBuiltPackage(BuildConfig config, string packageName, string outputPackageDirectory, string packageVersion)
        {
            if (string.IsNullOrWhiteSpace(outputPackageDirectory) || !Directory.Exists(outputPackageDirectory))
            {
                Debug.LogWarning($"[Publish] 构建输出目录不存在，跳过整理: {packageName} => {outputPackageDirectory}");
                return string.Empty;
            }

            if (string.IsNullOrWhiteSpace(packageVersion))
            {
                Debug.LogWarning($"[Publish] 版本号为空，跳过整理: {packageName} => {outputPackageDirectory}");
                return string.Empty;
            }

            var targetDirectory = GetPublishPackageDirectory(config, packageName, packageVersion);

            if (config.CleanPublishPackageDirectory && Directory.Exists(targetDirectory))
            {
                Directory.Delete(targetDirectory, true);
            }

            Directory.CreateDirectory(targetDirectory);
            CopyDirectory(outputPackageDirectory, targetDirectory);

            var versionRecordPath = Path.Combine(targetDirectory, "_build_version.txt");
            File.WriteAllText(versionRecordPath, packageVersion ?? string.Empty);
            Debug.Log($"[Publish] 发布整理完成: {packageName} => {targetDirectory}");
            return targetDirectory;
        }

        private static Dictionary<string, DateTime> GetPackageVersionDirectories(BuildConfig config, string packageName)
        {
            var packageRoot = Path.Combine(GetBuildPlatformOutputRoot(config), packageName);
            if (!Directory.Exists(packageRoot))
            {
                return new Dictionary<string, DateTime>(StringComparer.Ordinal);
            }

            var packageVersions = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            foreach (var directory in Directory.GetDirectories(packageRoot, "*", SearchOption.TopDirectoryOnly))
            {
                var directoryName = Path.GetFileName(directory);
                if (string.IsNullOrWhiteSpace(directoryName) || string.Equals(directoryName, "OutputCache", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                packageVersions[directoryName] = Directory.GetLastWriteTimeUtc(directory);
            }

            return packageVersions;
        }

        private static string GetPackageVersionDirectory(BuildConfig config, string packageName, string packageVersion)
        {
            var packageRoot = Path.Combine(GetBuildPlatformOutputRoot(config), packageName, packageVersion);
            return Path.GetFullPath(packageRoot).Replace('\\', '/');
        }

        private static void CopyDirectory(string sourceDirectory, string targetDirectory)
        {
            foreach (var directory in Directory.GetDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(sourceDirectory, directory);
                Directory.CreateDirectory(Path.Combine(targetDirectory, relativePath));
            }

            foreach (var file in Directory.GetFiles(sourceDirectory, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(sourceDirectory, file);
                var targetFile = Path.Combine(targetDirectory, relativePath);
                var targetParent = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(targetParent))
                {
                    Directory.CreateDirectory(targetParent);
                }

                File.Copy(file, targetFile, true);
            }
        }

        #endregion

        #region 最小包后处理

        /// <summary>
        /// 读取文件的文本数据
        /// </summary>
        public static string ReadAllText(string filePath)
        {
            if (File.Exists(filePath) == false)
            {
                return null;
            }
            return File.ReadAllText(filePath, System.Text.Encoding.UTF8);
        }

        /// <summary>
        /// 最小包模式：删除 StreamingAssets 中不带保留 tag 的 .bundle 文件
        /// 使用构建输出的 BuildReport（JSON）获取 bundle 的 tag 信息
        /// </summary>
        public static void ProcessMinimalPackage(IReadOnlyList<string> packageNames, string packageVersion, string retainTags, string outputPackageDirectory)
        {
            string streamingRoot = BundleBuilderHelper.GetStreamingAssetsRoot();

            HashSet<string> retainFileNames = new HashSet<string>();
            string[] retainTagArray = ParseRetainTags(retainTags);

            foreach (var packageName in packageNames)
            {
                string reportFileName = YooAssetConfiguration.GetBuildReportFileName(packageName, packageVersion);
                string reportPath = $"{outputPackageDirectory}/{reportFileName}";
                if (!File.Exists(reportPath))
                {
                    Debug.LogError($"[最小包] 未找到构建报告: {reportPath}，跳过 {packageName} 处理");
                    continue;
                }

                YooAsset.Editor.BuildReport buildReport;
                try
                {
                    string jsonData = ReadAllText(reportPath);
                    buildReport = YooAsset.Editor.BuildReport.Deserialize(jsonData);
                }
                catch (Exception e)
                {
                    Debug.LogError($"[最小包] 反序列化构建报告失败: {packageName} - {e.Message}");
                    continue;
                }

                if (retainTagArray.Length <= 0)
                {
                    continue;
                }

                foreach (var bundleInfo in buildReport.BundleInfos)
                {
                    if (bundleInfo.Tags != null && HasTag(bundleInfo.Tags, retainTagArray))
                    {
                        retainFileNames.Add(bundleInfo.FileName);
                    }
                }
            }

            if (retainTagArray.Length > 0)
            {
                Debug.Log($"[最小包] 保留 Tag: [{string.Join(", ", retainTagArray)}]，匹配 {retainFileNames.Count} 个 bundle");
            }

            if (!Directory.Exists(streamingRoot))
            {
                Debug.LogWarning($"[最小包] StreamingAssets 目录不存在: {streamingRoot}");
                return;
            }

            string[] bundleFiles = Directory.GetFiles(streamingRoot, "*.bundle", SearchOption.AllDirectories);
            int deletedCount = 0;
            int retainedCount = 0;

            foreach (var file in bundleFiles)
            {
                string fileName = Path.GetFileName(file);
                if (retainFileNames.Contains(fileName))
                {
                    retainedCount++;
                    Debug.Log($"[最小包] 保留: {fileName}");
                }
                else
                {
                    File.Delete(file);
                    deletedCount++;
                    Debug.Log($"[最小包] 删除: {fileName}");
                }
            }

            Debug.Log($"[最小包] 处理完成 - 删除 {deletedCount} 个 .bundle，保留 {retainedCount} 个 .bundle");
            CleanEmptyDirectories(streamingRoot);
        }

        private static EBuildPipeline ResolveBuildPipeline(BuildConfig config, RuntimePackageEntry runtimePackage)
        {
            return runtimePackage.BuildPipeline switch
            {
                RuntimePackageBuildPipeline.ScriptableBuildPipeline => EBuildPipeline.ScriptableBuildPipeline,
                RuntimePackageBuildPipeline.BuiltinBuildPipeline => EBuildPipeline.ScriptableBuildPipeline,
                RuntimePackageBuildPipeline.RawFileBuildPipeline => EBuildPipeline.RawFileBuildPipeline,
                RuntimePackageBuildPipeline.ArchiveFileBuildPipeline => EBuildPipeline.ArchiveFileBuildPipeline,
                _ => config.BuildPipeline,
            };
        }

        private static int GetBuildBundleType(EBuildPipeline buildPipeline)
        {
            return buildPipeline switch
            {
                EBuildPipeline.RawFileBuildPipeline => (int)EBundleType.RawBundle,
                EBuildPipeline.ArchiveFileBuildPipeline => (int)EBundleType.ArchiveBundle,
                _ => (int)EBundleType.AssetBundle,
            };
        }

        private static EBundledCopyOption GetBundledFileCopyOption(EBundledCopyOption option, bool appendBuildinFiles)
        {
            if (!appendBuildinFiles)
            {
                return option;
            }

            return option switch
            {
                EBundledCopyOption.ClearAndCopyAll => EBundledCopyOption.OnlyCopyAll,
                EBundledCopyOption.ClearAndCopyByTags => EBundledCopyOption.OnlyCopyByTags,
                _ => option
            };
        }

        private static List<RuntimePackageEntry> GetBuildPackages(string packageName = null)
        {
            var runtimePackages = Settings.UpdateSetting != null
                ? Settings.UpdateSetting.GetEnabledRuntimePackages()
                : null;
            var buildPackages = runtimePackages != null && runtimePackages.Count > 0
                ? runtimePackages
                : new List<RuntimePackageEntry>
                {
                    new RuntimePackageEntry
                    {
                        Enable = true,
                        PackageName = "DefaultPackage",
                        InitOnStartup = true,
                        UpdateManifestOnStartup = true,
                        DownloadOnDemand = true,
                        SaveVersion = true,
                        VersionKey = "GAME_VERSION",
                        BuildPipeline = RuntimePackageBuildPipeline.UseGlobal,
                    }
                };

            if (string.IsNullOrWhiteSpace(packageName))
            {
                return buildPackages;
            }

            return buildPackages
                .Where(x => x != null && string.Equals(x.PackageName, packageName, StringComparison.Ordinal))
                .ToList();
        }

        private static bool IsAssemblyPackage(string packageName)
        {
            var assemblyPackageName = Settings.UpdateSetting != null
                ? Settings.UpdateSetting.GetAssemblyPackageName()
                : "CodePackage";
            return string.Equals(packageName, assemblyPackageName, StringComparison.Ordinal);
        }

        private static bool HasTag(string[] bundleTags, string[] matchTags)
        {
            foreach (var matchTag in matchTags)
            {
                foreach (var bundleTag in bundleTags)
                {
                    if (bundleTag == matchTag)
                        return true;
                }
            }
            return false;
        }

        private static string[] ParseRetainTags(string retainTags)
        {
            if (string.IsNullOrWhiteSpace(retainTags))
                return Array.Empty<string>();

            return retainTags
                .Split(',', '，')
                .Select(t => t.Trim())
                .Where(t => !string.IsNullOrEmpty(t))
                .ToArray();
        }

        private static void CleanEmptyDirectories(string rootPath)
        {
            foreach (var dir in Directory.GetDirectories(rootPath))
            {
                CleanEmptyDirectories(dir);
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                }
            }
        }

        #endregion

        #region Player 构建

        public static bool BuildImp(BuildTargetGroup buildTargetGroup, BuildTarget buildTarget, string locationPathName, string subtarget = "", bool cleanOutputDirectory = false)
        {
            var prevSubtarget = EditorUserBuildSettings.standaloneBuildSubtarget;
            try
            {
                if (!string.IsNullOrWhiteSpace(subtarget)
                    && Enum.TryParse<StandaloneBuildSubtarget>(subtarget, true, out var st))
                {
                    EditorUserBuildSettings.standaloneBuildSubtarget = st;
                    Debug.Log($"[BuildImp] 设置 standaloneBuildSubtarget = {st}");

                    // DS 构建提醒：Debugger 组件依赖 IMGUI 模块，DS 包会剥离 IMGUI 导致运行时崩溃
                    if (st == StandaloneBuildSubtarget.Server)
                    {
                        WarnDedicatedServerDebuggerConflict();
                    }
                }

                EditorUserBuildSettings.SwitchActiveBuildTarget(buildTargetGroup, buildTarget);
                AssetDatabase.Refresh();

                // 统一将项目根相对路径（./ 前缀）或非根路径转为绝对路径，BuildPipeline.BuildPlayer 需要绝对路径
                if (!string.IsNullOrWhiteSpace(locationPathName) && !Path.IsPathRooted(locationPathName))
                {
                    locationPathName = Path.GetFullPath(Path.Combine(Application.dataPath, "..", locationPathName));
                }

                if (cleanOutputDirectory)
                {
                    CleanPlayerOutputDirectory(locationPathName);
                }

                BuildPlayerOptions buildPlayerOptions = new BuildPlayerOptions
                {
                    scenes = EditorBuildSettings.scenes.Select(scene => scene.path).ToArray(),
                    locationPathName = locationPathName,
                    targetGroup = buildTargetGroup,
                    target = buildTarget,
                    options = BuildOptions.None
                };
                var report = BuildPipeline.BuildPlayer(buildPlayerOptions);
                BuildSummary summary = report.summary;
                if (summary.result == BuildResult.Succeeded)
                {
                    Debug.Log($"Build success: {summary.totalSize / 1024 / 1024} MB, {summary.outputPath}");
                    return true;
                }
                else
                {
                    Debug.LogError($"Build Failed: {summary.result}");
                    return false;
                }
            }
            finally
            {
                EditorUserBuildSettings.standaloneBuildSubtarget = prevSubtarget;
            }
        }

        /// <summary>
        /// DS 构建前检测 EditorBuildSettings 场景里是否挂了 TEngine.Debugger 组件。
        /// Debugger 依赖 IMGUI 模块，DS 包会剥离 IMGUI，运行时 Awake 调 new TextEditor() 会崩溃。
        /// 提醒用户在场景里禁用或移除 Debugger 组件（Log 系统不受影响，走 DebuggerModule）。
        /// </summary>
        private static void WarnDedicatedServerDebuggerConflict()
        {
            const string DEBUGGER_TYPENAME = "TEngine.Debugger";
            var conflictScenes = new List<string>();
            foreach (var entry in EditorBuildSettings.scenes.Where(s => s.enabled))
            {
                if (string.IsNullOrEmpty(entry.path) || entry.path.EndsWith(".unity") == false)
                {
                    continue;
                }

                // 用 OpenScene 加载检测，避免修改场景文件
                var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(entry.path, UnityEditor.SceneManagement.OpenSceneMode.Additive);
                try
                {
                    var debuggerType = System.Type.GetType(DEBUGGER_TYPENAME + ", TEngine.Runtime");
                    if (debuggerType != null)
                    {
                        var found = UnityEngine.Object.FindObjectsByType(debuggerType, FindObjectsSortMode.None);
                        if (found != null && found.Length > 0)
                        {
                            conflictScenes.Add(entry.path);
                        }
                    }
                }
                finally
                {
                    UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
                }
            }

            if (conflictScenes.Count > 0)
            {
                Debug.LogWarning(
                    "[BuildImp] 检测到以下场景挂载了 TEngine.Debugger 组件，DS 构建会剥离 IMGUI 模块，" +
                    "Debugger.Awake 调用 new TextEditor() 会导致 DS 包运行时崩溃。\n" +
                    $"冲突场景：{string.Join(", ", conflictScenes)}\n" +
                    "请在场景中禁用或移除 Debugger 组件后重新构建（Log 系统不受影响，走 DebuggerModule）。");
            }
        }

        /// <summary>
        /// 清空 Player 输出目录：输出路径指向文件（.exe/.apk/.app）时清其所在目录，
        /// 指向目录（iOS XCode 工程、WebGL 输出）时清该目录本身；目录不存在则跳过。
        /// </summary>
        private static void CleanPlayerOutputDirectory(string locationPathName)
        {
            if (string.IsNullOrWhiteSpace(locationPathName))
            {
                return;
            }

            // 输出末段带扩展名（.exe/.apk/.app）视为文件、清父目录；否则视为目录（XCode 工程/WebGL）清自身
            var hasExtension = !string.IsNullOrEmpty(Path.GetExtension(locationPathName));
            var targetDirectory = hasExtension
                ? Path.GetDirectoryName(locationPathName)
                : locationPathName;

            if (string.IsNullOrWhiteSpace(targetDirectory))
            {
                return;
            }

            targetDirectory = Path.GetFullPath(targetDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            // 安全兜底：项目根与磁盘根不允许清空
            var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(targetDirectory, projectRoot, StringComparison.OrdinalIgnoreCase))
            {
                Debug.LogWarning($"[Player清理] 输出目录为项目根，跳过清空：{targetDirectory}");
                return;
            }

            if (string.Equals(targetDirectory, Path.GetPathRoot(targetDirectory), StringComparison.OrdinalIgnoreCase))
            {
                Debug.LogWarning($"[Player清理] 输出目录为磁盘根，跳过清空：{targetDirectory}");
                return;
            }

            if (!Directory.Exists(targetDirectory))
            {
                Debug.Log($"[Player清理] 输出目录不存在，无需清空：{targetDirectory}");
                return;
            }

            Directory.Delete(targetDirectory, true);
            Debug.Log($"[Player清理] 已清空 Player 输出目录：{targetDirectory}");
        }

        #endregion

        #region 工具方法

        private static void RecordPackageBuild(BuildConfig config, string packageName, string packageVersion, string outputDirectory)
        {
            try
            {
                long sizeBytes = 0;
                if (Directory.Exists(outputDirectory))
                {
                    sizeBytes = Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories)
                        .Sum(file => new FileInfo(file).Length);
                }

                config.PackageRecords.Add(new PackageBuildRecord
                {
                    PackageName = packageName,
                    PackageVersion = packageVersion,
                    OutputDirectory = outputDirectory,
                    OutputSizeBytes = sizeBytes,
                });
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[BuildWithConfig] 统计包体积失败（忽略）：{packageName} - {e.Message}");
            }
        }

        /// <summary>把发布整理结果回填到同名同版本的构建记录上，供摘要使用。</summary>
        private static void RecordPublishDirectory(BuildConfig config, string packageName, string packageVersion, string publishDirectory)
        {
            if (config == null || string.IsNullOrWhiteSpace(publishDirectory))
            {
                return;
            }

            for (int i = config.PackageRecords.Count - 1; i >= 0; i--)
            {
                var record = config.PackageRecords[i];
                if (string.Equals(record.PackageName, packageName, StringComparison.Ordinal) &&
                    string.Equals(record.PackageVersion, packageVersion, StringComparison.Ordinal))
                {
                    record.PublishDirectory = publishDirectory;
                    return;
                }
            }
        }

        /// <summary>
        /// 输出本次构建的资源包摘要：平台、版本线、每包版本/文件数/体积、发布目录与上传目标。
        /// 只输出资源包产物信息，不含任何鉴权凭据。
        /// </summary>
        public static void LogBuildSummary(BuildConfig config)
        {
            if (config == null || config.PackageRecords.Count <= 0)
            {
                return;
            }

            var versionLine = GetPublishAppVersionLine();
            var lines = new List<string>
            {
                "[BuildSummary] ===== 资源包摘要 =====",
                $"[BuildSummary] 平台: {config.BuildTarget} | 版本线(远端目录层): {(string.IsNullOrEmpty(versionLine) ? "(无)" : versionLine)} | 版本号模式: {config.PackageVersionMode}",
            };

            long totalFiles = 0;
            long totalBytes = 0;

            foreach (var record in config.PackageRecords)
            {
                var measureDirectory = string.IsNullOrWhiteSpace(record.PublishDirectory)
                    ? record.OutputDirectory
                    : record.PublishDirectory;
                var (fileCount, sizeBytes) = CountFilesAndSize(measureDirectory);
                totalFiles += fileCount;
                totalBytes += sizeBytes;

                lines.Add($"[BuildSummary] 包 {record.PackageName} | 版本 {record.PackageVersion} | 文件 {fileCount} | 体积 {FormatBytes(sizeBytes)} | 构建目录 {record.OutputDirectory}");

                if (string.IsNullOrWhiteSpace(record.PublishDirectory))
                {
                    continue;
                }

                lines.Add($"[BuildSummary] 包 {record.PackageName} | 发布目录 {record.PublishDirectory}");
                var remoteUrl = TryGetRemoteUrl(record.PackageName);
                if (!string.IsNullOrWhiteSpace(remoteUrl))
                {
                    lines.Add($"[BuildSummary] 包 {record.PackageName} | 上传目标 {remoteUrl}");
                }
            }

            lines.Add($"[BuildSummary] 合计 {config.PackageRecords.Count} 个包 | 文件 {totalFiles} | 体积 {FormatBytes(totalBytes)}");
            if (!config.EnablePublishCopy)
            {
                lines.Add("[BuildSummary] 未启用发布整理：只有构建输出目录，没有可直接上传的目录。");
            }
            lines.Add("[BuildSummary] ======================");

            Debug.Log(string.Join("\n", lines));
        }

        private static (int FileCount, long SizeBytes) CountFilesAndSize(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return (0, 0);
            }

            var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
            long sizeBytes = 0;
            foreach (var file in files)
            {
                sizeBytes += new FileInfo(file).Length;
            }

            return (files.Length, sizeBytes);
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024)
            {
                return $"{bytes} B";
            }

            string[] units = { "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = -1;
            do
            {
                value /= 1024d;
                unit++;
            }
            while (value >= 1024d && unit < units.Length - 1);

            return $"{value:0.##} {units[unit]}";
        }

        /// <summary>按运行时同样的拼接规则给出该包的上传目标 URL；取不到时返回空串。</summary>
        private static string TryGetRemoteUrl(string packageName)
        {
            try
            {
                var updateSetting = Settings.UpdateSetting;
                return updateSetting != null ? updateSetting.GetPackageHostServerURL(packageName) : string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static BuildTarget GetBuildTarget(string platform)
        {
            BuildTarget target = BuildTarget.NoTarget;
            switch (platform)
            {
                case "Android":
                    target = BuildTarget.Android;
                    break;
                case "IOS":
                    target = BuildTarget.iOS;
                    break;
                case "Windows":
                    target = BuildTarget.StandaloneWindows64;
                    break;
                case "MacOS":
                    target = BuildTarget.StandaloneOSX;
                    break;
                case "Linux":
                    target = BuildTarget.StandaloneLinux64;
                    break;
                case "WebGL":
                    target = BuildTarget.WebGL;
                    break;
                case "Switch":
                    target = BuildTarget.Switch;
                    break;
                case "PS4":
                    target = BuildTarget.PS4;
                    break;
                case "PS5":
                    target = BuildTarget.PS5;
                    break;
            }

            return target;
        }

        private static string GetBuiltinShaderBundleName(string packageName)
        {
            var uniqueBundleName = BundleCollectorSettingData.Setting.UniqueBundleName;
            var packRuleResult = DefaultBundlePackRule.CreateShadersPackRuleResult();
            return packRuleResult.GetBundleName(packageName, uniqueBundleName);
        }

        /// <summary>
        /// 根据 EncryptionType 枚举获取加密服务
        /// </summary>
        private static IBundleEncryptor GetEncryptionFromType(EncryptionType encryptionType)
        {
            return BundleCrypto.Create(encryptionType)?.Encryptor;
        }

        /// <summary>
        /// 根据版本模式解析当前包的版本号。
        /// PerPackage 模式下优先取 PackageVersionMap，其次取 _build_version.txt，最后自动生成。
        /// </summary>
        private static string ResolvePackageVersion(BuildConfig config, string packageName)
        {
            if (config.PackageVersionMode != PackageVersionMode.PerPackage)
            {
                return config.PackageVersion;
            }

            if (config.PackageVersionMap.TryGetValue(packageName, out var version) && !string.IsNullOrWhiteSpace(version))
            {
                return version;
            }

            // 尝试从已有构建目录的 _build_version.txt 读取
            var existingDir = GetBuildPlatformOutputRoot(config) + "/" + packageName;
            if (Directory.Exists(existingDir))
            {
                var versionFile = Path.Combine(existingDir, "_build_version.txt");
                if (File.Exists(versionFile))
                {
                    var fileVersion = File.ReadAllText(versionFile).Trim();
                    if (!string.IsNullOrWhiteSpace(fileVersion))
                    {
                        config.PackageVersionMap[packageName] = fileVersion;
                        return fileVersion;
                    }
                }
            }

            // 自动生成
            var autoVersion = BuildConfig.GetDefaultPackageVersion();
            config.PackageVersionMap[packageName] = autoVersion;
            return autoVersion;
        }

        #endregion
    }
}
