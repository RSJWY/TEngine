# Fork 改动时间线

本文件按时间记录 fork 中的重要定制改动。专题设计和使用说明见同目录下对应文档。

## 2026-12-06

- UI 层级加入 HUD、Popup、Loading，保留旧层级 ID；补齐容量检查、动态 Widget/特效重排、全屏遮挡豁免及关闭/输入状态一致性，加载页与输入弹窗迁至专用层。源码逻辑回归与构建证据见研究记录，真实 Unity 验证待补。详见 [ui-expansion.md](ui-expansion.md)。

## 2026-12-05

- 修复版本线切换时旧缓存目录残留：`AppVersionLineGuard` 原先委托的 `ClearAllBundleFiles()` 是 YooAsset 包级清理，只作用于当前包自己的沙盒根（即新版本线 `appline-{新版本}/{包名}/`），旧版本线 `appline-{旧版本}/` 整棵目录不属于任何已初始化的包，跨版本升级会逐次累积残留。新增 `IResourceModule.ClearOtherAppVersionLineCaches()`：同步扫描缓存根下所有 `appline-*` 目录，删除与当前版本线（`appline-{当前版本}`，经 `SanitizePathSegment` 同规则清洗后比对）不匹配的整棵目录；多开实例（`instance-{id}`）位于 appline 目录内部，随旧版本线一并清除；单个目录删除失败只记日志，不影响其余目录与启动流程。核心逻辑拆为 `ResourceModule.ClearAppVersionLineDirectories(cacheRoot, currentLine)` 静态方法（可注入任意临时目录验证）。守卫改为调用该函数 + 既有 `ClearPackageVersionRecords()`，不再调用包级 `ClearAllBundleFiles`。详见 [app-version-line.md](app-version-line.md)。

## 2026-11-29

- 资源清单绑定 App 版本线（五层兜底）：清单不再跨 exe 基础包串用。①「安装包版本」从只读的安装包配置页移到打包窗口「高级 / 版本号」并改为可编辑，编辑/开窗/构建三处经 `ApplyAppVersion` 同步到 `UpdateSetting.Version` + `PlayerSettings.bundleVersion`，新增 `UpdateSetting.SetVersion`；②`UpdateSetting.GetRemotePackageSubPath` 拼入版本线，远端地址变为 `.../{项目}/{平台}/{版本}/{包名}/`；③`PackageMetadata` 新增 `appVersionLine`/`buildTime`，`ReleaseTools` 构建时写入 PackageNote，`ProcedureInitResources` 校验不一致即弹窗退出（旧清单无该字段时放行）；④`ResourceModule.BuildIsolatedRoot` 让沙盒根目录变为 `appline-{版本}/{包名}`（与 `instance-{实例}` 叠加）；⑤新增 `AppVersionLineGuard`，启动时 `PlayerPrefs["TEngine.AppVersionLine"]` 与当前版本线不一致即自清理一次沙盒缓存与各包本地版本记录（首次运行只登记不清理），清理后不再走「远端失败回退本地版本」分支；版本记录清理委托给新增的 `IResourceModule.ClearPackageVersionRecords()`，守卫不直接操作 `VersionKey`。详见 [app-version-line.md](app-version-line.md)。

## 2026-11-23

- 安装包输出目录平台化：Inno Setup 产物目录不再写死 `Releases/Windows/setup`，`BuildConfig`/`BuildPipelineSetting` 新增 `InstallerOutputRoot`（默认 `./Releases/Installer/`，支持工程根相对路径与绝对路径，留空回退历史目录）与 `InstallerPlatformSubfolder`（默认开，按 `Windows`/`Linux` 分子目录）；`ReleaseTools` 补 `GetResolvedInstallerOutputRoot`/`GetInstallerPlatformOutputRoot`/`GetInstallerPlatformFolderName`，`InnoSetupBuilder` 新增 `ResolveInstallerOutputDir` 与 `SyncIssOutputDir`（构建前把 `OutputDir=` 改写成解析后的绝对路径并保留原行尾，等于历史默认时仍写 `setup`，模板缺行时自动补在 `[Setup]` 后），`BuildInstaller` 增加 `buildConfig` 参数。打包窗口「安装包配置」新增「安装包输出目录」BoxGroup（根目录 浏览/默认值/打开 + 按平台分子目录开关），预览、构建日志与「从模板重新生成」都走同一解析结果；`CLIBridge` 新增 `installerOutputRoot`/`installerPlatformSubfolder` 两字段并回传解析后的 `installerOutputPath`。Linux debkit 产物目录未纳入本次改动。详见 [resource-build.md](resource-build.md)。

## 2026-10-30

- 安装包多配置档案（Windows 多 iss / Linux 多 conf）：Windows 侧 `setup.iss` 保留为唯一模板、构建过程永不回写，每份配置对应一份编辑脚本 `setup.<配置名>.iss`（默认配置名 `generated`，与历史 `setup.generated.iss` 一致），面板「iss 配置」切换后按落盘脚本回填 6 项 `#define`，构建只回写所选脚本，并新增「从模板创建」；Linux 侧 `Releases/Linux/appConfigs/*.conf` 即变体，写入/回读/预览/WSL 打包全部作用于所选 conf，同样支持「从模板创建」（以 `example.conf` 键集为模板生成，同名先确认覆盖）。BuildCLI 新增 `installerIssScript` / `debkitConfFile` / `debkitDistro` 三字段（随预设与 `_last_session` 保存）与 `buildLinuxInstaller` 动作，CLI 增加 `--iss-script` / `--debkit-conf` / `--debkit-distro`。详见 [resource-build.md](resource-build.md)。

## 2026-10-29

- 新增 Linux `debkit` 一键打 deb 工具（`Releases/Linux/`）：`debkit.sh` 唯一入口 + `lib/`（common/icons/wizard/progress）+ `templates/`（launcher/appctl/desktop/postinst/prerm/postrm）+ `appConfigs/` 配置示例 + README/NOTES。把 Unity Linux Player 目录封装成 `.deb`，装完自带开始菜单项、桌面快捷方式、可开关的开机自启、画质档位与图形接口切换；`.gitattributes` 补 `*.sh` / `*.in` / `*.conf` 的 `eol=lf`，`.gitignore` 忽略 `output/` 与 `work/` 运行产物。
- Linux 安装包支持 WSL 发行版选择与一键打包：打包窗口「安装包配置」平台选 Linux 后，debkit 面板新增 WSL 发行版下拉（调 `wsl.exe -l -v` 探测，UTF-16LE 解码、缓存 10 分钟，带「刷新列表」）与「构建安装包」按钮——写 `appConfigs/<包名>.conf` 后在选定发行版执行 `debkit.sh`，stdout/stderr 分帧回显到构建日志，结束后校验并报出 `output/<包名>_<版本>_<架构>.deb` 路径与体积；「快速构建」的 Linux 安装包阶段改走同一执行链路。打包命令同时给出 Windows 侧（`wsl.exe -d ... -- bash -lc`）与 WSL 内两种形态，并补 WSL↔Windows 路径互转与产物校验；源目录缺失时提示先构建 Linux Player。详见 [resource-build.md](resource-build.md)。

## 2026-10-17

- YooAsset 本地化：`com.tuyoogame.yooasset` 从 openupm registry 依赖转为 `Packages/` 下的本地（embedded）包，锁定原版本 `3.0.6`（tag 即 package.json 记录的 commit `3b4cfb36…`，内容与原 registry 包一致，零行为变化）。新增一键同步脚本 `Packages/sync-yooasset-local.sh` / `.bat`（与前四个本地包脚本同一套约定：不传参自动解析最新稳定 tag，可指定 tag/分支/commit，`SYNC_YOOASSET_REPO` 切镜像，幂等重同步并改写 manifest）。YooAsset 包根为仓库子目录 `Assets/YooAsset`；上游自带 `.meta` 且 `YooAsset` / `YooAsset.Editor` 两个 asmdef GUID 与工程一致，`TEngine.Runtime` / `TEngine.Editor` / `GameLogic` / `RuntimeTools` / `YooAsset.Custom.Editor` 五个按 GUID 引用的程序集不受影响。详见 [local-packages.md](local-packages.md)。
- InnoSetup 安装包阶段排除 Unity 不可发布目录并增加兜底校验：打包前剔除 Unity 侧不可发布的崩溃/临时产物目录，并对安装包输入做兜底校验，避免把无法运行的目录封进安装包。
- InnoSetup 安装向导许可协议页默认勾选「我同意」，减少安装步骤。

## 2026-10-16

- 安装包配置支持从 iss 脚本提取回填：打包窗口「安装包配置」InnoSetup 安装包区新增「提取来源 + 从脚本提取」，来源可选模板 `setup.iss` 或实际编译脚本 `setup.generated.iss`；解析脚本 `#define` 值并弹出差异预览，确认后回填应用名称/软件英文名/发布者/安装密码/发布者水印五个配置字段；缺失或重复的键不阻断提取、逐条警告并跳过。该项为 2026-10-30「多配置档案按所选脚本回填」铺路。

## 2026-10-15

- `UpdateSetting` 新增 `Version` 配置并打通安装包版本：改动时同步到 `PlayerSettings.bundleVersion`，Project Settings 的 TEngine/UpdateSettings 页补出该字段；安装包「安装包版本」取消独立覆盖，固定取 `UpdateSetting.Version`，由 `InnoSetupBuilder.ResolveInstallerVersion()` 回写 iss 的 `MyAppVersion`，窗口只保留一行只读显示；`BuildConfig`/`BuildPipelineSetting`/`CLIBridge`/BuildCLI 表单中的 `InstallerVersion` 字段与持久化配置一并移除。

## 2026-10-11

- 场景枚举协同冲突修复（B：身份派生化）：枚举值不再用「本地计数器 `max+1`」分配（两分支各加一个场景必然撞值），改为由场景 GUID 确定性派生（`SceneEnumIdentity.DeriveValue`，FNV-1a，31 位、避开 0）——不同场景在任何分支/机器算出的值都不同，合并后不会撞值；`SceneEntry.EnumValue` 由序列化字段改为计算属性，配置资产不再存该字段。新增场景撞名时加 GUID 短后缀，窗口「体检」页新增「修复重复枚举名」（按冲突 + 自身 GUID 确定性加 `_<GUID4>`，多分支合并后收敛）；生成前校验保留为哈希碰撞兜底（31 位下约 100 场景碰撞概率 2.3e-6）。删除场景不再需要「枚举值保留占位」。详见 [scene-system.md](scene-system.md)。
- 场景枚举生成代码隔离到 `Generated/` 子目录：`DefaultOutputFolder` 与配置 `OutputFolder` 改为 `Assets/GameScripts/HotFix/GameLogic/Module/GameScene/Generated`，生成产物与手写代码分开放；生成器改为输出目录缺失时自动创建（原先直接报错）。详见 [scene-system.md](scene-system.md)。
- 场景枚举配置改造：`SceneEnumConfig` 资产从 `Assets/Resources/` 迁到 `Assets/Editor/SceneTools/SceneEnumGenerator/`（与工具代码同目录，避免 Editor-only 资产被 Player 打包），GUID 保持不变；菜单 `TEngine/场景枚举配置` 由「选中 .asset」改为打开新的 Odin 窗口 `SceneEnumConfigWindow`（「配置」页内联编辑 + 「体检」页列出场景引用缺失、枚举名非法/重复、枚举值碰撞等阻断错误与 YooAsset 收集范围警告）；新增 `SceneEnumConfig.ConfigAssetPath` 单一路径常量与 `Load()` / `LoadOrCreate()`，`SceneEnumConfigSceneSource` 等引用方统一复用；修复体检页每帧重算导致的窗口卡顿（结果缓存 + 1s 节流，`YooAssetCollectorReader` 缓存 `BundleCollectorSetting` 查找）。详见 [scene-system.md](scene-system.md)。
- 第三方包本地化补齐：`com.code-philosophy.obfuz4hybridclr`、`com.cysharp.unitask` 从 Git URL 依赖转为 `UnityProject/Packages/` 下的本地（embedded）包（`manifest.json` 改为 `file:` 引用，包内容随版本库提交，保留自带 `.meta` GUID），消除浮动依赖、提升可复现与 CI/内网可用性。
- 新增一键同步脚本 `Packages/sync-obfuz4hybridclr-local.sh` / `sync-unitask-local.sh` 及对应 `.bat` 双击包装，与既有 `sync-hybridclr-local.sh` / `sync-obfuz-local.sh` 同一套约定：不传参自动解析上游最新稳定 tag，支持指定 tag/分支/完整 commit，环境变量切 gitee 镜像，幂等重同步并改写 manifest。Obfuz4HybridCLR 包根即仓库根、不含 dnlib；UniTask 包根为仓库子目录 `src/UniTask/Assets/Plugins/UniTask`（脚本以 `SUBDIR` 标记并在缺失时显式报错）。详见 [local-packages.md](local-packages.md)、[obfuscation.md](obfuscation.md)。

## 2026-09-27

- 新增 PurrNet 网络模块封装（阶段一：基础引用打通）：`GameLogic.asmdef` 添加 `PurrNet.Runtime` 引用（GUID `6e20f757a1bae164fa42750dd2b27dcb`）；新建 `INetworkModule` 接口 + `NetworkModule` 实现（`Module/NetworkModule/`）；`GameModule` 新增 `Network` 访问器 + `Shutdown` 清理；`GameApp.StartGameLogic` 注册模块。NetworkManager 获取采用三层策略：OnInit 主动查一次（`NetworkManager.main` → `FindFirstObjectByType`）→ 懒加载兜底（首次访问触发 `EnsureNetworkManager`）→ `BindNetworkManager` 预制体注入。`StartClient` 无参（地址配在 transport Inspector）。`Shutdown` 只清引用不调 `StopNetwork`（NM 的 `OnDestroy` 自行断连）。编译零 Error。详见 [purrnet-ds.md](purrnet-ds.md)。

## 2026-09-26

- `BuildCLI` 新增批量执行（多步骤队列 + 分段合并）：预设保持纯表单快照不动，新增独立的批量任务（`BuildCLI/batches/*.json`，有序动作队列 + 绑定预设 + 失败即停）；`generateAll` / `switchPlatform` 触发域重载各自独立成段（单独 Unity 进程），其余动作合并到同一进程内顺序执行（C# 侧 `CLIBridge.BuildRequestDTO` 新增 `actions[]`，`Run()` 循环调用 `Execute`，`BuildResultDTO` 新增 `steps`/`executedActions` 按步记录）。首包 4 步从 4 次冷启动降到 2 次，日常热更 3 步降到 1 次。GUI 新增「批量执行」标签页（任务管理 + `BatchStepsDialog` 步骤编辑器 + 进度横幅）；CLI 新增 `--batch` 与可重复 `--action`。单 `action` 请求向后兼容。详见 [resource-build.md](resource-build.md)。
- 新增 `BuildCLI` 外置 Python GUI 构建工具（`UnityProject/BuildCLI/`，PySide6）：与打包窗口构建部分对齐，支持热更 DLL、构建 AB/Player/发布整理、切换平台（batchmode 独立进程，避开窗口模式切平台 domain reload）、统一/独立版本号模式、AB 输出目录等项目目录/Unity.exe 可配置；Unity 侧仅新增薄入口 `CLIBridge.cs`（`-tengineConfig` JSON → `BuildConfig` → 复用 `ReleaseTools` 既有链路，退出码回传），并提供 `--no-gui` CI 模式与预设管理。详见 [resource-build.md](resource-build.md)。

## 2026-09-25

- 日志系统新增早期日志缓冲 `EarlyLogBuffer`：`UnityLoggerBridge` 在 `BeforeSplashScreen` 才订阅 Unity 日志事件并创建 `FileLogger`，此前（如 `AfterAssembliesLoaded` 阶段的 Obfuz 静态密钥初始化）的日志只进 Console/Player.log、不进 TouchSocket 文件日志。新增 `EarlyLogBuffer`（线程安全 `ConcurrentQueue`，容量上限 256），`Log` 新增 `EarlyInfo`/`EarlyWarning`/`EarlyError` 三个专用 API，调用时先入缓冲再走常规 Console 路径；`UnityLoggerBridge.Init` 末尾 `Flush` 把缓冲补写到文件日志（带 `[Early]` 前缀）并关闭缓冲区（后续 `Enqueue` 变 no-op，避免重复落盘）；`Shutdown` 里 `Reset` 兼容 Domain Reload。Obfuz 静态密钥初始化改用 Early 系列 API。详见 [logging.md](logging.md)。

## 2026-09-24

- 加密密钥从 Resources 搬到代码常量：新增运行时程序集 `TEngine.CryptoKeys`（`KeyStore` 静态类以 `public static readonly byte[]` 存储密钥），密钥配置类搬到 Editor only 程序集 `TEngine.CryptoKeys.Editor`，`Resources/EncryptConfigs/` 删除不再入包；新增 `Build/加密密钥配置` 面板管理密钥编辑与烘焙到代码。详见 [resource-build.md](resource-build.md)。
- 新增第三方 UI 效果插件文档：研究并记录已集成的 `com.coffee.ui-effect@5.11.7`（材质级 8 大类视觉效果：色调/颜色/采样/过渡/阴影/渐变/边缘/细节）与 `com.coffee.softmask-for-ugui@3.6.5`（RenderTexture 软遮罩）的能力、协作机制和使用方式。两者通过 shader 内嵌 `SOFTMASKABLE` 代码块和 ProjectSettings 双向 shader 映射实现协作。详见 [third-party-plugins.md](third-party-plugins.md)。
- 存档系统序列化引擎从 Newtonsoft.Json 切换为 Nino 二进制序列化器（`com.jasonxudeveloper.nino` 3.9.17）：`BaseClientSaveData` 内部序列化/反序列化改用 `NinoSerializer`/`NinoDeserializer`，存储模式 `JsonFile` 重命名为 `BinaryFile`（`.json`→`.bin`），首次加载自动迁移旧版 JSON 存档并删除旧文件；`SaveDataVersion` / `SettingParams` 等 private setter 改为 internal setter 以兼容 Nino generator，存档类加 `partial` 修饰符。新增 `Utility.Nino`（TEngine.Runtime）封装 `Serialize<T>`/`Deserialize<T>`/`DeserializeIntoClass<T>`/文件 IO/Base64/旧版 JSON 迁移辅助方法。详见 [save-data.md](save-data.md)。

## 2026-09-23

- UI 脚本生成器集成自研 UI 组件扩展：在 `UIComponentName` 枚举补 `UIButton`/`UIText`/`UITMPText`/`UIImage`/`UIRawImage` 五项（25–29），`GetComponentTypeFromEnumName` switch 补对应 `typeof` 映射，`ScriptGeneratorSetting.cs` 默认规则表与已序列化 `ScriptGeneratorSetting.asset` 同步追加 5 条规则。前缀设计为 `m_uiBtn`/`m_uiText`/`m_uiTmp`/`m_uiImg`/`m_uiRimg`，与原生 `m_btn`/`m_text`/`m_tmp`/`m_img`/`m_rimg` 并存。详见 [ui-expansion.md](ui-expansion.md)。
- 新增模块级自定义异步操作 `AsyncOperationModule`：借鉴 YooAsset 3.0.6 `CustomAsyncOperation` 体系，做成 TEngine 框架自有模块，不依赖 YooAsset 运行时。`GameAsyncOperation` 基类提供状态机/`Completed` 事件/优先级/进度/子任务树/协程/awaiter/同步等待；调度器双队列+时间切片预算；多调度器管理；abort-on-cancel 重载（`StartOperation(op, token)` 取消即中止操作，注明独占要求）；UniTask 完整支持（`ToUniTask`/`WithCancellation`/进度上报/池化零分配）；`AsyncOperationMonitor` 编辑器可视化监控组件（`#if UNITY_EDITOR` 打包剥离）。详见 [async-operation.md](async-operation.md)。
- `Debugger` 新增组合快捷键切换 Debug UI：`_toggleHotkey`（默认 `BackQuote`）+ `_toggleModifierKeys`（默认 `{ LeftShift }`），修饰键全按住时按主键即切换 `ShowFullWindow`；暴露 `ToggleHotkey`/`ToggleModifierKeys` 公共属性，Inspector 可配。详见 [debugger.md](debugger.md)。
- `ScreenModule` 新增动态摆窗 API：`SetLayout` / `BringToFront` / `SetTitle`，不依赖 `ScreenConfig` 直接以参数下发单窗布局，仍走平台守卫与句柄缓存；同步修正 `IScreenModule.IsSupported` 注释，去掉 Editor 被排除的误导描述。详见 [window-management.md](window-management.md)。

## 2026-09-22

- `RuntimeConfigModule` 覆盖链与缓存加固，清单强制 TOML：① 配置读取支持 `persistentDataPath/Configs` 覆盖 `StreamingAssets/Configs`，清单本身也走覆盖链；② 清单强制 `config_manifest.toml`，移除 `config_manifest.json` 回退；③ `TryGet<T>` 对象缓存命中但类型不兼容时移除旧缓存并回源重析，不再同配置名跨类型永久失败；④ 新增 `GetConfigNames()`。详见 [runtime-config.md](runtime-config.md)。
- 加密密钥配置按用途重命名：Bundle 用密钥类/资产加 `Bundle` 前缀（`ChaCha20KeyConfig` → `BundleChaCha20KeyConfig`、`XorKeyConfig` → `BundleXorKeyConfig`），与清单用 `ManifestChaCha20KeyConfig` 命名对齐。详见 [resource-build.md](resource-build.md)。
- `ScreenModule` 降侵入与 TOML DTO 字段转属性修复配置丢失：① `WindowsScreenNative` 真实实现收紧为 `#if UNITY_STANDALONE_WIN && !UNITY_EDITOR`，Editor 下整体 no-op，不再误操作编辑器窗口；② `ScreenConfig` 新增顶层 `Enabled` 总开关，`false` 时所有布局 API 短路；③ 副屏句柄配对新增显示器几何匹配（`MonitorFromWindow` + `GetMonitorInfo`，按配置目标点落区判定），几何不可用回退枚举顺序配对；④ `ScreenConfig`/`ScreenSetting`/`DeployConfig`/`RuntimeConfigManifest` 的公有字段全部转为属性——Tomlyn 反序列化不映射公有字段，字段会静默得到空列表/默认值导致配置丢失。详见 [window-management.md](window-management.md)。
- Player 输出路径统一为项目根相对路径并归一到 `Releases/`：所有平台（含 Android/iOS/MacOS/WebGL）默认输出 `Releases/{平台}/build/`，路径统一 `./` 前缀，由构建链路在使用处转绝对路径；旧 `Output/Player/` 路径自动迁移。详见 [resource-build.md](resource-build.md)。
- 打包工具操作区分区重构：原「操作」大分组拆为「构建 / 打开目录 / 热更DLL / 设置 / 构建日志」五个分区，新增「打开 AB 输出目录」「打开 Player 输出目录」按钮。详见 [resource-build.md](resource-build.md)。
- 打包窗口资源包表格补充「清单加密」列：`RuntimePackageEntry.ManifestEncrypted` 可在窗口内直接勾选，与构建端清单加密注入联动。详见 [resource-build.md](resource-build.md)。
- 构建输出目录生成 `BuiltinCatalog`：新增 `CatalogOutputHelper`（`YooAsset.Custom.Editor` 友元程序集），打包窗口「高级」页新增开关，开启后构建完成时在 AB 输出目录额外生成 `BuiltinCatalog.bytes/json`，直接复制该目录即可用于 `OfflinePlayMode` 加载。详见 [resource-build.md](resource-build.md)。

## 2026-09-21

- 同步上游 Alex-Rachel/TEngine `main`（`0d75fcb7..482a441e`）：① 事件模块新增 `GameEvent.HasEventListener`（PR #288，int/string × 0~6 泛型参数 + Delegate 重载，检查指定委托是否已注册）；② 生成器入口 `EventCenter` 改名 `GameEventHelper`（PR #290，与本 fork 文档既有叫法一致），重编 `GameEventAnalyzer.dll`/`SourceGenerator.dll`；③ `SetSprite`/`SetSubSprite` 增加地址判空提前返回。合并冲突仅 `EventInterfaceGenerator.cs`（本地为整文件换行符翻转，无逻辑差异），取上游版本；fork 自有的 `RemoveAllListeners` 与上游 `HasEventListener` 自动合并共存。主 wiki 已补充 `HasEventListener`/`RemoveAllListeners` API 与 SetSprite 判空说明。
- 修复大场景切换时加载页（SwitchSceneUI）提前关闭：阶段 2 收尾原为纯固定时长驱动，`UnSuspend` 仅解除挂起、激活与首帧渲染仍异步，大场景激活超过约 2.5s 遮盖窗口即露黑屏/残影。现关闭条件改为「动画走满 + 场景真实激活完成（新增 `ISceneModule.IsSceneLoadDone`）+ 激活后 2 帧 + 100% 停留」，带 30s 绝对超时兜底；`_skipMode` 同样走激活等待，仅跳过动画与停留。详见 [scene-system.md](scene-system.md)。（GitHub Issue #5）

## 2026-09-10

- 接入 YooAsset 桌面多开缓存隔离：`ResourceModule` 新增 `InstanceId`，命令行 `--yoo-instance <id>` 驱动，沙盒缓存与内置解包目录隔离到 `instance-{id}/{PackageName}`；不传参时行为与现状完全一致。详见 [desktop-multi-instance.md](desktop-multi-instance.md)。
- DynamicSpawn 接入 YooAsset 资源弱引用：`DynamicSpawnPoint` 新增 `prefabRef`（包裹名 + GUID）作为主引用通道，运行时 GUID 优先、`location` 保留为回落与代码列表法通道；预制体改名/移动目录不再断引用。旧引用（PPtr/`prefabGuid`）自动迁移进 `prefabRef`，`DefaultPackage` 收集器开启 `IncludeAssetGUID`。详见 [scene-system.md](scene-system.md)。
- 修复 DynamicSpawn 测试启动回归：地址解析挪入 YooAsset 分支（未初始化时 `GetPackage` 会抛异常），编辑器回退按 GUID 经 `AssetDatabase` 实例化；`CompleteSpawn` 对未注册的 `IGameSceneEvent` 判空。详见 [scene-system.md](scene-system.md)。
- DynamicSpawn 清理废弃引用数据：删除 `prefabReference`（旧 PPtr）、`prefabGuid`（迁移中转）字段及全部迁移代码（含管理器"迁移历史引用并保存"按钮）；存量 MainScene 数据此前已迁入 `prefabRef`，数据模型收敛为 `prefabRef` + `location` 双通道。详见 [scene-system.md](scene-system.md)。

## 2026-08-30

- 资源清单加密接入：`RuntimePackageEntry` 新增 `ManifestEncrypted` 开关，固定 ChaCha20 算法 + 独立密钥（`ManifestChaCha20KeyConfig`），构建端注入 `IManifestEncryptor`/`IManifestDecryptor`（含 Catalog 生成），运行时四个 FileSystem 分支按配置注入 `IManifestDecryptor`。详见 [resource-build.md](resource-build.md)。
- `GameSceneModule.LoadScene` 新增三个可选时长参数 `warmupDuration` / `finishDuration` / `holdAt100Duration`，按调用覆盖三段式进度"遮羞"时长（默认 0.7s/2s/0.5s，传 null 走默认，传 0 跳过对应阶段）；原三个 `const` 拆为默认常量 + 会话字段，`SkipLoadingAnimation` 与 `warmupDuration<=0` 并列触发跳过模式。详见 [scene-system.md](scene-system.md)。
- `GameSceneModule.StartSceneLoad` 并发抢占改硬保护：`_isActive` 为 true 时直接拒绝新请求并打 `Log.Error`，不再抢占重置状态机；不触发被拒绝请求的 `finishCallBack`（场景未激活，按成功语义回调会误操作）。详见 [scene-system.md](scene-system.md)。

## 2026-08-29

- `CodePackage` 接入 YooAsset 3.0.5 `ArchiveFileBuildPipeline`，补齐 ArchiveBundle 构建、编辑器模拟、Builtin/Host/Web 加载、ChaCha20 加密解密和 `RawFileObject` 热更字节加载；修复密钥配置 Player 编译与 ChaCha20 仅输出 keystream 的错误。详见 [yooasset-3-migration.md](yooasset-3-migration.md)。
- 记录上游 TEngine 正式支持 YooAsset 3.x 后的收敛计划：优先合并上游 `ResourceModule`，统一二进制加载 API，补充归档加密往返测试并评估整包内存解密峰值。
- YooAsset 升级到 3.0.5 并完成无 `YOOASSET_LEGACY_API` 迁移；补充 2.x/3.x 差异、OfflinePlayMode 使用要求，并修复 `EPlayMode` 枚举偏移导致的编辑器运行模式误判。详见 [yooasset-3-migration.md](yooasset-3-migration.md)。

## 2026-08-28

- 热更构建链路接入 Obfuz 多态 DLL：`CopyAOTHotUpdateDlls` 在混淆后按 `polymorphicDllSettings.enable` 调 `GeneratePolymorphicDll` 把热更程序集转为多态格式（产物目录 `Obfuz/{target}/PolymorphicHotUpdateAssemblies/`），运行时加载代码零改动，补充元数据暂维持标准格式。详见 [obfuscation.md](obfuscation.md)。
- 新增 `ObfuzRuntimeInitializer`：用 `[RuntimeInitializeOnLoadMethod(AfterAssembliesLoaded)]` 初始化静态密钥（`#if ENABLE_OBFUZ && !UNITY_EDITOR` 守卫），失败延迟到 `ProcedureLaunch` 经 `LauncherMgr.ShowMessageBox` 弹仅含确认的对话框并退出。Editor 下不编译，规避 Obfuz FAQ 禁止 Editor 跑混淆代码的约束。详见 [obfuscation.md](obfuscation.md)。

## 2026-08-27

- 迁移 DGame `AnimModule` 到 `TEngine/Runtime/Module/AnimModule/`（框架层）：基于 PlayableGraph 的代码驱动 3D 动画图，封装 Unity 底层 Playable API（`AnimationClipPlayable`/`AnimationMixerPlayable`/`AnimationLayerMixerPlayable`），支持多层级混合/权重过渡/动态增删动画片段/手动驱动；9 个 .cs 文件自成体系无外部依赖；`MemoryObject` API 对齐（`Spawn→Alloc`/`Release→Dealloc`/`OnRelease→InitFromPool+RecycleToPool`），`Module.OnCreate/OnDestroy→OnInit/Shutdown`，`DGameException→Exception`，`DLogger→Log`，私有字段 `_小驼峰`；靠 `ModuleSystem` 反射约定自动注册（接口→实现类去 `I` 前缀）；热更 `GameModule` 新增 `Anim` 访问器。

## 2026-08-27

- 迁移 DGame `FrameAnimModule`（序列帧动画）到 `GameLogic/Module/FrameAnimModule/`：含 `FrameAnimatorAgent`（场景版 `SpriteRenderer`）、`UIFrameAnimatorAgent`（UI 版 `Image`），**新增 `UIFrameRawAnimatorAgent`**（`RawImage` 版，`rawImage.texture = sprite.texture`）；`FrameSpritePool` 的 Roslyn SourceGenerator 改手写 `FrameSpritePool.Gen.cs`；`ModelConfig` Luban 依赖改新建 `FrameAnimConfig` 结构体；`GameTimer` 对象句柄改 `ITimerModule` 的 `int timerId`；`MemoryObject` API 对齐（`Spawn→Alloc`/`Release→Dealloc`/`OnRelease→InitFromPool+RecycleToPool`）；私有字段 `_小驼峰`。
- 迁移 DGame `GameObjectPoolModule` 到 `TEngine/Runtime/Module/GameObjectPoolModule/`（框架层）：基于 YooAsset location 的异步实例化池，支持预热/容量上限/自动销毁/DontDestroy 常驻/并发建池锁/每帧空池回收；靠 `ModuleSystem` 反射约定自动注册（接口→实现类去 `I` 前缀）；`DGameLinkedList`→`LinkedList`，`AddMonoBehaviour` 内联，`DGameException`→`Exception`；热更 `GameModule` 新增 `GameObjectPool` 访问器；Editor 调试窗口菜单 `TEngine Tools/Debugger/GameObject Pool`。

## 2026-08-27

- 迁移 DGame `Utility/` 7 个 UGUI 散件到 `GameLogic/Module/UIModule/Expansion/Utility/`：`EmptyGraph`（零顶点 Graphic）、`NestedScrollRect`（嵌套滚动冲突解决）、`CircleLayoutGroup`（圆形/扇形布局）、`UIEffectSortingOrder`（特效排序同步 Canvas）、`UIDragListener`（拖拽事件聚合）、`UIExtension`（SetActive 防抖 + UniTask 缓动 + 坐标转换）、`UIImageEffect`（灰度 + 圆形遮罩二合一）。
- 搬 `EaseUtil.cs` + `EaseType` 枚举到 `Expansion/Utility/EaseUtil/`（命名空间 `DGame`→`GameLogic`），自包含 UniTask 缓动工具，TEngine 原生 `Utility.Tween` 是空壳无实现。

## 2026-08-27

- 删除 TEngine 原生 `Utility.Tween` 僵尸模块：`Assets/TEngine/Runtime/Extension/Tween/` 整目录（`Utility.Tween.cs` 845 行 + `ITweenHelper.cs` 79 行 + 2 个 .meta）。845 行代码里 82 处 `if (_tweenHelper == null) throw new GameFrameworkException("ITweenHelper is invalid.")`，全仓库无任何 `ITweenHelper` 实现类、无 `SetTweenHelper` 调用，调任何 Tween API 都会抛异常。本次迁移引入的 `GameLogic.EaseUtil` 已满足缓动需求，后续上游若补充实现可再合并回来。
- `UIDragListener` 的 `DGame.Utility.UnityUtil.AddMonoBehaviour` 改 `TEngine.Utility.Unity.AddMonoBehaviour`（第一梯队已补齐此 API，签名一致）。
- `UIExtension` 内联 `TryGetMouseDownUIPos`（从 DGame `MathUtil` 抽单方法），`UIModule.UICanvas`→`UIModule.UIRoot`、`UIModule.UICamera`→`UIModule.Instance.UICamera`。
- `UIImageEffect` 的 `GameModule.ResourceModule.LoadAsset<Material>` 改 `GameModule.Resource.LoadAsset<Material>`（同步 API 签名一致）；`UIMat.mat` 材质复制到 `Assets/AssetRaw/Materials/`，引用的 `Sprites Shader.shader` GUID 已在第一梯队迁移时保留，材质直接生效。
- `CircleLayoutGroupEditor`/`UIEffectSortingOrderEditor` 迁移到 `Assets/Editor/UIModuleExpansion/Utility/`，依赖已迁移的 `UnityEditorUtil.LayoutFrameBox`。
- 迁移来源：[DGame](https://github.com/AmaniDawn/DGame) `Assets/Scripts/HotFix/GameLogic/Module/UIModule/Expansion/Utility/` + `Assets/Scripts/HotFix/GameLogic/Module/UIModule/Editor/`。
- 编译修复（命名空间遮蔽）：① `EaseUtil.cs` 原按 DGame 习惯写为 `namespace GameLogic { public static partial class Utility { ... } }`，导致 `GameLogic.Utility` 遮蔽 `TEngine.Utility`，`UIDragListener`/`BaseClientSaveData` 报 `CS0117`；修复为 `EaseUtil`/`EaseType` 独立平级类，`GameLogic` 命名空间下不保留 `Utility` 类名。② `CircleLayoutGroupEditor`/`UIEffectSortingOrderEditor` 的 `: Editor` 报 `CS0118`（`Assets/Editor/` 下 `Editor` 是命名空间），修复为 `: UnityEditor.Editor` 完全限定名。

## 2026-08-27

- 合并 DGame `UnityUtil` 缺失方法到 `Utility.Unity`：补回组件增删（`AddMonoBehaviour`/`RmvMonoBehaviour`，TryGetComponent 去重）、子节点查找（`FindChild`/`FindChildByName`/`FindChildComponent`）、`SetLayer` 批量、`AddCustomEventListener`/`RemoveCustomEventListener`（EventTrigger 封装）、随机数/实例化/射线/正则/材质/触摸/数组创建/HashCode/分辨率等共 14 个 region；4 个 `Type` 参数泛型方法标注 `[TypeInferenceRule]`（Obfuz 混淆类型推断），需 `using UnityEngineInternal;` + `#pragma warning disable CS0618`。
- 新建 `UnityExtension.cs`（`TEngine/Runtime/Extension/Unity/`）：`AddCustomEventListener`/`RemoveCustomEventListener` 扩展方法糖衣，`UIBehaviour` 直接调用。
- JSON 体系补 `FromJsonOverwrite`：`IJsonHelper` 接口 + `NewtonsoftJsonHelper`（`PopulateObject`）+ `DefaultJsonHelper`（`JsonUtility.FromJsonOverwrite` 兜底）+ `Utility.Json` 对外 API，四件套同步。
- 迁移来源：[DGame](https://github.com/AmaniDawn/DGame) `Assets/DGame/Runtime/Core/Utility/UnityUtil.cs` + `ExtensionUtil.cs`。

## 2026-08-27

- 迁移 DGame 自研 UI 组件扩展到 `GameLogic/Module/UIModule/Expansion/`：`UIButton`（5 Extend：点击保护/缩放/长按/双击/音效）、`UIImage`（圆角/遮罩/镜像）、`UIText`（描边/渐变/阴影/字间距/顶点色/环形）、`RichTextItem`（图文混排）；`ListPool<T>`+`Pool<T>` 抽到 `TEngine/Runtime/Core/ListPool/` 公共化（`internal`→`public`，命名空间 `GameLogic`→`TEngine`）；2 个配套 Shader 迁移；Editor 脚本隔离到 `Assets/Editor/UIModuleExpansion/` 含配套 `UnityEditorUtil`。
- `UIButtonClickSoundExtend` 去 Luban 依赖：`int m_clickSoundID`（查 `SoundConfigMgr` 表）改为 `string m_clickSoundLocation`（直接资源地址），`SetClickSoundID(int)`→`SetClickSoundLocation(string)`；`BaseUIButton` 对应方法名同步。
- `UITextOutlineExtend` 的 `DGame.Utility.UnityUtil.FindObjectOfType` 改 `Object.FindObjectOfType`；`DGame.DLogger.Error` 改 `Log.Error`；`GameModule.ResourceModule`→`GameModule.Resource`；`GameModule.AudioModule`→`GameModule.Audio`。
- `RichTextItem`/`RichTextConfig` 删 `using DGame`，TEngine `SetSpriteExtensions` 是全局静态类无命名空间，`image.SetSprite(...)` 天然兼容。
- `UIButtonClickSoundExtend` 加 `using AudioType = TEngine.AudioType;` 别名消除 `TEngine.AudioType` 与 `UnityEngine.AudioType` 二义性。
- `SuperScrollView`（付费第三方插件）和 `Utility/` 散件（四组件无引用）未迁移。

## 2026-08-26

- 迁移 DGame `ClientSaveData` 存档系统与 `DataCenterSys` 数据中心到 `GameLogic/DataCenter/`：特性驱动注册、双存储后端（PlayerPrefs/JsonFile）、版本升级、坏档备份、PlayerPrefs→JsonFile 懒迁移、异步线程池写入；复用 `Singleton<T>`/`IUpdate`/`SingletonSystem` 自动驱动，避免重复实现；`GameLogic.asmdef` 新增 Newtonsoft.Json 引用。
- 整合 DGame `GameTimerModule` 改进到 `TimerModule`：底层 `List<Timer>` 改为 `GameFrameworkLinkedList<T>`（O(1) 删除 + 节点池）；坏帧处理由递归改为 `while` + `MaxBadFrameCheckCount=10` 上限，消除栈溢出风险；新增 `AddLoopCountTimer` 支持限定循环次数；旧 API（`int` 句柄、`params` 传参）全保留，业务代码零改动；`DestroySystemTimer` 补 `Dispose`/`Clear`。
- 迁移 DGame 的 `GameTickWatcher` 到独立 `RuntimeTools` 程序集（`Assets/GameScripts/RuntimeTools/`），命名空间改为 `RuntimeTools`，日志由 `DLogger.Info` 改为 `Log.Info`，补全 XML 文档注释；行为不变（构造即启动、`Restart` 清零、`ElapseTime` 返回秒）。

## 2026-08-24

- Inno Setup 改为版本管理模板与本地生成脚本分离，构建面板补充脚本状态和打开/重新生成入口；构建失败可阻断旧产物打包，ISCC 异常与超时会完整输出日志并清理进度条。
- InnoSetup 安装目录改用英文名：`setup.iss` 新增 `#define MyAppEnglishName`，`GetDefaultDir` 改用它作为默认安装目录（`MyAppName` 中文仅用于显示/图标/安装包文件名）；`InnoSetupBuilder`/`IssInstallerConfig` 增加 `AppEnglishName` 字段并回写，为空时回退用 `AppName`；`BuildConfig`/`BuildPipelineSetting`/`BuildPipelineWindow` 新增 `InstallerAppEnglishName` 持久化字段与「软件英文名」UI（默认取 `PlayerSettings.productName`），全链路同步。

## 2026-08-23

- 补全 InnoSetup 安装包变量输入：`InnoSetupBuilder` 新增 `IssInstallerConfig`，`SyncIssDefines` 回写范围由 `MyAppExeName`/`MyAppVersion` 扩展到 6 项（含 `MyAppName`/`MyAppPublisher`/`MyAppPassword`/`BrandWatermark`）；`MyAppId` 不回写、以 iss 手填值为准。窗口「安装包配置」拆为「InnoSetup 安装包」参数区与「ISCC 编译」工具区，新增应用名/发布者/安装密码/水印 4 个字段（默认取 `PlayerSettings`）。
- 统一构建产物到 `UnityProject/Releases/` 平铺：`Bundles/`、`Windows/{setup.iss,build/,setup/}`、`Linux/build/`、`Publish/`；`BuildConfig`/`BuildPipelineSetting`/`BuildPipelineWindow`/`ReleaseTools` 默认路径由 `Output/` 改为 `Releases/`，Windows/Linux Player 归 `Releases/{平台}/build/`，其它平台 Player 仍走 `Output/Player/`。
- 发布整理目录扁平化：去掉 `{项目名}` 一层，结构变为 `Releases/Publish/{平台}/{包名}/`。
- 已入库 `BuildPipelineSetting.asset` 的旧 `Output/` 路径自动迁移到 `Releases/`。
- InnoSetup 集成进 `BuildPipelineWindow`：`FullReleaseBuilder` 迁移为 `TEngine/Editor/ReleaseTools/InnoSetupBuilder.cs`（纳入 `TEngine` 命名空间），删除其重复的 YooAsset 构建实现、复用 `ReleaseTools.BuildWithConfig`；`FindIscc` 改注册表+PATH 查找；新增 `BuildInstaller`/`InstallerVersion` 字段与 UI，`ExecuteBuild` 在 Player 后按需编译安装包；删除独立窗口与 `Build/一键出安装包` 菜单。
- `.gitignore` 补 `Releases/` 产物忽略（保留 `setup.iss`），删去废弃 `/Publish/`。

## 2026-08-22

- 清理 `UpdateSetting` 死配置：删除 `BuildAddress`、`isAutoAssetCopeToBuildAddress` 字段及对应 getter，它们从未被代码读取；YooAsset 内置资源复制实际由 `BuildinFileRoot = StreamingAssets + DefaultYooFolderName(package)` 决定，与这两个字段无关。

## 2026-08-16

- `RuntimeConfigModule` 加载容错：单个配置失败（缺失、重名、格式不支持）只记录错误并跳过，不再中断整体加载；`IsLoaded` 改为"一次加载流程完成"语义，下游统一按 `TryGet` 兜底默认值。
- 配置名支持 `Configs` 相对子目录路径：缓存键保留目录、只去扩展名（如 `sub/Foo`），不同子目录同名文件不再冲突。
- 配置扩展名格式校验前置到读文件之前，避免读完内容才发现格式不支持。

## 2026-08-15

- 接入 Obfuz 代码混淆（含 `obfuz4hybridclr` 扩展）：HybridCLR 与 Obfuz 转为 `Packages/` 本地包以解决双 dnlib 冲突（移除 HybridCLR 的 dnlib，全项目共用 Obfuz 定制 dnlib），新增 `Packages/sync-*-local` 一键同步脚本，支持指定版本、自动解析最新稳定 tag 和 gitee 镜像切换。

## 2026-08-13

- `CodePackage` 资源目录拆分为 `AOT/`、`HotDll/`、`PDB/` 三子目录：`UpdateSetting` 新增可配置子路径字段，`BuildDLLCommand` 拷贝目标与 manifest 路径同步适配，新增 pdb 符号拷贝逻辑，YooAsset 收集器三分组各收集对应子目录，`.gitignore` 扩展忽略规则。

## 2026-08-07

- 修复 `GameSceneModule` 阶段 1 固定 5s 超时误杀大场景冷启动慢加载：改为停滞超时 60s + 绝对超时 180s 双门槛，冷启动 progress=0 期间不累计停滞，超时日志补全排查字段。
- 新增场景枚举自动生成工具 `SceneEnumConfig`：扫描场景资源自动生成 `SceneType`/`SceneConstName`/`SceneTypeMapping`，替代手工同步 4 处；GUID 追踪改名、枚举值顺序稳定、Odin 表格编辑，含重复 key 三层防护。
- `SceneEnumConfig` 增强：同步目录联动 YooAsset Scenes Group（避免配置脱节）、场景增删改自动提示同步、生成前校验场景在收集范围内。

## 2026-07-01

- 新增纯数据 DataBinding 运行时与 Editor 生成器，菜单和 Odin 面板统一中文化。
- DataBinding 生成代码补充公开同步函数注释，生成器面板支持单模型重新生成。
- 补充 DataBinding Attribute 用途、生成行为和限制说明。
- 移除 `DataBindFormat`，DataBinding 只同步源字段原值，展示格式由订阅方或 UI 层决定。

## 2026-06-30

- 热更清单加载按 PlayMode 分流：Editor/Offline 只读本地包，Host/Web 保留远端失败回退。
- `JsonConfigModule` 通用化为 `RuntimeConfigModule`，默认清单和轻量配置切换为 TOML。
- 场景加载进度从 `SwitchUI` / `LoadingUI` 下沉到 `GameSceneModule`，UI 降为纯展示。
- 新增 `DisplayProgress`，由 `SwitchUI` 每帧读取并渲染进度条和百分比。
- 场景加载终结顺序调整为 `回调 -> 关加载页 -> OnSceneReady`，对齐 `DynamicSceneSpawner` 契约。
- Fork 改动说明文档改为分层结构：README 概览、索引页、专题文档和时间线。

## 2026-06-27

- `HangarSceneSpawner` 通用化为 `SpawnPointSceneSpawner`。
- `HangarManager` 调整为 `ExampleSceneGameManager` 示例脚本。
- `BuildPipelineWindow` 迁移为 `OdinEditorWindow`。
- 打包工具增加构建流程预览、资源包表格延迟落盘、状态缓存和日志刷新节流。

## 2026-06-04

- `DeployConfig` 新增 `DebuggerActiveWindow` 字段。
- `Debugger` 抽出 `ApplyActiveWindowType`，支持部署配置二次覆盖调试器激活策略。

## 2026-06-03

- 新增 `Tools/LogViewer/` 桌面日志查看工具。
- 支持日志打开、拖入、级别筛选、关键词高亮、富文本标签剥离和堆栈折叠。

## 2026-06-02

- 新增 TouchSocket 与 Unity Console 的日志桥接。
- 新增 `UnityLoggerBridge`，统一落盘 Unity、Task、UniTask 日志与未观察异常。
- 新增 `JsonConfigModule`，用于从 `StreamingAssets/Configs` 加载轻量 JSON 配置。
- 新增 `DeployConfig`，支持打包后覆盖热更资源服务器地址。

## 2026-06-01

- 新增 `TEngine/HotUpdate/Package Version PlayerPrefs` 工具。
- 支持按 `RuntimePackages` 的 `VersionKey` 清理热更新版本记录。

## 2026-05-30

- 新增按包构建管线，资源包可分别选择 YooAsset 构建管线。
- 新增发布整理流程，统一发布目录与运行时远端平台名。
- 新增代码包 XXTEA 加密，仅对 `CodePackage` 等指定包应用。
- 恢复版本确认与下载流程：有本地版本可取消，无本地版本强制更新。
- 增强部署配置和运行时配置管理流程。

## 2026-05-28

- 热更 DLL 从 `DefaultPackage` 拆分到独立 `CodePackage`。
- `UpdateSetting` 引入 `RuntimePackages`，运行时初始化、清单更新和下载器创建改为按包执行。

## 未单独标注日期

- 新增 `AOTMetadataManifest`，支持 AOT 元数据清单随 `CodePackage` 热更。
- 增加 AOT 元数据打包期校验，缺少 `AOTGenericReferences.PatchedAOTAssemblyList` 必需程序集时中断构建。
- 新增 `Utility.Toml` 和默认 `TomlynTomlHelper`，提供 TOML 序列化门面。
- 新增 `ScreenModule`，支持 Windows Standalone 下控制多显示器窗口位置、大小、置顶和无边框。
- 新增 `GameEvent.RemoveAllListeners`，支持按事件 ID 批量移除监听。
