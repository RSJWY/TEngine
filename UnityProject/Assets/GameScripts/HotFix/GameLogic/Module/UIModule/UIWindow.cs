using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using TEngine;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace GameLogic
{
    public abstract class UIWindow : UIBase
    {
        #region Propreties

        private SetUISafeFitHelper _setUISafeFitHelper;

        private System.Action<UIWindow> _prepareCallback;

        private bool _isCreate = false;

        private GameObject _panel;

        private Canvas _canvas;
        
        public Canvas Canvas => _canvas;

        private readonly Dictionary<Canvas, int> _canvasOffsets = new Dictionary<Canvas, int>();

        private GraphicRaycaster _raycaster;
        
        public GraphicRaycaster GraphicRaycaster => _raycaster;

        private readonly Dictionary<GraphicRaycaster, bool> _raycasterStates = new Dictionary<GraphicRaycaster, bool>();
        private readonly HashSet<UIEffectSortingOrder> _sortingEffects = new HashSet<UIEffectSortingOrder>();

        public override UIType Type => UIType.Window;

        /// <summary>
        /// 窗口位置组件。
        /// </summary>
        public override Transform transform => _panel.transform;
        
        /// <summary>
        /// 窗口矩阵位置组件。
        /// </summary>
        public override RectTransform rectTransform => _panel.transform as RectTransform;

        /// <summary>
        /// 窗口的实例资源对象。
        /// </summary>
        public override GameObject gameObject => _panel;

        /// <summary>
        /// 窗口名称。
        /// </summary>
        public string WindowName { private set; get; }

        /// <summary>
        /// 窗口层级。
        /// </summary>
        public int WindowLayer { private set; get; }

        /// <summary>
        /// 资源定位地址。
        /// </summary>
        public string AssetName { private set; get; }

        /// <summary>
        /// 是否为全屏窗口。
        /// </summary>
        public virtual bool FullScreen { private set; get; } = false;

        /// <summary>仅豁免全屏遮挡；不影响主动隐藏。</summary>
        public bool IgnoreFullScreenOcclusion { get; internal set; }

        /// <summary>
        /// 是内部资源无需AB加载。
        /// </summary>
        public bool FromResources { private set; get; }
        
        /// <summary>
        /// 隐藏窗口关闭时间。
        /// </summary>
        public int HideTimeToClose { get; set; }
        
        public int HideTimerId { get; set; }

        /// <summary>
        /// 窗口深度值。
        /// </summary>
        public int Depth
        {
            get
            {
                if (_canvas != null)
                {
                    return _canvas.sortingOrder;
                }
                else
                {
                    return 0;
                }
            }

            set
            {
                if (_canvas != null)
                {
                    if (_canvas.sortingOrder == value)
                    {
                        return;
                    }

                    if (value < short.MinValue || (long)value + UIModule.WINDOW_DEEP - 1 > short.MaxValue)
                        throw new ArgumentOutOfRangeException(nameof(value), "Window depth exceeds the Canvas sortingOrder range.");

                    _canvas.sortingOrder = value;
                    ApplyHierarchy(Visible);

                    // 虚函数
                    if (Visible && _isCreate)
                    {
                        _OnSortDepth();
                    }
                    else
                    {
                        _isSortingOrderDirty = true;
                    }
                }
            }
        }

        /// <summary>
        /// 窗口可见性。
        /// </summary>
        public bool Visible
        {
            get
            {
                if (_canvas != null)
                {
                    return _canvas.gameObject.layer == UIModule.WINDOW_SHOW_LAYER;
                }
                else
                {
                    return false;
                }
            }

            set
            {
                if (_canvas != null)
                {
                    bool changed = Visible != value;
                    if (changed)
                        ApplyHierarchy(value);

                    if (value && _isCreate && (changed || _isSortingOrderDirty))
                    {
                        _isSortingOrderDirty = false;
                        _OnSortDepth();
                    }

                    // 虚函数
                    if (changed && _isCreate)
                    {
                        OnSetVisible(value);
                    }
                }
            }
        }

        /// <summary>
        /// 原生动态增删/移动组件后显式刷新；Widget 生命周期会自动注册和注销。
        /// 已登记 Canvas 保留其窗口内偏移，不通过每帧扫描同步。
        /// </summary>
        public void RefreshHierarchy()
        {
            if (_canvas == null || IsDestroyed)
                return;

            foreach (var canvas in new List<Canvas>(_canvasOffsets.Keys))
                if (canvas == null || !canvas.transform.IsChildOf(transform))
                    _canvasOffsets.Remove(canvas);
            foreach (var raycaster in new List<GraphicRaycaster>(_raycasterStates.Keys))
                if (raycaster == null || !raycaster.transform.IsChildOf(transform))
                    _raycasterStates.Remove(raycaster);
            _sortingEffects.RemoveWhere(effect => effect == null || !effect.transform.IsChildOf(transform));
            RegisterHierarchy(transform);
        }

        internal void RegisterHierarchy(Transform root)
        {
            if (_canvas == null || root == null || IsDestroyed)
                return;

            int parentOffset = 0;
            var parentCanvas = root == transform ? null : root.parent?.GetComponentInParent<Canvas>();
            if (parentCanvas != null && parentCanvas != _canvas)
                parentOffset = ClampCanvasOffset(parentCanvas.sortingOrder - Depth, parentCanvas.name);

            foreach (var canvas in root.GetComponentsInChildren<Canvas>(true))
            {
                if (canvas != _canvas && !_canvasOffsets.ContainsKey(canvas))
                {
                    int offset = ClampCanvasOffset((long)parentOffset + canvas.sortingOrder, canvas.name);
                    _canvasOffsets.Add(canvas, offset);
                }
            }
            foreach (var raycaster in root.GetComponentsInChildren<GraphicRaycaster>(true))
                if (!_raycasterStates.ContainsKey(raycaster))
                    _raycasterStates.Add(raycaster, raycaster.enabled);
            foreach (var effect in root.GetComponentsInChildren<UIEffectSortingOrder>(true))
            {
                _sortingEffects.Add(effect);
                effect.ResetCache();
            }

            ApplyHierarchy(Visible);
        }

        internal void UnregisterHierarchy(Transform root)
        {
            if (root == null)
                return;
            foreach (var canvas in root.GetComponentsInChildren<Canvas>(true))
                _canvasOffsets.Remove(canvas);
            foreach (var raycaster in root.GetComponentsInChildren<GraphicRaycaster>(true))
                _raycasterStates.Remove(raycaster);
            foreach (var effect in root.GetComponentsInChildren<UIEffectSortingOrder>(true))
                _sortingEffects.Remove(effect);
        }

        private int ClampCanvasOffset(long offset, string canvasName)
        {
            if (offset >= 0 && offset < UIModule.WINDOW_DEEP)
                return (int)offset;
            Log.Warning($"UI {WindowName}/{canvasName} Canvas offset {offset} is outside [0, {UIModule.WINDOW_DEEP - 1}]; clamped to its window slot.");
            return offset < 0 ? 0 : UIModule.WINDOW_DEEP - 1;
        }

        private void ApplyHierarchy(bool visible)
        {
            bool wasVisible = Visible;
            if (wasVisible && !visible)
            {
                // 保存业务在可见期间设置的输入状态；纯重排不能重新启用被业务禁用的射线。
                foreach (var raycaster in new List<GraphicRaycaster>(_raycasterStates.Keys))
                    if (raycaster != null)
                        _raycasterStates[raycaster] = raycaster.enabled;
            }
            int layer = visible ? UIModule.WINDOW_SHOW_LAYER : UIModule.WINDOW_HIDE_LAYER;
            _canvas.gameObject.layer = layer;
            foreach (var entry in _canvasOffsets)
            {
                if (entry.Key == null)
                    continue;
                entry.Key.sortingLayerID = _canvas.sortingLayerID;
                entry.Key.sortingOrder = Depth + entry.Value;
                entry.Key.gameObject.layer = layer;
            }
            foreach (var entry in _raycasterStates)
                if (entry.Key != null)
                {
                    if (!visible)
                        entry.Key.enabled = false;
                    else if (!wasVisible)
                        entry.Key.enabled = entry.Value;
                }
            foreach (var effect in _sortingEffects)
                if (effect != null)
                {
                    effect.RefreshOrder(Depth, Depth + UIModule.WINDOW_DEEP - 1);
                    effect.SetWindowLayer(layer);
                }
        }

        /// <summary>
        /// 是否加载完毕。
        /// </summary>
        internal bool IsLoadDone = false;
        
        /// <summary>
        /// UI是否销毁。
        /// </summary>
        internal bool IsDestroyed = false;
        
        /// <summary>
        /// UI是否隐藏标志位。
        /// </summary>
        public bool IsHide { internal set; get; } = false;

        #endregion

        public void Init(string name, int layer, bool fullScreen, string assetName, bool fromResources, int hideTimeToClose)
        {
            WindowName = name;
            WindowLayer = layer;
            FullScreen = fullScreen;
            AssetName = assetName;
            FromResources = fromResources;
            HideTimeToClose = hideTimeToClose;
        }

        #region 刘海屏适配

        /// <summary>
        /// 移动设备屏幕适配
        /// </summary>
        /// <param name="fitRect">适配的RectTransform对象</param>
        /// <param name="liuHaiFit">是否开启刘海屏顶部适配</param>
        /// <param name="topSpacing">刘海屏顶部适配偏移高度</param>
        /// <param name="bottomFit">是否开启刘海屏底部适配</param>
        /// <param name="bottomSpacing">刘海屏底部适配偏移高度</param>
        public void SetUIFit(RectTransform fitRect, bool liuHaiFit = true, float topSpacing = 0, bool bottomFit = true, float bottomSpacing = 0)
        {
            if (_setUISafeFitHelper == null)
            {
                _setUISafeFitHelper = new SetUISafeFitHelper(fitRect, liuHaiFit, topSpacing, bottomFit, bottomSpacing);
            }
            _setUISafeFitHelper?.SetUIFit();
        }

        /// <summary>
        /// rectTransform不受m_curRect适配影响
        /// </summary>
        /// <param name="rect"></param>
        public void SetUINotFit(RectTransform rect)
        {
            if (rect == null)
            {
                return;
            }

            _setUISafeFitHelper?.SetUINotFit(rect);
        }

        /// <summary>
        /// 设置某一个节点不受指定RectTransform的影响
        /// </summary>
        /// <param name="rect">设置的RectTransform</param>
        /// <param name="refRect">依赖的RectTransform</param>
        public void SetUINotFit(RectTransform rect, RectTransform refRect)
        {
            if (rect == null || refRect == null)
            {
                return;
            }
            if (_setUISafeFitHelper == null)
            {
                _setUISafeFitHelper = new SetUISafeFitHelper();
            }
            _setUISafeFitHelper?.SetUINotFit(rect, refRect);
        }

        #endregion

        internal void TryInvoke(System.Action<UIWindow> prepareCallback, System.Object[] userDatas)
        {
            CancelHideToCloseTimer();
            base._userDatas = userDatas;
            if (IsPrepare)
            {
                prepareCallback?.Invoke(this);
            }
            else
            {
                _prepareCallback = prepareCallback;
            }
        }

        internal async UniTaskVoid InternalLoad(string location, Action<UIWindow> prepareCallback, bool isAsync, System.Object[] userDatas)
        {
            _prepareCallback = prepareCallback;
            this._userDatas = userDatas;
            if (!FromResources)
            {
                if (isAsync)
                {
                    var uiInstance = await UIModule.Resource.LoadGameObjectAsync(location, parent: UIModule.UIRoot);
                    Handle_Completed(uiInstance);
                }
                else
                {
                    var uiInstance = UIModule.Resource.LoadGameObject(location, parent: UIModule.UIRoot);
                    Handle_Completed(uiInstance);
                }
            }
            else
            {
                GameObject panel = Object.Instantiate(Resources.Load<GameObject>(location), UIModule.UIRoot);
                Handle_Completed(panel);
            }
        }

        internal void InternalCreate()
        {
            if (_isCreate == false)
            {
                _isCreate = true;
                Inject();
                ScriptGenerator();
                BindMemberProperty();
                RegisterEvent();
                OnCreate();
                // 包含 OnCreate 中直接添加的组件，不只是在加载完成时缓存一次。
                RefreshHierarchy();
                _isSortingOrderDirty = true;
            }
        }

        internal void InternalRefresh()
        {
            OnRefresh();
        }

        internal bool InternalUpdate()
        {
            if (!IsPrepare || !Visible)
            {
                return false;
            }

            List<UIWidget> listNextUpdateChild = null;
            if (ListChild != null && ListChild.Count > 0)
            {
                listNextUpdateChild = _listUpdateChild;
                var updateListValid = _updateListValid;
                List<UIWidget> listChild = null;
                if (!updateListValid)
                {
                    if (listNextUpdateChild == null)
                    {
                        listNextUpdateChild = new List<UIWidget>();
                        _listUpdateChild = listNextUpdateChild;
                    }
                    else
                    {
                        listNextUpdateChild.Clear();
                    }

                    listChild = ListChild;
                }
                else
                {
                    listChild = listNextUpdateChild;
                }

                for (int i = 0; i < listChild.Count; i++)
                {
                    var uiWidget = listChild[i];

                    if (uiWidget == null)
                    {
                        continue;
                    }

                    var needValid = uiWidget.InternalUpdate();

                    if (!updateListValid && needValid)
                    {
                        listNextUpdateChild.Add(uiWidget);
                    }
                }

                if (!updateListValid)
                {
                    _updateListValid = true;
                }
            }

            bool needUpdate = false;
            if (listNextUpdateChild == null || listNextUpdateChild.Count <= 0)
            {
                _hasOverrideUpdate = true;
                OnUpdate();
                needUpdate = _hasOverrideUpdate;
            }
            else
            {
                OnUpdate();
                needUpdate = true;
            }

            return needUpdate;
        }

        internal void InternalDestroy(bool isShutDown = false)
        {
            IsDestroyed = true;
            _isCreate = false;

            RemoveAllUIEvent();

            for (int i = 0; i < ListChild.Count; i++)
            {
                var uiChild = ListChild[i];
                uiChild.CallDestroy();
                uiChild.OnDestroyWidget();
            }

            // 注销回调函数
            _prepareCallback = null;

            OnDestroy();

            // 销毁面板对象
            if (_panel != null)
            {
                Object.Destroy(_panel);
                _panel = null;
            }
            
            IsPrepare = false;
            _canvasOffsets.Clear();
            _raycasterStates.Clear();
            _sortingEffects.Clear();
            _canvas = null;
            _raycaster = null;

            if (!isShutDown)
            {
                CancelHideToCloseTimer();
            }
        }

        /// <summary>
        /// 处理资源加载完成回调。
        /// </summary>
        /// <param name="panel">面板资源实例。</param>
        private void Handle_Completed(GameObject panel)
        {
            if (panel == null)
            {
                return;
            }

            IsLoadDone = true;
            
            if (IsDestroyed)
            {
                Object.Destroy(panel);
                return;
            }
            
            panel.name = GetType().Name;
            _panel = panel;
            _panel.transform.localPosition = Vector3.zero;

            // 获取组件
            _canvas = _panel.GetComponent<Canvas>();
            if (_canvas == null)
            {
                throw new Exception($"Not found {nameof(Canvas)} in panel {WindowName}");
            }

            _canvas.overrideSorting = true;
            _canvas.sortingOrder = 0;
            _canvas.sortingLayerName = "Default";

            // 获取组件
            _raycaster = _panel.GetComponent<GraphicRaycaster>();
            RegisterHierarchy(transform);

            // 通知UI管理器
            IsPrepare = true;
            _prepareCallback?.Invoke(this);
        }
        
        protected virtual void Hide()
        {
            UIModule.Instance.HideUI(this.GetType());
        }

        protected virtual void Close()
        {
            UIModule.Instance.CloseUI(this.GetType());
        }
        
        internal void CancelHideToCloseTimer()
        {
            IsHide = false;
            if (HideTimerId > 0)
            {
                ModuleSystem.GetModule<ITimerModule>().RemoveTimer(HideTimerId);
                HideTimerId = 0;
            }
        }
    }
}
