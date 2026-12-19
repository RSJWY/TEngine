# 当前 Fork 定制功能

本文描述当前仓库相对上游 TEngine 的稳定能力。通用框架原理仍可参考 Wiki 其他章节；当旧页面与本文或当前代码冲突时，以当前代码和本文为准。

改动背景、迁移过程和时间线不在 Wiki 重复展开，统一查阅：

- [Fork 定制改动总览](../../../../../Books/Fork/README.md)
- [Fork 改动时间线](../../../../../Books/Fork/CHANGELOG.md)

## 当前技术基线

| 领域 | 当前基线 |
| --- | --- |
| 资源系统 | YooAsset 3.x 原生 API，不启用 `YOOASSET_LEGACY_API` |
| 热更新包 | 热更程序集位于独立程序集包，默认配置名为 `CodePackage`，实际名称通过 `UpdateSetting.GetAssemblyPackageName()` 获取 |
| 代码包构建 | 默认使用 `ArchiveFileBuildPipeline` 与 `EncryptionType.ChaCha20` |
| 清单加密 | 按包开关 `ManifestEncrypted`（ChaCha20），密钥与 Bundle 用密钥相互独立；密钥以代码常量存储于 `KeyStore`（`TEngine.CryptoKeys` 程序集），不再随 Resources 打入运行时包 |
| 轻量配置 | 使用 `GameModule.Config` 加载 TOML/JSON，支持 `persistentDataPath/Configs` 覆盖 `StreamingAssets/Configs`；项目默认不使用 Luban |
| 模块访问 | 热更业务通过 `GameModule.XXX` 访问模块 |
| 构建工具 | 使用 `Build/打包工具窗口`，运行时包配置与构建配置共用 `UpdateSetting.RuntimePackages`；外置命令行/GUI 构建走 `UnityProject/BuildCLI/`（Python，复用同一套 `ReleaseTools` 链路，支持批量任务多步骤队列 + 分段合并省冷启动，见 [Fork构建与调试工具](../编辑器工具/Fork构建与调试工具.md)）；安装包支持 Windows Inno Setup（多 iss 档案，产物目录可配、默认平台化到 `Releases/Installer/<平台>`）与 Linux debkit 经 WSL 打 deb（多 conf 档案） |

## 资源与热更新

### YooAsset 3

当前资源模块使用 YooAsset 3 的 `EditorSimulateModeOptions`、`OfflinePlayModeOptions`、`HostPlayModeOptions` 和 `WebPlayModeOptions`，并为不同运行模式配置 `FileSystemParameters`。

注意事项：

- `EPlayMode` 包含 `None = 0`，Editor 下拉框必须保存真实枚举值。
- `OfflinePlayMode` 只读取已构建并复制到 StreamingAssets 的资源，不访问远端。
- 下载器使用 `StartDownload()` 后等待 `Task`，不要使用旧版 `BeginDownload()`。
- 清单更新返回 `LoadPackageManifestOperation`，缓存清理返回 `ClearCacheOperation`。

### RuntimePackages 与 CodePackage

`UpdateSetting.RuntimePackages` 是运行时初始化和 Editor 构建共用的数据源。每个资源包可独立配置：

- 是否启用、启动时初始化和更新清单；
- 是否按需下载、是否保存版本；
- 构建管线与加密方式；
- 独立版本键和远端包目录。

程序集包目录分为 `AOT/`、`HotDll/` 和 `PDB/`。不要硬编码包名、子目录或版本键。

### Archive 二进制加载

ArchiveBundle 中的 DLL、PDB、AOT 元数据和 Obfuz 动态密钥返回 `RawFileObject`：

```csharp
var raw = await GameModule.Resource.LoadAssetAsync<RawFileObject>(
    location, cancellationToken, packageName);
byte[] bytes = raw.GetBytes();
GameModule.Resource.UnloadAsset(raw);
```

非 Archive 管线继续兼容 `TextAsset.bytes`。这项分流只属于热更新二进制加载链路，普通业务资源仍使用 `IResourceModule` 的类型化 API。

### 资源清单加密与 BuiltinCatalog

- 资源清单默认明文二进制，可在 `UpdateSetting.RuntimePackages` 按包勾选 `ManifestEncrypted` 启用 ChaCha20 加密（构建端与运行时自动注入加密器/解密器，密钥与 Bundle 用密钥独立）。Editor 模拟模式不生效。
- 加密密钥以代码常量存储于 `KeyStore`（`TEngine.CryptoKeys` 程序集），不再以 `.asset` 形式放在 `Resources` 下；Editor 下通过 `Build/加密密钥配置` 面板管理密钥并烘焙到代码，配合 Obfuz `FieldEncrypt` 保护。
- 打包窗口「高级」页「在构建输出目录生成 Catalog」开启后，构建完成时在 AB 输出目录额外生成 `BuiltinCatalog.bytes/json`，整目录复制即可用于 `OfflinePlayMode` 离线加载。
- 修改任何加密密钥后必须烘焙到代码并重新构建资源，旧加密包与缓存不能混用。

### 安装包版本与清单版本线

- 安装包版本（`UpdateSetting.Version`，同时是 ProjectSettings 的 Version）统一在打包窗口「高级 / 版本号」编辑，是构建工具里的唯一写入口；编辑字段、打开窗口、每次构建三处共用 `ApplyAppVersion` 同步到 `UpdateSetting.Version` + `PlayerSettings.bundleVersion`。版本号语义为完整版本号（如 `1.2.5`），不使用范围表达式。
- 该版本号同时是「App 版本线」，资源清单绑定到产出它的那一版 exe 基础包，五层兜底：① 构建单一入口 → ② 远端 URL 拼版本线（`.../{项目}/{平台}/{版本}/{包名}/`）→ ③ `PackageNote.appVersionLine` 校验（不匹配直接拒绝，旧清单无该字段时放行）→ ④ 沙盒根目录 `appline-{版本}/{包名}` → ⑤ 启动守卫 `AppVersionLineGuard` 在 `PlayerPrefs["TEngine.AppVersionLine"]` 不一致时自清理一次沙盒缓存与本地版本记录（首次运行只登记不清理），清理后不再走「远端失败回退本地版本」分支。
- 版本记录的清理归 `IResourceModule.ClearPackageVersionRecords()` 所有，守卫不直接操作 `VersionKey`，外部不会再有第二处直接删版本记录的地方。
- 详见 [Books/Fork/app-version-line.md](../../../../../Books/Fork/app-version-line.md)。

### 桌面多开缓存隔离

桌面平台多进程同时运行时，通过命令行参数 `--yoo-instance <id>` 为每个进程隔离 YooAsset 缓存：`ResourceModule.InstanceId` 非空时，沙盒下载缓存与内置解包目录落到 `{DefaultCacheRoot}/instance-{id}/{PackageName}/`。不传参时目录结构与默认行为完全一致。仅在 `UNITY_STANDALONE || UNITY_EDITOR` 下生效，无跨进程文件锁，相同实例标识仍会冲突。

### HybridCLR 与 Obfuz

- 包已本地化：`com.code-philosophy.hybridclr` / `com.code-philosophy.obfuz` / `com.code-philosophy.obfuz4hybridclr` 从 Git URL 转为 `Packages/` 下的本地（embedded）包，配套一键同步脚本 `sync-hybridclr-local.sh` / `sync-obfuz-local.sh` / `sync-obfuz4hybridclr-local.sh`；同类本地化的还有 `com.cysharp.unitask`（`sync-unitask-local.sh`）与 `com.tuyoogame.yooasset`（原 openupm registry 依赖，`sync-yooasset-local.sh`，锁 `3.0.6`，上游自带 `.meta` 保证工程侧按 GUID 的 asmdef 引用不受影响），详见 [本地化第三方包](../../../../../Books/Fork/local-packages.md)。
- 构建前同步 `AOTMetadataManifest`，缺少补充元数据程序集时中断构建。
- 静态 Obfuz 密钥在 `AfterAssembliesLoaded` 初始化，动态密钥在 `Assembly.Load` 前初始化。
- 多态热更 DLL 的构建顺序为：编译 -> 混淆 -> `GeneratePolymorphicDll` -> 拷贝 `.dll.bytes`。
- 首次发布多态 App 前必须执行 `HybridCLR/ObfuzExtension/GenerateAll`。
- 当前 `disableLoadStandardDll = 0`，热更 DLL 可使用多态格式，AOT 补充元数据可保持标准格式。

## Fork 运行时模块

| 入口 | 作用 | 关键约束 |
| --- | --- | --- |
| `GameModule.Config` | TOML/JSON 轻量运行时配置 | 单项失败可跳过；消费方优先使用 `TryGet` |
| `GameModule.GameScene` | 业务场景切换与展示进度 | UI 只展示 `DisplayProgress`，不控制状态机 |
| `GameModule.Screen` | Windows 多显示器窗口布局 | 仅 Windows Standalone 打包后生效，Editor 下 no-op；配置 `Enabled=false` 可整体禁用 |
| `GameModule.GameObjectPool` | 基于 YooAsset location 的 GameObject 实例池 | 与逻辑对象 `ObjectPoolModule` 不同 |
| `GameModule.Anim` | 基于 PlayableGraph 的代码驱动 3D 动画 | 创建后必须显式销毁 `IAnimPlayable` |
| `GameModule.Network` | PurrNet NetworkManager 生命周期封装 | OnInit 主动查一次 + 懒加载兜底 + `BindNetworkManager` 预制体注入；`StartClient` 无参（地址配在 transport Inspector） |

`TimerModule` 保留旧 API，并新增 `AddLoopCountTimer`。坏帧补触发单帧最多执行 10 次，业务对象销毁时仍需主动移除计时器。

## 业务数据与 UI

- `DataBinding`：纯数据变化通知和代码生成，不依赖 `UIWindow` 或 `GameEvent`。
- `ClientSaveDataMgr`：支持 PlayerPrefs/BinaryFile（Nino 二进制）、版本升级、坏档备份和异步保存。旧版 JSON 存档首次加载自动迁移到 Nino 二进制。
- `DataCenterSys`：管理当前玩家会话数据，不应由持久化存档对象替代。
- UGUI 扩展：`UIButton`、`UIImage`、`UIText`、`RichTextItem` 及常用布局、拖拽和效果组件。
- UI 八层：Bottom/HUD/UI/Top/Popup/Tips/Loading/System，保留旧 ID，增加容量约束、动态 Widget/特效重排和显隐一致性，见 [UI层级与排序](../UI系统/UI层级与排序.md)。
- 第三方 UI 效果插件：已集成 `com.coffee.ui-effect`（材质级 8 大类视觉效果）和 `com.coffee.softmask-for-ugui`（RenderTexture 软遮罩），详见 [第三方UI效果插件](../UI系统/第三方UI效果插件.md) 和 [Books/Fork/third-party-plugins.md](../../../../../Books/Fork/third-party-plugins.md)。
- `Utility.Unity`：补充组件、子节点、Layer、EventTrigger、射线、材质和分辨率等工具。
- `Utility.Json.FromJsonOverwrite`：支持覆盖已有对象。
- `GameEvent.RemoveAllListeners`：支持按事件 ID 批量清理监听。

## 日志与运行时工具

- `UnityLoggerBridge` 将 Unity、Task、UniTask 和未观察异常统一写入持久化日志目录。
- TouchSocket 可通过 `AddUnityDebugLogger()` 接入 Unity Console。
- `EarlyLogBuffer` + `Log.EarlyInfo`/`EarlyWarning`/`EarlyError`：`UnityLoggerBridge` 在 `BeforeSplashScreen` 才就绪，此前（如 `AfterAssembliesLoaded` 阶段的 Obfuz 静态密钥初始化）的日志只进 Console/Player.log、不进文件日志。Early 系列在调用时先入内存缓冲再走常规 Console 路径，`UnityLoggerBridge.Init` 末尾把缓冲补写到文件日志（带 `[Early]` 前缀）并关闭缓冲区（后续 `Enqueue` 变 no-op，避免重复落盘）。详见 [日志系统](../../../../../Books/Fork/logging.md)。
- `GameTickWatcher` 位于独立 `RuntimeTools` 程序集，用于轻量逻辑耗时统计。
- GameObjectPool 调试窗口菜单为 `TEngine Tools/Debugger/GameObject Pool`。

## Editor 与发布流程

打包工具的主要流程为：

```text
编译热更 DLL -> 构建资源包 -> 发布整理 -> 最小包处理
-> 构建 Player -> 编译安装包（Windows: Inno Setup / Linux: debkit 经 WSL 打 deb）
```

主要产物目录：

```text
Releases/
├── Bundles/
├── Windows/{setup.iss, setup.<配置名>.iss, build/, setup/}
├── Linux/{build/, debkit.sh, appConfigs/, output/}
├── Android/build/
├── IOS/build/
├── MacOS/build/
├── WebGL/build/
└── Publish/{平台}/{包名}/
```

所有平台 Player 产物统一归到 `Releases/{平台}/build/`。Player 输出路径使用项目根相对路径（`./` 前缀），由构建链路在使用处转为绝对路径；旧的 `Output/Player/` 路径会自动迁移。AssetBundle 或 Player 构建失败时，安装包阶段必须停止，不能复用旧产物。

安装包采用「文件即变体、模板只读」的多配置档案约定：Windows 以 `setup.iss` 为唯一模板，每份配置对应编辑脚本 `setup.<配置名>.iss`（默认配置名 `generated`），面板「iss 配置」切换后按落盘脚本回填 6 项 `#define`，构建只回写所选脚本；Linux 以 `appConfigs/<配置名>.conf` 为变体，选中即打包该 conf（`debkit.sh -c`），debkit 面板支持 WSL 发行版选择与一键打包，产物为 `Releases/Linux/output/<包名>_<版本>_<架构>.deb`。两平台均可「从模板创建」新变体，BuildCLI 对应 `buildInstaller` / `buildLinuxInstaller` 动作与 `--iss-script` / `--debkit-conf` / `--debkit-distro` 参数。详见 [Fork构建与调试工具](../编辑器工具/Fork构建与调试工具.md) 与 [资源构建与发布](../../../../../Books/Fork/resource-build.md)。

场景枚举使用 `TEngine/场景枚举配置` 打开 Odin 配置窗口维护（配置资产在 `Assets/Editor/SceneTools/SceneEnumGenerator/` 下，Editor-only），通过 GUID 跟踪场景并生成 `SceneType.g.cs`、`SceneConstName.g.cs` 和 `SceneTypeMapping.g.cs`。

场景内动态装饰物使用 DynamicSpawn 占位点加载：占位点序列化 `prefabRef` 弱引用（包裹名 + GUID），运行时 GUID 优先寻址，`location` 字符串保留为回落与代码动态寻址通道；`DefaultPackage` 收集器需开启 `Include Asset GUID`。

## 详细改动文档

| 主题 | 文档 |
| --- | --- |
| YooAsset 3 迁移 | [yooasset-3-migration.md](../../../../../Books/Fork/yooasset-3-migration.md) |
| 热更新 | [hot-update.md](../../../../../Books/Fork/hot-update.md) |
| 资源构建与发布 | [resource-build.md](../../../../../Books/Fork/resource-build.md) |
| 代码混淆 | [obfuscation.md](../../../../../Books/Fork/obfuscation.md) |
| 本地化第三方包 | [local-packages.md](../../../../../Books/Fork/local-packages.md) |
| 运行时配置 | [runtime-config.md](../../../../../Books/Fork/runtime-config.md) |
| 场景系统 | [scene-system.md](../../../../../Books/Fork/scene-system.md) |
| 窗口管理 | [window-management.md](../../../../../Books/Fork/window-management.md) |
| DataBinding | [data-binding.md](../../../../../Books/Fork/data-binding.md) |
| 存档与数据中心 | [save-data.md](../../../../../Books/Fork/save-data.md) |
| UI 扩展 | [ui-expansion.md](../../../../../Books/Fork/ui-expansion.md) |
| GameObject 对象池 | [game-object-pool.md](../../../../../Books/Fork/game-object-pool.md) |
| 动画模块 | [anim-module.md](../../../../../Books/Fork/anim-module.md) |
| 桌面多开 | [desktop-multi-instance.md](../../../../../Books/Fork/desktop-multi-instance.md) |
| PurrNet 网络模块封装 | [purrnet-ds.md](../../../../../Books/Fork/purrnet-ds.md) |
| 第三方 UI 效果插件 | [third-party-plugins.md](../../../../../Books/Fork/third-party-plugins.md) |
