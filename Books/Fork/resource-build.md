# 资源打包

本页记录 fork 中围绕 YooAsset 构建、发布整理和打包工具体验的改动。

## 按包构建管线

### 背景

多包架构下，不同资源包可能需要不同 YooAsset 构建管线。继续使用全局单一管线会限制代码包、普通资源包和 RawFile 包的独立配置。

### 改动摘要

- 资源包不再统一使用单一构建管线。
- 支持按包指定 YooAsset 构建管线。
- 保留 SBP 与 RawFile，并新增 ArchiveFile 管线。
- 移除 BBP（BuiltinBuildPipeline）。
- 打包工具页面直接读写运行时配置 `UpdateSetting.RuntimePackages`。
- 编辑器配置与运行时初始化配置共用同一数据源，避免双份维护。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/BuildConfig.cs`
- `Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`

### 相关记录

- `UnityProject/conversation-summaries/2026-05-30-resource-package-pipeline-and-default-package-summary.md`

## ArchiveFileBuildPipeline 代码包构建

### 背景

`CodePackage` 由 DLL、PDB、AOT 元数据和动态密钥等原始文件组成。YooAsset 3.0.5 的 `ArchiveFileBuildPipeline` 可以按 BundleName 将这些文件合并为 `ArchiveBundle`，更适合代码包独立发布。

### 改动摘要

- 打包窗口支持选择 `ArchiveFileBuildPipeline`。
- `CodePackage` 默认使用 ArchiveFile 管线和 ChaCha20 加密。
- 构建参数使用 `ArchiveFileBuildParameters`，Bundle 类型为 `ArchiveBundle`，默认 4 字节对齐。
- 编辑器模拟模式按包选择 `VirtualArchiveBundle`。
- 原有 Scriptable 和 RawFile 管线保持可用。

### 注意事项

- ArchiveBundle 加密后只能使用内存解密器，整包解密会产生内存峰值。
- 修改密钥或 ChaCha20 实现后必须重新构建资源，旧加密包和缓存不能混用。
- TEngine 上游支持 YooAsset 3.x 后，应优先合并上游构建抽象并减少本地分支判断。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`
- `Assets/TEngine/Runtime/Core/UpdateSetting.cs`

### 相关记录

- `UnityProject/conversation-summaries/2026-08-29-yooasset-archive-code-package-summary.md`

## 发布整理流程

### 背景

构建后手工整理产物到发布目录容易漏包、错平台名或生成 404。发布整理流程用于把构建产物按运行时实际访问路径归档。

### 改动摘要

- `BuildConfig` 新增 `EnablePublishCopy`。
- `BuildConfig` 新增 `PublishRoot`。
- `BuildConfig` 新增 `CleanPublishPackageDirectory`。
- 打包窗口新增“发布整理”面板。
- 新增 `GetRemotePlatformName(BuildTarget)`。
- 发布目标目录统一使用运行时远端平台名，如 `Windows64`、`MacOS`、`IOS`。
- 解决构建目录名 `StandaloneWindows64` 等与运行时远端平台名不一致导致的 404。
- 补齐运行时 `Linux` 分支。
- 支持“仅执行发布整理”，可对历史已构建版本重新整理上传。
- 仅允许整理所有启用包都存在的“公共版本”。
- `PublishRoot` 默认值改为 `./Releases/Publish/`，与 AB 输出、Player 输出统一平铺到 `Releases/` 下。
- 发布目录扁平化：去掉原 `{项目名}` 一层，结构变为 `Releases/Publish/{平台}/{包名}/`。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/BuildConfig.cs`
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`
- `Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`
- `Assets/TEngine/Runtime/Core/UpdateSetting.cs`

### 相关记录

- `UnityProject/conversation-summaries/2026-05-30-resource-package-publish-workflow-summary.md`

## 打包工具构建流程预览

### 背景

原打包窗口中折叠区域顺序和实际执行顺序不完全一致，容易让使用者误判构建流程。

### 改动摘要

- 打包工具窗口新增「构建流程预览」面板。
- 按实际执行顺序动态展示步骤：
  1. 编译热更 DLL
  2. 构建 AB
  3. 发布整理
  4. 最小包处理
  5. 构建 Player
  6. 编译 InnoSetup 安装包（仅 Windows + 勾选时）
- 启用步骤递增编号。
- 未启用步骤灰显跳过。
- 随配置实时刷新。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`

## 打包工具 Odin 化与卡顿优化

### 背景

原 `BuildPipelineWindow` 使用传统 IMGUI，随着资源包、发布整理、热更 DLL、Player 设置和构建日志都集中在一个窗口中，维护成本和编辑卡顿都开始明显。

### 改动摘要

- `BuildPipelineWindow` 迁移为 `OdinEditorWindow`。
- 使用 `BoxGroup` / `TitleGroup` 组织基础设置、资源包列表、发布整理、最小包、高级设置、热更 DLL、Player 设置、构建流程预览、操作按钮与构建日志。
- 使用 `TableList` 展示 `UpdateSetting.RuntimePackages` 与构建流程步骤。
- 通过窗口内的 `RuntimePackageView` 包装运行时配置，避免给运行时程序集引入 Odin 依赖。
- 使用 `ValueDropdown` 替代手写 Popup，统一平台、构建管线、压缩方式、包级加密、内置文件拷贝与文件名风格选项。
- 继续隐藏和规避已废弃的 BBP 路径。
- 保留原有 `EditorPrefs` key、菜单路径与 `ReleaseTools` 构建入口。
- 原有一键构建、仅构建 AB、仅构建 Player、仅发布整理、编译热更 DLL、同步 AOT 元数据清单等行为不变。

### 性能处理

- 资源包表格编辑先写内存并标脏。
- 0.75 秒静默后统一 `AssetDatabase.SaveAssets()`。
- 窗口关闭或点击保存时强制 flush。
- 状态栏、发布目录预览、构建流程预览改为配置变化时刷新缓存。
- 避免每次 `OnImGUI` 绘制都重新计算包摘要。
- 构建日志 `Repaint()` 增加 0.1 秒节流。
- 版本号、路径、保留 Tag、包名、版本键等文本字段使用 `DelayedProperty`，减少输入过程中反复触发同步。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs.meta`

### 相关记录

- `UnityProject/conversation-summaries/2026-06-27-odin-build-pipeline-window-summary.md`

## 清理 UpdateSetting 死配置字段

### 背景

`UpdateSetting` 原有 `BuildAddress` 与 `isAutoAssetCopeToBuildAddress` 两个字段，字面含义是「Player 打包后把内置资源复制到指定目录」。但经核对 YooAsset 2.3.19 源码，YooAsset 内置资源复制目标由 `BuildinFileRoot` 决定，而本 fork 将其设为 `AssetBundleBuilderHelper.GetStreamingAssetsRoot()` = `StreamingAssets + DefaultYooFolderName`（项目配置为 `package`），实际落地到 `Assets/StreamingAssets/package/{PackageName}/`。这两个字段从未被任何代码读取，属于误导性死配置：修改它们对打包行为无任何影响。

### 改动摘要

- 删除 `UpdateSetting.BuildAddress` 字段及 getter `GetBuildAddress()`。
- 删除 `UpdateSetting.isAutoAssetCopeToBuildAddress` 字段及 getter `IsAutoAssetCopeToBuildAddress()`。
- 原悬挂在它们上方的 `[Header("构建资源设置")]` 下移到保留字段 `ReplaceAssetPathWithAddress`，保持分组语义。
- 同步清理 `UpdateSetting.asset` 中对应的序列化行。
- YooAsset 内置资源复制机制（`DefaultYooFolderName=package` + `BuildinFileCopyOption`）保持不变，行为无任何回归。

### 注意事项

- YooAsset 内置资源复制目标仍由 `YooAssetSettings.asset` 的 `DefaultYooFolderName` 决定，与 `UpdateSetting` 无关。
- 若未来需要「打出 Player 后把 StreamingAssets 再复制到 Player 目录」的能力，需另行实现并校正默认路径（现走 `Releases/Windows/build` + Inno Setup 路线，原默认值 `../../Builds/Unity_Data/StreamingAssets` 已不适用）。

### 关键文件

- `Assets/TEngine/Runtime/Core/UpdateSetting.cs`
- `Assets/TEngine/Settings/UpdateSetting.asset`

### 相关记录

- `UnityProject/conversation-summaries/code-research/2026-08-22-updatesetting-buildaddress-yooasset-research.md`

## 统一产物目录到 Releases/ 与 InnoSetup 集成

### 背景

原仓库存在两套并行、互不相交的打包产物目录约定：`ReleaseTools`/`BuildPipelineWindow` 体系默认输出到 `UnityProject/Output/`（AB→`Output/Bundles`、Player→`Output/Player/{平台}`、发布整理→`Output/Publish/{项目名}/{平台}/{包名}`）；而独立的 `FullReleaseBuilder` 脚本输出到 `UnityProject/Releases/`，且自行重复实现了一遍 YooAsset 构建（与 ReleaseTools 的 `BuildInternalWithConfig` 逻辑重复并不同步，连 AB 输出根都不同），还以全局命名空间落在 `Assets/Editor/Build/` 下，跨程序集引用不便。`setup.iss` 也从不入库，一键打包实际跑不起来。

### 目录结构

所有构建产物统一平铺到 `UnityProject/Releases/` 下：

```
Releases/
├── Bundles/                       # yooasset 资源输出根（内部由 YooAsset 拼 {平台}/{包名}/{版本}/）
├── Windows/
│   ├── setup.iss                  # InnoSetup 脚本（用户自行放入）
│   ├── build/                     # Unity Player 产物（<productName>.exe + _Data/）
│   └── setup/                     # InnoSetup ISCC 编译输出的安装包
├── Linux/
│   └── build/                     # Unity Player 产物（安装包方式 TBD）
└── Publish/                       # 发布整理产物（内部 {平台}/{包名}/）
```

仅 Windows/Linux 的 Player 原先归 `Releases/{平台}/build/`；2026-09-22 起扩展到全部平台（见「Player 输出路径统一为项目根相对路径」）。

### 改动摘要

- `BuildConfig` 的 `OutputRoot`/`PublishRoot` 默认值由 `./Output/Bundles/`、`./Output/Publish/` 改为 `./Releases/Bundles/`、`./Releases/Publish/`；`BuildPipelineSetting`、`BuildPipelineWindow` 常量与 `ReleaseTools` 回退默认值、`MenuItem` 预设路径同步。
- `BuildConfig.GetDefaultPlayerOutputPath`：Windows→`Releases/Windows/build/<name>.exe`，Linux→`Releases/Linux/build/<name>`；其它平台分支保持 `Output/Player/{平台}/`。
- `ReleaseTools.PublishBuiltPackage` 去掉 `{项目名}` 一层，发布目录扁平化为 `Releases/Publish/{平台}/{包名}/`；窗口发布预览文本同步去项目名。
- 已入库 `BuildPipelineSetting.asset` 的旧 `Output/` 路径自动迁移到 `Releases/`：扩展 `LoadFromSetting` 的 legacy 判定，把 `./Output/Bundles/`、`./Output/Publish/`、`Output/Player/` 前缀也纳入迁移（保留更早的 `./Builds/`、`./Publish/` 历史兼容）。
- `FullReleaseBuilder` 迁移到 `Assets/TEngine/Editor/ReleaseTools/InnoSetupBuilder.cs`，纳入 `TEngine` 命名空间；删除其重复的 YooAsset 构建实现，仅保留 InnoSetup 专属逻辑（`FindIscc`/`CompileSetup`/`GetIssDefine`/`SyncIssDefines`），AB 与 Player 构建复用 `ReleaseTools.BuildWithConfig`。
- `FindIscc` 去除硬编码 `D:\Program Files\...`，改为注册表 `HKLM\SOFTWARE\...\Inno Setup <ver>` → PATH → ProgramFiles 三级查找。
- 新增 `IsccPath` 字段与 UI「ISCC 路径」输入框（浏览/打开），作为自动查找失败的兜底；`InnoSetupBuilder.ResolveIscc` 优先用用户指定路径，其次自动查找，并在窗口显示「ISCC 状态」只读指示。
- `BuildConfig`/`BuildPipelineSetting`/`BuildPipelineWindow` 新增 `BuildInstaller` + `InstallerVersion` 字段与 UI（「InnoSetup 安装包」分组，仅 Windows Player 下显示）；`ExecuteBuild` 在 Player 构建成功后按需调用 `InnoSetupBuilder.BuildInstaller` 回写 iss 并编译安装包。
- 删除独立窗口 `FullReleaseBuilderWindow` 及菜单 `Build/一键出安装包`，InnoSetup 步骤并入 `Build/打包工具窗口` 的「一键构建 (AB + Player)」流程。
- `.gitignore` 补 `Releases/` 产物忽略（`/Releases/Bundles/`、`/Releases/*/build/`、`/Releases/*/setup/`、`/Releases/Publish/`），保留 `setup.iss` 可跟踪；删去已废弃的 `/Publish/`，保留 `/Output/`（其它平台 Player 仍用）。

### 注意事项

- `setup.iss` 需用户自行放入 `Releases/Windows/setup.iss` 后 InnoSetup 流程才可用；缺失时 `InnoSetupBuilder.BuildInstaller` 抛 `FileNotFoundException` 并提示路径。
- `setup.iss` 的 `OutputDir` 需指向 `Releases/Windows/setup`，`Source` 需指向 `Releases/Windows/build`（脚本内容由用户维护，本工具回写 `MyAppName`/`MyAppVersion`/`MyAppPublisher`/`MyAppExeName`/`MyAppPassword`/`BrandWatermark` 六项，`MyAppId` 不回写，详见下文「iss 变量输入补全」）。
- Linux 安装包方案当时待定，仅建好 `Releases/Linux/build/` 的 Player 输出（2026-10-29 起已由 `Releases/Linux/` 下的 debkit 落地，见下文「Linux debkit 安装包」一节）。
- YooAsset 内置资源复制链路（`BuildinFileRoot = GetStreamingAssetsRoot()` → `Assets/StreamingAssets/package/`）不受影响，与 `OutputRoot` 相互独立。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/BuildConfig.cs`
- `Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineSetting.cs`
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`
- `Assets/TEngine/Editor/ReleaseTools/InnoSetupBuilder.cs`（新增，由 `Assets/Editor/Build/windows/FullReleaseBuilder.cs` 迁移重构）
- `UnityProject/.gitignore`

## iss 变量输入补全

### 背景

`setup.iss` 顶部用 `#define` 暴露了一组安装包元信息（应用名、版本、发布者、exe 名、AppId、安装密码、水印），并注释声明「打包工具构建时按窗口参数回写」。但 InnoSetup 集成初版只在窗口暴露了「安装包版本」「ISCC 路径」两项，`SyncIssDefines` 实际只回写 `MyAppExeName`/`MyAppVersion`；应用名、发布者、安装密码、水印等始终停留在 iss 模板写死的占位值（如「我的软件」「我的公司」），打出安装包后还得手动改 iss 再编译。本次把这部分变量补成窗口输入字段，让一键出包即出即用。

### 改动摘要

- `InnoSetupBuilder` 新增 `IssInstallerConfig` 结构承载窗口侧输入（`AppName`/`InstallerVersion`/`Publisher`/`ExeName`/`Password`/`Watermark`），`BuildInstaller` 改为接收该结构。
- `SyncIssDefines` 回写范围由 2 项扩展到 6 项：`MyAppName`/`MyAppPublisher`/`MyAppPassword`/`BrandWatermark` 与既有的 `MyAppExeName`/`MyAppVersion`（版本为空时沿用 iss 现值不回写，避免清空版本号）。
- **`MyAppId` 不回写**，始终以 `setup.iss` 文件内手填值为准——它决定升级覆盖 vs 并存的安装包身份，需稳定不随窗口参数漂移；iss 顶部注释同步标注此约束。
- `BuildConfig`/`BuildPipelineSetting` 新增 4 个持久化字段 `InstallerAppName`/`InstallerPublisher`/`InstallerPassword`/`InstallerWatermark`；默认值：应用名取 `PlayerSettings.productName`、发布者取 `PlayerSettings.companyName`、密码默认空、水印默认随发布者（为空时运行时回退用发布者值）。
- 打包窗口「安装包配置」tab 拆为两个 BoxGroup：**InnoSetup 安装包**（开关、版本、应用名、发布者、安装密码、发布者水印）与 **ISCC 编译**（ISCC 路径+浏览/打开、ISCC 状态、iss 脚本、安装包输出预览、构建按钮），参数与工具链分离；4 个新字段经 `LoadFromSetting`/`SaveSettings`/`ApplyConfigToFields`/`CreateConfig` 全链路同步，首次为空时从 `PlayerSettings` 补默认值并持久化。
- **新增软件英文名**（2026-08-24）：`setup.iss` 新增 `#define MyAppEnglishName`，`GetDefaultDir` 默认安装目录改用英文名而非中文 `MyAppName`（中文名仍用于显示/图标/安装包文件名）；`IssInstallerConfig` 增加 `AppEnglishName` 并回写，为空时回退用 `AppName`；`BuildConfig`/`BuildPipelineSetting`/`BuildPipelineWindow` 新增 `InstallerAppEnglishName` 字段与「软件英文名」UI（默认取 `PlayerSettings.productName`），全链路同步。

### 使用方式

在「打包工具窗口 → 安装包配置」tab 勾选「构建安装包」后：

- **应用名称**：填软件中文名（如「我的软件」），回写 `MyAppName`，影响开始菜单组、桌面/启动项图标名、安装包文件名（不再影响安装目录）。
- **软件英文名**：回写 `MyAppEnglishName`，**仅用于默认安装目录**（`DefaultDirName`→`GetDefaultDir`），中文名含非 ASCII 字符会污染路径，故目录改用英文名；为空时回退用「应用名称」。默认取 `PlayerSettings.productName`。
- **发布者**：回写 `MyAppPublisher`，仅用于安装向导显示（不影响路径）。
- **安装密码**：留空表示不加密；填入后 iss 的 `#if MyAppPassword != ""` 自动启用 `Password`+`Encryption`。
- **发布者水印**：安装向导左下角灰色文字，回写 `BrandWatermark`；留空时回退用「发布者」值。
- **AppId**：直接改 `Releases/Windows/setup.iss` 的 `#define MyAppId`，窗口不提供入口。

### 注意事项

- `MyAppId` 改动会影响旧版升级覆盖（同 AppId 覆盖、不同 AppId 并存），首次部署需在 iss 里填稳定值，勿随手改。
- 密码以明文写入 iss（Inno Setup 本身如此），iss 已入库则密码会随仓库泄露，敏感场景注意仓库可见范围。
- 老工程升级到本版后，`BuildPipelineSetting.asset` 无新字段，首次打开窗口会自动从 `PlayerSettings` 补应用名/发布者并保存；密码、水印默认空，需按需填写。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/InnoSetupBuilder.cs`（`IssInstallerConfig`、`BuildInstaller`、`SyncIssDefines`）
- `Assets/TEngine/Editor/ReleaseTools/BuildConfig.cs`（4 字段 + `CreateDefault` 默认值）
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineSetting.cs`（4 字段 + `ApplyDefaults`）
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`（4 个 UI 字段 + 双 Box 分区 + 全链路同步 + `ExecuteInstallerBuild` 组装 `IssInstallerConfig`）
- `Releases/Windows/setup.iss`（注释更新回写清单与 `MyAppId` 约束）

### 相关记录

- `UnityProject/conversation-summaries/2026-08-23-releases-unify-innosetup-integration-summary.md`

## Inno Setup 模板分离与构建可靠性增强

### 背景

原流程会直接回写受版本控制的 `setup.iss`，项目参数和安装密码容易污染框架模板；同时 AssetBundle 或 Player 构建失败后，安装包阶段可能继续使用旧产物。ISCC 失败时 stderr 管道和进度条清理也不完整，存在编辑器长时间卡住的风险。

### 改动摘要

- `Releases/Windows/setup.iss` 固定作为版本管理模板，构建面板不再修改它。
- 面板首次打开时自动从模板创建忽略版本管理的 `setup.generated.iss`；实际参数和密码只同步到生成脚本，ISCC 也只编译生成脚本。
- Inno Setup 页显示模板路径、实际编译脚本、生成状态和最后修改时间，并提供“打开模板”“打开生成脚本”“从模板重新生成”操作。
- `BuildWithConfig` 和 Player 构建返回明确成功状态；AssetBundle 或 Player 失败时立即阻断安装包阶段，避免打入旧产物。
- 安装包编译前校验固定输入目录 `Releases/Windows/build`、目录内容和主 EXE。
- Player 输出路径增加“规范化路径”，只替换平台目录段并保留后续子目录和文件名。
- ISCC stdout/stderr 改为并行读取，增加十分钟超时，并在所有异常路径通过 `finally` 清理 Unity 进度条。
- Windows64 模板增加 `ArchitecturesAllowed=x64compatible`；旧版本卸载器返回失败或等待超时时中止安装，不再兜底删除整个 `{app}`。
- 保留 `BuildPipelineSetting.asset` 中的安装密码持久化，也保留模板里的分卷配置，由实际项目按需修改。

### 使用方式

打开构建面板后，`setup.generated.iss` 不存在时会自动生成。日常修改应用名、版本、发布者、密码和水印后直接构建即可；需要继承最新模板结构时，点击“从模板重新生成”，确认后覆盖生成脚本并重新应用面板参数。

### 注意事项

- `MyAppId` 仍直接维护在模板中，不由面板覆盖。
- `setup.generated.iss` 可供实际项目手工定制；普通打开面板和普通构建不会用模板覆盖它。
- Inno Setup 输入目录继续固定为 `Releases/Windows/build`，一键安装包要求 Windows Player 输出与该约定一致。
- `DiskSpanning`、`DiskSliceSize` 和 `SlicesPerDisk` 等分卷设置继续由模板维护。

### 关键文件

- `UnityProject/Assets/TEngine/Editor/ReleaseTools/InnoSetupBuilder.cs`
- `UnityProject/Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`
- `UnityProject/Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`
- `UnityProject/Releases/Windows/setup.iss`
- `UnityProject/.gitignore`

### 相关记录

- `UnityProject/conversation-summaries/2026-08-24-innosetup-build-hardening-plan.md`

## 安装包版本统一与 iss 参数提取回填

### 背景

安装包版本原先是窗口里的独立覆盖字段，与工程版本号脱节，容易出现「Player 一个版本、安装包另一个版本」的错位；iss 脚本参数此前只支持面板 → 脚本单向回写，手工改过脚本后无法把改动带回面板。

### 改动摘要

- `UpdateSetting` 新增 `Version` 字段与 `GetVersion()`，改动时同步写入 `PlayerSettings.bundleVersion`（Project Settings 的 TEngine/UpdateSettings 页可见）。
- 安装包「安装包版本」取消独立覆盖，固定取 `UpdateSetting.Version`，由 `InnoSetupBuilder.ResolveInstallerVersion()` 回写 iss 的 `MyAppVersion`；窗口只保留一行只读显示，`BuildConfig`/`BuildPipelineSetting`/`CLIBridge`/BuildCLI 表单中的 `InstallerVersion` 字段与持久化配置一并移除。
- 「安装包配置」InnoSetup 安装包区新增「提取来源 + 从脚本提取」：来源可选模板 `setup.iss` 或实际编译脚本 `setup.generated.iss`，解析 `#define` 值并弹出差异预览，确认后回填应用名称/软件英文名/发布者/安装密码/发布者水印五个字段；缺失或重复的键不阻断提取、逐条警告并跳过。该项为「多配置档案按所选脚本回填」铺路。

### 关键文件

- `UnityProject/Assets/TEngine/Editor/ReleaseTools/InnoSetupBuilder.cs`
- `UnityProject/Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`
- `UnityProject/Assets/TEngine/Runtime/Core/UpdateSetting.cs`

## Linux debkit 安装包（WSL 一键打 deb）

### 背景

Linux Player 产物原先只有裸目录，缺少与 Windows Inno Setup 对应的安装包形态：无开始菜单项、无桌面快捷方式，卸载与开机自启无从谈起。

### 改动摘要

- 新增 `Releases/Linux/` 下的 debkit：`debkit.sh` 唯一入口 + `lib/`（common/icons/wizard/progress）+ `templates/`（launcher/appctl/desktop/postinst/prerm/postrm）+ `appConfigs/` 配置示例 + README/NOTES。把 Unity Linux Player 目录封装成 `.deb`，装完自带开始菜单项、桌面快捷方式、可开关的开机自启、画质档位与图形接口切换。
- 打包窗口「安装包配置」平台选 Linux 后，debkit 面板新增 WSL 发行版下拉：调 `wsl.exe -l -v` 探测（UTF-16LE 解码、缓存 10 分钟），带「刷新列表」按钮。
- 新增「构建安装包」按钮：写 `appConfigs/<包名>.conf` 后在选定发行版里执行 `debkit.sh`，stdout/stderr 分帧回显到构建日志，结束后校验并报出 `output/<包名>_<版本>_<架构>.deb` 路径与体积；「快速构建」的 Linux 安装包阶段改走同一条执行链路，不再只打印提示。
- 打包命令同时给出 Windows 侧（`wsl.exe -d ... -- bash -lc`）与 WSL 内两种形态，复制按钮复制前者；补 WSL↔Windows 路径互转与产物路径校验；源目录缺失时提示先构建 Linux Player。
- `.gitattributes` 补 `*.sh` / `*.in` / `*.conf` 的 `eol=lf`（CRLF 会破坏脚本与配置），`.gitignore` 忽略 debkit 的 `output/` 与 `work/` 运行产物。

### 使用方式

面板路径：`Build/打包工具窗口 → 安装包配置 → 平台选择 Linux`。选发行版、填好 debkit 参数后点「构建安装包」；命令行走 BuildCLI 的 `buildLinuxInstaller` 动作。debkit 自身用法见 `Releases/Linux/` 内的 README 与 NOTES。

### 注意事项

- 需要本机已安装 WSL 且至少一个发行版；debkit 在 WSL 内执行，依赖发行版自带的打包基础工具。
- 打包输入是 `Releases/Linux/build/` 的 Linux Player 产物，目录缺失时先构建 Linux Player。
- `appConfigs/*.conf` 是唯一变体来源；conf 里的手工改动会被「写入配置」按当前面板字段覆盖，改字段前先「从配置回读」。

### 关键文件

- `UnityProject/Releases/Linux/debkit.sh`、`UnityProject/Releases/Linux/lib/`、`UnityProject/Releases/Linux/templates/`、`UnityProject/Releases/Linux/appConfigs/example.conf`
- `UnityProject/Assets/TEngine/Editor/ReleaseTools/DebkitConfig.cs`
- `UnityProject/Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`

## 安装包多配置档案（Windows 多 iss / Linux 多 conf）

### 背景

此前 Windows 只有一份 `setup.generated.iss`、Linux conf 文件名被包名绑定，一套工程无法同时维护多份安装包变体（不同客户/渠道的应用名、密码、水印），差异只能靠构建前来回手改。

### 改动摘要

- 原则：**文件即变体，模板只读**。两平台各自用原生文件格式承载变体，工具只负责「选哪一份 + 编译」，差异直接 `git diff` 对应文件即可。
- Windows：`setup.iss` 保留为唯一模板，构建过程永不回写；每份配置对应一份编辑脚本 `setup.<配置名>.iss`（默认配置名 `generated`，与历史 `setup.generated.iss` 一致、无需迁移）。面板「iss 配置」切换后按落盘脚本回填 6 项 `#define`，构建只回写所选脚本。
- Linux：`appConfigs/*.conf` 即变体，写入 / 回读 / 预览 / WSL 打包全部作用于所选 conf，实际执行为 `debkit.sh -c appConfigs/<配置名>.conf`。
- 两平台均新增「从模板创建」：弹窗填配置名即生成并切换。Windows 以 `setup.iss` 为模板生成 `setup.<配置名>.iss`（同名只切换、不覆盖）；Linux 以 `example.conf` 键集为模板、用面板字段生成 `appConfigs/<配置名>.conf`（同名先确认覆盖）。
- `BuildConfig`/`BuildPipelineSetting` 新增 `InstallerIssScript`（存配置名）/ `DebkitConfFile` 持久化字段；未选择时分别回退默认配置 `generated` 与 `<包名>.conf`，与旧行为一致。
- BuildCLI：新增 `installerIssScript` / `debkitConfFile` / `debkitDistro` 三字段（随预设与 `_last_session` 保存）与 `buildLinuxInstaller` 动作，CLI 增加 `--iss-script` / `--debkit-conf` / `--debkit-distro` 参数。

### 使用方式

新增变体：面板「从模板创建」填配置名生成，或手工放一份同名文件；删除变体 = 删除文件。命令行示例：

```powershell
python -m tengine_build --no-gui run --action buildInstaller --iss-script customer-a
python -m tengine_build --no-gui run --action buildLinuxInstaller --debkit-conf example.conf --debkit-distro ai-dev
```

### 注意事项

- `MyAppId` 仍只在脚本中手工维护、不由面板覆盖；切换变体后先按所选脚本载入参数再回写，避免抹掉该变体自带的身份信息。
- iss/conf 均不做继承或 include 合成，也不支持跨平台共用一份变体定义与批量矩阵出包。
- Windows 侧一切写入仍只落在 `setup.<配置名>.iss` 编辑脚本，「模板不回写」的不变量保持不变。

### 关键文件

- `UnityProject/Assets/TEngine/Editor/ReleaseTools/InnoSetupBuilder.cs`（`ListIssConfigs` / `SelectIssConfig` / `GetIssFileName` / `BuildInstaller` 按所选配置参数化）
- `UnityProject/Assets/TEngine/Editor/ReleaseTools/DebkitConfig.cs`（`ListConfFiles` / `GetConfPathByFile` / `WriteConfig` / `BuildWslCommand`）
- `UnityProject/Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`、`BuildConfig.cs`、`BuildPipelineSetting.cs`、`CLIBridge.cs`
- `UnityProject/BuildCLI/tengine_build/`（app / cli / config_store / dto）

### 相关记录

- `UnityProject/.plans/2026-10-30-installer-profiles-multi-config.md`（方案归档，含命名定案与验证记录）

## 资源清单加密（Manifest Encryption）

### 背景

YooAsset 3.x 的资源清单（Manifest）默认是明文二进制，包含全部资源路径、依赖关系、Hash 和 Bundle 元数据，是离线包里最先被抓取的高价值元数据。YooAsset 原生提供 `IManifestEncryptor` / `IManifestDecryptor` 两个对称接口，但 fork 之前未接入运行时解密链路，构建端选了加密器也会因运行时缺解密器导致清单加载失败。

Bundle 加密与清单加密在 fork 中独立配置：Bundle 加密按 `RuntimePackageEntry.EncryptionType` 走 `FileOffSet`/`FileStream`/`ChaCha20` 三档，清单加密固定为 ChaCha20，密钥与 Bundle 隔离，避免从清单解密链路逆向到 Bundle 密钥。

### 改动摘要

- `RuntimePackageEntry` 新增 `bool ManifestEncrypted`（per-package，默认 false，向后兼容）。
- 清单加密固定为 ChaCha20（RFC 7539），算法不暴露为枚举，未来更换算法为 breaking change。
- 新增 `ManifestChaCha20KeyConfig`（`CryptoKeyConfig<T>` 子类，32B key + 12B nonce 单资产承载），密钥资产路径 `Resources/EncryptConfigs/ManifestChaCha20KeyConfig.asset`，与 Bundle 用的 `ChaCha20KeyConfig` 独立。
- 新增 `ManifestChaCha20Encryptor` / `ManifestChaCha20Decryptor`，复用 `ChaCha20Util`，不引入新加密实现。
- `ResourceModule` 四个 `Create*FileSystemParameters`（Builtin/Sandbox/WebServer/WebNetwork）及微信小游戏分支统一经 `AddManifestDecryptor` 按 `ManifestEncrypted` 注入 `IManifestDecryptor`。
- `ReleaseTools` 构建端按 `ManifestEncrypted` 同时设置 `BuildParameters.ManifestEncryptor` 与 `ManifestDecryptor`：前者用于序列化加密清单，后者供 `TaskCreateCatalog` 反序列化生成首包 Catalog（缺解密器会导致 Catalog 生成时 `FileMagic` 校验失败）。
- `NormalizeRuntimePackageEntry` 同步 `ManifestEncrypted` 字段。

### 使用方式

在 `UpdateSetting` 的 `RuntimePackages` 列表中，对需要清单加密的资源包勾选 `ManifestEncrypted`。首次启用时编辑器会自动创建 `ManifestChaCha20KeyConfig.asset` 并生成随机密钥；如需自定义密钥，在 Project 视图选中该资产，用 Inspector 的 Hex 输入框或「重新生成密钥」按钮修改。

Editor 模拟模式（`EditorSimulateMode`）不经过真实构建清单，清单加密对它不生效，与 Bundle 加密在 EditorSimulate 下的行为一致。

### 注意事项

- 修改密钥或 nonce 后必须重新构建资源，并清理 StreamingAssets、沙盒缓存和远端旧版本，旧加密清单不能与新密钥混用。
- `ManifestEncrypted` 是 per-package 配置：可以为 `CodePackage` 启用而对 `DefaultPackage` 关闭，互不影响。
- 清单加密不与 Bundle 加密联动：一个包可以 Bundle 用 `None` 而清单用 ChaCha20，反之亦可。
- 算法更换（如换 AES-GCM）属于 breaking change，不做运行时自动识别或兼容迁移——清单版本与 Bundle 版本绑定，不存在线上旧清单需兼容的场景。

### 关键文件

- `Assets/TEngine/Runtime/Core/UpdateSetting.cs`（`RuntimePackageEntry.ManifestEncrypted`、`NormalizeRuntimePackageEntry`）
- `Assets/TEngine/Runtime/Module/ResourceModule/Crypto/ManifestChaCha20KeyConfig.cs`
- `Assets/TEngine/Runtime/Module/ResourceModule/ResourceModule.ManifestCrypto.cs`（`ManifestChaCha20Encryptor`/`Decryptor`）
- `Assets/TEngine/Runtime/Module/ResourceModule/ResourceModule.cs`（`AddManifestDecryptor`、`GetManifestEncrypted`、四个 `Create*FileSystemParameters`）
- `Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`（构建端注入）

### 相关记录

- `UnityProject/conversation-summaries/2026-08-30-yooasset-manifest-encryption-summary.md`

## Player 输出路径统一为项目根相对路径并归一到 Releases/

### 背景

原先仅 Windows/Linux 的 Player 归 `Releases/{平台}/build/`，Android/iOS/MacOS/WebGL 仍走 `Output/Player/{平台}/`，两套目录并存；且默认路径用 `Application.dataPath + "/../..."` 拼绝对路径，序列化进配置后跨机器不可移植。

### 改动摘要

- `BuildConfig.GetDefaultPlayerOutputPath` 所有平台分支统一为项目根相对路径（`./` 前缀），全部归到 `Releases/{平台}/build/`：Windows/Linux/MacOS 为可执行文件路径，Android 为 apk，iOS 为 XCode 工程目录，WebGL 为目录。
- `ReleaseTools` 构建 Player 前将相对路径统一转绝对路径（`Path.GetFullPath` + `Application.dataPath/..`），`BuildPipeline.BuildPlayer` 入参不受影响。
- 旧 `Output/Player/` 前缀路径沿用既有 legacy 迁移逻辑，打开窗口时自动迁移到 `Releases/{平台}/build/`。
- `.gitignore` 中 `/Output/` 注释更新为历史残留说明。

### 注意事项

- 一键构建安装包不再强制 Windows Player 使用默认路径：按配置解析 exe 与构建目录，并把生成 iss 的 `[Files] Source` 同步到实际路径（默认路径仍写 `build\*`）；构建目标不是 Windows 时回退默认 Windows 路径。平台不符或前置构建失败时，拦截信息同时输出到 Console。
- 手填的绝对路径（`Path.IsPathRooted`）保持原样使用，不做转换。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/BuildConfig.cs`
- `Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`
- `UnityProject/.gitignore`

## 打包工具操作区分区重构

### 背景

原「操作」分组把构建、打开目录、热更 DLL、设置、构建日志十几个按钮堆在一组，主次不清。

### 改动摘要

- 「操作」拆为五个独立分区：「构建」（构建 AB / 一键构建 / 一键构建安装包 / 构建 Player / 仅执行发布整理）、「打开目录」（AB 输出 / Player 输出 / 发布目录）、「热更DLL」（编译拷贝 / 同步 AOT 清单 / 拷贝 AOT DLL）、「设置」（刷新设置 / 重置默认）、「构建日志」（独立折叠区）。
- 新增「打开 AB 输出目录」「打开 Player 输出目录」按钮；Player 输出目录按钮仅勾选构建 Player 时显示，目录不存在时仅告警。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`

## 打包窗口清单加密开关

### 背景

`RuntimePackageEntry.ManifestEncrypted` 此前只能在 `UpdateSetting` Inspector 中修改，打包窗口的资源包表格没有对应列，容易漏配。

### 改动摘要

- 资源包表格（`RuntimePackageView`）新增「清单加密」列，直接编辑 `ManifestEncrypted` 并随 `CreateConfig`/窗口视图双向同步。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`

## 加密密钥配置按用途重命名

### 背景

Bundle 用密钥原名 `ChaCha20KeyConfig` / `XorKeyConfig`，与清单用 `ManifestChaCha20KeyConfig` 命名不对称，容易误解为全局通用密钥。

### 改动摘要

- `ChaCha20KeyConfig` → `BundleChaCha20KeyConfig`、`XorKeyConfig` → `BundleXorKeyConfig`，密钥资产同步重命名。
- `ResourceModule.Services` 等引用处同步更新；密钥内容不变，已生成密钥的工程重命名后无需重新打包。

### 关键文件

- `Assets/TEngine/Runtime/Module/ResourceModule/Crypto/BundleChaCha20KeyConfig.cs`
- `Assets/TEngine/Runtime/Module/ResourceModule/Crypto/BundleXorKeyConfig.cs`
- `Assets/TEngine/Runtime/Module/ResourceModule/ResourceModule.Services.cs`

## 加密密钥从 Resources 搬到代码常量（KeyStore）

### 背景

密钥原以 ScriptableObject `.asset` 存放在 `Resources/EncryptConfigs/`，打包后明文进入 `resources.assets`，任何 ResourceBrowser 工具可直接提取。Obfuz 混淆的是 DLL 代码，对资源文件中的明文密钥无保护效果。

### 改动摘要

- 新增运行时程序集 `TEngine.CryptoKeys`（`Assets/TEngine/CryptoKeys/`），内含 `KeyStore` 静态类，密钥以 `public static readonly byte[]` 代码常量存储，编入 DLL 后可被 Obfuz `FieldEncrypt` 加密。
- 密钥配置类（`CryptoKeyConfig<T>` 基类 + `BundleChaCha20KeyConfig` / `BundleXorKeyConfig` / `ManifestChaCha20KeyConfig`）从 `TEngine.Runtime` 搬到 Editor only 程序集 `TEngine.CryptoKeys.Editor`（`Assets/TEngine/Editor/CryptoKeys/`），`.asset` 文件搬到 `Assets/TEngine/Editor/CryptoKeys/EncryptConfigs/`。
- `Resources/EncryptConfigs/` 目录删除，密钥不再随 `Resources` 打入运行时包。
- `ResourceModule.Services.cs` 和 `ResourceModule.ManifestCrypto.cs` 中所有 `XxxKeyConfig.Instance.key` 改为 `KeyStore.XxxKey`，不再引用任何 ScriptableObject 密钥类。
- `CryptoUtils` 精简为运行时校验工具（`ValidateKey` / `IsEmpty`），`GenerateRandomBytes` 和 `ResourceConfigFolder` 移到 Editor 基类。
- `TEngine.Runtime.asmdef` 追加引用 `TEngine.CryptoKeys`。

### 使用方式

1. 菜单 `Build/加密密钥配置` 打开面板，编辑或重新生成密钥。
2. 切到「烘焙」页，点「烘焙密钥到代码」，将 `.asset` 中的密钥值写入 `KeyStore.cs`。
3. 重新打包资源（使新密钥生效于 Bundle/Manifest）。
4. 构建玩家（Obfuz 在构建时加密 DLL 中的密钥字段）。

烘焙面板会对比 Asset 与 Code 中的密钥值，显示「已烘焙」「全零」「不一致」状态。

### 注意事项

- **修改密钥后必须重新烘焙并重新打包资源**，否则运行时解密用的密钥与 Bundle/Manifest 加密端不一致。
- `KeyStore` 中全零占位符是初始状态，烘焙前运行时会因 `CryptoUtils.ValidateKey` 校验失败而抛异常。
- Obfuz 配置：`assembliesToObfuscate` 需追加 `TEngine.CryptoKeys`，`FieldEncrypt` Pass 需开启，可在 `fieldEncryptSettings.ruleFiles` 中加 XML 规则只加密 `KeyStore` 类的字段。
- `.asset` 文件仅在 Editor 下使用，不会打入运行时包（Editor only 程序集 + 非 Resources 路径）。

### 关键文件

- `Assets/TEngine/CryptoKeys/TEngine.CryptoKeys.asmdef`
- `Assets/TEngine/CryptoKeys/KeyStore.cs`
- `Assets/TEngine/Editor/CryptoKeys/TEngine.CryptoKeys.Editor.asmdef`
- `Assets/TEngine/Editor/CryptoKeys/CryptoKeyConfig.cs`
- `Assets/TEngine/Editor/CryptoKeys/BundleChaCha20KeyConfig.cs`
- `Assets/TEngine/Editor/CryptoKeys/BundleXorKeyConfig.cs`
- `Assets/TEngine/Editor/CryptoKeys/ManifestChaCha20KeyConfig.cs`
- `Assets/TEngine/Editor/CryptoKeys/CryptoKeyConfigWindow.cs`
- `Assets/TEngine/Runtime/Module/ResourceModule/ResourceModule.Services.cs`
- `Assets/TEngine/Runtime/Module/ResourceModule/ResourceModule.ManifestCrypto.cs`
- `Assets/TEngine/Runtime/Module/ResourceModule/Crypto/CryptoUtils.cs`
- `Assets/TEngine/Runtime/TEngine.Runtime.asmdef`

## 构建输出目录生成 BuiltinCatalog

### 背景

`OfflinePlayMode` 需要 `BuiltinCatalog` 文件，但 YooAsset 只在构建内置包（拷贝到 StreamingAssets）时生成；直接把 AB 输出目录复制到目标机器做离线加载时缺 Catalog 无法使用。

### 改动摘要

- 新增 `Editor/YooAssetCustom/CatalogOutputHelper.cs` 与友元程序集 `YooAsset.Custom.Editor`（需 YooAsset 3.0.6+ 的 InternalsVisibleTo 声明），直接调用 YooAsset internal 的 `BuiltinCatalogHelper.CreateFile`。
- 打包窗口「高级」页新增「在构建输出目录生成 Catalog」开关（`BuildConfig.GenerateCatalogInOutput`，默认关闭，随 `BuildPipelineSetting` 持久化）。
- 构建成功后按开关在 AB 输出目录额外生成 `BuiltinCatalog.bytes` + `BuiltinCatalog.json`；清单加密时自动传入 `ManifestChaCha20Decryptor`。
- `TEngine.Editor.asmdef` 增加 `YooAsset.Custom.Editor` 引用。

### 使用方式

勾选开关后正常构建 AB，输出目录（`Releases/Bundles/{平台}/{包名}/{版本}/`）即含 `BuiltinCatalog.bytes/json`，整目录复制到目标机器可直接用于 `OfflinePlayMode`。

### 注意事项

- 依赖 YooAsset 3.0.6+ 的友元程序集声明，降级 YooAsset 会编译失败。
- 开关只影响输出目录的额外产物，不影响 StreamingAssets 内置包的 Catalog 生成。

### 关键文件

- `Assets/TEngine/Editor/YooAssetCustom/CatalogOutputHelper.cs`
- `Assets/TEngine/Editor/YooAssetCustom/YooAsset.Custom.Editor.asmdef`
- `Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`

## BuildCLI：仓库外置 Python GUI 构建工具

### 背景

打包窗口只能在打开的 Unity Editor 内操作；切平台要经历整窗 domain reload，长构建占住编辑器，也无法在无显示环境（CI）出包。需要一个不依赖编辑器窗口的命令行/GUI 构建入口，且构建逻辑不另起炉灶——与打包窗口共用同一套 `ReleaseTools` 链路，避免两套实现漂移。

### 改动摘要

- 新增 `UnityProject/BuildCLI/`（Python 3.10+，PySide6 GUI，随项目目录走）：
  - `tengine_build/app.py`：PySide6 主窗口，三个 Tab（快速构建 / 发布与Player / 高级）+ 实时日志面板 + 9 个构建动作按钮；顶栏可配置项目目录与 `Unity.exe` 路径（目录联动校验、按项目版本自动定位匹配的编辑器）。
  - `tengine_build/cli.py`：`--no-gui` 纯命令行模式（`run --action buildAb --target Android --preset 名字`），适合 CI。
  - `tengine_build/unity_runner.py`：Unity batchmode 进程管理、日志 tail、`[TEngineCLI]` 哨兵 + 退出码双判定、取消。
  - `tengine_build/config_store.py`：预设 JSON + 会话快照；对 `BuildPipelineSetting.asset` / `UpdateSetting.asset` 只读解析（手写迷你 UnityYAML 解析器），Python 侧绝不写 Unity 资产。
  - `tengine_build/unity_locator.py`：Unity Hub 配置 / 注册表 / 常见盘符 / 项目版本匹配多级定位 `Unity.exe`。
- Unity 侧仅新增一个薄入口 `Assets/TEngine/Editor/ReleaseTools/CLIBridge.cs`：`-executeMethod TEngine.CLIBridge.Run -tengineConfig=<json>`，JSON 字段与 GUI 表单一一对应，转换为 `BuildConfig` 后完全复用 `ReleaseTools.BuildWithConfig` / `BuildDLLCommand` 既有实现；batchmode 下以 `EditorApplication.Exit(0/1)` 回传结果。
- 支持 9 种 action：`build`（AB+可选 Player）、`buildAb`、`buildPlayer`、`publish`（发布整理）、`hotfixDll`、`generateAll`、`syncAotManifest`、`copyAotDll`、`switchPlatform`。
- 对齐打包窗口的版本号模式：统一/独立（PerPackage）联动切换；「从上次构建读取」扫描 `Releases/Bundles/{平台}/{包名}/` 下最新版本目录（与 `ReleaseTools.GetPackageVersionDirectories` 同源）。
- 构建留痕：每次执行在 `BuildCLI/logs/<时间戳>/` 落盘 `unity.log` + `build_request.json`，可导出比对。
- 仓库根旧 `BuildCLI/`（build_android.bat 等上游遗留脚本）保持原样不动。

### 批量执行（多步骤队列）

预设保持纯表单快照不动；新增独立的**批量任务**（`BuildCLI/batches/*.json`）记录有序动作队列 + 绑定预设（可选）：

```json
{
  "name": "first-package",
  "preset": "win-std",
  "steps": ["generateAll", "hotfixDll", "build", "publish"],
  "stopOnFailure": true
}
```

**分段合并执行**解决"多按钮逐步冷启动 Unity 太慢"的问题：`generateAll` / `switchPlatform` 会触发脚本重编译 + 域重载，中断 `-executeMethod` 执行流，故各自独立成一个 Unity 进程；其余动作合并到**同一进程内顺序执行**（CLIBridge 收到 `actions[]` 后循环调用 `Execute`，全部完成才 `Exit`）。

- 首包 `generateAll → hotfixDll → build → publish`：4 次冷启动 → **2 次**（`[generateAll] | [hotfixDll→build→publish]`）。
- 日常热更 `hotfixDll → buildAb → publish`：**1 次**。
- 同进程合并的白名单判断标准：该动作结束后当前 AppDomain 未被卸载重载。资源导入（含 `AssetDatabase.Refresh` 自动生成 .meta）不影响；只有变动脚本类资产（`.cs`/`.asmdef`/Plugins 下裸 `.dll`）才触发域重载。

实现要点：

- C# 侧 `CLIBridge.BuildRequestDTO` 新增 `actions` 列表，`Run()` 解析动作列表循环执行 `Execute`，失败即停；`BuildResultDTO` 新增 `steps`/`executedActions` 按步记录耗时与错误。单 `action` 请求向后兼容。
- Python 侧 `unity_runner.split_into_segments` 按域重载动作切分段；`BatchRun` 编排器逐段起进程、失败即停、进度/取消回调。
- GUI「批量执行」标签页：任务下拉 + `BatchStepsDialog` 步骤编辑器（左列可用动作双击添加、右列队列上移/下移/移除）+ ▶ 运行 + 横幅显示 `第 2/4 步：热更DLL（段 2/2）`。
- CLI：`--batch 名称` 加载任务队列，或可重复 `--action hotfixDll --action buildAb` 临时组队。

### 使用方式

```powershell
UnityProject\BuildCLI\build_gui.bat          # GUI（首次自动建 venv 装 PySide6）
python -m tengine_build --no-gui run --action buildAb --target StandaloneWindows64   # CI
```

### 注意事项

- batchmode 是独立 Unity 进程：**必须先关闭已打开的 Unity Editor**（Library 锁互斥），否则启动失败。
- Player 构建需要 GPU，batchmode 不加 `-nographics`。
- Python 侧配置（预设/会话）存 `BuildCLI/presets/*.json`，不回写 `BuildPipelineSetting.asset`；「从 Unity 窗口配置读取」为单向导入。
- 安装包已纳入 CLI：Windows 走 `buildInstaller` 动作（`--iss-script` 选 iss 配置），Linux 走 `buildLinuxInstaller` 动作（`--debkit-conf` / `--debkit-distro` 选 conf 与 WSL 发行版），三字段随预设与 `_last_session` 保存，见上文「安装包多配置档案」。
- `.venv/`、`logs/*`、`presets/_last_session.json` 已在 `BuildCLI/.gitignore` 中忽略。

### 关键文件

- `UnityProject/BuildCLI/tengine_build/`（app / cli / unity_runner / config_store / unity_locator / dto）
- `UnityProject/BuildCLI/batches/`（批量任务 JSON：有序动作队列 + 绑定预设，随仓库提交）
- `UnityProject/BuildCLI/build_gui.bat` / `build_gui.sh` / `requirements.txt` / `README.md`
- `Assets/TEngine/Editor/ReleaseTools/CLIBridge.cs`（新增，Unity 侧唯一入口）

## 安装包输出目录平台化

### 背景

Inno Setup 的产物目录此前写死在 `Releases/Windows/setup`：iss 模板里是相对路径 `OutputDir=setup`，`InnoSetupBuilder.InstallerOutputDir` 也是常量。多平台/多配置出包时所有安装包都堆在同一个 Windows 目录里，既没法把产物导到工程外的发布盘，也没法按平台分目录归档。本次把「安装包输出根目录 + 是否按平台分子目录」提升为可配置项，默认改为平台化的 `Releases/Installer/<平台>`。

### 改动摘要

- `BuildConfig` 新增 `DefaultInstallerOutputRoot = "./Releases/Installer/"`、`InstallerOutputRoot`、`InstallerPlatformSubfolder`（默认 `true`），`CreateDefault()` 带默认值；`BuildPipelineSetting` 同步两个持久化字段并纳入 `ApplyDefaults`。
- `ReleaseTools` 新增 `GetResolvedInstallerOutputRoot` / `GetInstallerPlatformOutputRoot` / `GetInstallerPlatformFolderName`：根目录留空回退历史 `Releases/Windows/setup`；非空时支持工程根相对路径与绝对路径，平台子目录名取 `Windows` / `Linux`（其余平台回落 `BuildTarget` 名）。
- `InnoSetupBuilder` 保留 `InstallerOutputDir` 作为历史默认，新增 `ResolveInstallerOutputDir(config)`；`BuildInstaller` 增加 `buildConfig` 参数，构建前先 `SyncIssOutputDir` 把 `OutputDir=` 改写成解析后的绝对路径（等于历史默认时仍写回 `setup`，模板缺该行时自动补在 `[Setup]` 段后），再创建目录并输出。
- 打包窗口「安装包配置」tab 新增 BoxGroup「安装包输出目录」：**输出根目录**（浏览 / 默认值 / 打开三个 InlineButton）、**按平台分子目录**开关（根目录留空时自动隐藏）；「安装包输出」预览与构建日志都改用解析结果。
- 「从模板重新生成」在覆盖生成脚本后立即同步一次 `OutputDir`，避免面板预览与实际构建不一致。
- `CLIBridge` 请求 DTO 新增 `installerOutputRoot` / `installerPlatformSubfolder`，安装包动作按请求组装临时 `BuildConfig`，`installerOutputPath` 回传解析后的目录。

### 使用方式

「打包工具窗口 → 安装包配置 → 安装包输出目录」：

- **输出根目录**：默认 `./Releases/Installer/`（相对工程根），也可填 `D:/BuildOut/Setup` 这类绝对路径；清空则完全回到旧行为 `Releases/Windows/setup`。
- **按平台分子目录**：开启时最终目录为 `<根目录>/Windows`、`<根目录>/Linux`；关闭时直接落在根目录。

解析结果对照：

| 输出根目录 | 分子目录 | 结果 |
| --- | --- | --- |
| 默认 `./Releases/Installer/` | 开 | `<工程根>/Releases/Installer/Windows` |
| 留空 | — | `<工程根>/Releases/Windows/setup`（历史行为） |
| `D:/BuildOut/Setup` | 关 | `D:/BuildOut/Setup` |
| `D:/BuildOut/Setup` | 开（Linux 平台） | `D:/BuildOut/Setup/Linux` |

### 注意事项

- 兼容性优先：老工程 `BuildPipelineSetting.asset` 没有新字段时按 C# 初始化器取默认值，即**新行为默认开启**；要保留旧目录，把输出根目录清空即可。
- 只影响 Inno Setup 产物。Linux `debkit` 仍写 `Releases/Linux/output`，未纳入本次重定向。
- `SyncIssOutputDir` 只改 `OutputDir=` 的值部分并保留原行尾，不会把模板的 CRLF 改成 LF。
- 目录支持绝对路径，但产物落在工程外时不受 `Releases/` 的忽略规则保护，注意别误提交。

### 关键文件

- `Assets/TEngine/Editor/ReleaseTools/BuildConfig.cs`（默认常量 + 2 字段 + `CreateDefault`）
- `Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`（3 个解析方法）
- `Assets/TEngine/Editor/ReleaseTools/InnoSetupBuilder.cs`（`ResolveInstallerOutputDir` / `SyncIssOutputDir` / `BuildInstaller` 新参数）
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`（输出目录 BoxGroup + 预览 + 重新生成后同步）
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineSetting.cs`（持久化）
- `Assets/TEngine/Editor/ReleaseTools/CLIBridge.cs`（DTO + 安装包动作）

### 相关记录

- Issue [#6](https://github.com/RSJWY/TEngine/issues/6) 优化计划第 1 项「安装包输出目录平台化」。

## BuildCLI 与打包窗口增量对齐

### 背景

打包窗口新增单包修复发布、Linux 安装包和安装包输出目录配置后，外置 `BuildCLI` 需要继续复用同一套 `CLIBridge` 协议，避免 GUI 与 Unity 窗口分别维护不同的构建语义。

### 改动摘要

- BuildCLI「快速构建」页新增「修复包（单包快速发布）」：选择资源包和修复版本后，只构建该包并按当前发布整理配置输出；自动关闭热更 DLL、Player 和最小包步骤，不改其它资源包版本号。
- GUI 与 `--no-gui` CLI 都支持 `buildLinuxInstaller`，可通过 `--debkit-conf` 和 `--debkit-distro` 选择 Linux `conf` 与 WSL 发行版；项目 release CLI 的动作校验同步放行该动作。
- BuildCLI 安装包配置新增 `installerOutputRoot` 与 `installerPlatformSubfolder`，从 `BuildPipelineSetting.asset` 读取并下发给 `CLIBridge`。
- BuildCLI 内部的 `installerIssScript` 在生成请求时转换为协议字段 `issScript`，保证选择的 `setup.<配置名>.iss` 不会静默回退到默认配置。
- 切换到 `PerPackage` 版本模式时，统一版本号会初始化所有包的版本输入，行为与打包窗口一致。

### 使用方式

GUI 中可在「快速构建 → 修复包（单包快速发布）」执行修复包。无界面模式可直接构建指定资源包：

```powershell
python -m tengine_build --no-gui run --action buildAb \
  --package DefaultPackage --version 2026-12-20-720
```

Windows / Linux 安装包动作：

```powershell
python -m tengine_build --no-gui run --action buildInstaller --iss-script customer-a
python -m tengine_build --no-gui run --action buildLinuxInstaller \
  --debkit-conf example.conf --debkit-distro ai-dev
```

### 注意事项

- 修复包仍通过 `buildAb + packageName + PerPackage` 下发给 `CLIBridge`，没有新增 Unity 侧平行构建入口。
- BuildCLI 的 Python 配置只读导入 Unity 资产，预设和会话文件不会回写 `BuildPipelineSetting.asset`。
- batchmode 执行前仍需关闭占用工程的 Unity Editor；Player 构建不使用 `-nographics`。

### 关键文件

- `UnityProject/BuildCLI/tengine_build/app.py`
- `UnityProject/BuildCLI/tengine_build/cli.py`
- `UnityProject/BuildCLI/tengine_build/config_store.py`
- `UnityProject/BuildCLI/tengine_build/dto.py`
- `UnityProject/BuildCLI/tengine_build/unity_runner.py`
- `UnityProject/.codex/scripts/workflow_lib/release.py`
- `Assets/TEngine/Editor/ReleaseTools/CLIBridge.cs`
