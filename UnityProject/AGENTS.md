# AGENTS.md — 项目开发约定

## 项目边界

- **本目录就是实际 Unity 项目工程的根目录**，由 Unity 打开、运行和验证；默认在此开发项目业务、资源及工程配置，不改 TEngine 框架。即使本工程当前位于 Fork 仓库的 `UnityProject/` 子目录内，也仍按实际项目工程处理。
- 本工程与外层 TEngine Fork 开发仓库是两层不同的工作对象：外层仓库用于维护框架及 Fork 工具/文档，本目录用于维护使用该框架的实际项目。项目业务需求不得仅因依赖框架而扩展成框架源码修改；未经用户明确要求，不修改 `TEngine.Runtime`、`TEngine.Editor` 或内置模块实现。
- 本工程需要能够作为 Unity 项目独立识别和交付，业务开发不得依赖上级 `Books/Fork/`、README 或配置目录。只有任务明确要求修改 TEngine 框架，且上级仓库在当前工作区可用时，才额外读取上级 `AGENTS.md` 并按其框架开发约定处理。
- 当前代码、asmdef 和验证证据优先于历史说明。先定位并读取磁盘实现，复用已有封装；只做必要修改，交付前检查 Diff，不覆盖用户改动。
- **默认未使用 Luban，用户主动要求前不引入相关流程。** 启用后才读取 `luban-dev`；框架仓库的配置源在上级 `Configs/GameConfig`，独立项目须核实实际位置，修改生成物应追溯模板。

## 工作入口

- 技能唯一源为 `.codex/skills/`，不得复制到第二套目录。**任务命中下表时，操作前必须读取对应文件，再按需读其引用。**

| 任务 | 必读入口 |
|---|---|
| TEngine 模块、UI、事件、资源生命周期、热更 | [tengine-dev](.codex/skills/tengine-dev/SKILL.md) |
| Unity 场景、Prefab、组件、资源数据库、实际编译测试 | [unity-cli](.codex/skills/unity-cli/SKILL.md) |
| UI-DSL HTML 转 UGUI Prefab | [html-to-ugui](.codex/skills/html-to-ugui/SKILL.md) |
| 用户主动启用的 Luban 配置维护 | [luban-dev](.codex/skills/luban-dev/SKILL.md) |
| 明确修改框架后的 Fork 文档维护 | [fork-docs](.codex/skills/fork-docs/SKILL.md) |
| 总结、研究、Wiki、索引、归档、墓碑、变更日志维护 | [项目文档维护规范](repowiki/zh/content/项目概述/项目文档维护规范.md) |

- Unity 版本查 `ProjectSettings/ProjectVersion.txt`；`Tools/unity.exe` 是本项目 CLI，仅 Unity 6+ 可用。低版本或连接不可用时如实报告验证阻塞，不借用其他工程。
- 涉及中文路径的 PowerShell 命令先执行 `[Console]::OutputEncoding = [System.Text.Encoding]::UTF8`。

## 业务编码红线

1. **模块**：业务只通过 `GameModule.XXX` 访问，不直接 `ModuleSystem.GetModule<T>()`、反射或 new 内部类型；框架启动层保留现有初始化方式。需混淆类型名的热更 `TEngine.Module`，必须在首次获取前按 `OnInit` 依赖顺序用 `ModuleSystem.RegisterModule<T>(module)` 注册，增删同步清单，不依赖按名查找。
2. **异步**：新增业务 IO / 资源加载用 `UniTask`，处理取消、失败和销毁竞争，不引入 Coroutine；不要把框架已有同步 API 当作不存在。
3. **热更**：`Assets/GameScripts/GameEntry.cs`、`Assets/GameScripts/Procedure/`、`Assets/Launcher/` 属于主包；热更业务在 `Assets/GameScripts/HotFix/`，具体边界以 asmdef 为准，不虚构 `GameScripts/Main`。
4. **事件**：模块间用 `GameEvent`，UI 监听用 `AddUIEvent`，非 UI 类自行管理订阅；销毁时注销，隐藏不等于销毁。需要按事件 ID 批量移除时优先 `GameEvent.RemoveAllListeners`。
5. **Editor**：代码放规范的 Editor 目录，热更运行时程序集不得引用 Editor 程序集；自定义窗口优先 Odin，热更脚本的自定义 Inspector 优先放 `Assets/Editor`。
6. **资源编辑**：除非用户主动要求，不直接编辑 Scene/Prefab YAML、GUID 或 `.meta` 代替资源数据库操作；新增源文件的 `.meta` 由 Unity 生成。

### 资源所有权

- Sprite 优先 `SetSprite`；普通实例用 `LoadGameObjectAsync`。`LoadGameObject` / `LoadGameObjectAsync` 自带 `AssetsReference`，销毁自动归计数，不再手动 `UnloadAsset`。
- `LoadAsset` / `LoadAssetAsync`（含回调、泛型）返回裸资源，用完必须通过资源模块 `UnloadAsset(asset)` 归计数。切场景排查泄漏时检查 Debugger → Profiler/Object Pool 的引用计数。
- 需要池化的 GameObject 使用基于 YooAsset location 的 `GameObjectPoolModule`，不以手工 `Instantiate` / `Destroy` 绕过池。

### UI

- UI 必须落盘为符合 TEngine 规范的 Prefab，便于微调；除非用户主动要求，不靠运行时代码美化。允许创建生成脚本，但必须产出 Prefab。
- 优先 `UIButton`、`UIText`、`UITMPText`、`UIImage`、`UIRawImage`，不重复造原生替代组件；绑定和前缀见 [UI 脚本生成器](repowiki/zh/content/UI系统/UI脚本生成器.md)。
- 已集成 UIEffect 与 UISoftMask，效果需求优先复用，见 [第三方 UI 效果插件](repowiki/zh/content/UI系统/第三方UI效果插件.md)；勿与自研 `UIEffectSortingOrder`（Canvas 排序同步）混淆。

## Fork 能力约束

涉及对应功能时必须沿用现有实现，不引入上游旧流程或另一套方案。

| 功能 | 约束 |
|---|---|
| 资源与热更 | YooAsset 3 原生 API、`ArchiveFileBuildPipeline`、加密归档加载；不加旧 API 兼容层、不混用 `Imp_` 实现。HybridCLR 使用独立 `CodePackage`、归档二进制、AOT 元数据清单及 `VersionConfirm` 链路，不引入 `HybridCLRBridge` |
| 混淆 | 统一 Obfuz，不引入其他混淆方案；多态 DLL 产物与本地包同步脚本保持一致，不手改产物 |
| 运行时配置 | 先询问用户是否采用 `RuntimeConfigModule` + `DeployConfig`（TOML/JSON） |
| DataBinding | 纯数据运行时 + 生成器 + Odin 面板；不引入 GameObject 绑定变体，不手写生成绑定路径 |
| 计时 | `TimerModule`，不自造 `Invoke` / `InvokeRepeating`；逻辑计时用 `GameTickWatcher`（`RuntimeTools`） |
| 动画 | 默认不引入 3D PlayableGraph；用户明确采用现有动画图时沿用其代码驱动方案，不擅自换成 Animator Controller。帧动画复用现有场景/UI/RawImage 模块，不引入 SourceGenerator |
| 桌面多开 | `--yoo-instance` 隔离缓存，不手动 new `YooAssetsDriver`，包括专用服务器 |
| 自定义异步操作 | 确需模块级异步操作封装时用 `AsyncOperationModule`，不依赖 YooAsset 的异步操作体系，不为普通 UniTask 调用强加封装 |
| 存档与数据 | `ClientSaveDataMgr` + `DataCenterSys`，不自造存档格式或绕过数据中心直接读写文件 |
| 桌面窗口 | Windows Standalone 多屏布局用 `ScreenModule`，不以 `Screen.SetResolution` 或原生 Screen API 替代 |
| 日志 | TouchSocket 桥接 + Unity 日志落盘 + LogViewer，不直接用 `Debug.Log` 输出业务日志 |

## 验证与交付

入口为 `python .codex/scripts/workflow.py`，解决方案为 `UnityProject.sln`：

| 子命令 | 用途 |
|---|---|
| `doctor` / `check` | 环境与后端预检（支持 `--repo-mode auto\|framework\|project`、Unity 2022.3 batchmode）/ 结构、文档体检与离线单元测试 |
| `docs-audit` / `wiki-audit` | 总结与研究报告索引体检（支持 `--strict`、`--include-wiki`、`--archive-candidates`）/ RepoWiki 断链与孤儿页检查 |
| `code-audit` / `config-audit` / `asset-audit` | 零依赖离线静态体检：C#/asmdef 规范、YooAsset/UpdateSetting/运行时配置与生成漂移、`.meta`/GUID/Missing Script 与 UI Prefab 健康度 |
| `preflight` / `commit-check` | 按 Git/SVN 变更路由的最小必跑验证（支持 `--staged`/`--base`）/ 提交前敏感信息、临时脚本、`.cs` BOM/CRLF 与提交信息规范检查 |
| `release` / `codegen` | 受控发版预检/打包/产物体积对比（`preflight`/`preview`/`apply`/`diff`，经 `CLIBridge`）与无头代码生成（`databinding`/`scene-enum`/`aot`/`hotfix-dll`，均须 `preview → approve → apply`） |
| `clean-runs` | 清理历史 `.codex/runs/` 运行记录（默认保留最近 30 次与 14 天，保护审批凭证，支持 `--dry-run`） |
| `verify --profile docs` | 文档检查（含 `docs-audit`），不连接 Editor |
| `verify --profile code` | docs + `code-audit` + `config-audit` + 完整解决方案构建 |
| `verify --profile unity` | Editor 编译、指定资源及明确测试集（Unity 2022.3 自动走无头 batchmode，发现 `Temp/UnityLockfile` 即阻塞） |
| `verify --profile full` | 全部验证；Luban 默认跳过，仅传 `--with-luban` 时运行，不得为通过而擅自启用 Luban |

- C# / 资源变更须有 .NET 及相关 Unity 验证证据；纯文档 / Python 不必启动 Unity。Editor 断开、忙、多实例或零用例不能算通过；缺依赖或能力时报告阻塞及待验项，不降级宣称验收完成。
- Pipeline 描述文件含鉴权信息，不得输出到日志、提交或分享；不得连接本机其他工程替代验证。

## 文档、记忆与任务

- 长期说明放 `repowiki/`；新增页面按功能域归类并保持导航可达。随项目交付的说明不能仅留在上级仓库。
- 用户要求研究代码时，详细研究并记录到 `conversation-summaries/code-research/`；会话总结放 `conversation-summaries/`。各自只有一个 `INDEX.md`，新增正文同步索引；先按关键词定位，再按需读正文。
- 文档维护前必须读取上表规范；同主题优先续写，遵守冷热分层、索引硬预算与归档不丢证据原则，新增或整理后执行 `python .codex/scripts/workflow.py docs-audit` 核验。
- 用户要求存储记忆时，保存到随仓库走的项目级记忆，不仅保存在工具私有存储。
- `tasks/` 存暂存任务，`.plans/` 存跨会话计划（目标、步骤、涉及代码、约束、验证）；未经用户明确要求不执行。执行前读取当前文件，任务完成后删除或标记完成。
- 仅在明确修改框架且上级仓库存在时，经用户同意维护 Fork 分层文档与 CHANGELOG，并同步 Wiki 的“当前Fork定制功能”入口；日常业务不执行此流程。

## 版本控制

- 不自行开分支或逐改逐提交；大变动确需分支也须用户同意。提交、推送均需用户授权；要求写总结不视为自动授权提交，需推送时先确认授权，不具备条件则明确说明。
- 提交信息以中文为主；由 agent 提交 AI 辅助代码时，commit 末尾及对应 PR 描述必须注明 `assisted-by：{agent_name}：{供应商/实际模型}`，多工具/模型逐行列出，不猜测模型身份；纯人工改动不加 AI 声明，并在 PR 说明。
- 项目也可能使用 SVN，按实际版本控制环境工作，不强行依赖 Git。
