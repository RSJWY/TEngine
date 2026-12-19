using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TEngine
{
    /// <summary>
    /// 资源包元数据（存储在 YooAsset PackageNote 中）
    /// </summary>
    [Serializable]
    public class PackageMetadata
    {
        public string mode; // "dev" / "release"

        /// <summary>
        /// App 版本线：产出这份清单的安装包版本（即 UpdateSetting.Version）。
        /// 运行时用它校验清单是否属于当前 exe 基础包，空值视为旧清单（不参与版本线校验）。
        /// </summary>
        public string appVersionLine;

        /// <summary>
        /// 构建时间（ISO 8601，UTC），仅用于排查，不参与校验。
        /// </summary>
        public string buildTime;
    }

    /// <summary>
    /// 强制更新类型。
    /// </summary>
    public enum UpdateStyle
    {
        /// <summary>
        /// 强制更新(不更新无法进入游戏。)
        /// </summary>
        Force = 1,

        /// <summary>
        /// 非强制(不更新可以进入游戏。)
        /// </summary>
        Optional = 2,
    }

    /// <summary>
    /// 是否提示更新。
    /// </summary>
    public enum UpdateNotice
    {
        /// <summary>
        /// 更新存在提示。
        /// </summary>
        Notice = 1,

        /// <summary>
        /// 更新非提示。
        /// </summary>
        NoNotice = 2,
    }

    /// <summary>
    /// WebGL平台下，
    /// StreamingAssets：跳过远程下载资源直接访问StreamingAssets
    /// Remote：访问远程资源
    /// </summary>
    public enum LoadResWayWebGL
    {
        Remote,
        StreamingAssets,
    }

    public enum RuntimePackageBuildPipeline
    {
        UseGlobal,
        ScriptableBuildPipeline,
        BuiltinBuildPipeline,
        RawFileBuildPipeline,
        ArchiveFileBuildPipeline,
    }

    [Serializable]
    /// <summary>
    /// 运行时资源包配置。
    /// </summary>
    public class RuntimePackageEntry
    {
        /// <summary>
        /// 资源包名称。
        /// </summary>
        public string PackageName = "DefaultPackage";

        /// <summary>
        /// 是否启用该资源包。
        /// </summary>
        public bool Enable = true;

        /// <summary>
        /// 启动时是否初始化该资源包。
        /// </summary>
        public bool InitOnStartup = true;

        /// <summary>
        /// 启动时是否更新该资源包清单。
        /// </summary>
        public bool UpdateManifestOnStartup = true;

        /// <summary>
        /// 是否在更新流程中检查并下载该资源包。
        /// </summary>
        public bool DownloadOnDemand = true;

        /// <summary>
        /// 是否保存该资源包的版本记录。
        /// </summary>
        public bool SaveVersion = true;

        /// <summary>
        /// 资源包版本记录键。
        /// </summary>
        public string VersionKey = "GAME_VERSION";

        /// <summary>
        /// 资源包构建管线。
        /// </summary>
        public RuntimePackageBuildPipeline BuildPipeline = RuntimePackageBuildPipeline.UseGlobal;

        /// <summary>
        /// 资源包加密方式。
        /// </summary>
        public EncryptionType EncryptionType = EncryptionType.None;

        /// <summary>
        /// 是否对该资源包的清单文件加密。
        /// <remarks>固定使用 ChaCha20（RFC 7539）算法，密钥与 Bundle 加密独立。</remarks>
        /// </summary>
        public bool ManifestEncrypted = false;
    }

    [CreateAssetMenu(menuName = "TEngine/UpdateSetting", fileName = "UpdateSetting")]
    public class UpdateSetting : ScriptableObject
    {
        private const string DefaultPackageName = "DefaultPackage";
        private const string DefaultGameVersionKey = "GAME_VERSION";
        private const string DefaultCodeVersionKey = "CODE_VERSION";
        private const string DefaultVersion = "1.0";

        /// <summary>
        /// 项目名称。
        /// </summary>
        [SerializeField]
        private string projectName = "Demo";

        /// <summary>
        /// 公司名称。
        /// </summary>
        [SerializeField]
        private string companyName = "DefaultCompany";

        /// <summary>
        /// 项目版本号（同步到 PlayerSettings.bundleVersion，即 ProjectSettings 的 Version；
        /// 同时作为安装包「安装包版本」的默认来源）。
        /// </summary>
        [SerializeField]
        private string version = DefaultVersion;

        public bool Enable
        {
            get
            {
#if ENABLE_HYBRIDCLR
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// 当前构建是否为开发模式（由编译期宏 ENABLE_RELEASE 决定：未定义 = dev，已定义 = release）。
        /// 与 ENABLE_OBFUZ（混淆开关）完全解耦，两者可独立组合。
        /// </summary>
        public bool IsDevelopmentBuild
        {
            get
            {
#if ENABLE_RELEASE
                return false; // release 模式：不生成/不加载 pdb
#else
                return true;  // dev 模式：pdb 有则加载
#endif
            }
        }

        /// <summary>
        /// 获取当前构建模式字符串（"dev" / "release"）
        /// </summary>
        public string BuildMode => IsDevelopmentBuild ? "dev" : "release";

        /// <summary>
        /// dev 模式下是否生成/加载 pdb 调试符号（真机调试堆栈行号）。
        /// 仅 dev 模式生效；release 模式强制不生成。Editor 序列化配置，切换不触发重编译。
        /// </summary>
        [Header("dev 模式生成 pdb 调试符号")]
        public bool GeneratePdb = true;

        /// <summary>
        /// 当前配置实际是否会产出 pdb（dev 且 GeneratePdb 开启）。
        /// </summary>
        public bool WillGeneratePdb => IsDevelopmentBuild && GeneratePdb;

        [Header("Auto sync with [HybridCLRGlobalSettings]")]
        public List<string> HotUpdateAssemblies = new List<string>() {"GameProto.dll", "GameLogic.dll" };

        [Header("Need manual setting!")]
        public List<string> AOTMetaAssemblies = new List<string>() { "mscorlib.dll", "System.dll", "System.Core.dll", "TEngine.Runtime.dll" ,"UniTask.dll", "YooAsset.dll"};

        /// <summary>
        /// Dll of main business logic assembly
        /// </summary>
        public string LogicMainDllName = "GameLogic.dll";

        /// <summary>
        /// 程序集文本资产打包Asset后缀名
        /// </summary>
        public string AssemblyTextAssetExtension = ".bytes";

        /// <summary>
        /// 程序集文本资产资源目录
        /// </summary>
        public string AssemblyTextAssetPath = "AssetRaw/DLL";

        [Header("程序集子目录（相对 AssemblyTextAssetPath）")]
        public string AOTAssemblySubPath = "AOT";
        public string HotUpdateAssemblySubPath = "HotDll";
        public string PdbAssemblySubPath = "PDB";

        /// <summary>
        /// 程序集文本资产资源包名
        /// </summary>
        public string AssemblyPackageName = "CodePackage";

        [Header("运行时资源包")]
        public List<RuntimePackageEntry> RuntimePackages = new List<RuntimePackageEntry>();

        [Header("更新设置")]
        public UpdateStyle UpdateStyle = UpdateStyle.Force;

        public UpdateNotice UpdateNotice = UpdateNotice.Notice;

        /// <summary>
        /// 资源服务器地址。
        /// </summary>
        [SerializeField]
        private string ResDownLoadPath = "http://127.0.0.1:8081";

        /// <summary>
        /// 资源服务备用地址。
        /// </summary>
        [SerializeField]
        private string FallbackResDownLoadPath = "http://127.0.0.1:8082";

        /// <summary>
        /// WebGL平台加载本地资源/加载远程资源。
        /// </summary>
        [Header("WebGL设置")]
        [SerializeField]
        private LoadResWayWebGL LoadResWayWebGL = LoadResWayWebGL.Remote;
        /// <summary>
        /// 是否使用可寻址资源代替资源路径
        /// 说明：开启此项可以节省运行时清单占用的内存！
        /// </summary>
        [Header("构建资源设置")]
        [SerializeField, Tooltip("是否使用可寻址资源代替资源路径 说明：开启此项可以节省运行时清单占用的内存！")]
        private bool ReplaceAssetPathWithAddress = false;

        public List<RuntimePackageEntry> GetEnabledRuntimePackages()
        {
            var sourcePackages = RuntimePackages != null && RuntimePackages.Count > 0
                ? RuntimePackages
                : GetDefaultRuntimePackages();
            var runtimePackages = new List<RuntimePackageEntry>(sourcePackages.Count);
            var packageNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sourcePackage in sourcePackages)
            {
                if (sourcePackage == null || !sourcePackage.Enable || string.IsNullOrWhiteSpace(sourcePackage.PackageName))
                {
                    continue;
                }

                var runtimePackage = NormalizeRuntimePackageEntry(sourcePackage);
                if (!packageNames.Add(runtimePackage.PackageName))
                {
                    continue;
                }

                runtimePackages.Add(runtimePackage);
            }

            EnsureRequiredRuntimePackages(runtimePackages, packageNames);
            return runtimePackages;
        }

        public string GetDefaultPackageName()
        {
            var runtimePackages = GetEnabledRuntimePackages();
            return runtimePackages.Count > 0 ? runtimePackages[0].PackageName : DefaultPackageName;
        }

        public RuntimePackageEntry GetRuntimePackage(string packageName)
        {
            if (string.IsNullOrWhiteSpace(packageName))
            {
                return null;
            }

            foreach (var runtimePackage in GetEnabledRuntimePackages())
            {
                if (string.Equals(runtimePackage.PackageName, packageName, StringComparison.Ordinal))
                {
                    return runtimePackage;
                }
            }

            return null;
        }

        public RuntimePackageEntry GetAssemblyPackage()
        {
            return GetRuntimePackage(GetConfiguredAssemblyPackageName());
        }

        public string GetAssemblyPackageName()
        {
            var assemblyPackage = GetAssemblyPackage();
            if (assemblyPackage != null)
            {
                return assemblyPackage.PackageName;
            }

            return GetConfiguredAssemblyPackageName();
        }

        public string GetVersionKey(string packageName)
        {
            var runtimePackage = GetRuntimePackage(packageName);
            if (runtimePackage != null)
            {
                return runtimePackage.VersionKey;
            }

            var isAssemblyPackage = string.Equals(packageName, GetConfiguredAssemblyPackageName(), StringComparison.Ordinal);
            return GetDefaultVersionKey(packageName, isAssemblyPackage);
        }

        public string GetRemotePackageSubPath(string packageName)
        {
            // App 版本线进远端子路径：.../{Project}/{Platform}/{AppVersionLine}/{Package}/
            // 让新旧 exe 基础包各自请求独立目录，服务端指针物理隔离，无法互相串用。
            var appVersionLine = GetAppVersionLine();
            if (string.IsNullOrEmpty(appVersionLine))
            {
                return NormalizePathSegment(packageName);
            }

            return $"{NormalizePathSegment(appVersionLine)}/{NormalizePathSegment(packageName)}";
        }

        /// <summary>
        /// 获取 App 版本线：当前安装包的版本号，清单只允许被同一版本线的 exe 使用。
        /// </summary>
        public string GetAppVersionLine()
        {
            return GetVersion();
        }

        public string GetPackageHostServerURL(string packageName)
            => CombineUrl(GetResDownLoadPath(), GetRemotePackageSubPath(packageName));

        public string GetPackageFallbackHostServerURL(string packageName)
            => CombineUrl(GetFallbackResDownLoadPath(), GetRemotePackageSubPath(packageName));

        private List<RuntimePackageEntry> GetDefaultRuntimePackages()
        {
            var runtimePackages = new List<RuntimePackageEntry>
            {
                CreateDefaultPackageEntry()
            };
            var assemblyPackage = CreateAssemblyPackageEntry();
            if (!string.Equals(assemblyPackage.PackageName, DefaultPackageName, StringComparison.Ordinal))
            {
                runtimePackages.Add(assemblyPackage);
            }

            return runtimePackages;
        }

        private void EnsureRequiredRuntimePackages(List<RuntimePackageEntry> runtimePackages, HashSet<string> packageNames)
        {
            if (!packageNames.Contains(DefaultPackageName))
            {
                var defaultPackage = CreateDefaultPackageEntry();
                runtimePackages.Insert(0, defaultPackage);
                packageNames.Add(defaultPackage.PackageName);
            }

            if (!Enable)
            {
                return;
            }

            var assemblyPackageName = GetConfiguredAssemblyPackageName();
            if (packageNames.Contains(assemblyPackageName))
            {
                return;
            }

            var assemblyPackage = CreateAssemblyPackageEntry();
            runtimePackages.Add(assemblyPackage);
            packageNames.Add(assemblyPackage.PackageName);
        }

        private RuntimePackageEntry NormalizeRuntimePackageEntry(RuntimePackageEntry sourcePackage)
        {
            var packageName = sourcePackage.PackageName.Trim();
            var isAssemblyPackage = string.Equals(packageName, GetConfiguredAssemblyPackageName(), StringComparison.Ordinal);
            return new RuntimePackageEntry
            {
                Enable = true,
                PackageName = packageName,
                InitOnStartup = sourcePackage.InitOnStartup,
                UpdateManifestOnStartup = sourcePackage.UpdateManifestOnStartup,
                DownloadOnDemand = sourcePackage.DownloadOnDemand,
                SaveVersion = sourcePackage.SaveVersion,
                VersionKey = string.IsNullOrWhiteSpace(sourcePackage.VersionKey)
                    ? GetDefaultVersionKey(packageName, isAssemblyPackage)
                    : sourcePackage.VersionKey.Trim(),
                BuildPipeline = sourcePackage.BuildPipeline switch
                {
                    RuntimePackageBuildPipeline.BuiltinBuildPipeline => RuntimePackageBuildPipeline.ScriptableBuildPipeline,
                    _ => sourcePackage.BuildPipeline,
                },
                EncryptionType = sourcePackage.EncryptionType,
                ManifestEncrypted = sourcePackage.ManifestEncrypted,
            };
        }

        private RuntimePackageEntry CreateDefaultPackageEntry()
        {
            return new RuntimePackageEntry
            {
                Enable = true,
                PackageName = DefaultPackageName,
                InitOnStartup = true,
                UpdateManifestOnStartup = true,
                DownloadOnDemand = true,
                SaveVersion = true,
                VersionKey = DefaultGameVersionKey,
                BuildPipeline = RuntimePackageBuildPipeline.UseGlobal,
                EncryptionType = EncryptionType.None,
            };
        }

        private RuntimePackageEntry CreateAssemblyPackageEntry()
        {
            var packageName = GetConfiguredAssemblyPackageName();
            return new RuntimePackageEntry
            {
                Enable = true,
                PackageName = packageName,
                InitOnStartup = true,
                UpdateManifestOnStartup = true,
                DownloadOnDemand = true,
                SaveVersion = true,
                VersionKey = GetDefaultVersionKey(packageName, true),
                BuildPipeline = RuntimePackageBuildPipeline.ArchiveFileBuildPipeline,
                EncryptionType = EncryptionType.ChaCha20,
            };
        }

        private string GetConfiguredAssemblyPackageName()
            => string.IsNullOrWhiteSpace(AssemblyPackageName) ? "CodePackage" : AssemblyPackageName.Trim();

        /// <summary>
        /// 获取 AOT 程序集资产目录（Assets/ 开头的 Unity 资产路径）。
        /// </summary>
        public string GetAOTAssemblyAssetPath()
            => Utility.Path.GetRegularPath(Path.Combine("Assets", AssemblyTextAssetPath, AOTAssemblySubPath));

        /// <summary>
        /// 获取热更程序集资产目录（Assets/ 开头的 Unity 资产路径）。
        /// </summary>
        public string GetHotUpdateAssemblyAssetPath()
            => Utility.Path.GetRegularPath(Path.Combine("Assets", AssemblyTextAssetPath, HotUpdateAssemblySubPath));

        /// <summary>
        /// 获取 PDB 符号资产目录（Assets/ 开头的 Unity 资产路径）。
        /// </summary>
        public string GetPdbAssemblyAssetPath()
            => Utility.Path.GetRegularPath(Path.Combine("Assets", AssemblyTextAssetPath, PdbAssemblySubPath));

        /// <summary>
        /// 获取 AOT 元数据清单资产路径（Assets/ 开头的 Unity 资产路径）。
        /// </summary>
        public string GetAOTMetadataManifestAssetPath()
            => Utility.Path.GetRegularPath(Path.Combine(GetAOTAssemblyAssetPath(), $"{AOTMetadataManifest.ManifestAssetName}.asset"));

        /// <summary>
        /// 获取 AOT 元数据清单打包资产路径（.json.bytes，供 YooAsset 收集与运行时加载）。
        /// 归档管线与非归档管线统一从此路径加载 JSON 字节流。
        /// </summary>
        public string GetAOTMetadataManifestBytesAssetPath()
            => Utility.Path.GetRegularPath(Path.Combine(GetAOTAssemblyAssetPath(), AOTMetadataManifest.ManifestJsonAssetName));

        private string GetDefaultVersionKey(string packageName, bool isAssemblyPackage)
        {
            if (string.Equals(packageName, DefaultPackageName, StringComparison.Ordinal))
            {
                return DefaultGameVersionKey;
            }

            if (isAssemblyPackage)
            {
                return DefaultCodeVersionKey;
            }

            return $"PACKAGE_VERSION_{packageName}";
        }

        private static string NormalizePathSegment(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            return path.Trim().Replace('\\', '/').Trim('/');
        }

        private static string CombineUrl(string root, string segment)
        {
            if (string.IsNullOrWhiteSpace(segment))
            {
                return root.TrimEnd('/');
            }

            return $"{root.TrimEnd('/')}/{segment}";
        }

        /// <summary>
        /// 获取是否使用可寻址资源代替资源路径
        /// </summary>
        /// <returns></returns>
        public bool GetReplaceAssetPathWithAddress()
            => ReplaceAssetPathWithAddress;

        /// <summary>
        /// 是否加载远程资源
        /// </summary>
        /// <returns></returns>
        public LoadResWayWebGL GetLoadResWayWebGL()
        {
            return LoadResWayWebGL;
        }
        /// <summary>
        /// 获取资源下载路径。
        /// </summary>
        public string GetProjectName()
        {
            return string.IsNullOrWhiteSpace(projectName) ? "Demo" : projectName.Trim();
        }

        /// <summary>
        /// 获取公司名称。
        /// </summary>
        public string GetCompanyName()
        {
            return string.IsNullOrWhiteSpace(companyName) ? "DefaultCompany" : companyName.Trim();
        }

        /// <summary>
        /// 获取项目版本号（同步目标：PlayerSettings.bundleVersion / ProjectSettings 的 Version）。
        /// </summary>
        public string GetVersion()
        {
            return string.IsNullOrWhiteSpace(version) ? DefaultVersion : version.Trim();
        }

        /// <summary>
        /// 设置项目版本号（与 GetVersion 配套）。
        /// <para>调用方仍负责把返回值同步到 PlayerSettings.bundleVersion：编辑器侧请走
        /// UpdateSettingEditor.SyncProjectInfoToPlayerSettings，保证 UpdateSetting 与 ProjectSettings 版本一致。</para>
        /// </summary>
        /// <param name="newVersion">新的完整版本号；为空时回退默认版本。</param>
        /// <returns>规范化后的版本号。</returns>
        public string SetVersion(string newVersion)
        {
            version = string.IsNullOrWhiteSpace(newVersion) ? DefaultVersion : newVersion.Trim();
            return version;
        }

        public string GetResDownLoadPath()
        {
            string root = GetDeployOverride()?.ResDownloadPath;
            if (string.IsNullOrWhiteSpace(root))
            {
                root = ResDownLoadPath;
            }

            return Path.Combine(root, GetProjectName(), GetPlatformName()).Replace("\\", "/");
        }

        /// <summary>
        /// 获取备用资源下载路径。
        /// </summary>
        public string GetFallbackResDownLoadPath()
        {
            string root = GetDeployOverride()?.FallbackResDownloadPath;
            if (string.IsNullOrWhiteSpace(root))
            {
                root = FallbackResDownLoadPath;
            }

            return Path.Combine(root, GetProjectName(), GetPlatformName()).Replace("\\", "/");
        }

        /// <summary>
        /// 读取外部部署配置（StreamingAssets/Configs/DeployConfig.toml 或 .json），用于现场覆盖资源服务器地址。
        /// 读取不到时返回 null，调用方回退 Inspector 默认值。
        /// </summary>
        private static DeployConfig GetDeployOverride()
        {
            try
            {
                var configModule = ModuleSystem.GetModule<IRuntimeConfigModule>();
                if (configModule == null || !configModule.IsLoaded)
                {
                    return null;
                }

                return configModule.TryGet<DeployConfig>(out var deployConfig, "DeployConfig") ? deployConfig : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 获取当前的平台名称。
        /// </summary>
        /// <returns>平台名称。</returns>
        public static string GetPlatformName()
        {
#if UNITY_ANDROID
        return "Android";
#elif UNITY_IOS
        return "IOS";
#elif UNITY_WEBGL
        return "WebGL";
#else
            switch (Application.platform)
            {
                case RuntimePlatform.WindowsEditor:
                    return "Windows64";
                case RuntimePlatform.WindowsPlayer:
                    return "Windows64";

                // DS 构建平台：复用对应桌面平台资源（DS 包资源结构同 Player）
                case RuntimePlatform.WindowsServer:
                    return "Windows64";
                case RuntimePlatform.LinuxServer:
                    return "Linux";
                case RuntimePlatform.OSXServer:
                    return "MacOS";

                case RuntimePlatform.OSXEditor:
                case RuntimePlatform.OSXPlayer:
                    return "MacOS";

                case RuntimePlatform.IPhonePlayer:
                    return "IOS";

                case RuntimePlatform.LinuxEditor:
                case RuntimePlatform.LinuxPlayer:
                    return "Linux";

                case RuntimePlatform.Android:
                    return "Android";
                case RuntimePlatform.WebGLPlayer:
                    return "WebGL";

                case RuntimePlatform.PS5:
                    return "PS5";
                default:
                    throw new NotSupportedException($"Platform '{Application.platform.ToString()}' is not supported.");
            }
#endif
        }
    }
}
