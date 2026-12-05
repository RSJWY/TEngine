# 安装包版本与资源清单版本线

本页记录 fork 中「安装包版本单一入口 + 资源清单绑定 App 版本」的改动。

## 背景

YooAsset 清单文件的标识只有「包版本字符串」（如 `2026-11-29-1030`），与产出它的 exe 之间没有任何强关联。实际会出事的原因有三处：

1. **服务端只有一条版本轨道**：远端 `PackageVersion` 指针被所有 exe 共用，新包一发布，旧 exe 也会拉到不匹配的清单。
2. **沙盒残留**：Windows / Linux 下 YooAsset 沙盒位于 `<安装目录>/<Game>_Data/yoo/`（见 `CacheRootHelper.GetDefaultCacheRoot`）。覆盖安装不清安装目录时，旧的 `ManifestFiles` 会被新 exe 当成自己的用。Android / iOS / WebGL 才走 `Application.persistentDataPath`。
3. **PlayerPrefs 残留**：本地版本记录 `VersionKey` 不含 App 版本，PlayerPrefs 存在注册表，覆盖安装一定读得到旧 exe 写的值。

## 总体设计：五层绑定

App 版本线取 `UpdateSetting.GetVersion()`，即 ProjectSettings 里的版本号（如 `1.2.5`），按**完整版本号全等**匹配，不做范围表达式。

| 层 | 位置 | 作用 |
|---|---|---|
| 1 | 构建工具单一入口 | 版本号只有一处可改，且三处强制同步 |
| 2 | 远端 URL 子路径 | 新旧 exe 请求物理隔离的目录 |
| 3 | `PackageNote` 版本线校验 | 清单自带出身，不匹配直接拒绝 |
| 4 | 沙盒目录 `appline-{版本}` | 覆盖安装残留的旧清单读不到 |
| 5 | 启动守卫自清理一次 | 版本线变化时清掉上一版本的缓存与版本记录 |

五层是**互相兜底**关系，任意一层失效都能挡住跨版本串用。

## 1. 构建工具单一写入口

- 版本号从「安装包配置」页（原来只读）移到 **「高级 / 版本号」** 分组，改为可编辑字段 `_appVersion`。
- 同组有只读的「ProjectSettings 版本」对照。
- 三处同步共用 `ApplyAppVersion`：

| 时机 | 行为 |
|---|---|
| 编辑字段 | `OnAppVersionChanged` → 写 `UpdateSetting.Version` + `PlayerSettings.bundleVersion` + 存盘 |
| 打开窗口 | `SyncAppVersionOnLoad`：以 UpdateSetting 为权威源比对 ProjectSettings，不一致则告警并回写 |
| 每次构建 | `ExecuteBuild` 开头强制再同步一次，并把当前版本打进构建日志 |

同步动作复用现成的 `UpdateSettingEditor.SyncProjectInfoToPlayerSettings`，与 `UpdateSetting` 的 CustomEditor 收敛到同一条路径。写入口是新增的 `UpdateSetting.SetVersion(string)`。

## 2. 远端 URL 子路径

`UpdateSetting.GetRemotePackageSubPath(packageName)` 返回 `{AppVersionLine}/{PackageName}`，最终远端地址形如：

```
<ResDownloadPath>/<Platform>/<项目名>/1.2.5/<包名>/
```

发布新 exe 时资源按版本号分目录上传，旧 exe 的请求永远落在自己的目录里，从物理上无法拿到新清单。

> 兼容性：`appVersionLine` 为空时退回旧格式（不拼版本线），保证老工程不会因为没设版本号而 404。

## 3. `PackageNote` 版本线校验

`PackageMetadata` 增加两个字段：

- `appVersionLine`：产出这份清单的 App 版本。
- `buildTime`：ISO 8601 UTC，仅用于排查，不参与校验。

构建侧在 `ReleaseTools` 组装 `buildParameters.PackageNote` 时写入。

运行时在 `ProcedureInitResources` 校验清单模式之后校验版本线：

- 清单 `appVersionLine` 为空 → **放行**（历史包没有该字段，不破坏兼容）。
- 与服务端版本线不一致 → 报错并弹窗退出，日志打印双方版本线。

## 4. 沙盒目录版本线隔离

`ResourceModule` 新增 `BuildIsolatedRoot(packageName)`，沙盒根目录变为：

```
<CacheRoot>/appline-{版本}/{包名}/
```

与既有的桌面多开隔离 `instance-{InstanceId}` 叠加，顺序为 `appline-{版本}/instance-{实例}/包名`。版本号里的非法路径字符会被替换为下划线。

结果：即使覆盖安装保留了整个安装目录，新 exe 也只会看自己版本线的子目录，旧清单读不到。

## 5. 启动守卫自清理

`AppVersionLineGuard`（`Assets/GameScripts/Procedure/`）在 `InitResources` 最前面执行：

| 场景 | 行为 |
|---|---|
| `PlayerPrefs["TEngine.AppVersionLine"]` 为空（首次运行 / 从旧版升级） | 只登记，不清理 |
| 与当前版本线一致 | 无动作 |
| 不一致 | 委托资源模块删除其他版本线的 `appline-*` 缓存目录 + 清本地版本记录，再登记新版本线 |

清理后本地版本记录为空，因此不会再走「请求远端失败 → 回退本地版本」这条分支。

**为什么还要第 5 层**：手工解压 exe 覆盖、或用户把新 exe 丢进旧安装目录时，第 4 层的目录隔离只能保证"读不到旧的"，但如果旧版本记录还在，回退逻辑仍可能拿旧版本号去请求。第 5 层把这类残留一次清干净，且每个版本线只发生一次。

### 目录级清理（ClearOtherAppVersionLineCaches）

YooAsset 的包级缓存清理（`ClearCacheMethods.ClearAllBundleFiles` 等）只作用于**当前包自己的沙盒根**（`appline-{新版本}/{包名}/`），旧版本线的 `appline-{旧版本}/` 整棵目录不属于任何已初始化的包，包级清理永远够不到——跨版本升级会逐次累积残留。

因此版本线切换时的清理走 `IResourceModule.ClearOtherAppVersionLineCaches()`：

- 同步扫描 `CacheRootHelper.GetDefaultCacheRoot()` 下所有 `appline-*` 目录；
- 与当前版本线目录名（`appline-{SanitizePathSegment(版本)}`）做全等比较，不匹配的整棵删除（递归）；
- 多开实例（`instance-{id}`）位于 appline 目录内部，随旧版本线一并清除；
- 单个目录删除失败（如文件被占用）只记日志，不影响其余目录与启动流程；
- 实现为 `ResourceModule.ClearAppVersionLineDirectories(cacheRoot, currentLine)` 静态方法，缓存根与版本线都由参数注入，可在任意临时目录验证行为。

### 职责边界

守卫只做「比对版本线 + 触发清理」，**不直接操作资源模块的数据**：

- 删 `VersionKey` 这类版本记录归 `IResourceModule.ClearPackageVersionRecords()` 所有（新增接口），守卫不 import `RuntimePackageEntry`、不 import `Utility.PlayerPrefs` 去删键。
- 这样「谁写版本记录、谁删版本记录」都收在资源模块内，外部不会再有第二个地方直接 `PlayerPrefs.DeleteKey(VersionKey)`。

主包 Procedure 层访问模块走 `ModuleSystem.GetModule<IResourceModule>()`，与 `ProcedureBase`、`ProcedureLaunch` 的既有惯例一致（`GameModule` 门面只属于 HotFix 热更层，主包不可引用）。

## 涉及文件

- `Assets/TEngine/Runtime/Core/UpdateSetting.cs`：`SetVersion`、`GetAppVersionLine`、`GetRemotePackageSubPath`、`PackageMetadata.appVersionLine/buildTime`
- `Assets/TEngine/Editor/ReleaseTools/BuildPipelineWindow.cs`：`_appVersion`、`ApplyAppVersion`、`SyncAppVersionOnLoad`、`ExecuteBuild`
- `Assets/TEngine/Editor/ReleaseTools/ReleaseTools.cs`：构建时写入 `PackageNote`
- `Assets/TEngine/Runtime/Module/ResourceModule/IResourceModule.cs`：新增 `ClearPackageVersionRecords()`
- `Assets/TEngine/Runtime/Module/ResourceModule/ResourceModule.cs`：`BuildIsolatedRoot`、`ClearPackageVersionRecords`、`ClearOtherAppVersionLineCaches` / `ClearAppVersionLineDirectories`
- `Assets/GameScripts/Procedure/AppVersionLineGuard.cs`：守卫
- `Assets/GameScripts/Procedure/ProcedureInitResources.cs`：接入守卫 + `PackageNote` 版本线校验

## 注意事项

- 发布流程要同步改：资源按 `.../{版本}/{包名}/` 上传，`PackageVersion` 指针也要按版本目录各放一份。
- 版本号一旦发布不应回改，否则版本线身份失效。
- `_appVersion` 只是界面中间值，不写入 `BuildPipelineSetting`；真正的持久化数据在 `UpdateSetting.asset`。
- Editor 模拟模式不经过远端路径与沙盒，只有 `PackageNote` 校验在真机/打包后生效。
