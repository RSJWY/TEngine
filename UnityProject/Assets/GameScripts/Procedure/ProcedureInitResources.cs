using System;
using Cysharp.Threading.Tasks;
using Launcher;
using TEngine;
using UnityEngine;
using YooAsset;
using ProcedureOwner = TEngine.IFsm<TEngine.IProcedureModule>;

namespace Procedure
{
    public class ProcedureInitResources : ProcedureBase
    {
        private const float VersionConfirmAutoDelaySeconds = 5f;
        private const float LocalVersionFallbackAutoContinueDelaySeconds = 5f;

        private bool _initResourcesComplete;
        private bool _usedLocalPackageVersion;
        private bool _handledLocalPackageVersionNotice;
        private bool _needDownloadCheck;

        public override bool UseNativeDialog => true;

        private ProcedureOwner _procedureOwner;

        protected override void OnEnter(ProcedureOwner procedureOwner)
        {
            _procedureOwner = procedureOwner;

            base.OnEnter(procedureOwner);

            _initResourcesComplete = false;
            _usedLocalPackageVersion = false;
            _handledLocalPackageVersionNotice = false;
            _needDownloadCheck = false;

            // DS 模式：跳过加载 UI 显示（LauncherMgr 未初始化，m_uiRoot 为空），仍执行资源初始化
            if (Launcher.DedicatedServerLauncher.IsDedicatedServerBuild)
            {
                Log.Info("[ProcedureInitResources] Dedicated Server 模式，跳过加载 UI 显示，仍执行资源初始化。");
            }
            else
            {
                LauncherMgr.ShowUI<LoadUpdateUI>("初始化资源中...");
            }

            InitResources(procedureOwner).Forget();
        }

        private void ChangeToCreateDownloaderState(ProcedureOwner procedureOwner)
        {
            ChangeState<ProcedureCreateDownloader>(procedureOwner);
        }

        private bool IsUpdatablePlayMode()
        {
            return _resourceModule.PlayMode == EPlayMode.HostPlayMode || _resourceModule.PlayMode == EPlayMode.WebPlayMode;
        }

        protected override void OnUpdate(ProcedureOwner procedureOwner, float elapseSeconds, float realElapseSeconds)
        {
            base.OnUpdate(procedureOwner, elapseSeconds, realElapseSeconds);

            if (!_initResourcesComplete)
            {
                return;
            }

            if (_usedLocalPackageVersion)
            {
                HandleLocalPackageVersionFallback(procedureOwner);
                return;
            }

            if (_needDownloadCheck)
            {
                ChangeToCreateDownloaderState(procedureOwner);
                return;
            }

            if (_resourceModule.PlayMode == EPlayMode.HostPlayMode || _resourceModule.PlayMode == EPlayMode.WebPlayMode)
            {
                if (_resourceModule.PlayMode == EPlayMode.WebPlayMode || _resourceModule.UpdatableWhilePlaying)
                {
                    ChangeToPreloadState(procedureOwner);
                    return;
                }

                ChangeToCreateDownloaderState(procedureOwner);
                return;
            }

            ChangeToPreloadState(procedureOwner);
        }

        private async UniTaskVoid InitResources(ProcedureOwner procedureOwner)
        {
            var runtimePackages = GetRuntimePackages();
            var updatablePlayMode = IsUpdatablePlayMode();

            // 清单版本线守卫：App 版本变化（覆盖安装/手工解压）时先清掉上一版本线的本地缓存与版本记录，
            // 否则旧清单会被当成当前 exe 的清单使用。清理后本地版本记录为空，不再走“回退本地版本”分支。
            if (AppVersionLineGuard.EnsureCurrentLine())
            {
                Log.Warning("已切换 App 版本线，本回合不使用本地版本回退。");
            }

            Log.Info($"开始更新资源清单，共 {runtimePackages.Count} 个包：{GetPackageNamesLogText(runtimePackages)}");

            foreach (var runtimePackage in runtimePackages)
            {
                if (!runtimePackage.UpdateManifestOnStartup)
                {
                    Log.Info($"跳过资源包清单更新：{runtimePackage.PackageName}");
                    continue;
                }

                // DS 模式：跳过加载 UI 显示（LauncherMgr 未初始化）
                if (!Launcher.DedicatedServerLauncher.IsDedicatedServerBuild)
                {
                    LauncherMgr.ShowUI<LoadUpdateUI>($"更新清单文件...({runtimePackage.PackageName})");
                }

                Log.Info($"请求资源包版本：{runtimePackage.PackageName}");

                var savedVersion = updatablePlayMode ? GetLocalPackageVersion(runtimePackage) : string.Empty;
                var versionOperation = _resourceModule.RequestPackageVersionAsync(customPackageName: runtimePackage.PackageName);
                await versionOperation;
                if (versionOperation.Status != EOperationStatus.Succeeded)
                {
                    if (updatablePlayMode && !string.IsNullOrEmpty(savedVersion))
                    {
                        Log.Warning($"请求资源包版本失败，回退使用本地版本记录：{runtimePackage.PackageName}，本地版本：{savedVersion}，错误：{versionOperation.Error}");
                        var localManifestOperation = _resourceModule.UpdatePackageManifestAsync(savedVersion,
                            customPackageName: runtimePackage.PackageName);
                        await localManifestOperation;
                        if (localManifestOperation.Status != EOperationStatus.Succeeded)
                        {
                            OnInitResourcesError(procedureOwner, runtimePackage.PackageName,
                                $"本地版本清单恢复失败：{localManifestOperation.Error}");
                            return;
                        }

                        SavePackageVersionData(procedureOwner, runtimePackage, savedVersion);
                        _usedLocalPackageVersion = true;
                        _needDownloadCheck = true;
                        Log.Warning($"资源包已回退到本地版本：{runtimePackage.PackageName} => {savedVersion}");
                        continue;
                    }

                    OnInitResourcesError(procedureOwner, runtimePackage.PackageName, versionOperation.Error);
                    return;
                }

                var packageVersion = versionOperation.PackageVersion;
                if (!updatablePlayMode)
                {
                    if (string.IsNullOrEmpty(packageVersion))
                    {
                        OnInitResourcesError(procedureOwner, runtimePackage.PackageName, "资源包版本为空，无法更新资源清单。");
                        return;
                    }

                    Log.Info($"资源包本地版本：{runtimePackage.PackageName} => {packageVersion}");
                    var localManifestOperation = _resourceModule.UpdatePackageManifestAsync(packageVersion,
                        customPackageName: runtimePackage.PackageName);
                    await localManifestOperation;
                    if (localManifestOperation.Status != EOperationStatus.Succeeded)
                    {
                        OnInitResourcesError(procedureOwner, runtimePackage.PackageName, localManifestOperation.Error);
                        return;
                    }

                    SavePackageVersionData(procedureOwner, runtimePackage, packageVersion);
                    Log.Info($"资源包本地清单加载完成：{runtimePackage.PackageName} => {packageVersion}");
                    continue;
                }

                Log.Info($"资源包版本比对：{runtimePackage.PackageName}，上次版本：{GetVersionLogText(savedVersion)}，本次版本：{GetVersionLogText(packageVersion)}");

                var selectedVersion = packageVersion;
                var versionChanged = !string.Equals(savedVersion, packageVersion, StringComparison.Ordinal);
                if (versionChanged)
                {
                    bool useRemoteVersion = true;
                    await ConfirmPackageVersion(runtimePackage, savedVersion, packageVersion, value => { useRemoteVersion = value; });
                    selectedVersion = useRemoteVersion ? packageVersion : savedVersion;
                    _needDownloadCheck = true;

                    if (useRemoteVersion)
                    {
                        procedureOwner.SetData(ConfirmedVersionUpdateKey, true);
                    }

                    Log.Info($"资源包版本选择：{runtimePackage.PackageName} => {(useRemoteVersion ? "使用远端版本" : "继续使用本地版本")} {selectedVersion}");
                }

                if (string.IsNullOrEmpty(selectedVersion))
                {
                    OnInitResourcesError(procedureOwner, runtimePackage.PackageName, "资源包版本为空，无法更新资源清单。");
                    return;
                }

                var manifestOperation = _resourceModule.UpdatePackageManifestAsync(selectedVersion, customPackageName: runtimePackage.PackageName);
                await manifestOperation;
                if (manifestOperation.Status != EOperationStatus.Succeeded)
                {
                    OnInitResourcesError(procedureOwner, runtimePackage.PackageName, manifestOperation.Error);
                    return;
                }

                SavePackageVersionData(procedureOwner, runtimePackage, selectedVersion);
                Log.Info($"资源包清单更新完成：{runtimePackage.PackageName} => {selectedVersion}");

                // 校验资源包模式与 exe 模式是否匹配
                var package = YooAssets.GetPackage(runtimePackage.PackageName);
                var packageNote = package.GetPackageNote();
                if (!string.IsNullOrEmpty(packageNote))
                {
                    try
                    {
                        var metadata = JsonUtility.FromJson<TEngine.PackageMetadata>(packageNote);

                        // 校验清单版本线：清单必须由同一版 exe 基础包产出，避免跨 exe 串用。
                        if (!AppVersionLineGuard.IsManifestCompatible(metadata))
                        {
                            string lineError = $"资源清单版本线不匹配！\\n\\n包名：{runtimePackage.PackageName}\\n当前 exe 版本线：{AppVersionLineGuard.GetExpectedLine()}\\n清单版本线（{(metadata == null || string.IsNullOrEmpty(metadata.appVersionLine) ? "无" : metadata.appVersionLine)}）\\n\\n请重新安装与当前 exe 匹配的资源包，或更新 exe。";
                            Log.Error(lineError);
                            LauncherMgr.ShowMessageBox(lineError, Application.Quit);
                            return;
                        }

                        var exeBuildMode = Settings.UpdateSetting.BuildMode;
                        if (metadata != null && !string.IsNullOrEmpty(metadata.mode) &&
                            !string.Equals(metadata.mode, exeBuildMode, StringComparison.OrdinalIgnoreCase))
                        {
                            string errorMessage = $"资源模式不匹配！\n\n包名：{runtimePackage.PackageName}\nExe 模式：{exeBuildMode}\n资源包模式：{metadata.mode}\n\n请使用匹配的资源包，或重新构建 Exe。";
                            Log.Error(errorMessage);

                            // DS 模式：无 UI 可用，直接退出
                            if (Launcher.DedicatedServerLauncher.IsDedicatedServerBuild)
                            {
                                Log.Fatal($"[ProcedureInitResources] DS 资源模式不匹配，退出。包名：{runtimePackage.PackageName}，Exe 模式：{exeBuildMode}，资源包模式：{metadata.mode}");
                                Application.Quit(1);
                                return;
                            }

                            LauncherMgr.ShowMessageBox(errorMessage, Application.Quit);
                            return;
                        }
                    }
                    catch (Exception e)
                    {
                        // PackageNote 格式错误或为旧版本（非 JSON），跳过校验
                        Log.Warning($"PackageNote 解析失败，跳过模式校验：{e.Message}");
                    }
                }
            }

            _initResourcesComplete = true;
        }


        private async UniTask ConfirmPackageVersion(RuntimePackageEntry runtimePackage, string localVersion, string remoteVersion, Action<bool> onConfirm)
        {
            bool handled = false;
            bool useRemoteVersion = true;
            bool firstVersion = string.IsNullOrEmpty(localVersion);
            bool forceUpdate = Settings.UpdateSetting.UpdateStyle != UpdateStyle.Optional;
            string message = firstVersion
                ? $"首次获取资源包版本，需要更新资源。\n\n包名：{runtimePackage.PackageName}\n上次版本：无本地记录\n本次版本：{remoteVersion}\n\n点击确定开始检查并下载资源。"
                : $"检测到资源包版本更新。\n\n包名：{runtimePackage.PackageName}\n上次版本：{localVersion}\n本次版本：{remoteVersion}\n\n{(forceUpdate ? "本次为强制更新，点击确定开始检查并下载资源。" : "点击确定更新到新版本，点击取消继续使用本地版本。")}";

            if (firstVersion || forceUpdate)
            {
                LauncherMgr.ShowMessageBox(message,
                    () =>
                    {
                        useRemoteVersion = true;
                        handled = true;
                    },
                    autoConfirmDelay: VersionConfirmAutoDelaySeconds);
            }
            else
            {
                LauncherMgr.ShowMessageBox(message,
                    () =>
                    {
                        useRemoteVersion = true;
                        handled = true;
                    },
                    () =>
                    {
                        useRemoteVersion = false;
                        handled = true;
                    },
                    autoConfirmDelay: VersionConfirmAutoDelaySeconds);
            }

            await UniTask.WaitUntil(() => handled);
            onConfirm(useRemoteVersion);
        }

        private string GetLocalPackageVersion(RuntimePackageEntry runtimePackage)
        {
            if (runtimePackage == null || !runtimePackage.SaveVersion)
            {
                return string.Empty;
            }

            var versionKey = GetVersionPlayerPrefsKey(runtimePackage);
            return string.IsNullOrEmpty(versionKey) ? string.Empty : Utility.PlayerPrefs.GetString(versionKey, string.Empty);
        }

        private static string GetVersionLogText(string version)
        {
            return string.IsNullOrEmpty(version) ? "无本地记录" : version;
        }

        private void SavePackageVersionData(ProcedureOwner procedureOwner, RuntimePackageEntry runtimePackage, string packageVersion)
        {
            procedureOwner.SetData(GetPackageVersionDataKey(runtimePackage.PackageName), packageVersion);
        }

        private void ChangeToPreloadState(ProcedureOwner procedureOwner)
        {
            ChangeState<ProcedurePreload>(procedureOwner);
        }

        private void OnInitResourcesError(ProcedureOwner procedureOwner, string packageName, string message)
        {
            Log.Error(message);

            // DS 模式：无 UI 可用，直接退出
            if (Launcher.DedicatedServerLauncher.IsDedicatedServerBuild)
            {
                Log.Fatal($"[ProcedureInitResources] DS 资源初始化失败，退出。包名：{packageName}，原因：{message}");
                Application.Quit(1);
                return;
            }

            LauncherMgr.ShowMessageBox($"初始化资源失败！点击确定重试\n包名：{packageName}\n<color=#FF0000>{message}</color>",
                () => { RetryInitResources(procedureOwner); }, Application.Quit);
        }

        private void RetryInitResources(ProcedureOwner procedureOwner)
        {
            _initResourcesComplete = false;
            _usedLocalPackageVersion = false;
            _handledLocalPackageVersionNotice = false;
            _needDownloadCheck = false;
            procedureOwner.RemoveData(ConfirmedVersionUpdateKey);
            InitResources(procedureOwner).Forget();
        }

        private void HandleLocalPackageVersionFallback(ProcedureOwner procedureOwner)
        {
            if (_handledLocalPackageVersionNotice)
            {
                return;
            }

            _handledLocalPackageVersionNotice = true;
            Log.Warning("远程版本获取失败，已使用本地版本记录，接下来检查本地资源完整性。");
            if (Settings.UpdateSetting.UpdateNotice == UpdateNotice.Notice)
            {
                LauncherMgr.ShowUI<LoadUpdateUI>(LoadText.Instance.Label_Load_Notice);
                LauncherMgr.ShowMessageBox("远程版本获取失败，已回退到本地资源清单。\n\n点击确定重新获取远程版本，点击取消检查本地资源完整性后继续进入游戏。",
                    () => { RetryInitResources(procedureOwner); },
                    () => { ChangeToCreateDownloaderState(procedureOwner); },
                    autoConfirmDelay: LocalVersionFallbackAutoContinueDelaySeconds,
                    autoConfirmUsesCancel: true);
                return;
            }

            ChangeToCreateDownloaderState(procedureOwner);
        }
    }
}
