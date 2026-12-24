using System.Collections.Generic;
using TEngine;
using UnityEngine;
using UnityEngine.Rendering;

namespace GameLogic
{
    public class UIEffectSortingOrder : MonoBehaviour
    {
        public enum ApplyTarget
        {
            Auto,
            SortingGroup,
            Renderer,
            Both
        }

        [SerializeField] private ApplyTarget m_applyTarget = ApplyTarget.Auto;

        [SerializeField] private int m_orderOffset = 0;

        [SerializeField] private bool m_followCanvasOrder = true;

        [SerializeField] private bool m_keepChildOrder = false;
        
        private Canvas m_cachedCanvas;
        private int m_minOrder = short.MinValue;
        private int m_maxOrder = short.MaxValue;
        
        private Dictionary<Object, int> m_childBaseOrder = new Dictionary<Object, int>();

        private void OnEnable()
        {
            RefreshOrder();
        }

        public void ResetCache()
        {
            m_cachedCanvas = null;
        }

        public void RecaptureChildOrder()
        {
            m_childBaseOrder.Clear();
        }

        public void SetOrderOffset(int offset)
        {
            m_orderOffset = offset;
            RefreshOrder();
        }

        public void RefreshOrder()
        {
            RefreshOrder(m_minOrder, m_maxOrder);
        }

        // 由所属窗口设置排序槽位，后续 SetOrderOffset/OnEnable 也遵守该范围。
        internal void RefreshOrder(int minOrder, int maxOrder)
        {
            m_minOrder = minOrder;
            m_maxOrder = maxOrder;
            int canvasOrder = 0;

            if (m_followCanvasOrder)
            {
                if (m_cachedCanvas == null)
                {
                    m_cachedCanvas = GetComponentInParent<Canvas>();
                }

                if (m_cachedCanvas == null)
                {
                    return;
                }
                
                canvasOrder = m_cachedCanvas.sortingOrder;
            }
            long targetOrder = (long)canvasOrder + m_orderOffset;

            switch (m_applyTarget)
            {
                case ApplyTarget.SortingGroup:
                    ApplyToSortingGroups(targetOrder);
                    break;

                case ApplyTarget.Renderer:
                    ApplyToRenderers(targetOrder);
                    break;

                case ApplyTarget.Both:
                    ApplyToSortingGroups(targetOrder);
                    ApplyToRenderers(targetOrder);
                    break;
                
                case ApplyTarget.Auto:
                default:
                    if (!ApplyToSortingGroups(targetOrder))
                    {
                        ApplyToRenderers(targetOrder);
                    }
                    break;
            }
        }

        // Canvas 的隐藏层不会向普通 Renderer 继承，UI 特效必须同步剔除层。
        internal void SetWindowLayer(int layer)
        {
            foreach (var renderer in GetComponentsInChildren<Renderer>(true))
                renderer.gameObject.layer = layer;
        }

        private void ApplyToRenderers(long targetOrder)
        {
            var renderers = GetComponentsInChildren<Renderer>(true);
            if (renderers == null)
            {
                return;
            }
            for (int i = 0; i < renderers.Length; i++)
            {
                renderers[i].sortingOrder =
                    ClampOrder(targetOrder + GetChildBaseOrder(renderers[i], renderers[i].sortingOrder));
                if (m_followCanvasOrder && m_cachedCanvas != null)
                    renderers[i].sortingLayerID = m_cachedCanvas.sortingLayerID;
            }
        }

        private bool ApplyToSortingGroups(long targetOrder)
        {
            var sortingGroups = GetComponentsInChildren<SortingGroup>(true);
            if (sortingGroups == null)
            {
                return false;
            }
            for (int i = 0; i < sortingGroups.Length; i++)
            {
                sortingGroups[i].sortingOrder =
                    ClampOrder(targetOrder + GetChildBaseOrder(sortingGroups[i], sortingGroups[i].sortingOrder));
                if (m_followCanvasOrder && m_cachedCanvas != null)
                    sortingGroups[i].sortingLayerID = m_cachedCanvas.sortingLayerID;
            }
            return sortingGroups.Length > 0;
        }

        private int ClampOrder(long order)
        {
            if (order >= m_minOrder && order <= m_maxOrder)
                return (int)order;
            Log.Warning($"UI effect {name} sortingOrder {order} is outside [{m_minOrder}, {m_maxOrder}]; clamped.");
            return GetEffectiveOrder(order);
        }

        /// <summary>只读预览最终槽位限制，不写组件或重复打印警告。</summary>
        public int GetEffectiveOrder(long order) => order < m_minOrder ? m_minOrder : order > m_maxOrder ? m_maxOrder : (int)order;

        private int GetChildBaseOrder(Object element, int curOrder)
        {
            if (!m_keepChildOrder)
            {
                return 0;
            }

            if (!m_childBaseOrder.TryGetValue(element, out var baseOrder))
            {
                baseOrder = curOrder;
                m_childBaseOrder[element] = baseOrder;
            }
            return baseOrder;
        }
    }
}
