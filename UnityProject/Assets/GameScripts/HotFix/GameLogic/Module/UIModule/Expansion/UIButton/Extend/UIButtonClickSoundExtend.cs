using TEngine;
using UnityEngine;
using AudioType = TEngine.AudioType;

namespace GameLogic
{
    [System.Serializable]
    public class UIButtonClickSoundExtend
    {
        [SerializeField] private bool m_isUseClickSound = true;
        [SerializeField] private string m_clickSoundLocation = "btn_click";

        public void OnPointerClick()
        {

        }

        public void OnPointerDown()
        {
            if (!m_isUseClickSound)
            {
                return;
            }

            if (!string.IsNullOrEmpty(m_clickSoundLocation))
            {
                // UI 点击音效走专用入口：固定 2D、非循环、异步加载并保留缓存，
                // 同帧同资源同音量的重复点击由模块去重，避免连点占满通道。
                GameModule.Audio.PlayUiSound(m_clickSoundLocation);
            }
        }

        public void OnPointerUp()
        {

        }

        public void SetClickSoundLocation(string location)
        {
            m_clickSoundLocation = location;
        }
    }
}
