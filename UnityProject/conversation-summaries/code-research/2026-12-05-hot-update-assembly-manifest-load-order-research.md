# 热更程序集清单与依赖顺序研究

日期：2026-12-05。范围：检查 AOT 清单、HybridCLR 编译程序集依赖、CodePackage 收集规则和 `ProcedureLoadAssembly`，并实现热更 DLL 顺序清单。未运行 Player/CodePackage 构建或真机热更。

## 现有链路与依赖

- AOT 元数据由 `AOTMetadataManifest.json.bytes` 提供运行时顺序，位于 `Assets/AssetRaw/DLL/AOT`；HotDll 目前只有 DLL/PDB 资产，运行时按 `UpdateSetting.HotUpdateAssemblies` 原始顺序逐个请求资源并在回调内立即 `Assembly.Load`。
- 当前设置为 `GameProto.dll`、`GameLogic.dll`。`GameLogic.asmdef` 引用了 `GameProto.asmdef`，反向引用不存在，因此依赖边为 `GameProto.dll -> GameLogic.dll`。若先载入 GameLogic，HybridCLR/运行时在解析引用时可能遇到 GameProto 尚未加载的问题。
- CodePackage 的 HotDll Collector 已使用 `CollectBytesOnly`，只收集 `.bytes`。因此 JSON 字节清单可与热更 DLL 一同进入现有 CodePackage，无需改 Collector 或打包流程配置。

## 实现

- `Assets/Editor/TEngineSettingsProvider/TEngineSettingsProvider.cs` 新增 Editor 清单同步器：读取 `CompilationPipeline.GetAssemblies(AssembliesType.Player)` 的声明程序集引用，在 `UpdateSetting.HotUpdateAssemblies` 节点间构造依赖图并用稳定拓扑排序生成加载顺序。互不依赖的节点沿用设置顺序；配置程序集缺失或图有环时保留旧 JSON、不写入错误清单。
- 同步器在脚本域重载后及 UpdateSetting 编辑后排队执行，也可通过 `HybridCLR/Build/Sync Hot Update Assembly Manifest` 手动执行。输出到 `Assets/AssetRaw/DLL/HotDll/HotUpdateAssemblyManifest.json.bytes`；实际 Unity 导入已生成其 `.meta`。
- `HotUpdateAssemblyManifest` 与 `ProcedureLoadAssembly` 同属主程序集，JSON 字段为 `HotUpdateAssemblies`。运行时在 PDB/DLL 请求前加载清单，校验程序集集合与 UpdateSetting 一致；缺失、解析失败或集合不一致时回退设置列表，兼容尚未包含该清单的旧 CodePackage。
- PDB 预取、DLL 的 `Assembly.Load` 顺序以及 `GameApp.Entrance` 收到的热更程序集列表统一遵循清单顺序。EditorSimulate 从 AppDomain 收集程序集时也按该顺序重组，避免依赖 AppDomain 枚举顺序。

## 验证

- Unity Editor `CompileScripts` 完成后运行同步器，日志确认依赖边 `GameProto.dll -> GameLogic.dll`，写出顺序 `GameProto.dll, GameLogic.dll`；JSON 与 `.meta` 均已由 Unity 导入生成。
- `dotnet build UnityProject.sln --no-restore --nologo -v:q -clp:ErrorsOnly`：通过。
- `python .codex/scripts/workflow.py verify --profile code` 未通过：环境缺少 `yaml`、`markdown_it`，且 `.codex/tests` 目录不存在；因此结构检查与工作流单测未运行。该次首次构建还发现静态构造函数签名错误，修正后完整解决方案构建通过。
- 未执行 CodePackage/Player 构建、资源包清单核对或目标设备加载；运行时加载行为仍需随下一次 CodePackage 构建验证。
