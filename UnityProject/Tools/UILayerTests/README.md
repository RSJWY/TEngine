# UI 层级源码逻辑回归

```powershell
dotnet run --project Tools/UILayerTests/UILayerTests.csproj
```

沿用现有 AudioModuleTests 的独立 .NET 10 控制台回归方式，不安装测试包、不更改 Unity 包依赖。csproj 直接链接生产代码的 WindowAttribute、UIModule、UIWindow、UIWidget、UIBase、UIEffectSortingOrder，**不是重新实现一套 UI 排序算法来测试自身**。

覆盖旧 ID/构造函数兼容、八层混合插入、同层重开、20/21 容量、隐藏条目占位、自定义层边界、全屏/HUD 豁免/主动隐藏、加载完成顺序、保留底层窗口关闭其遮挡者、可见顶部查询、OnCreate/运行时/嵌套 Widget、原生层级显式刷新、Raycaster 原始/业务禁用状态、Canvas/特效偏移限制、Renderer/SortingGroup/Both 模式、特效移动和注销、关闭后迟到加载。

替身不模拟 Unity 原生渲染、射线输入、延迟 Destroy、PlayerLoop、Prefab 克隆或 YooAsset 引用计数。不能把测试通过宣称为 Unity 编译或 UI 视觉验收。Editor Inspector 只由完整解决方案构建检查编译，仍需实际 Editor 验证。

项目使用 Unity 2022.3.62f3，Unity 6 CLI 不适用且本机项目内未安装该 CLI。本工具不会连接其他工程、启动 Unity、改写 Scene/Prefab 或修改项目设置。`bin/obj` 是本目录忽略的临时产物。
