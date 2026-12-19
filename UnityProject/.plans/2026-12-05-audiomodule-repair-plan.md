# AudioModule 修复计划

- 日期：2026-12-05。
- 状态：**已实施（阶段 0–3 完成、阶段 4 验证部分受阻，见第八节）**。
- 本次授权范围：制定并保存计划；没有执行框架修复、业务迁移、资源写入、依赖安装或提交。
- 目标：保留 Module → Category → Agent 与 Mixer 分类架构，修复播放状态和资源所有权，提供可安全控制单次播放的接口。
- 依据：[当前设计复核](../conversation-summaries/code-research/archive/2026/2026-12-05-audiomodule-design-verification.md)。同日初评中的过强结论以复核为准。
- 后续优化：[AudioModule 优化方案](./2026-12-05-audiomodule-optimization-design.md) 基于本文件实施记录对应的新代码，补齐取消、预加载、资源交付与测量方案；该方案尚未执行。
- 实施位置包含 `TEngine.Runtime`，属于框架改动；开始实施时以用户后续对本计划的执行指令为依据，不因计划已经存在而自行执行。

## 一、范围与实施约束

本轮完成：请求状态、取消/停播/销毁、共享缓存释放、暂停、播放句柄、音量与静音、默认异步调用、UI 通道响应、配置默认值和必要回归。

本轮保持 Mixer 现有资产与声道分组，Mixer 仍可作为主包 Resources 基础资产。保留当前 4 类音频与初始通道数，不改音频内容和项目存档格式。

交叉淡入淡出、距离/优先级抢占、动态跟随声源、随机变调、遮挡、复杂队列和新设置面板列为后续能力，不作为本轮完成条件。3D 本轮只补齐明确的配置入口和参数验证，不引入新的空间音频系统。

实施前重新读取磁盘文件与调用方，保留所有已有修改；不创建分支，不提交/推送。不得手改 Scene/Prefab YAML、GUID、meta；新增脚本的 meta 由当前工程 Unity 生成。业务仍通过 `GameModule.Audio` 访问，加载继续使用现有 ResourceModule/YooAsset 3 句柄，不改资源框架、不接入 Luban。

## 二、已经确定的设计契约

### 1. 请求、通道与资源分开管理

- 每次 Play 建立独立请求，保存 location、loop、volume、加载方式、缓存意图、取消令牌及唯一编号；排队不能覆盖正在加载或播放的请求参数。
- Agent 只管理一条声源通道；通道状态明确区分 Idle、Loading、Playing、Paused、FadingOut、Disposed。Loading、Paused 和 FadingOut 都不属于空闲。
- 请求通过完成结果区分 NaturalEnd、Stopped、Preempted、Canceled、LoadFailed、Rejected、Shutdown；每个请求只结束一次。
- 模块维护生命周期代次，通道维护请求代次。异步完成、取消与播放控制均验证代次，旧回调不得影响新通道或新模块生命周期。
- 所有声源操作和状态变更在 Unity 主线程执行；取消回调若来自其他线程，只登记取消或切回主线程处理。

### 2. 资源缓存统一持有所有权

- 复用 `IResourceModule.GetAssetInfo` 解析资源，以默认包身份与规范化 AssetPath 建立内部键，避免写入 Address、查询原始 path 的混用；本轮不新增多包播放 API。
- 内部缓存项独占一个底层 AssetHandle，记录进行中的加载、缓存保留标记、等待请求以及播放租约数量。Agent 不直接 Dispose 借来的共享句柄。
- 同键并发请求合并进行中的加载。`bInPool=true` 表示缓存保留；非池化请求只持有播放租约，资源结束后可自动释放。
- 只有缓存保留已解除、没有播放租约且没有有效加载等待者时，才能释放句柄；播放结束前先停止/解除 AudioSource.clip，再释放租约。
- Clean/Remove 只解除缓存保留和旧预加载意图，正在播放的租约继续有效。清理前开始的加载不能在完成后重新填回缓存。
- 某个请求取消仅移除自己的等待/租约，不取消其他请求仍需要的共享加载。加载失败向所有有效等待者报告并释放失败句柄，后续请求允许重试。
- 缓存字典和底层句柄不再作为可写公共接口暴露；必要诊断仅提供不带资源所有权的只读数据。

### 3. 播放控制以请求身份为准

- `Play` 返回拟新增的 `AudioPlaybackHandle`，不再返回会被复用的 AudioAgent；句柄关联模块生命周期与请求编号。
- 通过门面提供按句柄 Stop/Pause/UnPause/查询与结束等待；旧句柄操作返回失败或无效状态，不影响新播放。
- 结束等待使用 UniTask，等待取消只取消等待；传入播放请求的 cancellationToken 才取消该次播放，两种语义写入 API 注释。
- 完成通知在内部状态和资源归属更新后发出，允许回调里再次 Play/Stop；清除终态记录时不得留下无限增长的请求字典。

### 4. 音量与静音不再从输出反推

- 用户音量、用户开关与实际音频后端是否可用独立保存，getter 不从 Mixer dB 或 Editor 禁音状态反推。
- 总输出为 `Enable ? Volume : 0`；分类输出为 `CategoryEnable ? CategoryVolume : 0`。设置音量不能绕过关闭状态，音量 0 也不改变用户开关真值。
- 推荐统一所有 `*Enable` 为输出静音开关，不再隐式 Stop；已有与后续接受的播放继续维护时间线。真正结束播放使用 Stop，暂停使用 Pause。此行为变化必须在迁移文档中说明。
- 初始 Volume/Mute 同步应用到输出；Editor 音频禁用时仍保留用户设置。Mixer 参数名常量化，参数缺失给出带名称的日志。
- 沿用现有项目设置读取位置；本轮不在音频框架内新建存档，不主动扩展设置面板或另建持久化系统。

### 5. 加载和满通道策略明确化

- 保留 Play 的分类、地址、loop、volume、bAsync、bInPool 参数含义，返回值改为播放句柄，默认 `bAsync=true`，追加明确的取消入口。显式同步入口仅保留给确有需求的既有调用；业务调用统一异步。
- 新增可等待、可取消且能报告失败的 `PreloadAsync`，替代无结果的 PutInAudioPool；Remove/Clean 继续提供清除缓存意图的入口。
- UISound 通道满时立即抢占最早开始的有效播放，不先等待 0.2 秒；同帧同资源请求合并/去重。暂不添加可调毫秒级节流字段。
- 其他分类本轮保持最早开始请求优先让位及原有淡出时长，先把计时、请求替换、完成结果做正确；Paused 不作为隐式抢占候选，缺少可抢占通道时返回 Rejected。
- 最多保留一个明确的待播请求；后续替换待播请求时，旧待播请求必须得到 Preempted 并释放所有权，不得静默覆盖。
- 淡出使用真实时间并 Clamp 到有效区间；循环和音量在新声音 Play 之前应用，不提前写到正在淡出的旧声源。

## 三、执行阶段

### 阶段 0：核对基线与验证能力

- [x] 重读 AudioModule 全部类型、ResourceModule 句柄入口、MemoryPool.Dealloc、UIButton 和 ProcedureLaunch；确认本计划的假设仍成立。
- [x] 全项目搜索 AudioAgent、AudioClipPool、AudioResource、Play、预加载及停止调用，列出实际受影响的类型与签名。
- [x] 确认当前 Editor 版本、安装位置、程序集、测试组件和可用运行方式，记录 `.NET` 与 Unity 验证入口。
- [x] 保存用户已有修改清单；后续只检查本轮明确涉及的 diff，不恢复无关文件。

完成条件：可定位所有调用方；验证缺口清晰，不把缺测试环境当作测试通过。

### 阶段 1：一次性修好状态与资源生命周期

- [x] 增加不可被后续请求改写的请求数据、请求编号、生命周期代次及终态结果。
- [x] 以状态分配通道；AddAudio 立即初始化正确编号的 Agent，消除 null 占位与初次加载重入。
- [x] 为加载保留可清理的所有权；Stop 清掉待播、使当前请求失效；Destroy/Shutdown/Restart 对称取消并回收，迟到回调只清理自身资源。
- [x] 用内部缓存项与租约替换共享裸句柄流转，合并并发预加载，处理失败、取消和清理期间的加载。
- [x] 增加 Paused 状态并保留暂停前状态/淡出进度；UnPause 恢复原状态。淡出和音量更新不推进暂停时间。
- [x] 自然结束、立即停播、淡出结束、请求替换均回收资源；复用现有 MemoryPool.Dealloc 的先清理后归池顺序，清除 Agent 对已归池 AudioData 的引用。
- [x] Restart/Shutdown 销毁全部自有分类与 Agent 节点；只销毁模块自建的根节点，外部传入的根节点保留。Restart 恢复用户音量/开关，旧生命周期请求不可复活。

完成条件：Stop 后不复播；不会因共享缓存清理或请求参数覆盖而提前释放/遗留句柄；Restart 不积累节点；所有请求恰好结束一次。

### 阶段 2：收口公共接口与设置语义

- [x] Play 返回 AudioPlaybackHandle，实现有效性验证、单次控制、状态查询、结束结果和 UniTask 等待。
- [x] Agent、AudioData 与可变缓存集合收为内部实现；审查 AudioMixer/InstanceRoot 的现有公开用途，不为本轮无关接口做额外重构。
- [x] 实现统一的 ApplyMasterVolume/ApplyCategoryVolume；配置默认值、静音、音量 0、后端禁用均使用同一套真值。
- [x] 分类完整性、通道数、资源地址、Mixer/组/参数缺失给出可定位的失败，初始化失败也必须清理已分配的节点与句柄。
- [x] 配置补充 spatialBlend，默认 0 保持现有 2D 表现；校验距离上下界。仅在需要调整已有资产时通过本工程 Editor 操作，不写 YAML。
- [x] 同步更新所有编译调用方；重点核查具名参数、显式 AudioAgent 变量和对 AudioResource 的直接操作。

完成条件：旧播放句柄不能操作新声音；开关和音量赋值顺序不影响结果；配置 Mute/Volume 确实生效；编译调用方全部迁移。

### 阶段 3：异步入口与分类响应

- [x] Play 默认异步，完成 PreloadAsync 的取消和失败结果；移除或迁移所有 PutInAudioPool 调用。
- [x] UIButton 明确使用异步播放并保留缓存意图；冷缓存首播不执行同步资源 IO。
- [x] UISound 同帧去重、满通道立即抢占；其余分类正确处理 Loading/FadingOut 与待播替换，不用 Duration 冒充实际播放时长。
- [x] 淡出切到真实时间；所有新播放参数在新声源开始前应用，timeScale=0 时淡出与请求收尾仍可完成。
- [x] ProcedureLaunch 使用配置默认值作为偏好缺省值，保留已有偏好键和存储机制，避免启动回填覆盖有效配置默认值。

完成条件：UI 满通道响应无固定 0.2 秒等待；相同资源的重叠加载合并；冷缓存加载、取消、失败都有明确结果。

### 阶段 4：验证与文档交付

- [ ] 执行下方状态与所有权回归矩阵，记录非零用例数、失败数、引用与节点计数。
- [ ] 使用 Unity 生成/同步工程文件，再完整构建 UnityProject.sln；新 C# 或测试文件不可遗漏在解决方案之外。
- [ ] 在本项目 Unity 完成编译及实际播放验证，确认没有回调异常、无主句柄、资源提前卸载和恢复播放错误。
- [x] 更新项目内音频 Wiki/API 页面中的返回值、默认异步、静音语义、预加载与生命周期说明；入口链接保持可达。
- [ ] 如本轮包含对外 fork 新功能，依用户授权及 fork-docs 技能同步上级专题与 CHANGELOG，并更新项目内 fork 功能入口。
- [x] 将实际修改文件、接口变化、验证证据和未通过项补回本计划；只有核心场景与编译均有证据才标记已完成。

## 四、预计修改文件

| 区域 | 现有文件 / 拟新增内容 | 目的 |
|---|---|---|
| 门面与生命周期 | `Assets/TEngine/Runtime/Module/AudioModule/AudioModule.cs`、`IAudioModule.cs` | 播放身份、缓存封装、设置与关闭/重启 |
| 通道与请求 | 同目录 `AudioCategory.cs`、`AudioAgent.cs`、`AudioAgentRuntimeState.cs` | 通道占用、请求替换、暂停和淡出 |
| 资源归属 | 同目录 `AudioData.cs`，拟新增内部缓存项/租约类型 | 句柄唯一释放、缓存借用与并发加载合并 |
| 公开播放模型 | 拟新增 AudioPlaybackHandle、状态与完成结果类型 | 请求控制、结束结果与过期保护 |
| 配置 | 同目录 `AudioGroupConfig.cs`，必要时调整 `AudioSetting.cs` | 配置生效、3D 入口和校验 |
| 业务接入 | `Assets/GameScripts/HotFix/GameLogic/Module/UIModule/Expansion/UIButton/Extend/UIButtonClickSoundExtend.cs` | 默认异步与缓存播放 |
| 启动设置 | `Assets/GameScripts/Procedure/ProcedureLaunch.cs` | 保留偏好读取、修正缺省值 |
| 测试 | 先复用当前可用测试程序集；不存在时拟建独立 Editor/PlayMode 测试程序集 | 不把测试放入运行时或热更业务程序集 |
| 文档 | `repowiki/zh/content/音频系统/`、`repowiki/zh/content/API参考/音频与本地化API.md` | 迁移指引与新契约 |

拟新增类型按最终最小实现合并或拆分文件，不预先创建空壳抽象。ResourceModule、MemoryPool、YooAsset 实现是复用和核查对象，不是默认修改范围。

## 五、必须覆盖的回归矩阵

| 场景 | 验收结果 |
|---|---|
| 首次并发播放 4 个不同资源，加载保持未完成 | 使用 4 个 Loading 通道，不覆盖首个请求 |
| 加载期间 Stop、取消或关闭模块 | 完成后不播放；旧句柄/回调不能访问新生命周期；各自所有权归还 |
| 同资源 2 次预加载 + 多次播放 | 共享一次进行中加载；不重复 Add；不产生遗留句柄 |
| 预加载一半 Clean，再等加载完成 | 无旧缓存意图复活；无正在播放引用被强制释放 |
| 池化/非池化交替抢占与取消 | 每个请求按自己的所有权释放，不串用后续请求的 bInPool |
| 播放中 Remove/Clean，直到最后一个声音结束 | 声音保持有效，最后一个租约结束后满足释放条件 |
| Pause 跨多帧后 UnPause；暂停淡出中的声音 | 通道不空闲、不被误回收，恢复原状态与淡出进度 |
| timeScale=0 时淡出并切换待播 | 按真实时间收尾，音量不越界，新声音参数不污染旧声音 |
| 旧播放句柄在通道复用、Restart 后 Stop | 返回无效/失败，新播放不受影响 |
| 总开关/分类开关与音量以不同顺序赋值 | 输出一致；getter 保留用户真值；音量 0 不反推为关闭 |
| 初始化配置 Mute=true/Volume=0.5，偏好键不存在 | 配置立即生效，不被默认 1/false 覆盖 |
| UISound 满通道、同帧连续相同请求 | 无固定淡出等待；去重结果可解释且无无主请求 |
| 无效地址、加载失败、缺 Mixer 参数或分类 | 有上下文错误，所有部分初始化资源均回收 |
| Restart 连续 3 次，之后 Shutdown | 自有节点数不累加；非池化/缓存/进行中句柄回到应有基线；外部根不被删除 |
| 完成回调内再 Play/Stop；取消一个共享加载等待者 | 恰好一次结束，集合遍历安全，其他等待者不被误取消 |

状态机、租约计数、顺序无关性与句柄过期适合可控的 EditMode 测试；AudioSource 暂停、淡出、真实 YooAsset 生命周期和节点销毁必须取得 PlayMode/本项目运行证据。通过可控延迟制造真实的 Loading 窗口，不能只用热缓存掩盖竞态。

## 六、当前验证限制与执行路径

截至制定计划时，`ProjectSettings/ProjectVersion.txt` 是 **Unity 2022.3.62f3**，当前 `Packages/manifest.json` 未列出 `com.unity.pipeline`，也未显式列出 Unity Test Framework；仓库内未发现现成音频测试程序集。这些是实施前需要再次核实的事实，不能沿用文档中的 Unity 6 CLI 假设。

1. 本计划为 Markdown，本次仅检查计划结构、本地链接与 diff，不连接 Editor、不运行音频测试。
2. 实施时优先使用该版本本工程的 Editor/Test Runner 或已核实可用的 Unity Editor 命令行测试入口；不得使用 Unity 6 项目 CLI，不借其他工程验证，不主动升级 Unity 或新增工具。
3. 如果 Test Framework 确实不可用，列出需要的具体依赖和测试方案，再依既有授权规则处理；缺运行环境时保持 Unity 验收未完成，不以静态检查替代。
4. .NET 完整构建可独立使用 `dotnet build UnityProject.sln --nologo -v:q -clp:ErrorsOnly`；执行前须保证该解决方案由当前 Unity 生成且覆盖新增源文件。该结果不能替代 Unity 编译和播放验证。
5. `verify --profile code/unity` 需先确认工作流仍适配当前项目；已知上次 docs 检查缺 yaml、markdown_it，且 `.codex/tests` 不可导入，不能自动安装依赖或改工作流来宣称通过。验证环境修复单列处理，不夹带进音频代码 diff。

## 七、交付与续做记录

- 当前阶段：代码已实施并通过 Roslyn 编译校验；Unity 运行验证未取得（见第八节）。
- 建议执行顺序：阶段 0 → 阶段 1 → 阶段 2 → 阶段 3 → 阶段 4；状态与所有权作为同一轮实现核查，不把临时不安全的接口当最终交付。
- 源码兼容性：Play 返回值、默认异步、缓存可见性、预加载入口和 Enable 语义均有变化；必须一次迁移本仓库调用方并记录升级说明，不声称外部项目零改动兼容。主包运行时 API 变化须与热更业务版本匹配。
- 实施期间持续更新本文件的复选框、实际决策与证据；任何阶段未验收，不标记整项完成。

## 八、实施记录（2026-12-05）

### 1. 实际修改文件

| 文件 | 变更 |
|---|---|
| `Assets/TEngine/Runtime/Module/AudioModule/AudioModule.cs` | 重写：请求注册表、生命周期代次、Play 返回句柄、统一音量/开关真值、PreloadAsync、Restart/Shutdown 对称回收、UISound 同帧去重 |
| 同目录 `AudioAgent.cs` | 重写：通道状态机（Loading/Playing/Paused/FadingOut/End/Disposed）、单待播请求、真实时间淡出、请求身份校验 |
| 同目录 `AudioCategory.cs` | 重写：按状态分配通道、最早开始让位、UISound 立即抢占、AddAudio 立即初始化正确编号通道 |
| 同目录 `AudioData.cs` | 改为持有播放租约；`DeAlloc` 复用 `MemoryPool.Dealloc`（先清理后归池） |
| 同目录 `IAudioModule.cs` | 更新：Play 签名/句柄、PreloadAsync、CachedClipCount、配置默认值查询，移除可变 AudioClipPool |
| 同目录 `AudioGroupConfig.cs` | 新增 `SpatialBlend`（默认 0）与 `ValidateDistance` |
| 同目录 `AudioAgentRuntimeState.cs` | 新增 `Paused`、`Disposed` |
| 新增 `AudioPlaybackHandle.cs` / `AudioPlaybackRequest.cs` / `AudioPlaybackState.cs` / `AudioPlaybackResult.cs` / `AudioClipCache.cs`（含 `AudioClipLease`） | 播放句柄、请求身份、缓存项独占句柄与租约合并加载 |
| `Assets/GameScripts/HotFix/.../UIButtonClickSoundExtend.cs` | 明确 `bAsync: true, bInPool: true` |
| `Assets/GameScripts/Procedure/ProcedureLaunch.cs` | 偏好缺省值改用配置默认值；避免 `AudioType` 与 `UnityEngine.AudioType` 二义性 |
| `repowiki/zh/content/音频系统/播放句柄与资源所有权.md`（新增） | 新契约权威说明 + 业务迁移清单 |
| 音频系统 5 个既有页面、`API参考/音频与本地化API.md` | 顶部加入契约变更提示并链接新页面 |

### 2. 接口变化（源码兼容性）

- `Play` 返回 `AudioPlaybackHandle`（原 `AudioAgent`），默认 `bAsync = true`，新增 `CancellationToken` 参数。
- 移除 `PutInAudioPool(List<string>)`，改为 `PreloadAsync(string)` / `PreloadAsync(IReadOnlyList<string>)`。
- 移除可写 `AudioClipPool`，改为只读 `CachedClipCount`。
- 分类 `*Enable` 改为输出静音语义（不再隐式 Stop）。
- `AudioAgent`、`AudioCategory`、`AudioData`、`AudioClipCache` 收为内部实现。
- 新增 `GetCategoryDefaultVolume/GetCategoryDefaultEnable`。

### 3. 验证证据

- **Roslyn 编译（已通过）**：用 dotnet SDK 自带 `csc.dll`，按 `TEngine.Runtime.csproj` 的 240 条引用 + `Library/ScriptAssemblies` 的 UniTask/YooAsset/TEngine.CryptoKeys，编译 `TEngine.Runtime` 全部 282 个源文件（含 5 个新增文件），`exit=0`、无错误无警告输出。
- **Assembly-CSharp（已通过）**：同一方式编译 18 个源文件（含 `ProcedureLaunch.cs`），`exit=0`。
- **GameLogic**：编译出现 `GameEventHelper` / `IGameSceneEvent_Event` 未定义，属 Nino 源生成器未参与的编译环境缺口，与本次 `UIButtonClickSoundExtend` 改动无关（该文件本身无诊断）。
- **未取得**：Unity Editor 编译与真实播放验证。本机无 `Tools/unity.exe`，项目为 Unity 2022.3.62f3（Unity 6 CLI 契约不适用），未连接其他工程代替验证。
- **未取得**：`dotnet build UnityProject.sln`。Unity 生成的 csproj 与 dotnet 10 SDK 不兼容，`_GetProjectReferenceTargetFrameworkProperties` 阶段失败且 0 错误，属环境问题，未作为验收依据。
- **未取得**：EditMode/PlayMode 自动化。`Packages/manifest.json` 未包含 `com.unity.test-framework`，仓库无音频测试程序集。

### 4. 阶段完成情况

- 阶段 0：基线核对完成（类型、句柄 API、MemoryPool、两个业务调用点、Unity/验证入口均实读确认）。
- 阶段 1：**已完成**（请求/通道状态分离、代次校验、缓存租约、Paused、真实时间淡出、对称回收）。
- 阶段 2：**已完成**（句柄、内部化、统一音量/开关真值、配置校验与 spatialBlend）。
- 阶段 3：**已完成**（默认异步、PreloadAsync、UISound 立即抢占与同帧去重、UIButton、ProcedureLaunch）。
- 阶段 4：**部分完成**。回归矩阵的静态推演与编译证据已具备，但回放类用例（真实加载窗口、暂停、淡出、节点计数、引用计数基线）必须在本项目 Unity 中运行，尚未取得，故不标记整项完成。

### 5. 待办（需在 Editor 环境继续）

1. 打开本工程，等待脚本编译通过（新增 5 个文件需由 Unity 生成 meta）。
2. 按第五节回归矩阵执行 PlayMode 验证，重点：首次并发 4 路加载、加载中 Stop、共享缓存预加载、暂停跨帧、timeScale=0 淡出、Restart×3 + Shutdown 的节点与句柄基线。
3. 需要自动化时先评估引入 `com.unity.test-framework` 的影响（不在本轮擅自安装）。

