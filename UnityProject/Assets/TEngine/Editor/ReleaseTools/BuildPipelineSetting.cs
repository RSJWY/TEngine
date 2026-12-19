using UnityEditor;
using UnityEngine;
using YooAsset;
using YooAsset.Editor;

namespace TEngine
{
    /// <summary>
    /// 打包工具窗口的持久化配置。
    /// <remarks>存放在 Assets/TEngine/Settings/ 下,随工程入库共享;首次打开打包窗口时自动创建。</remarks>
    /// </summary>
    [CreateAssetMenu(menuName = "TEngine/BuildPipelineSetting", fileName = "BuildPipelineSetting")]
    public sealed class BuildPipelineSetting : ScriptableObject
    {
        private const string DefaultAssetPath = "Assets/TEngine/Settings/BuildPipelineSetting.asset";

        /// <summary>
        /// 是否已从 EditorPrefs 迁移过旧配置(历史版本的打包设置存在 EditorPrefs 里)。
        /// </summary>
        public bool EditorPrefsImported;

        // 基础设置
        public BuildTarget BuildTarget;
        public EBuildPipeline BuildPipeline = EBuildPipeline.ScriptableBuildPipeline;
        public ECompressOption CompressOption = ECompressOption.LZ4;
        public string PackageVersion = "";
        public PackageVersionMode PackageVersionMode = PackageVersionMode.Unified;
        public string OutputRoot = "./Releases/Bundles/";

        // 发布整理设置
        public bool EnablePublishCopy;
        public string PublishRoot = "./Releases/Publish/";
        public bool CleanPublishPackageDirectory = true;

        // 最小包设置
        public bool MinimalPackage;
        public string RetainTags = "";

        // 高级设置
        public bool EnableSharePackRule = true;
        public bool EnableAssetPathValidation = true;
        public bool UseAssetDependencyDB = true;
        public bool ClearBuildCache;
        public bool VerifyBuildingResult = true;
        public EBundledCopyOption BuildinFileCopyOption = EBundledCopyOption.ClearAndCopyAll;
        public EFileNameStyle FileNameStyle = EFileNameStyle.BundleName_HashName;
        public bool GenerateCatalogInOutput = false;

        // 热更DLL设置
        public bool BuildHotFixDll = true;

        // 打包Player设置（Player 平台统一使用 BuildTarget）
        public bool BuildPlayer;
        public string PlayerOutputPath = "";
        public string subtarget = "";
        public bool CleanPlayerOutputDirectory = true;

        // InnoSetup 安装包设置（仅 Windows）
        public bool BuildInstaller;
        public BuildTarget InstallerPlatform = BuildTarget.StandaloneWindows64;
        public string IsccPath = "";
        // 应用显示名(中文软件名),回写 MyAppName
        public string InstallerAppName = "";
        // 软件英文名,回写 MyAppEnglishName;仅用于安装目录,为空时回退用 InstallerAppName
        public string InstallerAppEnglishName = "";
        // 发布者,回写 MyAppPublisher
        public string InstallerPublisher = "";
        // 安装密码,空表示不加密,回写 MyAppPassword
        public string InstallerPassword = "";
        // 向导水印,回写 BrandWatermark;为空时回退用 InstallerPublisher
        public string InstallerWatermark = "";
        // 选中的 Inno Setup 脚本(Releases/Windows/<name>.iss);为空回退 setup.iss
        public string InstallerIssScript = "";
        // 安装包输出根目录(工程根相对或绝对路径);空表示沿用历史默认 Releases/Windows/setup
        public string InstallerOutputRoot = BuildConfig.DefaultInstallerOutputRoot;
        // 是否在输出根目录下按平台分 Windows / Linux 子目录
        public bool InstallerPlatformSubfolder = true;

        // debkit 安装包设置（Linux；写入 Releases/Linux/appConfigs/<包名>.conf）
        public string DebkitAppTitle = "";
        public string DebkitPackageName = "";
        public string DebkitExecutable = "";
        public string DebkitLogo = "";
        public string DebkitInstallDir = "";
        public string DebkitSourceDir = "";
        public string DebkitQualityDefault = "none";
        public string DebkitGraphicsDefault = "none";
        public string DebkitAutostart = "yes";
        public string DebkitAutostartDelay = "3";
        public string DebkitCreateDesktopIcon = "yes";
        public string DebkitCompress = "auto";
        public string DebkitCompressLevel = "6";
        public string DebkitDepends = "";
        public string DebkitExtraArgs = "";
        public string DebkitWritableDirs = "";
        public string DebkitExclude = "";
        public string DebkitCategories = "Utility;";
        // 选中的 debkit 构建配置(Releases/Linux/appConfigs/<name>.conf);为空回退 <包名>.conf
        public string DebkitConfFile = "";
        // 执行打包用的 WSL 发行版；为空表示默认发行版
        public string DebkitWslDistro = "";

        public void ApplyDefaults()
        {
            var config = BuildConfig.CreateDefault();
            BuildTarget = config.BuildTarget;
            BuildPipeline = config.BuildPipeline;
            CompressOption = config.CompressOption;
            PackageVersion = config.PackageVersion;
            PackageVersionMode = config.PackageVersionMode;
            OutputRoot = config.OutputRoot;
            EnablePublishCopy = config.EnablePublishCopy;
            PublishRoot = config.PublishRoot;
            CleanPublishPackageDirectory = config.CleanPublishPackageDirectory;
            MinimalPackage = config.MinimalPackage;
            RetainTags = config.RetainTags;
            EnableSharePackRule = config.EnableSharePackRule;
            EnableAssetPathValidation = config.EnableAssetPathValidation;
            UseAssetDependencyDB = config.UseAssetDependencyDB;
            ClearBuildCache = config.ClearBuildCache;
            VerifyBuildingResult = config.VerifyBuildingResult;
            BuildinFileCopyOption = config.BuildinFileCopyOption;
            FileNameStyle = config.FileNameStyle;
            GenerateCatalogInOutput = config.GenerateCatalogInOutput;
            BuildHotFixDll = config.BuildHotFixDll;
            BuildPlayer = config.BuildPlayer;
            PlayerOutputPath = config.PlayerOutputPath;
            subtarget = config.subtarget;
            CleanPlayerOutputDirectory = config.CleanPlayerOutputDirectory;
            BuildInstaller = config.BuildInstaller;
            InstallerPlatform = config.InstallerPlatform;
            IsccPath = config.IsccPath;
            InstallerAppName = config.InstallerAppName;
            InstallerAppEnglishName = config.InstallerAppEnglishName;
            InstallerPublisher = config.InstallerPublisher;
            InstallerPassword = config.InstallerPassword;
            InstallerWatermark = config.InstallerWatermark;
            InstallerIssScript = config.InstallerIssScript;
            InstallerOutputRoot = config.InstallerOutputRoot;
            InstallerPlatformSubfolder = config.InstallerPlatformSubfolder;
            DebkitAppTitle = config.DebkitAppTitle;
            DebkitPackageName = config.DebkitPackageName;
            DebkitExecutable = config.DebkitExecutable;
            DebkitLogo = config.DebkitLogo;
            DebkitInstallDir = config.DebkitInstallDir;
            DebkitSourceDir = config.DebkitSourceDir;
            DebkitQualityDefault = config.DebkitQualityDefault;
            DebkitGraphicsDefault = config.DebkitGraphicsDefault;
            DebkitAutostart = config.DebkitAutostart;
            DebkitAutostartDelay = config.DebkitAutostartDelay;
            DebkitCreateDesktopIcon = config.DebkitCreateDesktopIcon;
            DebkitCompress = config.DebkitCompress;
            DebkitWslDistro = config.DebkitWslDistro;
            DebkitCompressLevel = config.DebkitCompressLevel;
            DebkitDepends = config.DebkitDepends;
            DebkitExtraArgs = config.DebkitExtraArgs;
            DebkitWritableDirs = config.DebkitWritableDirs;
            DebkitExclude = config.DebkitExclude;
            DebkitCategories = config.DebkitCategories;
            DebkitConfFile = config.DebkitConfFile;
        }

        /// <summary>
        /// 加载配置资产,不存在时在 Assets/TEngine/Settings/ 下创建。
        /// </summary>
        public static BuildPipelineSetting LoadOrCreate()
        {
            var setting = AssetDatabase.LoadAssetAtPath<BuildPipelineSetting>(DefaultAssetPath);
            if (setting == null)
            {
                var guids = AssetDatabase.FindAssets("t:BuildPipelineSetting");
                if (guids.Length > 0)
                {
                    setting = AssetDatabase.LoadAssetAtPath<BuildPipelineSetting>(AssetDatabase.GUIDToAssetPath(guids[0]));
                }
            }

            if (setting == null)
            {
                setting = CreateInstance<BuildPipelineSetting>();
                setting.ApplyDefaults();
                AssetDatabase.CreateAsset(setting, DefaultAssetPath);
                AssetDatabase.SaveAssets();
            }

            return setting;
        }
    }
}
