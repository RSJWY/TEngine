# `workflow.py` 框架能力改造计划

- ID: 20261220-workflow-framework-upgrade
- 状态: completed（P0-P3 已实现；真实无头 Unity batchmode 验证受 Editor 占用阻塞，待关闭后补跑）
- 基准环境: Unity `2022.3.62f3` / Python 3.11+ / `UnityProject.sln`
- 对应入口: `.codex/scripts/workflow.py`、`.codex/scripts/workflow_lib/`

---

## 一、改造目标与关键决策

将 `workflow.py` 从当前偏“Unity 6 Pipeline + 文档/Luban/HTML”的通用骨架，升级为**贴合本 TEngine Fork 真实技术栈（Unity 2022.3 + YooAsset 3 + HybridCLR + Obfuz + Nino + RuntimeConfig + DataBinding + SceneEnum + CLIBridge）的全链路工程治理与验证入口**。

### 核心架构决策

1. **独立业务工程 vs 框架母仓库显式拆分**
   - `Context` 新增 `repo_mode`（`framework` | `project`，支持 CLI 参数 `--repo-mode auto|framework|project`，默认 `auto`）：
     - `auto` 判定规则：仅当上级目录同时具备 `Books/`、`README.md`、`AGENTS.md` 时识别为 `framework`（框架母仓库）；否则为 `project`（独立业务工程）。
   - 技能校验按分层处理：
     - `CORE_SKILLS = ("tengine-dev", "unity-cli", "luban-dev", "html-to-ugui")`：两种模式均必须存在，严格校验 `SKILL.md` frontmatter 与 `agents/openai.yaml`。
     - `FRAMEWORK_ONLY_SKILLS = ("fork-docs",)`：
       - `framework` 模式：识别并校验 `fork-docs/SKILL.md`（frontmatter、链接、敏感路径），对 `agents/openai.yaml` 不做强制报错（缺失时仅记 info/warning，不阻塞）；同步校验 `../AGENTS.md`、`../README.md`、`../Books/AI-Development-Workflow.md`。
       - `project` 模式：跳过上级仓库文档依赖；允许 `fork-docs` 不存在；若仍残留则输出提示（不阻塞交付）。
2. **零外部依赖优先**
   - 新增的所有静态体检（`code-audit`、`config-audit`、`asset-audit`、`preflight`、`clean-runs`、`commit-check`）全部基于 Python 3.11 标准库（含内置 `tomllib`、`xml.etree.ElementTree`、`re`、`json`、`pathlib`），不新增任何第三方 Python 包依赖。
   - 原 `checks.structure()` 对 `yaml`/`markdown_it` 的依赖保持现状或提供轻量回退策略（另行决策，不自动安装任何包）。
3. **Unity 2022.3 与 Unity 6 双后端共存**
   - 保留现有 Unity 6 Pipeline CLI (`Tools/unity.exe`) 逻辑，不破坏未来升级路径。
   - 针对当前 `2022.3.62f3` 无 `Tools/unity.exe` / `com.unity.pipeline` 的现实，新增 `batchmode` 后端（调用本机 `Unity.exe -batchmode -quit`），优先复用现有 `Assets/TEngine/Editor/ReleaseTools/CLIBridge.cs` 与 NUnit `-runTests`。
4. **程序集与框架边界保护**
   - 遵循 `AGENTS.md`：不修改 `TEngine.Runtime`、`TEngine.Editor` 核心源码。
   - 因 `DataBindingGenerator`、`SceneEnumCodeGenerator` 位于 `Assets/Editor/`（`Assembly-CSharp-Editor`），而 `CLIBridge` 位于 `TEngine.Editor` 不能反向引用默认 Editor 程序集，P2 新增无头代码生成桥接类放在 `Assets/Editor/Tools/WorkflowBatchBridge.cs`，天然可同时访问业务生成器和 `TEngine.Editor`。
5. **Luban 默认不启用**
   - `verify --profile full` 不再默认强制执行 Luban 回归与配置校验；仅当显式传入 `--with-luban`（或项目配置显式声明启用）时才执行 Luban 阶段，未启用时记录 `skipped` 原因。

---

## 二、分阶段实施步骤

### Phase 0（P0）：修补现状断层与底座兼容

**目标**：让 `doctor`、`check`、`verify`、`approve` 在当前 Unity `2022.3.62f3` 工程及独立/母仓库、Git/SVN 环境下都能准确工作，不误报、不死锁。

1. **`core.py` 扩展**
   - `Context` 增加 `repo_mode`（`auto` 解析为 `framework` 或 `project`）、`unity_version`（解析 `ProjectSettings/ProjectVersion.txt`）与 `vcs_type`（`git` / `svn` / `none`）。
   - `workspace_fingerprint()` 支持 Git 与 SVN 双后端：
     - Git：沿用现有 `git rev-parse HEAD` + `git ls-files`。
     - SVN：通过 `svn info --xml`（Revision + URL）与 `svn status --xml` + 文件哈希生成等价工作区指纹。
   - 新增 `workflow.py clean-runs [--keep-last N] [--keep-days D] [--include-failed] [--dry-run]`：清理 `.codex/runs/` 历史运行目录，默认保留最近 30 条与最近 14 天，默认不删 `approvals/` 消费回执与未完成/失败现场（除非显式 `--include-failed`）。
2. **`checks.py` 规则校准**
   - 拆分 `CORE_SKILLS` 与 `FRAMEWORK_ONLY_SKILLS`；按 `context.repo_mode` 决定是否校验上级 `AGENTS.md`、`README.md`、`Books/AI-Development-Workflow.md` 及 `fork-docs`。
   - `doctor` 区分 Unity 主版本与后端能力：
     - 检测到 Unity 6 且存在 `Tools/unity.exe` + `Packages/com.unity.pipeline` → 检查 Pipeline 连接；
     - 检测到 Unity 2022.3（无 Pipeline CLI）→ 报告 `backend: "batchmode"`，探测匹配版本的 `Unity.exe`（支持 `--unity-exe` 或环境变量 `UNITY_EDITOR_EXE` / Unity Hub 默认路径），不再因缺少 `Tools/unity.exe` 把整个 `doctor` 卡死为无意义错误。
   - `verify --profile full` 增加 `--with-luban` 标志（默认 `False`），未传时将 `luban-regression` 与 `project-config-validation` 标记为 `skipped (Luban disabled by default)`。
   - `checks.unit_tests()` 保持严格非零/无跳过断言，覆盖新增的 P0 测试。
3. **测试与文档**
   - 新增 `.codex/tests/test_core_modes.py`、`test_checks_split.py`、`test_clean_runs.py`（全临时目录隔离）。

---

### Phase 1（P1）：零 Unity 依赖静态体检体系（核心价值阶段）

**目标**：把 `AGENTS.md` 与 `fork-*.md` 中的工程红线转化为秒级离线检查，输出统一结构化结果（`errors` 阻断、`warnings` 提醒、`--strict` 将 warning 升级为失败）。

#### 1.1 `workflow_lib/code_audit.py` → `workflow.py code-audit [--paths ...] [--strict]`

默认扫描范围：业务源码（`Assets/GameScripts/`、`Assets/Editor/`），排除 `Generated/`、第三方插件目录，并支持精确规则豁免注释（如 `// workflow-audit-ignore: <rule-id>` 需附理由）。

| 规则 ID | 级别 | 检查内容 |
|---|---|---|
| `module-direct-access` | error | 热更业务代码（`Assets/GameScripts/HotFix/`）直接调用 `ModuleSystem.GetModule<T>()`（应走 `GameModule.XXX`） |
| `asmdef-editor-ref` | error | 非 Editor `.asmdef`（`includePlatforms` 不含 `Editor`）引用了 Editor-only `.asmdef`（通过 GUID 解析验证） |
| `gamelogic-utility-shadow` | error | `namespace GameLogic` 下定义 `class Utility` 遮蔽 `TEngine.Utility` |
| `banned-legacy-api` | error | 残留/误用 `YOOASSET_LEGACY_API`、`BeginDownload(`、`EncryptionType.XXTEA`、`XXTEAEncryption`、`HybridCLRBridge`、`LoopListView2`、`LoopGridView`、`PlayerPrefs.DeleteAll(` |
| `nino-savedata-contract` | error | 标记 `[ClientSaveData]` 的类缺 `[NinoType]`、缺 `partial` 关键字、或含 `private set` 属性 |
| `obfuz-editor-guard` | error | 含 Obfuz 密钥初始化调用却未处于 `#if !UNITY_EDITOR` 条件块内 |
| `business-api-policy` | warning | 热更业务代码直接使用 `Debug.Log*`、`Screen.SetResolution`、`Invoke(`/`InvokeRepeating(`、`StartCoroutine(` |
| `resource-lifecycle-hint` | warning | 单文件调用 `LoadAsset`/`LoadAssetAsync` 却无 `UnloadAsset`；调用 `CreateAnimPlayable` 却无 `DestroyAnimPlayable`；非 `UIWindow`/`UIWidget` 调 `AddEventListener` 却无 `RemoveEventListener`/`RemoveAllListeners` |
| `cs-encoding-eol` | warning | `.cs` 文件含 UTF-8 BOM 或 CRLF 换行符（对照 `.editorconfig`） |

#### 1.2 `workflow_lib/config_audit.py` → `workflow.py config-audit [--release-check] [--strict]`

| 规则 ID | 级别 | 检查内容 |
|---|---|---|
| `package-collector-sync` | error | 交叉解析 `Assets/TEngine/Settings/UpdateSetting.asset` 与 `Assets/Editor/AssetBundleCollector/AssetBundleCollectorSetting.asset`：所有 `Enable: 1` 的 `RuntimePackages` 必须在收集器中存在对应 Package 且至少有一个启用 Group |
| `codepackage-policy` | error | `AssemblyPackageName`（默认 `CodePackage`）的 `BuildPipeline` 必须为 `ArchiveFileBuildPipeline(4)` 且 `EncryptionType` 不得为废弃值；全量包禁止选用 `BuiltinBuildPipeline`（保留兼容值告警/阻断） |
| `hotfix-asmdef-sync` | error | `UpdateSetting.HotUpdateAssemblies` 列表与 `Assets/GameScripts/HotFix/**/*.asmdef` 名称一致 |
| `runtime-config-manifest` | error | 使用 `tomllib` 解析 `Assets/StreamingAssets/Configs/config_manifest.toml`：校验语法、检查 `files` 每项文件存在且 `.toml`/`.json` 解析合法；反向列出目录下未登记的孤立配置文件（warning） |
| `streaming-assets-stale` | warning / `--release-check` error | 扫描 `Assets/StreamingAssets/appdata/<Package>/`：检测同一包下是否存在多套历史版本号 `.bytes`/`.hash` 或未被 `BuiltinCatalog` 引用的孤立 `.bundle` 文件 |
| `codegen-drift` | warning | 对比 `Assets/AssetRaw/Scenes/*.unity` 与 `SceneType.g.cs` / `SceneTypeMapping.g.cs` 是否同步；扫描 `[DataBindingModel]` 类与 `Generated/DataBinding/*Binder.cs` 是否齐备；检测 `<auto-generated>` 文件头完整性 |
| `release-endpoint-guard` | warning / `--release-check` error | `UpdateSetting.asset` 的 `ResDownLoadPath`/`FallbackResDownLoadPath` 指向 `127.0.0.1` 或 `localhost`；`ENABLE_RELEASE` 与 `GeneratePdb: 1` 冲突检查；`Assets/Resources/EncryptConfigs/` 关键密钥文件存在性检查 |

#### 1.3 `workflow_lib/asset_audit.py` → `workflow.py asset-audit [--paths ...] [--strict]`

| 规则 ID | 级别 | 检查内容 |
|---|---|---|
| `meta-orphan` | error | 存在 `.meta` 但对应源文件/目录不存在 |
| `meta-missing` | error | `Assets/` 下存在文件/目录但缺少对应 `.meta`（排除 `.DS_Store`、隐藏临时文件） |
| `guid-duplicate` | error | 全 `Assets/` 范围 `.meta` 出现重复 `guid:` |
| `missing-script-offline` | error | 解析 `.prefab` 与 `.unity` 中 `m_Script: {fileID: 11500000, guid: ...}`，比对全项目 `.cs.meta`、已编译 `.dll.meta` 及 `Packages/`、`Library/PackageCache/` 脚本 GUID 索引，离线定位 Missing Script |
| `ui-prefab-health` | warning | 扫描 `Assets/AssetRaw/UI/**/*.prefab`：检测引用失效的字体/材质/Sprite GUID、空 `m_FontAsset`（TMP）等常见问题 |

#### 1.4 集成进 `verify`
- `verify --profile code` 顺序：`summary-docs-audit` → `skill-and-document-structure` → `workflow-unit-tests` → `code-audit` → `config-audit` → `solution-build`。
- 配套测试：`.codex/tests/test_code_audit.py`、`test_config_audit.py`、`test_asset_audit.py`（全部用合成最小 fixture 验证正反用例）。

---

### Phase 2（P2）：Unity 2022.3 Batchmode、发布编排与无头生成

**目标**：在不改 `TEngine.Editor` 核心代码的前提下，让 `workflow.py` 能在 Unity 2022.3 闭环驱动测试、代码生成与受控发布。

1. **Unity 2022.3 Batchmode 后端（`workflow_lib/unity.py`）**
   - 实现 `UnityBatchmode` 执行器（解析 `Unity.exe` 路径，带 `-batchmode -nographics -quit -projectPath <proj> -logFile <run>/unity.log`）。
   - 支持无头 NUnit 测试：`-runTests -testPlatform EditMode|PlayMode -assemblyNames <filter> -testResults <run>/test-results.xml`，解析 NUnit XML 报告并执行与现行 `validate_test_result()` 同等级的校验（禁止 0 用例、禁止静默跳过、失败即阻断）。
   - 保护机制：执行前检测目标工程是否已被打开的 Editor 占用（检测 `Temp/UnityLockfile`），占用时明确 `blocked` 并提示，绝不强杀或另起第二个冲突 Editor。
2. **受控发布编排（`workflow_lib/release.py` → `workflow.py release ...`）**
   - `release preflight [--target StandaloneWindows64|StandaloneLinux64|Android|...]`:
     - 执行 `code-audit` + `config-audit --release-check` + `asset-audit` + `dotnet build`；
     - Windows 目标额外检查 `Releases/Windows/setup.iss` 存在且 `MyAppId` 非占位符、探测 `ISCC.exe`；Linux 目标检查 `debkit` 脚本及 WSL 可用性。
   - `release preview --config <request.json>` → `approve --high-risk` → `release apply --plan ... --approval ...`:
     - 复用 `core.py` 审批链，把 `request.json` 与工作区指纹绑定；
     - 实际执行调用 `TEngine.CLIBridge.Run`（传入 `-tengineConfig=<json>` 与 `-tengineResult=<run>/build-result.json`），支持单包修复包（仅 `CodePackage`）、全量 AB、Player、Windows InnoSetup、Linux debkit；
     - 读取 `BuildResultDTO` 合并进 `report.json` 与 `report.md`。
   - `release diff --base <run_or_dir> --head <run_or_dir> [--max-growth-mb 20]`:
     - 对比两次构建的各 Package 体积、Player 体积、Bundle 列表增删，超过阈值输出告警。
3. **无头代码生成（`workflow_lib/codegen.py` + `Assets/Editor/Tools/WorkflowBatchBridge.cs`）**
   - 新增极简 `Assets/Editor/Tools/WorkflowBatchBridge.cs`（属 `Assembly-CSharp-Editor`，仅做参数解析与调用转发，不复制生成逻辑）：
     - `DataBinding` → 调用 `TEngine.Editor.Tools.DataBinding.DataBindingGenerator`；
     - `SceneEnum` → 同步并调用 `TEngine.SceneTools.SceneEnumCodeGenerator.Generate`；
     - `SyncAot` / `HotfixDll` → 直接转发至 `TEngine.CLIBridge` 或 `TEngine.BuildDLLCommand`。
   - CLI：`workflow.py codegen --target databinding|scene-enum|aot|hotfix-dll [--verify-build]`（属于写操作，走 `preview → approve → apply` 或显式授权开关，完成后可选执行 `dotnet build` 验证）。

---

### Phase 3（P3）：文档生态扩展与变更感知交付门禁

**目标**：补齐 `repowiki/` 治理与日常开发高速增量反馈。

1. **`docs_audit.py` 扩展**
   - 新增 `repowiki/` 审计（`--include-wiki` 或独立 `wiki-audit`）：检测 `repowiki/zh/content/` 内部相对死链、孤岛页面（从入口文档不可达）及敏感路径。
   - 新增 `docs-audit --archive-candidates`：结构化输出符合冷热分层归档条件的 `settled`/`superseded`/`[已落地]`/`[已替代]` 文档清单与目标归档路径建议（只读，不自动移动文件）。
   - `framework` 模式下检测工作区是否改动了 `Assets/TEngine/`：若改动，提示检查 `../Books/Fork/`、`../Books/Fork/CHANGELOG.md` 及 `repowiki/` 同步状态。
2. **变更感知增量门禁（`workflow_lib/preflight.py` → `workflow.py preflight [--staged] [--base REF]`）**
   - 自动读取 Git/SVN 变更文件清单并按路径路由：
     - `conversation-summaries/**` / `repowiki/**` → `docs-audit` + `wiki-audit`
     - `Assets/GameScripts/**` / `Assets/Editor/**` → `code-audit`（增量文件）+ `solution-build` + `codegen-drift`
     - `Assets/TEngine/Settings/**` / `Assets/StreamingAssets/**` / `Assets/Editor/AssetBundleCollector/**` → `config-audit`
     - `**/*.prefab` / `**/*.unity` / `**/*.meta` → `asset-audit`（增量 + `.meta`/GUID 全局校验）
   - 无变更时明确返回 `skipped`/空变更说明，不伪报通过。
3. **提交前校验（`workflow.py commit-check [--message-file PATH]`）**
   - 检查待提交文件是否含敏感密钥/未脱敏路径、误留临时脚本（如工程根零散 `.py`）、`.cs` 换行符/BOM 违规、以及生成物无源变更却被手改。
   - 传入 `--message-file` 时校验 commit 信息格式（中文主描述 + AI 辅助场景下的 `assisted-by：{agent}：{model}` 格式）。

---

## 三、涉及文件清单

### 修改现有文件
- `.codex/scripts/workflow.py`：注册新子命令（`clean-runs`、`code-audit`、`config-audit`、`asset-audit`、`release`、`codegen`、`preflight`、`commit-check`）与全局参数（`--repo-mode`、`--with-luban`、`--unity-exe`）。
- `.codex/scripts/workflow_lib/core.py`：`Context` 识别 `repo_mode`/`unity_version`/`vcs_type`，`workspace_fingerprint` 兼容 SVN，增加 `clean_runs`。
- `.codex/scripts/workflow_lib/checks.py`：拆分 `CORE_SKILLS` / `FRAMEWORK_ONLY_SKILLS`，按 `repo_mode` 分流文档校验，适配 Unity 2022.3 `doctor`，`verify` 接入新审计与可选 Luban。
- `.codex/scripts/workflow_lib/unity.py`：拆出 Pipeline CLI 后端与 Unity 2022.3 Batchmode 后端、NUnit XML 解析与 `Temp/UnityLockfile` 检测。
- `.codex/scripts/workflow_lib/docs_audit.py`：扩展 `repowiki/` 死链/孤岛检查与归档候选输出。
- `AGENTS.md`（及对应 skill 文档）：在各阶段完成后同步更新 `workflow.py` 子命令表（仅在实施对应阶段时更新）。

### 新增文件
- `.codex/scripts/workflow_lib/code_audit.py`（P1）
- `.codex/scripts/workflow_lib/config_audit.py`（P1）
- `.codex/scripts/workflow_lib/asset_audit.py`（P1）
- `.codex/scripts/workflow_lib/release.py`（P2）
- `.codex/scripts/workflow_lib/codegen.py`（P2）
- `.codex/scripts/workflow_lib/preflight.py`（P3）
- `Assets/Editor/Tools/WorkflowBatchBridge.cs`（P2，位于业务 Editor 目录，不动 `TEngine.Editor`）
- `.codex/tests/test_core_modes.py`、`test_checks_split.py`、`test_clean_runs.py`（P0）
- `.codex/tests/test_code_audit.py`、`test_config_audit.py`、`test_asset_audit.py`（P1）
- `.codex/tests/test_unity_batchmode.py`、`test_release.py`（P2）
- `.codex/tests/test_preflight.py`（P3）

---

## 四、硬约束与未授权边界

- **不改框架核心**：不修改 `Assets/TEngine/Runtime/`、`Assets/TEngine/Editor/` 既有源码（`CLIBridge.cs` 仅通过其既有 CLI 协议调用）。
- **不破坏现有安全模型**：所有写盘/构建/生成操作必须经过 `preview → approve → apply`（或明确只读 `--dry-run`），禁止绕过审批直接落盘。
- **不自动删生产资产**：`streaming-assets-stale`、`meta-orphan` 等只做报告与清理建议，不自动删除 `Assets/` 或 `StreamingAssets/` 下任何资产。
- **不自动安装工具或切版本**：不自动下载 Python 包、Unity 版本、ISCC 或 Luban；缺失时诚实返回 `blocked`。
- **不借用其他工程或打开的冲突 Editor**：`Temp/UnityLockfile` 存在时 `batchmode` 直接 `blocked`，不强杀进程。
- **不执行提交/推送/发布**：本计划仅落地工作流代码与隔离测试，不触发真实线上发布或 Git 提交。

---

## 五、分阶段验证与验收清单

- [x] **P0 验收**：
  - `python .codex/scripts/workflow.py check` 在 `framework` 模式（当前仓库）与 `project` 模式（`--repo-mode project` 及隔离无 `Books/` / 无 `fork-docs` 测试）下均 `passed`；
  - `python .codex/scripts/workflow.py doctor` 在当前 Unity `2022.3.62f3` 环境下准确识别 `batchmode` 后端并检出 `Temp/UnityLockfile`，不再因缺少 Unity 6 CLI 报错；
  - `python .codex/scripts/workflow.py clean-runs --dry-run` 准确输出可清理清单且不误删审批回执；
  - 新增 P0 单元测试 100% 通过。
- [x] **P1 验收**：
  - `python .codex/scripts/workflow.py code-audit`、`config-audit`、`asset-audit` 可在本工程直接运行并产出清晰分组报告（零误报阻塞现有合法框架代码，准确检出当前 `StreamingAssets/appdata/CodePackage/` 多版本残留、`127.0.0.1` 提示以及 `CommonInputDialogUI.prefab:183` 悬空 Sprite）；
  - `python .codex/scripts/workflow.py verify --profile code` 全阶段通过（含 `dotnet build UnityProject.sln`）；
  - P1 单元测试覆盖全部规则的正/反用例与豁免注释，无跳过。
- [x] **P2 验收**：
  - `WorkflowBatchBridge.cs` 通过完整 `dotnet build UnityProject.sln`（且在 `Assembly-CSharp-Editor.csproj` Compile 清单内）；
  - `release preflight`、`release diff` 通过隔离测试与真实目录校验；
  - Batchmode 后端的锁文件拦截、NUnit XML 解析（含 0 用例/跳过/失败拦截）、`CLIBridge` 参数构造与结果解析全部通过单元测试；**待验项**：当前本机存在 `Temp/UnityLockfile`（Unity Editor 打开中），真实无头 `batchmode` EditMode 测试与 `codegen apply` / `release apply` 实测需在关闭 Editor 后补跑。
- [x] **P3 验收**：
  - `docs-audit`（含 `--include-wiki`、`--archive-candidates`）+ `wiki-audit` 通过本工程实跑；
  - `preflight` 在真实工作区与模拟文档/Wiki/C#/Config/Prefab 变更下路由准确；
  - `commit-check` 在合规（14 个升级改动文件 0 错 0 警）与违规样本上断言准确。
