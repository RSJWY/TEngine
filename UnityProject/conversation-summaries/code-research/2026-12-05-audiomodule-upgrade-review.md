# AudioModule 升级实现审核与修正

日期：2026-12-05。授权：用户要求“审核，有问题你直接修改”。审核对象是当前磁盘已有的空间播放、预设、限流、作用域与 Editor 工具实现，并非只读旧版方案。

## 结论

分层与播放身份/租约结构保留。本轮修正请求控制、取消线程、限流、空间同步、资源交付及试听边界，并同步 [优化方案](../../.plans/2026-12-05-audiomodule-optimization-design.md)。完整解决方案构建通过，22 个替身逻辑回归通过；没有把这些结果等同 Unity 音频或 Editor 试听验收。

## 发现和修正

| 问题与触发条件 | 实际修正 |
|---|---|
| scope 生命周期 token 在后台线程取消，注册回调直接操作集合和 AudioSource | 移除直接执行的 token 回调；scope 保存令牌，模块主线程检查取消并收尾；加载交付/真正发声前也检查失效 |
| 预加载取消回调直接修改缓存 List；最后一位等待者取消后未完成句柄仍保留 | 取消等待由主线程推进，交付前检查取消条件；无消费者/保留时释放加载句柄 |
| 缓存回调内立即清池/关闭，后续等待者仍可能收到已失效资源；成功保留提交过早 | 整批交付保护、预建租约、逐回调异常隔离；保留在有效交付后按代次提交；关闭等已有租约结束才最终释放 |
| 完成通知 while 循环不断处理回调生成的新通知，可无限同步重入 | 每批处理进入时的快照；剩余通知登记到 PlayerLoop，不依赖可能已经关闭的 AudioModule.Update |
| 按地址缺少限流入口；空 LimitKey 不补默认值；同键不同上限能绕过约束；全局/作用域字符串键可碰撞 | 为地址入口追加可选 scope/concurrencyOptions；补 PresetId/规范资源键；限制参数冲突拒绝，域键长度编码；Scope 域缺 scope 明确拒绝 |
| scope 仅检查 IsClosed，不验证所属模块和注册身份；结束请求还保留整个 scope | 接受请求时验证拥有者与注册对象；终态解除 scope 引用；批量停止先处理待播，避免待播短暂启动 |
| 已由 scope 暂停后，句柄独立 Pause 被拒绝；Pending/Loading 的暂停不能可靠阻止发声 | 分开记录作用域/用户原因；待播、加载、已暂停都可追加用户原因；交付和延迟启动检查同一门禁 |
| 跟随目标在加载/待播期间销毁仍可能先发声；淡出 Update 的目标丢失收尾后继续推进替代请求 | 所有状态检查目标；发声前重新检查，替代请求启动后退出旧帧分支；KeepLastPosition 清引用并转定点 |
| 定点只在开始赋坐标，父节点移动后声源也被带走；复用留下空间残留 | 当前请求每次 Update 应用其世界位置；释放重置位置/旋转和空间状态；空间覆盖逐字段合并预设，不抹掉未覆盖距离 |
| 分类构造失败前未返回，外层初始化没有拿到半成品清理 | 分类构造阶段自身回滚，校验非有限配置数值和必需 Mixer 分类组 |
| EditorClip 字段在 Player 仍为序列化 Clip 引用，违背预设只存地址的资源边界 | EditorClip 字段/属性限制在 UNITY_EDITOR；运行时仍按 location 加载 |
| 原试听在 EditMode 创建普通 AudioSource，无法保证有效发声；PlayMode 不走模块独立 scope | EditMode 使用有版本检查的 Unity Clip 预览接口；PlayMode 使用工具专属 scope、2D 和非保留缓存，停止不影响游戏 scope |
| Inspector 可不经收集规则把任意资产路径覆盖为 location；未检查重复 ID | 移除直接覆盖地址按钮，保留复制供用户核查；Odin Inspector 低频检查重复 PresetId |
| Scene 工具每次绘制创建标签、画全部请求，且覆盖其他工具 Handles 状态 | 标签随低频快照缓存，默认只画选中实际声源，增加显式全部开关；绘制跟随连线/距离参考球并在 finally 恢复 Handles 状态 |
| 旧方案将含错误的手工编译记成通过，性能步骤未测量却已勾选 | 纠正证据与状态；性能验收保持未完成，未宣称优化百分比或零 GC |

## 验证

1. `dotnet build UnityProject.sln --nologo -v:q -clp:ErrorsOnly`：**通过，0 错误、32 警告**。本项目生成工程包含全部 20 个音频 Runtime 与 3 个音频 Editor 源文件，非遗漏新文件的空构建。
2. `dotnet run --project Tools/AudioModuleTests/AudioModuleTests.csproj`：**22/22 通过**。直接编译实际 Agent/Cache/Scope/Limit/空间参数等源码，使用可控替身制造失败、取消、交付重入、目标销毁、暂停叠加和根移动。没有引入测试包或修改 Unity 依赖。
3. 本机存在打开此工程的 Unity 2022.3.62f3 Editor；读取了进程项目路径和编译日志/程序集时间。没有取得覆盖本轮最终源码的 Unity 重编译及 PlayMode 结果，不能标记通过。
4. 本项目 `Tools/unity.exe` 与 `Packages/com.unity.pipeline` 不存在，且该版本不适用 Unity 6 CLI。本轮不启动第二个 Editor、不借其他工程、不改变许可证或安装工具。

## 残余边界

- EditMode Clip 预览是 Unity 编辑器共享通道，无法承诺与其他 Inspector 同时试听时独立隔离。工具拒绝占用正在使用的通道，提示试听期间不要再启动其他 Clip 预览；内部反射 API 缺失会显示原因。实际发声/关闭清理需在本项目 Editor 验证。
- PlayMode 真正方向/衰减、目标旋转缩放、AudioListener 切换、YooAsset 原生资源卸载、作用域及完成队列的完整集成，还需旧方案第 7 节矩阵的实际运行证据。
- 性能数据未采集。本轮回归替身不包含实际 AudioModule 门面与 PlayerLoop；不声称完成通知和作用域全部集成场景已经实测。
- 当前方法追加了可选参数，源码调用保持可编译；主包与已有热更二进制仍必须匹配版本，完整 .NET 编译不能证明旧 DLL 二进制兼容。

## 关键文件

- [AudioModule](../../Assets/TEngine/Runtime/Module/AudioModule/AudioModule.cs)、[AudioAgent](../../Assets/TEngine/Runtime/Module/AudioModule/AudioAgent.cs)、[AudioClipCache](../../Assets/TEngine/Runtime/Module/AudioModule/AudioClipCache.cs)。
- [AudioPlaybackScope](../../Assets/TEngine/Runtime/Module/AudioModule/AudioPlaybackScope.cs)、[AudioLimitRegistry](../../Assets/TEngine/Runtime/Module/AudioModule/AudioLimitRegistry.cs)、[AudioPreset](../../Assets/TEngine/Runtime/Module/AudioModule/AudioPreset.cs)。
- [试听服务](../../Assets/TEngine/Editor/AudioModule/AudioPreviewService.cs)、[预设 Inspector](../../Assets/TEngine/Editor/AudioModule/AudioPresetInspector.cs)、[Scene 可视化](../../Assets/TEngine/Editor/AudioModule/AudioSourceSceneView.cs)。
- [逻辑回归说明](../../Tools/AudioModuleTests/README.md)、[项目 Wiki 契约](../../repowiki/zh/content/音频系统/播放句柄与资源所有权.md)。
- 前置阶段研究（已归档）：[设计初评](./archive/2026/2026-12-05-audiomodule-design-review.md)、[当前设计复核](./archive/2026/2026-12-05-audiomodule-design-verification.md)、[修复后实现边界复核](./archive/2026/2026-12-05-audiomodule-implementation-followup.md)。

没有提交、推送、改 Scene/Prefab YAML 或覆盖用户无关修改。
