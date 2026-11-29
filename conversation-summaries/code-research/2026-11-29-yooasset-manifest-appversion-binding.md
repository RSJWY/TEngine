# YooAsset 清单与 App 版本绑定研究

> 日期：2026-11-29　关键词：YooAsset、清单、PackageVersion、App 版本线、PackageNote、沙盒残留、PlayerPrefs

## 结论

YooAsset 的清单只有「包版本字符串」一个身份，必须由业务侧额外建立与 exe 的绑定。有效手段是五层互补的「App 版本线」隔离，任意一层单独使用都不够。

## 问题根源

1. **远端单轨道**：远端 `PackageVersion` 是所有 exe 共用的一份指针，新包一发布旧 exe 也会取到。
2. **沙盒在安装目录**：`CacheRootHelper.GetDefaultCacheRoot` 在 `UNITY_STANDALONE_WIN || UNITY_STANDALONE_LINUX` 分支返回 `Application.dataPath/yoo`，即 `<安装目录>/<Game>_Data/yoo/`。覆盖安装保留目录 → 旧清单残留。AppData 分支只用于 Android/iOS/WebGL/主机。
3. **PlayerPrefs 在注册表**：本地版本记录（`RuntimePackageEntry.VersionKey`）存在注册表，覆盖安装必然保留，`SaveVersion` 为真时会被读出来。

三个触发场景：安装器清空目录（安全）、覆盖安装保留目录（危险）、手工拷贝/解压 exe（危险）。

## 五层方案

| 层 | 落点 | 失效情况 |
|---|---|---|
| 1 构建单一入口 | `BuildPipelineWindow` 高级/版本号，三处同步 | 人为改 ProjectSettings |
| 2 远端子路径 | `UpdateSetting.GetRemotePackageSubPath` → `{版本}/{包名}` | 发布脚本没按目录上传 |
| 3 PackageNote | `PackageMetadata.appVersionLine` + 启动校验 | 旧清单无字段（放行兼容） |
| 4 沙盒目录 | `ResourceModule.BuildIsolatedRoot` → `appline-{版本}/{包名}` | 不适用 Editor 模拟模式 |
| 5 启动守卫 | `AppVersionLineGuard` 自清理一次 | 首次运行只登记不清理 |

## 关键实现约束

- **版本线必须是完整版本号全等匹配**，不能用范围/通配，否则版本线身份不唯一。
- **旧清单缺字段必须放行**，否则已有线上包会全部启动失败。
- **守卫清理后不能再走本地回退**：`ProcedureInitResources` 中「远端请求失败 → 用本地版本记录」的分支依赖 `PlayerPrefs`，清掉记录后该分支自然失效，这是选择「删记录」而非「加标记位」的理由。
- **首次运行只登记**：从旧版升级上来的玩家 `PlayerPrefs` 里没有版本线记录，若直接走清理会全量重下。
- 沙盒隔离要与既有 `--yoo-instance` 多开隔离叠加，不能互相覆盖。

## 职责边界（结构规范）

`AppVersionLineGuard` 只做「比对版本线 + 触发清理」，不直接操作资源模块的数据：

- 删 `RuntimePackageEntry.VersionKey` 归 `IResourceModule.ClearPackageVersionRecords()`（本次新增接口）所有。守卫不 import `RuntimePackageEntry`、不 import `Utility.PlayerPrefs` 去删版本记录键。
- 理由：`VersionKey` 的写入（`ProcedureDownloadOver`）与删除都应收在资源模块内，否则外部任何地方都能删到「别人家的数据」。

## 分层可用的模块访问方式

**易错点**：AGENTS.md 写「业务模块通过 `GameModule` 访问；不要用 `ModuleSystem.GetModule<T>()`」，但该规则只适用于 **HotFix 热更层**。

- `GameModule` 定义在 `Assets/GameScripts/HotFix/GameLogic/GameModule.cs`，属热更程序集。
- 主包 `Assets/GameScripts/Procedure/` 不可引用热更程序集，因此只能走 `ModuleSystem.GetModule<T>()`——`ProcedureBase.cs:16`、`ProcedureLaunch.cs` 的 `IAudioModule`/`IRuntimeConfigModule` 都是这么写的。
- 在主包 Procedure 层新增代码时，照此惯例是**正确对齐**，不是违规。

## 相关文件

- `Assets/TEngine/Runtime/Core/UpdateSetting.cs`
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`
- `Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`
- `Assets/TEngine/Runtime/Module/ResourceModule/ResourceModule.cs`
- `Assets/GameScripts/Procedure/AppVersionLineGuard.cs`
- `Assets/GameScripts/Procedure/ProcedureInitResources.cs`
