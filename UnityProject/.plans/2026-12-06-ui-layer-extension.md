# UI 层级扩充与排序一致性

- ID: 20261206-ui-layer-extension
- 状态: validating（源码已实施，真实 Unity 验证受阻）
- 授权：用户先要求研究并确认，随后回复「可以，再追加HUD」，同意先补排序/显隐一致性并增加 Popup、Loading、HUD。

## 目标与决策

- 顺序：Bottom → HUD → UI → Top → Popup → Tips → Loading → System。
- 保留原五层枚举值 0–4，新层使用 5–7；层 ID 与排序基序分离。自定义 int 层继续支持，但新保留 ID 不再代表自定义层。
- 保留 2000/100 槽位大小，每层最多 20 个条目（含隐藏/加载中）。超量入栈前失败，不静默串层；局部 Canvas/特效偏移越界诊断并限制到窗口槽位。
- HUD 默认服从 FullScreen；窗口可显式声明遮挡豁免。Popup 不自动全屏隐藏背景，沿用现有 Prefab 遮罩；Loading 在 Tips 之上、System 之下。
- 旧顶部查询不变，增加可见且就绪窗口查询；修复保留窗口批量关闭后的显隐。
- 复用 Widget 生命周期、UIEffectSortingOrder、UIJumpControl，不改 UI 视觉结构、不手改 YAML/meta、不引入配置表或新导航系统。

## 实施步骤

1. 修改 WindowAttribute、UIModule：层映射、容量/范围检查、遮挡豁免、查询/关闭路径。
2. 修改 UIWindow/UIWidget/UIBase/既有特效组件：事件驱动的动态节点注册/注销、局部深度、递归回调和显隐同步。
3. 将 SwitchSceneUI 迁到 Loading，输入弹窗迁到 Popup。
4. 增加不依赖测试包的 .NET 源码链接回归；同步 Fork 专题、CHANGELOG、项目 Wiki 和研究索引。
5. 完整解决方案构建、源码逻辑回归、Diff/文档检查；记录真实 Unity 验证缺口。

## 验收

- [x] 层顺序与旧 ID/API 兼容、同层重开、20/21 边界、自定义层边界（逻辑回归）。
- [x] 隐藏/全屏/豁免、加载完成顺序、保留底层窗口关闭遮挡者、可见顶部查询（逻辑回归）。
- [x] 动态/嵌套 Widget、子 Canvas/Raycaster、特效移动与注销（逻辑回归）。
- [x] 完整 .NET 构建与真实源码替身回归。
- [ ] Unity Editor 编译与明确 UI 运行测试。

## 环境与未授权操作

当前 ProjectVersion 为 2022.3.62f3，本项目 Unity 6 CLI 不适用；不连接其他工程，不安装/升级工具，不改项目版本或资源、不启动第二个 Editor、不提交或发布。Unity 验证无法取得时须明确报告未完成，不能以替身测试替代。

## 实际证据

- `dotnet build UnityProject.sln --nologo -v:q -clp:ErrorsOnly`：0 错误、32 警告。9 个变动 C# 文件均在 28 个现有生成工程的 Compile 清单中。
- `dotnet run --project Tools/UILayerTests/UILayerTests.csproj`：29/29 源码链接逻辑回归通过，不等同 Unity 运行验收。
- 日志：`.codex/runs/20261206-ui-layer-extension/solution-build.log`、`ui-regressions.log`。
- 本轮新增/变更链接检查、相关 Diff 空白检查通过。先前 docs 工作流缺少 yaml/markdown_it 且 .codex/tests 不可导入，未安装或改工作流兜底。
- ProjectVersion 为 2022.3.62f3，Tools/unity.exe、Packages/com.unity.pipeline 均不存在；本工程真实 Editor 编译/运行测试待补，不借其他工程验收。
- 详细实现、授权与测试边界见 `conversation-summaries/code-research/2026-12-06-ui-layer-extension-review.md`；项目内使用文档见 `repowiki/zh/content/UI系统/UI层级与排序.md`。
