# 代码研究索引

> 本索引仅收录活跃或含待验项的代码研究；已落地/已被替代的过程稿已迁入 `archive/YYYY/`。
> 新增条目按日期倒序追加到顶部，严格遵守单条 5~8 关键词、≤ 40 字结论；维护规范见 [项目文档维护规范](../../repowiki/zh/content/项目概述/项目文档维护规范.md)。

## 2026-12-06
- [UI 框架层级扩充评估 [待验]](./2026-12-06-ui-layer-extension-review.md)
  - 关键词：UILayer、UIModule、UIWindow、UIWidget、HUD、Popup、GetTopVisibleWindow、UIEffectSortingOrder
  - 结论：已扩八层并补排序显隐，29 项逻辑回归通过，Unity 待验。

## 2026-12-05
- [热更程序集清单与依赖顺序研究 [待验]](./2026-12-05-hot-update-assembly-manifest-load-order-research.md)
  - 关键词：HotUpdateAssemblyManifest、CompilationPipeline、assemblyReferences、拓扑排序、ProcedureLoadAssembly、CodePackage
  - 结论：已接入依赖优先清单同步与运行时加载，Player 验证待做。
- [AudioModule 升级实现审核与修正 [待验]](./2026-12-05-audiomodule-upgrade-review.md)
  - 关键词：AudioModule、AudioClipCache、AudioPlaybackScope、AudioLimitRegistry、AudioPreset、AudioPreviewService
  - 结论：已修生命周期与工具边界，构建及 22 项回归通过，Unity 待验。

## 2026-10-22
- [场景切换加载页与“等待场景准备完毕”机制研究](./2026-10-22-scene-switch-loading-ui-research.md)
  - 关键词：GameSceneModule、SwitchSceneUI、suspendLoad、IsSceneLoadDone、OnSceneReady、RegisterInitTask
  - 结论：GameSceneModule 独占控制并落地阶段 3 初始化门闩，加载页可等业务就绪。

## 2026-10-17
- [BuildCLI 与 TEngine 打包工具对齐核查](./2026-10-17-buildcli-clibridge-alignment-check.md)
  - 关键词：BuildCLI、CLIBridge、BuildRequestDTO、BuildFormState、EBuildPipeline、BuildTarget
  - 结论：协议全对齐并修复 4 处枚举映射问题，28 项断言验证通过。
- [YooAsset registry 包转本地 embedded 包研究](./2026-10-17-yooasset-embedded-package-conversion-research.md)
  - 关键词：com.tuyoogame.yooasset、embedded、sync-yooasset-local.sh、YooAsset.asmdef、packages-lock.json
  - 结论：包根在 Assets/YooAsset 且 GUID 一致，锁 3.0.6 零断链。
- [构建产物不可发布目录（BackUpThisFolder/DoNotShip）处置研究](./2026-10-17-build-output-unshippable-folders-research.md)
  - 关键词：BackUpThisFolder_ButDontShipItWithYourGame、IL2CPP、setup.iss、InnoSetupBuilder、Excludes、ValidatePlayerBuild
  - 结论：属 IL2CPP 增量缓存须原地保留，用 iss Excludes 隔离。

## 2026-10-13
- [ROCKEY-ARM Linux SDK 与 Win API 一致性研究及双平台接入实施](./2026-10-13-rockey-arm-linux-win-api-parity-research.md)
  - 关键词：RockeyArmManager、libRockeyARM.so、Dongle_d.dll、StdCall、Cdecl、锁内程序版、双平台网关、设备绑定
  - 结论：Linux 与 Win API 一致，已内建双平台网关。

## 2026-10-11
- [Obfuz 介入 HybridCLR 热更流程的时机与冗余分析](./2026-10-11-obfuz-hybridclr-integration-research.md)
  - 关键词：ObfuscationProcess、ObfuscateHotUpdateAssemblies、GenerateAll、StripAOTDlls、BuildAndCopyDlls、CopyPdbToAssetPath
  - 结论：热更混淆在 Strip 后、MethodBridge 前，已删冗余编译拷贝。
- [HybridCLR v8 → v9 API 变动清单](./2026-10-11-hybridclr-v8-v9-api-diff-research.md)
  - 关键词：HybridCLR、HybridCLRSettings、MethodBridgeAnalyzer、AOTReferenceAnalyzer、SettingsUtil、linkPreserveLevel
  - 结论：破坏面集中在 Editor 命名空间与设置删减，Runtime 与命令 API 稳定。
- [Obfuz v4 + HybridCLR v9 升级影响研究 [待验]](./2026-10-11-obfuz-v4-hybridclr-v9-migration-research.md)
  - 关键词：Obfuz、HybridCLR、obfuz4hybridclr、enabledPasses、BuildDLLCommand、ObfuzConfigWindow
  - 结论：三包升级并去 WaterMark/EvalStack 后 0 错，待重装 il2cpp。

## 2026-09-24
- [TEngine 打包工具 Obfuz 与 AOT 元数据审查 [待验]](./2026-09-24-obfuz-packaging-aot-audit.md)
  - 关键词：Obfuz、BuildAndCopyDlls、CodePackage、AOTMetadataManifest、GenerateAll、AssembliesPostIl2CppStrip
  - 结论：打包工具新增手动 GenerateAll 分流入口，待 Unity 实测验证。
- [Obfuz 启用后业务模块发现失败](./2026-09-24-obfuz-module-discovery-failure.md)
  - 关键词：Obfuz、ModuleSystem、RegisterModule、GameSceneModule、UIJumpControl、Type.GetType
  - 结论：业务模块改按依赖顺序显式 RegisterModule，保留类型名混淆。

## 2026-08-29
- [UIRawImage 扩展可行性研究](./2026-08-29-uirawimage-expansion-feasibility-research.md)
  - 关键词：UIRawImage、RawImage、IMeshModifier、ModifyMesh、uvRect、UIImageDrawEditor
  - 结论：可行，BaseUIRawImage 同构于 UIImage，改 uvRect 可复用绘制。
- [UIText 的 TextMeshPro 版本可行性研究](./2026-08-29-uitext-textmeshpro-version-research.md)
  - 关键词：UIText、TextMeshProUGUI、OnPreRenderText、TMP_TextInfo、TMPShadowExtend、TMPGradientExtend
  - 结论：可行，用 OnPreRenderText 重写三扩展，其余复用 TMP 原生能力。

## 2026-08-28
- [DGame Obfuz 密钥加载分析与 TEngine 方案 [待验]](./2026-08-28-dgame-obfuz-secret-loading-analysis.md)
  - 关键词：ObfuzRuntimeInitializer、AfterAssembliesLoaded、DefaultStaticEncryptionScope、DefaultDynamicEncryptionScope、ProcedureLoadAssembly、ObfuzConfigWindow
  - 结论：静/动态密钥运行时与配置页已落地，待换正式种子与真机链路验证。

## 年度归档
- [2026 年历史代码研究归档（17 篇）](./archive/2026/) — 含已沉淀到 Wiki 的报告、8 月迁移评估/对比稿及 AudioModule 前置评审过程稿，追溯时按关键词检索目录。
