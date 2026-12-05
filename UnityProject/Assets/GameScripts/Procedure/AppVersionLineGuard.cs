using System;
using TEngine;
using UnityEngine;

namespace Procedure
{
    /// <summary>
    /// App 版本线守卫：保证资源清单只被产出它的那一版 exe 基础包使用。
    /// <para>Windows/Linux 下 YooAsset 沙盒位于安装目录（覆盖安装或手工解压可能残留旧清单），
    /// PlayerPrefs 存注册表且覆盖安装一定保留，因此启动时需要主动对比版本线并在不一致时自清理一次。</para>
    /// </summary>
    public static class AppVersionLineGuard
    {
        /// <summary>记录“上次成功运行所使用的 App 版本线”的 PlayerPrefs 键。</summary>
        public const string PlayerPrefsKey = "TEngine.AppVersionLine";

        /// <summary>
        /// 检查并同步版本线记录。
        /// <para>返回 true 表示检测到版本线变化且已触发自清理，调用方应跳过后续的本地版本回退。</para>
        /// </summary>
        /// <returns>是否发生了版本线切换。</returns>
        public static bool EnsureCurrentLine()
        {
            string expected = GetExpectedLine();
            if (string.IsNullOrEmpty(expected))
            {
                Log.Warning("App 版本线为空，跳过版本线守卫。");
                return false;
            }

            string recorded = Utility.PlayerPrefs.GetString(PlayerPrefsKey, string.Empty);

            // 首次运行（含从旧版本升级上来）：只登记，不做清理，避免首次启动就全量重下。
            if (string.IsNullOrEmpty(recorded))
            {
                Utility.PlayerPrefs.SetString(PlayerPrefsKey, expected);
                Log.Info($"App 版本线首次登记：{expected}");
                return false;
            }

            if (string.Equals(recorded, expected, StringComparison.Ordinal))
            {
                return false;
            }

            Log.Warning($"检测到 App 版本线变化：{recorded} → {expected}，开始清理上一版本线的本地资源记录。");
            ClearPreviousLineRecords(expected);
            return true;
        }

        /// <summary>
        /// 获取当前 exe 期望的版本线。
        /// </summary>
        public static string GetExpectedLine()
        {
            var updateSetting = Settings.UpdateSetting;
            return updateSetting == null ? string.Empty : updateSetting.GetAppVersionLine();
        }

        /// <summary>
        /// 校验清单自带的版本线是否属于当前 exe。
        /// </summary>
        /// <param name="metadata">从 PackageNote 解析出的元数据，可为 null（旧清单）。</param>
        /// <returns>true 表示清单可用于当前 exe。</returns>
        public static bool IsManifestCompatible(PackageMetadata metadata)
        {
            string expected = GetExpectedLine();
            if (string.IsNullOrEmpty(expected))
            {
                return true;
            }

            // 旧清单没有版本线字段：没有见证就放行，保持对历史包的兼容。
            if (metadata == null || string.IsNullOrEmpty(metadata.appVersionLine))
            {
                return true;
            }

            return string.Equals(metadata.appVersionLine, expected, StringComparison.Ordinal);
        }

        /// <summary>
        /// 清掉上一版本线留下的本地痕迹：委托资源模块删除其他版本线的沙盒缓存目录，并清理本地版本记录。
        /// <para>版本记录归 <see cref="IResourceModule"/> 所有，本守卫不直接操作 PlayerPrefs 键；
        /// 旧版本线的 <c>appline-*</c> 目录不属于任何已初始化的资源包，YooAsset 包级清理够不到，
        /// 必须走资源模块的目录级清理 <see cref="IResourceModule.ClearOtherAppVersionLineCaches"/>。</para>
        /// </summary>
        private static void ClearPreviousLineRecords(string currentLine)
        {
            try
            {
                var resourceModule = ModuleSystem.GetModule<IResourceModule>();
                if (resourceModule != null)
                {
                    resourceModule.ClearOtherAppVersionLineCaches();
                    resourceModule.ClearPackageVersionRecords();
                }
            }
            catch (Exception e)
            {
                Log.Warning($"清理上一版本线资源记录失败（不影响启动）：{e.Message}");
            }

            Utility.PlayerPrefs.SetString(PlayerPrefsKey, currentLine);
            Log.Info($"App 版本线已切换到 {currentLine}，上一版本线的缓存目录与版本记录已清理。");
        }
    }
}
