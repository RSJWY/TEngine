# UI 层级与排序

## 八层顺序

从后往前绘制：`Bottom → HUD → UI → Top → Popup → Tips → Loading → System`。

| 层 | ID | 首窗口深度 | 建议用途 |
| --- | ---: | ---: | --- |
| Bottom | 0 | 0 | 底层背景 |
| HUD | 5 | 2000 | 战斗信息、游戏内常规叠加信息 |
| UI | 1 | 4000 | 普通业务页 |
| Top | 2 | 6000 | 业务页上层覆盖 |
| Popup | 6 | 8000 | 模态弹窗 |
| Tips | 3 | 10000 | Toast、短提示 |
| Loading | 7 | 12000 | 场景加载、全局等待 |
| System | 4 | 14000 | 系统确认、诊断窗口 |

旧五层的枚举 ID 不变，**ID 不再等于绘制顺序**。比较层优先级应使用 `UILayerUtility.GetSortOrder((int)layer)`，不要比较枚举整数。所有窗口仍挂到原 UIRoot，没有新增必须维护的层级 GameObject。

`SwitchSceneUI` 使用 Loading 并声明 `fullScreen: true`；输入弹窗使用 Popup；CommonToastUI 继续使用 Tips，LogUI 继续使用 System。没有修改这些 Prefab 的视觉结构。

## 声明窗口与 HUD

```csharp
[Window(UILayer.HUD, location: "BattleHudUI")]
public sealed class BattleHudUI : UIWindow { }
```

上例资源地址仅作示意，必须换成项目实际收集的 Prefab。业务照常使用 `GameModule.UI.ShowUIAsync<T>()` 等已有入口，不另造 UI 管理器。

### 全屏遮挡豁免

HUD 默认会被更高的全屏窗口隐藏；普通非全屏 Popup 不隐藏背景。需要保留更新/显示资格的常驻窗口可显式设置：

```csharp
[Window(UILayer.HUD, location: "BattleHudUI", IgnoreFullScreenOcclusion = true)]
public sealed class PersistentBattleHudUI : UIWindow { }
```

豁免只是不执行全屏遮挡隐藏，不会提高绘制深度，仍可能被上层不透明画面盖住。主动 `HideUI` 仍生效。Loading 高于 Tips、低于 System；全屏 Loading 会隐藏更低的非豁免窗口，关闭或隐藏后恢复。

Popup 的背景点击拦截继续由 Prefab 遮罩负责，**层名本身不会自动生成遮罩或保证模态输入**。不要用 `fullScreen: true` 代替模态遮罩，否则背景会被隐藏。

## 深度槽位与兼容性

- 每层深度宽度仍为 2000，每个窗口占 100：同层最多 **20** 个条目，包括隐藏缓存和加载中窗口。第 21 个在入栈和资源加载前抛出 `ArgumentOutOfRangeException`，不允许撞入下一层。
- 根深度由管理器分配，子 Canvas 的窗口内偏移范围为 **0–99**。越界会记录 `Log.Warning` 并限制在窗口槽位内；嵌套 Widget 的偏移会累加并检查总偏移。
- 内置窗口的实际根深度因插层而改变。不要手写 `layer * LAYER_DEEP`，需要计算时使用 `UILayerUtility.GetWindowDepth(layerId, index)`。
- 自定义 `int` 层仍可用。5–7 现在是 HUD/Popup/Loading 的保留 ID；自定义层 ID -16…-1 位于 Bottom 下方，8…15 位于 System 上方。完整层槽位越出有符号 16 位范围时拒绝入栈。
- 旧 Show/Hide/Close 调用和 WindowAttribute 构造函数不变；这不是对旧编译 DLL 深度常量或外部手写排序公式的二进制兼容承诺。

## 动态 Widget、Canvas 与特效

窗口保存子 Canvas 的局部偏移，重排时重新计算绝对值，避免累计漂移。已有 Widget 创建/销毁入口会自动注册和注销其 Canvas、GraphicRaycaster、UIEffectSortingOrder；排序回调递归传到嵌套 Widget。

窗口 OnCreate 中直接添加的组件也会被采集。绕过 Widget 生命周期在运行期直接增删、移动原生节点后，显式调用：

```csharp
window.RefreshHierarchy();
```

这不会每帧扫描层级。全窗口刷新中新发现的 Canvas 用窗口内局部偏移；已登记 Canvas 保留其偏移。Widget 子树首次登记则以其父 Canvas 偏移为基准。移出窗口的原生组件会取消登记，但不会自动还原移出前的排序/输入状态；跨窗口移动需要先刷新旧窗口、再按新窗口的局部偏移重新登记，不建议绕过 Widget 生命周期搬运已绑定对象。

Raycaster 在隐藏时关闭、显示时恢复隐藏前状态；Prefab 原本禁用或业务在可见期间禁用的 Raycaster 不会因重排被重新启用。不要在窗口隐藏期间直接写 Raycaster.enabled 表达新的业务输入意图。

UIEffectSortingOrder 会在登记、窗口重排、显隐切换时刷新，跟随最近 Canvas 的 sortingLayer 和 sortingOrder。其子 Renderer 的 GameObject 剔除层也会随窗口切换到 UI/隐藏层，因为普通 Renderer 不继承 Canvas 的剔除层。Renderer/SortingGroup 的最终深度也受窗口 0–99 槽位限制，后续 SetOrderOffset、OnEnable、ResetCache 后刷新仍遵守范围；Inspector 预览使用同一限制。这不是材质视觉插件 UIEffect，也不提供独立的模态输入或资源生命周期。

## 顶部查询

- `GetTopWindow()` / `GetTopWindow(int)` 保留旧语义：查询栈最后一项，可能是隐藏或加载中的窗口。
- `GetTopWindow(UILayer)` 是方便调用的枚举重载。
- `GetTopVisibleWindow()` / `(int)` / `(UILayer)` 只返回已准备、未销毁、未主动隐藏且当前可见的窗口名；没有则返回空字符串。

“顶部可见”不等于“业务导航目标”或“可交互窗口”：它可能是 Toast、Loading 或诊断页，也可能禁用了 Raycaster。返回逻辑仍由 UIJumpControl 等业务策略决定。

## 验证边界

逻辑回归入口：`dotnet run --project Tools/UILayerTests/UILayerTests.csproj`。测试直接链接真实 UI 源码，但 Unity 对象、计时器和异步调度使用可控替身，不代表 Canvas 渲染、EventSystem、原生 SortingGroup 或资源卸载已经验收。

当前项目记录 Unity 2022.3.62f3，缺少适用的 Unity 6 CLI。还需在本工程 Editor 中完成编译及 UI 运行回归，重点检查全屏/模态/Loading 组合、隐藏缓存、动态嵌套 Widget 和特效遮挡。
