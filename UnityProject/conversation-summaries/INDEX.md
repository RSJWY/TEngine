# 会话总结索引

> 本索引仅收录活跃或含待验项的会话总结；已落地且无未决项的历史总结已迁入 `archive/YYYY/`。
> 新增条目按日期倒序追加到顶部，严格遵守单条 5~8 关键词、≤ 40 字结论；维护规范见 [项目文档维护规范](../repowiki/zh/content/项目概述/项目文档维护规范.md)。
> 代码研究见 [code-research/INDEX.md](./code-research/INDEX.md)。

## 2026-10-13
- [RockeyARM 模块去框架化改造（包化 + TEngine 消费侧适配）](./2026-10-13-rockey-arm-deframework-summary.md)
  - 关键词：RockeyArmManager、IRockeyArm、RockeyArmModule、RockeyARM.TEngine.asmdef、RockeyUIMgr、ExitErrorUI、Resources/UIWindow、LicenseError 事件、Logger 注入、Init/Release、ProcedureLaunch、GameApp、Unity MCP 验证
  - 结论：核心零框架依赖可裸用/TEngine 双接入，消费侧完成适配并经 Unity 编译验证 0 错误。

## 2026-09-23
- [UI 脚本生成器集成自研 UI 组件扩展](./2026-09-23-ui-script-generator-fork-components-summary.md)
  - 关键词：UIScriptGenerator、UIComponentName、UIButton、UIText、UITMPText、UIImage、UIRawImage、m_uiBtn
  - 结论：四处同步追加 5 项自研组件规则，m_ui* 与原生前缀并存。
- [模块级自定义异步操作 AsyncOperationModule](./2026-09-23-async-operation-module-summary.md)
  - 关键词：AsyncOperationModule、CustomAsyncOperation、UniTask、CancellationToken、StartOperation、GameEntry
  - 结论：实现独立模块级异步操作体系，支持协程、UniTask 取消与编辑器监控。

## 2026-09-10
- [DynamicSpawn 接入资源弱引用（GUID 寻址）](./2026-09-10-dynamic-spawn-asset-reference-summary.md)
  - 关键词：AssetReference、prefabRef、GetAssetInfoByGuid、IncludeAssetGUID、CompleteSpawn
  - 结论：占位点改 GUID 弱引用主通道并保留 location 回落，编辑器实测通过。

## 2026-08-30
- [YooAsset 资源清单加密解密](./2026-08-30-yooasset-manifest-encryption-summary.md)
  - 关键词：IManifestEncryptor、IManifestDecryptor、ManifestEncrypted、ChaCha20、ManifestChaCha20KeyConfig、ResourceModule
  - 结论：新增按包 ChaCha20 清单加密与独立密钥配置，与 Bundle 加密解耦。

## 2026-08-29
- [YooAsset ArchiveFileBuildPipeline 与 CodePackage 接入](./2026-08-29-yooasset-archive-code-package-summary.md)
  - 关键词：ArchiveFileBuildPipeline、CodePackage、ReleaseTools、ChaCha20、ArchiveBundleDecryptor、ResourceModule
  - 结论：接入归档构建管线与内存解密，CodePackage 默认归档加 ChaCha20 加密。
- [YooAsset 2.x/3.x 差异与运行模式修复](./2026-08-29-yooasset-2-vs-3-and-playmode-fix-summary.md)
  - 关键词：EPlayMode、EditorPrefs、OfflinePlayMode、EditorSimulateMode、YOOASSET_LEGACY_API
  - 结论：梳理 2.x/3.x 行为差异，修复工具将下拉索引误存为 3.x 枚举值问题。
- [YooAsset 3.0.5 无兼容层迁移 [待验]](./2026-08-29-yooasset-3-migration-summary.md)
  - 关键词：YooAsset、InitializePackageAsync、ResourcePackage、IRemoteService、BundleEncryptor、ClearCacheOptions
  - 结论：运行时与编辑器迁至 3.x 原生 API 并编过，待真实远端与真机验证。

## 2026-08-27
- [DGame AnimModule 迁移到 TEngine [待验]](./2026-08-27-anim-module-migration-summary.md)
  - 关键词：AnimModule、PlayableGraph、AnimPlayable、MemoryObject、ModuleSystem、GameModule
  - 结论：PlayableGraph 3D 动画图 9 文件迁移对齐，静态检查零残留待编译验证。
- [DGame Utility 散件迁移到 TEngine（第二梯队） [待验]](./2026-08-27-dgame-utility-migration-summary.md)
  - 关键词：EmptyGraph、NestedScrollRect、CircleLayoutGroup、UIEffectSortingOrder、UIDragListener、EaseUtil
  - 结论：7 散件与 EaseUtil 迁完并修命名空间遮蔽，仍有待验证项。
- [DGame UI 组件扩展迁移到 TEngine（第一梯队） [待验]](./2026-08-27-dgame-ui-expansion-migration-summary.md)
  - 关键词：UIButton、UIImage、UIText、RichTextItem、ListPool、ClickSound、SetSpriteExtensions
  - 结论：四组件与 ListPool 迁完并去 Luban 依赖，待 Unity 编译验证。

## 2026-08-26
- [DGame ClientSaveData + DataCenter 迁移到 GameLogic](./2026-08-26-clientsavedata-datacenter-migration-summary.md)
  - 关键词：ClientSaveDataMgr、BaseClientSaveData、DataCenterSys、DataCenterModule、SaveDataVersion、Newtonsoft.Json
  - 结论：存档系统与数据中心迁入 GameLogic，复用 Singleton。

## 2026-06-30
- [临时会话交接：纯数据 DataBinding 方案 [待验]](./binding-handoff-2026-06-30.md)
  - 关键词：DataBinding、DataBindingModel、DataBindingScope、DataBindingSignal、DataBindingGenerator
  - 结论：纯数据绑定运行时与生成器编译通过，尚未在 Unity 实测生成链路。

## 2026-06-04
- [DeployConfig 控制 Debugger 调试器开关 [待验]](./2026-06-04-deployconfig-debugger-toggle-summary.md)
  - 关键词：DeployConfig、Debugger、DebuggerActiveWindow、ApplyActiveWindowType、ProcedureLaunch
  - 结论：DeployConfig 支持打包后现场控制 Debugger 开关，待实测覆盖时序。

## 2026-06-03
- [ScreenModule 窗口布局控制模块 [待验]](./2026-06-03-screen-module-summary.md)
  - 关键词：ScreenModule、IScreenModule、WindowsScreenNative、SetWindowPos、ScreenConfig.json
  - 结论：Windows 窗口布局模块单屏已验证，多屏已实现待实机验证。

## 年度归档
- [2026 年历史会话总结归档（33 篇）](./archive/2026/) — 2026-05 至 2026-08 已落地或已被替代的历史过程记录，追溯时按关键词检索目录。
