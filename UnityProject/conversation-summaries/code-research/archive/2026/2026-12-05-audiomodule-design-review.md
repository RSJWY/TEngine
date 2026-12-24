# AudioModule 设计评审（TEngine Runtime）

> 评审对象：`Assets/TEngine/Runtime/Module/AudioModule/`（9 个类型）
> 关联资产：`Assets/TEngine/Runtime/Module/AudioModule/Resources/AudioMixer.mixer`、`Assets/TEngine/Settings/AudioSetting.asset`
> 关联业务：`Assets/GameScripts/Procedure/ProcedureLaunch.cs`、`Assets/GameScripts/HotFix/GameLogic/GameModule.cs`、`UIButtonClickSoundExtend.cs`
> 日期：2026-12-05　性质：代码研究 / 设计评审（未改动任何代码）

## 一、一句话结论

**分层骨架（Module → Category → Agent + Mixer 三层增益）是正确且成熟的，但实现层有 5 个会真实咬人的缺陷，接口层缺 3 项做游戏必需的能力，配置层有 2 处"配了不生效"的死配置。**
定位为"能跑通、边界不清楚的中上等脚手架"，距离"业务可以放心依赖"还差一轮止血 + 一次契约收口。

## 二、现有职责与数据流

```
IAudioModule / AudioModule      ── 门面：总音量、分类开关、分类音量、池、Update 驱动
   ├─ AudioCategory[4]          ── 一条轨道：MaxChannel 个 AudioAgent + 一个 Mixer 分类组 + 一个空父节点
   │    └─ AudioAgent[n]        ── 一个 AudioSource（预分配）+ AudioData（AssetHandle 持有者）
   ├─ AudioGroupConfig[]        ── 每轨道的配置：音量/通道数/3D 衰减
   └─ AudioClipPool             ── location → AssetHandle 的共享表
```

增益三层：`AudioListener.volume`（总开关）→ `AudioMixer` 的 `Master/<分类>` 与 `Master/<分类>/<分类> - <i>`（分类与每声道）→ `AudioSource.volume`（单次播放）。
`AudioSetting.asset` 实际配置：Music(1 通道, 0.5) / Sound(4, 0.5) / UISound(4, 0.5) / Voice(1, 0.5)；mixer 里对应分组与 `Sound - 0..3` 等子组**确实存在**，暴露参数含 `MasterVolume`、`MusicVolume`、`SoundVolume`、`UISoundVolume`、`VoiceVolume` 及每声道 `xxxVolume0..3`。

## 三、设计得好的地方（维持，勿在重构中丢）

1. **分类用 enum + 数组下标**（`AudioModule.cs:23-24`），`(int)AudioType.Max` 定容、`Initialize` 一次建齐、`Update`/`StopAll` 遍历零分配。比 `Dictionary<AudioType, ...>` 快且不会漏分类。
2. **通道预分配，播放期零 Instantiate**（`AudioCategory.cs:94-99` → `AudioAgent.Init`）。4 类共 10 个 AudioSource 在启动时建好，运行期无 GC 峰，这是音效模块最重要的性质。
3. **三层增益与资产一致**，能天然支撑"总音量 / 分类开关 / 分类音量 / 单次音量"四档设置面板，且每声道有独立子组，便于在 Audio Mixer 里看电平、做 A/B。
4. **资源加载全部走 `ResourceModule` 句柄**（`LoadAssetSyncHandle` / `LoadAssetAsyncHandle`），`AudioData` 用 `MemoryPool` 复用，`InPool` 标记区分"共享常驻"与"随用随释放"，方向正确。
5. **抢占策略是显式的**：`_pendingLoad` + `Stop(true)`（`AudioAgent.cs:268-277`）表达"新音效等旧音效淡出后再播"，比硬切好，且注释写清了意图。
6. **`_bUnityAudioDisabled` 探测**（`AudioModule.cs:362-377`）确实规避了"Editor 里关掉音频后业务崩溃/报警"的常见坑（实现方式见缺陷 3.7）。

## 四、真实缺陷（按严重度）

### P0 会崩 / 会泄漏 / 功能直接失效

| # | 位置 | 问题 |
|---|---|---|
| 1 | `AudioCategory.cs:106-113` + `:132-144` | `AddAudio(n)` 往列表塞 `null`，而 `Play` 的选路循环先解引用 `AudioAgents[i].AudioData` 再判 `IsFree` → **`AddAudio` 之后第一次 `Play` 必 NRE**；`:148-151` 的惰性 `Create` 分支因此永远走不到。 |
| 2 | `AudioAgent.cs:383-389` | `Playing` 状态下用 `!_source.isPlaying` 判结束。而 Unity 里 **paused 的 AudioSource `isPlaying == false`** → `Pause()` 后下一帧被判 `End`，通道被标记空闲、可能被别的请求抢走，`UnPause` 永远等不到。**Pause/UnPause 实际不可用。** |
| 3 | `AudioAgent.cs:419-430` | `Destroy()` 不取消挂起的 `handle.Completed += OnAssetLoadComplete`，也不 Dispose 句柄。销毁后回调仍会触发并访问已销毁的 `AudioSource`（MissingReferenceException），且 `!_inPool` 的句柄永不归还（引用计数泄漏）。`Restart()` 正好会走这条路径。 |
| 4 | `AudioAgent.cs:330-334`、`AudioModule.cs:506-513`、`:529-534`、`:547-551` | 共享句柄没有所有权模型：`TryAdd` 返回值被忽略 → 同帧两路加载同一 path 时**第二个句柄永不 Dispose**（`AudioData.InPool=true` 时 `RecycleToPool` 也不 Dispose）；`PutInAudioPool` 是"先 `ContainsKey` 后异步 `Add`"（异步回调里 `Add` 会抛 `ArgumentException`，且与 `TryAdd` 语义不一致）；`RemoveClipFromPool`/`CleanSoundPool` 直接 `Dispose` 共享句柄，而 agent 的 `_source.clip` 还指着它 → **播到一半的 AudioClip 被卸载**。 |
| 5 | `AudioModule.cs:560-569` | `Update` 把 **`elapseSeconds`（逻辑时间）** 传给淡出计时。`timeScale=0`（暂停/过场/UI 冻结）时淡出永不结束 → `_pendingLoad` 卡死、被抢占的轨道长期停在低音量。方法签名里本来就有 `realElapseSeconds`。 |

### P1 语义/契约错误（不一定崩，但业务会踩）

6. **抢占语义与注释不符，且 `else` 是死代码**（`AudioCategory.cs:132-164`）：`Duration` 是"自上次 Load 起的累计时间"，所以选的是**最老的那一路**而非"最久播放"；`freeChannel >= 0` 之外的分支（`:161` 的 `Log.Error("Here is no channel")`）**永远进不去**——列表非空时循环保证 `freeChannel` 有值。结果是"通道满"这个状态被静默吞掉，全部变成抢占。
7. **播放参数在开始播放之后才写入**（`AudioModule.cs:448-457`）：`Category.Play` 内部同步路径已经 `_source.Play()`，返回后才设 `IsLoop`/`Volume`。短音效这一帧已开始播，循环标志对已开始的短音效基本无意义。
8. **音频禁用会污染持久设置**：`_bUnityAudioDisabled` 为真时所有 setter 静默 `return`、getter 返回 `0/false`（`AudioModule.cs:44-316`）。`ProcedureLaunch.InitSoundSettings`（`:207-216`）用 PlayerPrefs 回填 → 回填被吞，界面读到"全静音"，用户开一次设置面板再保存就把真实配置写成静音。需要把"读取真值"和"生效值"分开。
9. **`AudioMixer.SetFloat` 的返回值全部被忽略**（`:116`、`:143`、`:170`、`:197`、`:234`、`:238`）。mixer 暴露参数名是字面量契约，改名/写错**不会有任何报错**，只有"调音量没反应"。另外 `SoundVolume` 的 setter 用的是裸字符串 `"SoundVolume"`（`:143`），与其余三个用常量的写法不一致。
10. **3D 配置形同虚设**：`AudioGroupConfig.audioRolloffMode/minDistance/maxDistance` 写进了 AudioSource（`AudioAgent.cs:225-227`），但 **`spatialBlend` 从未被设置（默认 0 = 2D），也没有任何公开 API 能设**。于是 `AudioSetting.asset` 里 Music 的 15/50、Sound 的 1/500 全是无效旋钮；`AudioAgent.Position`（`:132-136`）因此也无意义，且 `_transform` 为 null 时直接 NRE。
11. **设置不落盘**：`Constant.Setting.MusicVolume/SoundVolume/UISoundVolume/*Muted` 在整个工程里**只有读、没有任何写入点**（`ProcedureLaunch.cs:209-214` 是唯一使用处）。改完音量重启即回默认——这是功能缺口，不是 bug。

### P2 代码卫生（重构时顺手做）

12. **死配置双轨**：mixer 暴露了 `SoundVolume0..3`/`UISoundVolume0..3`/`MusicVolume0`/`VoiceVolume0` 等每声道参数，但代码只用 `_source.volume` 做单路音量，这些参数无人写。两套单路音量通道并存，后来人无法判断哪套生效。
13. **`Restart()` 泄漏空节点**（`:401-430`）：只 Destroy agent 的 GameObject，不 Destroy `AudioCategory.InstanceRoot`（`AudioCategory.cs:92-93` 每类新建），反复 Restart 会在 `[AudioModule Instances]` 下累积空节点。
14. **初始化强耦合、失败无指向性**：`Settings.AudioSetting`（`:325`）依赖场景里的 `Settings` 单例（`FindObjectOfType`），无该对象的场景（测试场景/专用服务器）直接 NRE；`_audioGroupConfigs.First(...)`（`:392`）缺分类抛 `InvalidOperationException`；`FindMatchingGroups("Master")[0]`（`AudioCategory.cs:88`）在无 Master 组时 `IndexOutOfRange`。三处都该给出"哪个资产缺哪一项"的可读报错。
15. **`Resources.Load<AudioMixer>("AudioMixer")`（`:386`）绕过 YooAsset**：mixer 位于 `.../AudioModule/Resources/`，永远进不了热更包，改一次 mixer 就要重打主包；与同模块内 AudioClip 走句柄的平台假设直接冲突。
16. **`_bUnityAudioDisabled` 判空散落 20+ 处**（每个属性 get/set 各一份复制），已有"空实现"分支却用粘贴实现，可收口成 NullObject 或单一入口。
17. **`AudioData.DeAlloc` 顺序反了**（`AudioData.cs:57-63`）：先 `MemoryPool.Release`（`MemoryPool.MemoryCollection.cs:83-98` 只调 `Clear()` 并入池）再 `RecycleToPool()`。当前单线程侥幸不出事，但对象已回到池中才执行 Dispose，属于随时会咬人的顺序。
18. **异步用回调而非 UniTask**（`AssetHandle.Completed += OnAssetLoadComplete`、`handle => AudioClipPool?.Add(...)`），无取消语义。框架代码可宽容，但这恰是本模块最容易出错的地方（缺陷 3/4 都源于此）。

## 五、缺失的必需能力（设计层）

- **没有"某一次播放"的标识**：`Play` 把内部状态对象 `AudioAgent` 直接交给业务，业务可改 `IsLoop`/`Volume`、可 `Destroy`，但**不能只停这一条**（只能按分类停或全停），也无法查询"某音效是否在播"。缺 `AudioHandle` 这类只读句柄。
- **没有播放完成回调**：做不到"语音播完接续下一句""BGM 播完自动下一首"，只能靠外部计时猜测。
- **没有节流/去重**：UI 连点会把 4 个 UISound 通道互相抢占（每一次都触发 fadeout + 重载），既吞音效又制造加载抖动。
- 次要：无淡入/交叉淡出、无 pitch 与随机变调、无声源跟随 Transform、无 `priority`/遮挡低通，`Play` 返回 null 的四种原因（分类关闭/通道满/加载失败/模块禁用）不可区分。

## 六、建议的改动路线（未执行，等用户决定；涉及框架层需授权）

**第 1 步：止血（不改架构，每处 ≤ 10 行）**
1. `Play` 选路循环加 `AudioAgents[i] == null ||` 判空（或删掉 `AddAudio`）。
2. `Update` 用 `realElapseSeconds` 驱动淡出计时，`elapseSeconds` 只用于播放时长累计。
3. `Destroy` 里取消 `Completed` 订阅并 Dispose 挂起句柄；`_source` 置空。
4. `TryAdd` 失败即 `Dispose`；`PutInAudioPool` 改 `TryAdd` 并在回调内判重；给共享句柄加引用计数或用"池所有权"统一回收。
5. Pause 单独一条状态（`Paused`），`Update` 判结束改为 `state == Playing && !_source.isPlaying`。
6. `SetFloat` 结果在 Editor 下断言 + 参数名常量化；补 `spatialBlend`（或从 `AudioGroupConfig` 增字段）。

**第 2 步：契约收口（接口层，影响调用方）**
7. 新增只读 `AudioHandle`，`Play` 返回它；`AudioAgent` 的写属性改 `internal`。
8. 增 `Stop(AudioHandle)`、`IsPlaying(path)`、`event Action<AudioHandle> Completed`。
9. UISound 增加同帧同 path 去重（或最小间隔）。

**第 3 步：配置与持久化**
10. 音量/开关写回 `Utility.PlayerPrefs`（或统一走 `ClientSaveDataMgr`，符合红线 20），并在 `ProcedureLaunch` 之外提供保存入口。
11. mixer 改由 `Settings`/`AudioSetting` 资产直接引用或走 `ResourceModule` 句柄，去掉 `Resources.Load` 硬路径（**框架改动，需用户明确同意**）。
12. 初始化三处失败改为带上下文的可读异常；清理 mixer 中无人使用的每声道暴露参数与 `AudioCategory` 上的 `[Serializable]`。

## 七、验证建议

- 单测/编辑器测试：`AddAudio` 后 `Play` 不抛；Pause 后 `IsFree == false`；`Restart` ×3 后 `[AudioModule Instances]` 子节点数不增长；`timeScale=0` 下抢占淡出仍能完成。
- 泄漏验证：`PutInAudioPool` 同一 path 并发两次后 `AssetHandle` 计数不增长；`CleanSoundPool` 后正在播放的 agent 不出现空 clip。
- 手工验证：Editor 关闭音频（`AudioSettings.unityAudioDisabled`）下启动 → 设置面板不应读出"全静音"；音量改后重启保持。
