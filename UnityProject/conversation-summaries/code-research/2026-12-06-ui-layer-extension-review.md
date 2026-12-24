# UI 框架层级扩充评估与实施

日期：2026-12-06。最初基于磁盘源码只读评估；随后用户回复「可以，再追加HUD」授权实施。下文 1–5 节保留实施前的研究依据，第 6 节记录实际实现与验证。任务决策和验收清单位于 [.plans 任务文档](../../.plans/2026-12-06-ui-layer-extension.md)。

## 结论（实施前评估）

建议保留现有 UIWindow / UIWidget / UIModule 结构，小范围补齐排序一致性和层级策略，再按业务需要增加 Popup、Loading 语义层。不是必须重写 UI 框架，也不宜只增加几个枚举值就视为完成。

当前实际业务窗口较少，五层并未被证实已在运行时不够用；发现的是源码中的确定性边界和现有窗口的职责混用。下面区分已有能力、实现缺口与待确认的业务选择。

## 研究范围与源码入口

- [WindowAttribute.cs](../../Assets/GameScripts/HotFix/GameLogic/Module/UIModule/WindowAttribute.cs)：8–15 行层级枚举，45–75 行特性构造函数。
- [UIModule.cs](../../Assets/GameScripts/HotFix/GameLogic/Module/UIModule/UIModule.cs)：25–28 行常量，185–212 行顶部查询，327–339 行重开置顶，397–424 行隐藏，443–474 行保留窗口关闭，476–520 行排序和遮挡，670–713 行栈插入。
- [UIWindow.cs](../../Assets/GameScripts/HotFix/GameLogic/Module/UIModule/UIWindow.cs)：87–138 行深度传播，143–218 行可见性/交互，464–501 行加载后初始化。
- [UIWidget.cs](../../Assets/GameScripts/HotFix/GameLogic/Module/UIModule/UIWidget.cs)：201–218 行创建，250–272 行子 Canvas 排序初始化。
- [UIBase.cs](../../Assets/GameScripts/HotFix/GameLogic/Module/UIModule/UIBase.cs)：204–223 行排序回调。
- [UIEffectSortingOrder.cs](../../Assets/GameScripts/HotFix/GameLogic/Module/UIModule/Expansion/Utility/UIEffectSortingOrder.cs)：启用时刷新，显式刷新接口及 Renderer / SortingGroup 偏移复用。
- [UIJumpControl.cs](../../Assets/GameScripts/HotFix/GameLogic/Module/UIJump/UIJumpControl.cs)：现有业务导航历史，避免重复实现导航栈。
- [SwitchSceneUI.cs](../../Assets/GameScripts/HotFix/GameLogic/UI/Core/SwitchSceneUI/SwitchSceneUI.cs)、[CommonInputDialog.cs](../../Assets/GameScripts/HotFix/GameLogic/UI/Core/CommonInputDialog/CommonInputDialog.cs)、[CommonToastUI.cs](../../Assets/GameScripts/HotFix/GameLogic/UI/Core/CommonToast/CommonToastUI.cs)：实际窗口声明。
- [GameSceneModule.cs](../../Assets/GameScripts/HotFix/GameLogic/Module/GameScene/GameSceneModule.cs)：711 行打开加载页，788–794 行完成回调与加载页关闭顺序。

## 1. 已有能力，不应重复建设

1. 已有五层：Bottom=0、UI=1、Top=2、Tips=3、System=4。
2. WindowAttribute 已接受 int 类型层级，UIModule 按整数层级插入窗口；不存在只能使用五个枚举值的硬限制。
3. 一个全局列表按层级分组、组内按打开顺序排列；重开已有窗口会 Pop / Push，置于本层末尾，而不是跨层置顶。
4. 根 Canvas 的深度公式为 `layer * 2000 + indexInLayer * 100`；窗口内部预留偏移空间，已有子 Canvas 差值传播。
5. 已有 FullScreen 遮挡隐藏、主动隐藏与延时关闭、OnSortDepth 回调。
6. 已有 UIEffectSortingOrder 处理特效排序，UIJumpControl 处理业务返回历史，扩展应复用它们。
7. 所有窗口实例化到同一个 UIRoot；当前逻辑层不是一组独立命名的层级容器。仅增加 Hierarchy 容器不等于修复排序或遮挡问题。

## 2. 优先补齐的实现边界

### A. 同层深度可能进入下一层，且没有范围校验

`LAYER_DEEP=2000`、`WINDOW_DEEP=100`，同层下标从 0 开始：第 21 个窗口的根深度已经等于下一整数层首个窗口的根深度。例如 UI 的第 21 个窗口与 Top 的第 1 个窗口均为 4000。隐藏和加载中的窗口也在列表中，占用排序位置。

子 Canvas 偏移同样没有窗口槽位边界校验。仅增大常量不能形成可靠契约：仍需明确单层容量、局部偏移范围、总深度范围及超限处理。

建议先补越界诊断和可验证的分配规则，不因推测有大量窗口就立即改成复杂动态分配器。

### B. 动态 Widget 与特效没有闭合统一重排链路

UIWindow 在加载完成、调用 OnCreate 前只采集一次 `_childCanvas` 和 `_childRaycaster`。OnCreate 或之后新增的 Widget Canvas 不在这份缓存中。

UIWidget.RestChildCanvas 只在创建时执行 `parentOrder + childOrder % 100`。窗口后续移动深度时，默认 OnSortDepth 为空；当前检索未发现业务覆写补齐这条链路。UIBase._OnSortDepth 也只是调用直接子 Widget 的 OnSortDepth，不是自动递归同步所有新增 Canvas。

UIEffectSortingOrder 默认只在 OnEnable 和显式 SetOrderOffset / RefreshOrder 时刷新；当前 UIModule 排序未自动调用它。窗口 Visible 使用 layer 切换，不会因隐藏/显示自动触发组件 OnEnable。因此不能认为特效会自动跟随每次窗口重排。

建议统一管理局部排序偏移、动态节点注册/注销和窗口重排通知，复用现有特效组件。顺带验证新 Raycaster 是否被窗口隐藏/显示正确管理。避免每帧扫描整个窗口树。

### C. 全屏遮挡是全局向下传播，没有按层豁免

OnSetWindowVisible 从高到低遍历，遇到已准备好的非主动隐藏全屏窗口后，隐藏后面所有窗口。位于其上方的 Tips/System 不受此次遮挡；位于其下方的 Bottom/HUD 则不能单独声明常驻。

这是当前策略的能力限制，不等于 FullScreen 逻辑必然错误。是否需要常驻 HUD、Loading 是否隐藏 Toast、系统确认框是否覆盖 Loading，都属于需要用户确定的规则。

建议保持 FullScreen 原意并向后兼容，再独立增加遮挡范围/豁免策略。模态弹窗的输入阻断不能简单用 FullScreen 代替，因为它应保留背景可见。

### D. 顶部查询不是“顶部可见且就绪窗口”

GetTopWindow 直接返回全局列表末尾或指定层最后一个元素，没有过滤 IsHide、Visible、IsPrepare、IsDestroyed。因此主动隐藏但未关闭、或还在加载的窗口仍可能被返回。

建议保留旧查询语义并补清晰命名的新查询或过滤参数，避免悄悄改变现有调用契约。后续 ESC/返回键应区分提示、业务窗口与可交互模态窗口，不能直接把最后一项作为统一返回目标。

相关一致性边界：两个 CloseAllWithOut 重载删除其他窗口后不重算剩余窗口显隐；如果保留的是被已删除全屏窗口遮住的窗口，它可能继续隐藏。这属于应纳入关闭路径回归的静态风险，本次未做 Unity 复现。

## 3. 业务层级扩充建议

现有声明已经存在职责混用：

- SwitchSceneUI 使用 UI 普通层，没有声明 FullScreen，因此没有天然优先于 Top/Tips 的排序保证；是否在具体切场景流程发生遮挡，仍需结合当时打开的窗口验证。
- CommonInputDialogUI 和 CommonToastUI 都在 Tips；二者相对顺序取决于打开/重开顺序，没有“Toast 永远高于普通弹窗”的策略保证。
- LogUI 在 System，需要保留其诊断用途，不能把它直接等同于业务系统弹窗策略。

建议优先讨论两个新增语义层：

| 层 | 意图 | 需确认 |
| --- | --- | --- |
| Popup | 普通模态弹窗，与非交互 Toast 分开 | 是否复用现有 Top 就已足够；是否集中管理遮罩与输入阻断 |
| Loading | 场景切换及全局等待界面 | 与 Toast、系统确认框、调试窗口的相对关系及输入规则 |

示意顺序可以是 `Bottom → UI → Top → Popup → Tips → Loading → System`，但这只是讨论稿，不是已经确定的规则。HUD、Guide、Debug 等独立层暂不预建，确有需求再增加。

兼容注意：不能既保持 Bottom/UI/Top/Tips/System 原有整数值，又通过简单追加枚举把 Popup 插在 Top 和 Tips 之间。若保留旧值，需要引入“层 ID 与排序基序分离”的定义；若直接调整枚举值，必须审计全部调用、生成器及任何存储整数层级的数据并明确迁移。已有 int 扩展入口也不能无说明废弃。

## 4. 建议实施边界（尚未授权）

1. 第一阶段：排序范围诊断、动态 Widget/特效联动、顶部查询语义、关闭后显隐一致性。
2. 第二阶段：确定层定义及遮挡/输入策略，再决定是否增加 Popup 和 Loading，以及是否调整现有窗口声明。
3. 仍使用 GameModule.UI、现有 UIWindow/UIWidget 生命周期和 UIJumpControl；不另造导航框架，不引入配置表依赖。
4. 不主动更改 Runtime/Editor 内置框架，不手改 Scene/Prefab YAML。若需要新增共享遮罩等 UI 结构，先确认资源方案并通过 Unity 资源操作落盘，保持 Prefab 可编辑。
5. 不顺带重写异步加载生命周期、多实例窗口、动画和整个 UI 配置体系。

## 5. 验证证据与后续验收

本次运行了不落盘的 Python 分支/公式模型，四项断言通过：第 21 个窗口撞层、全屏页隐藏更低 HUD 但保留更高 Toast、顶部查询包含隐藏窗口、顶部查询包含未准备窗口。它们只佐证源码计算和筛选语义，不是 C# 测试或 Unity 运行验收。

研究文档的 11 个本地链接及共享索引入口检查通过。执行了 `workflow.py verify --profile docs`，结果未通过：结构检查缺少 yaml、markdown_it 依赖，单元测试发现入口 `.codex/tests` 不可导入，未实际运行测试用例。证据保存在 `.codex/runs/20261206T005110Z-70720a3b/report.md`。未为此安装依赖或修改工作流。本次索引 Diff 空白检查通过；全工作区空白检查另报告用户原有 BuildPipelineSetting.asset 的尾部空白，未触碰该资源。

没有修改 C# 或资源，因此本次未执行 .NET 构建和 Unity 测试。未来若获准实施，至少需要：

- 完整解决方案构建、相关 Editor 编译与明确选择的 UI 测试。
- 不同层穿插打开、同层重开置顶、隐藏/关闭/超时关闭、加载完成顺序颠倒。
- 同层 20/21 个条目、局部偏移越界、层定义边界。
- OnCreate 与运行时新增 Widget、嵌套 Widget、子 Canvas/Raycaster、特效随重排联动。
- 全屏页叠模态框、提示与加载页组合、保留底层窗口关闭其遮挡者。
- 旧枚举/int 层级及旧 Show/Hide/Close 调用兼容。

以上是用户确认前的评估和验收建议，不代表这些问题在实施后仍原样存在。

## 6. 用户确认后的实现与验证

### 授权与最终规则

用户确认「先补排序与显隐一致性，再加入 Popup、Loading」，并追加 HUD。实际顺序为 `Bottom → HUD → UI → Top → Popup → Tips → Loading → System`。保留旧五层 ID，新增 HUD=5、Popup=6、Loading=7，通过 UILayerUtility 映射绘制顺序。旧构造函数和 Show/Hide/Close 调用保留，但窗口绝对深度改变。

### 已完成实现

- 统一比较与深度分配；每层 20 个条目，隐藏/加载中也占位，第 21 个入栈/加载前拒绝。完整槽位受有符号 16 位范围约束；局部 Canvas/特效偏移越界警告并限制到 0–99。
- HUD 默认服从 FullScreen；WindowAttribute.IgnoreFullScreenOcclusion 允许显式豁免，主动隐藏不豁免。Loading 高于 Tips、低于 System。
- 新增 GetTopVisibleWindow 的全局/int/枚举查询；旧 GetTopWindow 保留栈语义并补枚举重载。
- CloseAllWithOut 两重载共享逻辑，恢复剩余窗口的深度和显隐。
- UIWindow 登记局部 Canvas/Raycaster/特效；Widget 创建/销毁自动登记/注销，窗口 OnCreate 后补采集；原生动态节点提供 RefreshHierarchy，不每帧扫描。
- 嵌套 Widget 排序回调递归；Raycaster 隐藏前保存状态，纯重排不会解除业务输入锁。
- UIEffectSortingOrder 随窗口移动、显隐及显式刷新更新，Renderer/SortingGroup 同步排序层，子 Renderer 剔除层随窗口显隐切换；后续 SetOrderOffset/ResetCache 后刷新仍受槽位限制，移动到同窗口新 Canvas 后会重绑缓存。Inspector 预览与最终限制一致。
- SwitchSceneUI 迁到全屏 Loading，CommonInputDialogUI 迁到 Popup。Toast、LogUI 声明不变，没有修改 Scene/Prefab/.meta/项目设置。
- 同步 Fork UI 专题、CHANGELOG、README 简短概览及项目内 [UI层级与排序](../../repowiki/zh/content/UI系统/UI层级与排序.md) 和导航入口。

### 实际验证证据

1. `dotnet build UnityProject.sln --nologo -v:q -clp:ErrorsOnly`：通过，0 错误、32 警告。输入审计确认全部 9 个变动 C# 文件都显式包含在现有 28 个生成工程中，不是漏编新源码的空构建。
2. `dotnet run --project Tools/UILayerTests/UILayerTests.csproj`：29/29 通过。链接实际 UIModule/UIWindow/UIWidget/UIBase/WindowAttribute/特效源码，而不是重复实现算法。Unity 对象、计时器和调度使用可控替身；覆盖顺序、容量、遮挡、异步完成顺序、动态节点、Raycaster 状态、特效移动、剔除层和销毁等。运行说明见 [测试目录](../../Tools/UILayerTests/README.md)。
3. 本轮新增/变更文档链接检查、相关 Diff 空白检查通过；新增测试文件无尾部空白。全工作区原有资源修改保持不动。
4. 日志保存在 `.codex/runs/20261206-ui-layer-extension/solution-build.log`、`ui-regressions.log`（本机忽略目录）。完整 docs 工作流在先前评估时因缺 yaml/markdown_it 和不可导入的 .codex/tests 未通过，本轮未安装依赖或修改工作流。
5. **真实 Unity 验证未取得**：ProjectVersion 是 2022.3.62f3，项目内 Tools/unity.exe 和 Packages/com.unity.pipeline 均不存在，Unity 6 CLI 不适用。未连接其他工程、未启动第二个 Editor、未改版本或资源来绕过限制。

### 剩余边界

- 仍需本项目 Editor 编译与 UI 运行回归，包含原生 Canvas/SortingGroup 渲染、EventSystem 模态输入、真实 PlayerLoop、资源卸载和 Inspector 预览；逻辑替身通过不能替代这些验证。
- 原生节点移出窗口取消登记后不自动恢复旧排序/输入状态；跨窗口搬运已绑定 Widget 不作为新增支持功能。
- Popup 继续使用既有 Prefab 遮罩，没有新增运行时美化、统一遮罩生成器或新的业务导航系统。
