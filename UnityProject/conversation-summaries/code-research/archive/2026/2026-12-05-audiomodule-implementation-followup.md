# AudioModule 修复后实现边界复核

日期：2026-12-05。性质：只读源码研究，未运行 Unity、未修改音频代码。基线为当前磁盘已有的播放句柄与缓存租约实现，不是 Git HEAD 的旧实现。

## 结论

原修复方案的主要结构已经存在，但取消、完成回调、预加载关闭及共享资源交付仍有未闭合边界。性能优化之前应补充这些行为证据与修复。具体执行设计见 [AudioModule 优化方案](../../.plans/2026-12-05-audiomodule-optimization-design.md)，本研究不代表获得执行授权。

## 核对结果

| 位置 | 当前代码事实与推导 |
|---|---|
| `AudioModule.Play`、`AudioAgent.StartRequest` | 播放 token 仅在进入时检查；未见对之后 Loading/Playing/Paused/FadingOut 取消的监听或轮询，无法兑现全过程取消 |
| `AudioAgent.Enqueue`、`AudioModule.StopRequest` | 待播只设 State，未设 Channel；门面通过 request.Channel 路由，待播句柄 Stop 不可达 |
| `AudioAgent.StopRequest/StopCurrent` | 按当前句柄停止会调用清理 pending 的分类级路径，可能停止另一条请求 |
| `AudioAgent.Enqueue` 的 Loading 分支 | 旧请求标终态，但通道仍等待旧资源完成才能 StartPending，新加载响应受旧加载牵制 |
| `AudioClipCache.Acquire/OnLoadCompleted/Fail` | Entry.Handle 在确认有效 Clip 后才赋值；失败完成时 Fail 释放的是仍为 null 的字段，返回的失败 handle 没有进入释放路径 |
| `AudioClipCache.ClearAll`、`AudioModule.PreloadAsync` | 直接清掉 Waiters，未向预加载 CompletionSource 发出终态；无 token 的预加载可能长期不完成 |
| `AudioClipCache.OnLoadCompleted/Trim` | 一次只给一位等待者创建租约并立即同步回调；首位若立即释放非保留项，可在后续等待者获租约前移除并释放资源；回调抛异常也可能阻断后续分发 |
| `AudioClipCache.Acquire` | 字典键仍是原始 location，未实现计划约定的包名+AssetPath 规范键 |
| `AudioClipCache.AcquireRequest.Cancel`、`AudioModule.WaitForPreloadAsync` | Cancel 只移除等待者，不撤销预加载保留意图；token.Register 直接操作 List，后台取消存在跨线程集合访问风险；缓存即时命中可绕过 token 注册 |
| `AudioModule.CompleteRequest` 与失败/Enqueue 路径 | TrySetResult 可执行等待 continuation；部分调用点仍未完成通道字段清理，存在回调重入覆盖新状态的风险 |
| `AudioModule.Restart/InitializeInternal` | 自建根传回 InitializeInternal 后会被当成外部根将 ownsInstanceRoot 置 false，后续 Shutdown 可能遗留自建根 |
| `AudioModule.TryReuseUiSound` | 只记录最后一个地址，A→B→A 无法完整去重；重复 Play 返回同一可控句柄，两个调用者的取消和参数语义未分开 |
| `AudioModule.PreloadAsync(IReadOnlyList)` | 串行 await，可评估有界并发；不能在没有实际测量前量化收益 |
| `AudioPlaybackHandle.WaitForCompletionAsync` | 已有无参等待，没有等待方 token 重载；不能单独结束对循环声音的等待 |
| `AudioAgent.Init/OnLoaded`、`AudioPlaybackRequest`、`IAudioModule.Play` | 声源初始化到模块分类子节点的局部原点；现有请求和公开播放入口没有世界坐标、目标 Transform、偏移或目标丢失策略，SpatialBlend 不能替代完整的 3D 定位能力 |

以上为静态代码事实与触发路径推导；实际音频输出、资源卸载、同步 continuation 顺序和运行环境仍需本项目运行测试，未宣称已复现。

## 复用入口

- [AudioModule.cs](../../Assets/TEngine/Runtime/Module/AudioModule/AudioModule.cs)、[AudioAgent.cs](../../Assets/TEngine/Runtime/Module/AudioModule/AudioAgent.cs)、[AudioClipCache.cs](../../Assets/TEngine/Runtime/Module/AudioModule/AudioClipCache.cs)。
- [AudioPlaybackHandle.cs](../../Assets/TEngine/Runtime/Module/AudioModule/AudioPlaybackHandle.cs)、[AudioPlaybackRequest.cs](../../Assets/TEngine/Runtime/Module/AudioModule/AudioPlaybackRequest.cs)、[AudioCategory.cs](../../Assets/TEngine/Runtime/Module/AudioModule/AudioCategory.cs)。
- [ResourceModule.GetAssetInfo 实现](../../Assets/TEngine/Runtime/Module/ResourceModule/ResourceModule.cs)、[YooAsset AssetInfo](../../Packages/com.tuyoogame.yooasset/Runtime/ResourcePackage/AssetInfo.cs)：提供 PackageName、AssetPath、IsValid。
- [YooAsset Completed](../../Packages/com.tuyoogame.yooasset/Runtime/ResourceManager/Handles/AssetHandle.cs)：订阅已完成 provider 会同步触发回调。
- [ListPool](../../Assets/TEngine/Runtime/Core/ListPool/ListPool.cs)：已有临时列表池，后续减少容器分配优先复用。

当前 Unity 版本仍为 2022.3.62f3。原修复计划记有编译尝试和验证障碍，本次未重复执行或改变这些环境。

用户后续要求补齐空间播放，已将 2D/3D 定点/目标跟随、单次参数、目标丢失和复用清理加入优化方案第 4.5 节，并列为本轮范围；这是设计补充，尚未实现。
