# AudioModule 当前设计复核

日期：2026-12-05。范围：当前磁盘上的 AudioModule 全部 C#、AudioSetting、资源句柄实现、启动设置和 UIButton 调用。本文为静态代码研究，没有修改框架、业务代码或 Unity 资源，没有进行运行时复现。

## 结论

Module → Category → Agent 的职责划分、分类 Mixer 和启动时预建 AudioSource 值得保留；当前实现的播放状态、请求身份和资源所有权尚未闭合，不适合直接作为复杂业务长期依赖的音频基础设施。建议保留分层，优先修复状态与所有权，再完善接口。

当前配置为 Sound 4、UISound 4、Music 1、Voice 1，共 10 个预建声源。预建减少播放期间创建 GameObject 的开销，但不能据此声称整个播放路径零 GC：抢占会创建 LoadRequest，资源句柄也有分配。

## 源码证据

- [AudioModule](../../Assets/TEngine/Runtime/Module/AudioModule/AudioModule.cs)：属性、初始化、重启、播放门面、资源池、Update。
- [AudioCategory](../../Assets/TEngine/Runtime/Module/AudioModule/AudioCategory.cs)：通道分配与抢占。
- [AudioAgent](../../Assets/TEngine/Runtime/Module/AudioModule/AudioAgent.cs)：加载、播放、暂停、停止、回调、销毁。
- [AudioData](../../Assets/TEngine/Runtime/Module/AudioModule/AudioData.cs)、[状态枚举](../../Assets/TEngine/Runtime/Module/AudioModule/AudioAgentRuntimeState.cs)、[公开接口](../../Assets/TEngine/Runtime/Module/AudioModule/IAudioModule.cs)。
- [AudioGroupConfig](../../Assets/TEngine/Runtime/Module/AudioModule/AudioGroupConfig.cs)、[AudioSetting](../../Assets/TEngine/Settings/AudioSetting.asset)。
- [AssetHandle](../../Packages/com.tuyoogame.yooasset/Runtime/ResourceManager/Handles/AssetHandle.cs)、[HandleBase](../../Packages/com.tuyoogame.yooasset/Runtime/ResourceManager/Handles/HandleBase.cs)、[ProviderBase](../../Packages/com.tuyoogame.yooasset/Runtime/ResourceManager/Providers/ProviderBase.cs)。
- [UIButton 点击音效](../../Assets/GameScripts/HotFix/GameLogic/Module/UIModule/Expansion/UIButton/Extend/UIButtonClickSoundExtend.cs)、[启动设置恢复](../../Assets/GameScripts/Procedure/ProcedureLaunch.cs)。

## 1. 请求状态与通道状态混在一起

### 异步加载没有真正占住通道

`AudioCategory.Play:134` 以 `AudioData?.AssetHandle == null || IsFree` 判断可用。首次异步加载时 Agent 已经是 Loading，但 AudioData 要到完成回调才赋值，因此第二次 Play 仍会选中这个通道，进入 `_pendingLoad`；连续请求会覆盖 pending，其他预建通道可能仍然闲着。

这会让“4 通道异步并播”在首次加载阶段退化成单通道等待与请求替换。资源已完成、回调同步执行时不一定出现，触发条件是加载确实尚未完成。

### Stop 不终止请求

`AudioAgent.Stop:283-297` 只停止 AudioSource 并改状态，没有取消加载、清除 pending 或标记请求过期。`OnAssetLoadComplete:350-364` 不检查停止状态，加载完成后仍可调用 Play。分类关闭和 Shutdown 都使用 Stop，因此也缺少阻止迟到回调恢复播放的保障。

### 新请求会改写旧请求的所有权

`Load:243` 在判断是否能立即加载之前就覆盖 `_inPool`。例如非池化 A 尚在加载，池化 B 进入 pending，A 完成时会按 B 的池化标志处理；反向则可能对原本借用的池句柄执行 Dispose。池化策略必须属于一次请求或一份资源租约，不能放在可被后续请求覆盖的 Agent 字段中。

### 暂停状态缺失

Pause 仅调用 AudioSource.Pause，Update 仍以 `!isPlaying` 将 Playing 改成 End；该 Agent 随后可被重新分配。Unity 官方 AudioSource.isPlaying 文档明确说明暂停时返回 false。

准确结论是“暂停期间通道保留与状态恢复不可靠”。如果没有发生抢占，UnPause 仍可能恢复底层 AudioSource，不能断言它永远无法恢复。

### 淡出使用逻辑时间

`AudioModule.Update:566` 忽略 realElapseSeconds，淡出计时使用 elapseSeconds。暂停游戏使逻辑时间为零时，淡出以及淡出之后的 pending 请求都会停住。音频淡出应有明确的独立时间策略。

## 2. 共享缓存没有独立的所有权协议

`IAudioModule.AudioClipPool` 直接公开可替换的 Dictionary，Agent 与池共享同一个 AssetHandle 对象，AudioData 通过 InPool 决定是否释放，但没有借用计数或独立句柄。

- Agent 加载完成后 `TryAdd` 的失败结果被忽略，独立加载出的重复句柄可能无人释放；缓存命中再次提交同一句柄则不能直接 Dispose，不能机械地“TryAdd 失败就释放”。
- PutInAudioPool 是加载前 ContainsKey、完成后 Add，重叠的同地址预加载会重复提交，完成时可能键冲突。
- Remove/Clean 直接 Dispose 缓存句柄，不检查正在播放的借用者。本地 YooAsset 的 Release 会减少 Provider 引用，零引用时尝试卸载；能确认资源保护提前结束，是否立即打断声音还取决于其他引用及卸载条件。
- Destroy 仅处理已写入 AudioData 的句柄，没有持有、取消或回收正在加载的句柄；完成回调可能访问已经销毁的 AudioSource。
- 播放自然结束和 Stop 不回收 AudioData；非池化资源通常留到通道再次加载或 Destroy。Shutdown 只 StopAll + CleanSoundPool，不遍历回收非池化 AudioData。

建议明确“缓存持有一份所有权，播放期间持有一份租约”。移除缓存只释放缓存所有权，最后一个播放租约结束再允许卸载；预加载还要合并进行中的请求，并有生命周期取消机制。

## 3. 音量、静音、启用状态互相干扰

- `Enable=false` 写 AudioListener.volume=0；随后 `Volume=x` 无条件重新写 AudioListener.volume=x，总开关仍是 false 但声音可能恢复。赋值顺序影响结果。
- `MusicEnable=false` 同时禁用分类、停止当前播放，并将 Mixer 写为 -80dB，和注释中的“仅零音量”不一致。再次启用不会主动恢复已停止的音乐。
- MusicVolume setter 不保留 MusicEnable 的静音状态；MusicEnable getter 又从 dB 推导开关，存在分类仍禁用但 getter 返回 true 的情况。
- 初始化只把配置 Volume 写进 `_categoriesVolume`，没有同步应用至 Mixer；AudioGroupConfig.Mute 没有被消费。业务启动之后写入 Music/Sound/UISound 的偏好值，不能证明配置本身正确生效，Voice 也没有同样的恢复入口。

建议独立保存用户音量、静音和分类启用状态，通过统一 Apply 方法计算最终输出。持久化可由项目已有的设置/存档层负责，不要求底层 AudioModule 自己写盘。

## 4. 对外暴露可复用 Agent，缺少单次播放身份

Play 返回 AudioAgent，Agent 有 Stop/Pause/UnPause，确实可以停止单条声音；问题是同一个 Agent 会被后续播放复用。

业务保存 A 的 Agent，A 播完后通道被 B 复用，业务再调用旧引用 Stop，实际停止的是 B。暴露 AudioResource 和可变 AudioClipPool 也允许业务绕过模块状态与所有权。

建议 Play 返回带 generation/requestId 的播放句柄，Stop/Pause/查询先验证身份，通道复用使旧句柄失效。完成结果应区分自然结束、停止、抢占、取消和加载失败。没有完成通知会妨碍语音串联；不要求所有项目都加入复杂音频调度系统。

## 5. 通道策略应按分类定义

所有分类通道满时都复用累计 Duration 最大的 Agent，并先淡出 0.2 秒。UI 点击音效因此可能延后，音乐只有一个通道也无法在这一结构下真正交叉淡入淡出。

建议 UI 使用立即响应、短间隔去重或丢弃策略；战斗音效可按优先级/距离抢占；音乐按需求使用双声源过渡。不要为所有类别固定使用同一套 0.2 秒等待策略。

默认 Play 为同步加载，UIButton 只传 bInPool:true，因此冷缓存点击仍走同步资源加载。缓存改善重复播放，不能解决第一次读取的阻塞；可采用异步预加载就绪后再播放，并提供明确的默认异步入口。

## 6. 次要问题与边界

- AddAudio 追加 null，但选路先访问 Agent.AudioData，扫描到新增空槽时会空引用；已有空闲通道提前返回时不会立即触发，不能声称“增加后下一次播放必崩”。
- `_duration` 从 Load 开始累计，包含加载与空闲时间，只能近似请求年龄，不是准确播放时长。
- 新 Play 的 loop/volume 在 Category.Play 返回后写入；若旧声音正在淡出，这些参数会提前作用于旧声音。应和 pending 请求一起保存，在开始新播放前统一应用。
- 没有模块内的 spatialBlend 配置，3D 衰减参数缺少完整入口；业务可通过公开的 AudioResource 自行修改，因此不能说“完全无法设置”。
- 每声道一个 Mixer 子组有调试用途，但没有差异化效果需求时会增加维护成本；分类组 + AudioSource 音量通常已经足够。
- Resources.Load 的 Mixer 可作为主包固定基础资产，这本身不是错误；需要 Mixer 热更新时才应改变其加载边界。
- AudioData.DeAlloc 先归池再清理，与项目已有 MemoryPool.Dealloc 的顺序相反；可复用现有封装。Restart 也未销毁分类根节点。

## 对已有初评的修正

[同日初评](./2026-12-05-audiomodule-design-review.md) 保留原文。本文修正其中“不能单条停止”“暂停永远无法恢复”“AddAudio 后第一次播放必崩”“Dispose 必立即卸载”“Resources 路径天然设计错误”等过强结论，也不沿用“5 个 P0”的严重度划分。多数风险需要并发加载、重启、停播或缓存清理等具体触发条件，不能统一等同生产级紧急事故。

本文补充了初评遗漏的加载中通道误分配、Stop 后迟到回调复播、请求之间覆盖池化策略、总开关被音量赋值绕过、音乐开关与 getter 不一致、默认同步调用以及播放句柄过期问题。

## 建议实施顺序（仅建议，未执行）

1. 修正状态机：Loading/Playing/Paused/Fading/Ended/Disposed；Stop/Destroy 使旧请求失效，完成回调验证 requestId。
2. 收口资源所有权：请求私有池化策略、进行中请求合并、播放租约、结束与 Shutdown 对称释放。
3. 统一音量/静音状态，应用配置中的默认值。
4. 引入单次播放句柄与结束结果，保留业务门面；明确异步与预加载策略。
5. 按实际需求加入分类抢占、UI 去重、音乐过渡和 3D 声源配置。

后续改动涉及框架层，需要用户明确授权。验证应覆盖上述触发场景，并同时取得 .NET 与本项目 Unity 运行证据；本次研究不代表这些场景已经运行验证。

## 本次文档检查

复核文档 14 个本地链接及研究索引 28 个链接均可达，索引 diff 无空白错误。`verify --profile docs` 未通过：当前 Python 缺少 yaml、markdown_it，工作流测试发现入口 `.codex/tests` 不可导入。没有将此全检报告为通过，也未为纯文档研究连接 Unity 或构建 C#。
