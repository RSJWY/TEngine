using System;

namespace GameLogic
{
    /// <summary>
    /// UI层级枚举。
    /// </summary>
    public enum UILayer : int
    {
        Bottom = 0,
        UI = 1,
        Top = 2,
        Tips = 3,
        System = 4,
        // 保留旧 ID；实际绘制顺序由 UILayerUtility 决定，不按枚举值比较。
        HUD = 5,
        Popup = 6,
        Loading = 7,
    }

    /// <summary>
    /// 层 ID 与绘制顺序分离。自定义整数层按原整数顺序排列（5–7 已保留）。
    /// </summary>
    public static class UILayerUtility
    {
        public const int LayerDepth = 2000;
        public const int WindowDepth = 100;
        public const int MaxWindowsPerLayer = LayerDepth / WindowDepth;

        public static int GetSortOrder(int layer)
        {
            switch ((UILayer)layer)
            {
                case UILayer.Bottom: return 0;
                case UILayer.HUD: return 1;
                case UILayer.UI: return 2;
                case UILayer.Top: return 3;
                case UILayer.Popup: return 4;
                case UILayer.Tips: return 5;
                case UILayer.Loading: return 6;
                case UILayer.System: return 7;
                default: return layer;
            }
        }

        public static int GetWindowDepth(int layer, int index)
        {
            if (index < 0 || index >= MaxWindowsPerLayer)
                throw new ArgumentOutOfRangeException(nameof(index), $"UI layer {layer} supports at most {MaxWindowsPerLayer} windows, including hidden/loading windows.");

            long baseDepth = (long)GetSortOrder(layer) * LayerDepth;
            if (baseDepth < short.MinValue || baseDepth + LayerDepth - 1 > short.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(layer), $"UI layer {layer} exceeds the Canvas sortingOrder range.");

            return (int)baseDepth + index * WindowDepth;
        }
    }

    /// <summary>
    /// UI窗口属性。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public class WindowAttribute : Attribute    // 用于标记UI窗口,最好完整支持是做成配置表，可以支持货币栏位配置，UI跳转配置等等~
    {
        /// <summary>
        /// 窗口层级
        /// </summary>
        public readonly int WindowLayer;

        /// <summary>
        /// 资源定位地址。
        /// </summary>
        public readonly string Location;

        /// <summary>
        /// 全屏窗口标记。
        /// </summary>
        public readonly bool FullScreen;

        /// <summary>不被更高的全屏窗口遮挡；主动 Hide 仍然生效。HUD 默认不豁免。</summary>
        public bool IgnoreFullScreenOcclusion { get; set; }

        /// <summary>
        /// 是内部资源无需AB加载。
        /// </summary>
        public readonly bool FromResources;

        public readonly int HideTimeToClose;

        public WindowAttribute(int windowLayer, string location = "", bool fullScreen = false, int hideTimeToClose = 10)
        {
            WindowLayer = windowLayer;
            Location = location;
            FullScreen = fullScreen;
            HideTimeToClose = hideTimeToClose;
        }

        public WindowAttribute(UILayer windowLayer, string location = "", bool fullScreen = false, int hideTimeToClose = 10)
        {
            WindowLayer = (int)windowLayer;
            Location = location;
            FullScreen = fullScreen;
            HideTimeToClose = hideTimeToClose;
        }

        public WindowAttribute(UILayer windowLayer, bool fromResources, bool fullScreen = false, int hideTimeToClose = 10)
        {
            WindowLayer = (int)windowLayer;
            FromResources = fromResources;
            FullScreen = fullScreen;
            HideTimeToClose = hideTimeToClose;
        }

        public WindowAttribute(UILayer windowLayer, bool fromResources, string location, bool fullScreen = false, int hideTimeToClose = 10)
        {
            WindowLayer = (int)windowLayer;
            FromResources = fromResources;
            Location = location;
            FullScreen = fullScreen;
            HideTimeToClose = hideTimeToClose;
        }
    }
}
