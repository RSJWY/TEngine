# workflow.py 与 Unity CLI 操作规程

所有示例从 Unity 项目运行。工作流脚本无交互、无自动安装，本地和 CI 相同。全局参数 `--repo-mode`、`--unity-exe` 放在子命令之前。

## 查询

```powershell
python .codex/scripts/workflow.py doctor
python .codex/scripts/workflow.py unity list
python .codex/scripts/workflow.py unity query list_open_scenes
python .codex/scripts/workflow.py unity query get_player_settings
```

`unity list` 和 `unity query` 使用 Unity 6 Pipeline 后端。Unity 2022.3 等项目由 `doctor` 报告 batchmode 后端、匹配编辑器和锁文件状态；无头验证使用下文的 `verify`，不能借用 Pipeline 查询结果。

参数放在 JSON 文件中，通过 `--params-file` 传入，避免 PowerShell 转义差异。
直接查询底层 Pipeline CLI 时固定 `--project-path` 和 `--format json`：

```powershell
& ./Tools/unity.exe command --project-path . list_tests --mode all --format json
```

## 离线审计与变更预检

```powershell
python .codex/scripts/workflow.py check
python .codex/scripts/workflow.py docs-audit --include-wiki
python .codex/scripts/workflow.py wiki-audit
python .codex/scripts/workflow.py code-audit
python .codex/scripts/workflow.py config-audit
python .codex/scripts/workflow.py asset-audit
python .codex/scripts/workflow.py preflight
python .codex/scripts/workflow.py preflight --staged
python .codex/scripts/workflow.py commit-check --staged --message-file <message-file>
python .codex/scripts/workflow.py clean-runs --dry-run
```

- `docs-audit` 检查总结与研究索引；`--include-wiki` 同时检查 RepoWiki，`--archive-candidates` 只列出归档建议。独立 Wiki 检查用 `wiki-audit`。
- `code-audit`、`config-audit`、`asset-audit` 分别检查业务代码与程序集、资源与运行时配置、`.meta`/GUID/Missing Script/UI Prefab。这些审计均支持 `--strict`；资产配置发布门禁用 `config-audit --release-check`。
- `preflight` 按 Git/SVN 变更路由最小验证，可用 `--staged` 只查暂存区、`--base <ref>` 比较指定基线或 `--paths <path...>` 明确输入。
- `commit-check` 检查敏感信息、临时脚本、C# 编码与提交信息；`clean-runs` 默认保护审批凭证及近期记录，先用 `--dry-run` 核对清理范围。

## 预览、授权、执行

```powershell
python .codex/scripts/workflow.py unity preview tengine_bake_ugui --params-file request.json
python .codex/scripts/workflow.py approve --plan <preview.json> --by <approver> --reason <confirmation-reference> --high-risk
python .codex/scripts/workflow.py unity apply --plan <preview.json> --approval <approval.json>
```

先向用户展示 preview，再在确认后执行 approve。approve 不会替用户决定是否批准。
审批绑定项目、命令、参数、输入内容和预览时的工作树状态，并有有效期；代码、输入或目标变化后重新预览。
一次审批只允许一次尝试；网络超时或中途失败也消耗审批，先检查实际状态再决定下一次动作。
CI 的审批由上游人工审批阶段产生；记录不是密码学签名，不能保护有本地文件修改权的恶意调用者。

入口只支持已审核命令；不提供任意透传。需要新增能力时检查源码、风险和返回契约，再扩充目录和回归测试。
命令支持 dry_run 时预览实际执行 dry_run，否则只展示静态操作范围并注明未验证。
删除、覆盖、设置、包、构建类 preview 标记 high，approve 还需 `--high-risk`。
部分底层设置命令会调用全局 `AssetDatabase.SaveAssets`，并非只保存目标字段。
预览时说明可能保存其他脏资源；存在未处理的用户改动时先停止，不能把修改一个设置的确认扩大成保存所有资源。

无头代码生成与受控发布同样先 preview，再由用户确认后 approve、apply：

```powershell
python .codex/scripts/workflow.py codegen preview --target scene-enum
python .codex/scripts/workflow.py approve --plan <preview.json> --by <approver> --reason <confirmation-reference> --high-risk
python .codex/scripts/workflow.py codegen apply --plan <preview.json> --approval <approval.json> --verify-build

python .codex/scripts/workflow.py release preflight --target StandaloneWindows64
python .codex/scripts/workflow.py release preview --config <request.json>
python .codex/scripts/workflow.py approve --plan <preview.json> --by <approver> --reason <confirmation-reference> --high-risk
python .codex/scripts/workflow.py release apply --plan <preview.json> --approval <approval.json>
python .codex/scripts/workflow.py release diff --base <base-run-or-dir> --head <head-run-or-dir>
```

`codegen` 目标为 `databinding`、`scene-enum`、`aot`、`hotfix-dll`。`release apply` 通过 Unity batchmode 调用 `CLIBridge`；请求文件和工作区变化后必须重新预览。发布描述文件可能含鉴权信息，不输出、提交或分享其敏感内容。

## 验证与结果

```powershell
python .codex/scripts/workflow.py verify --profile docs
python .codex/scripts/workflow.py verify --profile code
python .codex/scripts/workflow.py verify --profile unity --test-filter TEngine.Workflow --filter-type assembly
python .codex/scripts/workflow.py verify --profile full
python .codex/scripts/workflow.py verify --profile full --with-luban
python .codex/scripts/workflow.py report --run <run-directory>
```

`docs` 不连接 Editor；`code` 增加代码/配置审计与完整解决方案构建；`unity` 按后端执行 Editor 或 batchmode 验证；`full` 默认跳过 Luban，仅在显式传入 `--with-luban` 时执行对应阶段。
默认测试过滤器只选择本次工作流测试，不等于项目全部业务测试。
验证指定资产用可重复的 `--asset Assets/...`。未指定资产时资产阶段标记 skipped，而不是通过。
输出在 `.codex/runs/<run-id>`，包括 `report.json`、`report.md` 和脱敏命令记录。
退出码 `0=passed`、`1=failed`、`2=blocked`；运行中断仍留下未完成阶段，不能被 report 提升为通过。

## 故障边界

- `STATUS_NO_INSTANCES`：请维护者打开本工程并确认 Pipeline Server；Pipeline 入口不会启动、安装或重置 Editor。
- batchmode：找不到匹配编辑器时用 `--unity-exe` 或 `UNITY_EDITOR_EXE` 指定；发现 `Temp/UnityLockfile` 时关闭本工程 Editor 后再执行，不强杀进程或另起冲突实例。
- 域重载：只对查询/轮询有限重试，重新检查同项目实例；不重复发送起始命令。
- 缺少测试：检查测试程序集导入与当前注册清单，不改成运行不相关的第三方测试凑数。
- 结果显示 completed 但业务结果失败：报告失败。传输成功不是测试、构建或烘焙成功。
- Player：使用显式 `--runtime-path`，先读 `runtime_status`，检查其 workingDirectory，不能用 Player 结果替代 Editor 验证。
- 不输出 `Library/Pipeline/.unity-pipeline-port` 内容。连接鉴权由底层 CLI 管理。

## 图像证据

先阅读包内 `commands/capture.md` 和实时描述。当前 `capture_game_view` 是相机 RenderTexture 渲染，
不等于真正的 GameView 截屏，也不能证明 ScreenSpaceOverlay UGUI 已渲染。
本工作流尚未将 capture 纳入只读白名单，因为它支持磁盘写入；不要通过 query 或 eval 绕过这一限制。
浏览器烘焙截图由 `ui bake`/`ui test` 存到 runs；Unity UGUI 的真实 GameView/设备截图和人工确认单独留证。
场景、相机或窗口状态不得为了截图未经确认修改，安全区和触摸必须在实际目标环境验收。
