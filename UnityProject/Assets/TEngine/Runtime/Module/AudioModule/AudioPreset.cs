using System;
using System.Collections.Generic;
using UnityEngine;

namespace TEngine
{
    /// <summary>
    /// 单个音效的可编辑预设：一组默认播放参数与限制策略。
    /// </summary>
    /// <remarks>
    /// <para>预设只保存资源地址，不把 <see cref="AudioClip"/> 当成运行时资源所有权；Inspector 可借助
    /// <see cref="EditorClip"/> 辅助解析地址，但只有资源收集规则支持时才能写回地址。</para>
    /// <para>请求接受时会复制参数快照，播放中修改预设只影响后续请求。</para>
    /// <para>不保存场景 Transform 或每次播放的位置，这些由调用时传入。</para>
    /// </remarks>
    [CreateAssetMenu(menuName = "TEngine/Audio Preset", fileName = "AudioPreset")]
    public sealed class AudioPreset : ScriptableObject
    {
        [SerializeField] private string presetId = string.Empty;
        [SerializeField] private AudioType audioType = AudioType.Sound;
        [SerializeField] private string location = string.Empty;
#if UNITY_EDITOR
        [SerializeField] private AudioClip editorClip;
#endif
        [SerializeField] private bool loop;
        [SerializeField, Range(0f, 1f)] private float volume = 1f;
        [SerializeField] private bool retainInPool = true;
        [SerializeField] private bool async = true;
        [SerializeField] private AudioSpatialMode spatialMode = AudioSpatialMode.Default;
        [SerializeField] private bool useSpatialOptions;
        [SerializeField] private AudioSpatialOptions spatialOptions;
        [SerializeField] private bool useConcurrencyOptions;
        [SerializeField] private AudioConcurrencyOptions concurrencyOptions;

        /// <summary>
        /// 人工可读、显式保存的稳定标识；为空时预设不可用于限流键。
        /// </summary>
        public string PresetId => presetId;

        /// <summary>
        /// 声音分类。
        /// </summary>
        public AudioType AudioType => audioType;

        /// <summary>
        /// 资源地址（YooAsset location）。
        /// </summary>
        public string Location => location;

        /// <summary>
        /// 仅用于编辑器辅助解析地址的 Clip 引用；运行时播放不使用该字段。
        /// </summary>
#if UNITY_EDITOR
        public AudioClip EditorClip => editorClip;
#endif

        /// <summary>
        /// 是否循环。
        /// </summary>
        public bool Loop => loop;

        /// <summary>
        /// 默认音量。
        /// </summary>
        public float Volume => volume;

        /// <summary>
        /// 是否保留资源缓存。
        /// </summary>
        public bool RetainInPool => retainInPool;

        /// <summary>
        /// 是否异步加载。
        /// </summary>
        public bool Async => async;

        /// <summary>
        /// 默认空间模式。
        /// </summary>
        public AudioSpatialMode SpatialMode => spatialMode;

        /// <summary>
        /// 是否启用了空间参数覆盖。
        /// </summary>
        public bool UseSpatialOptions => useSpatialOptions;

        /// <summary>
        /// 空间参数默认值。
        /// </summary>
        public AudioSpatialOptions SpatialOptions => spatialOptions;

        /// <summary>
        /// 是否启用了并发/冷却限制。
        /// </summary>
        public bool UseConcurrencyOptions => useConcurrencyOptions;

        /// <summary>
        /// 并发/冷却默认值。
        /// </summary>
        public AudioConcurrencyOptions ConcurrencyOptions => concurrencyOptions;

        /// <summary>
        /// 校验预设内容；用于 Inspector 与运行时接入前的自检。
        /// </summary>
        /// <param name="problems">问题清单；为空表示通过。</param>
        /// <returns>是否通过校验。</returns>
        public bool Validate(List<string> problems)
        {
            if (problems == null)
            {
                throw new ArgumentNullException(nameof(problems));
            }

            int before = problems.Count;

            if (string.IsNullOrEmpty(presetId))
            {
                problems.Add("PresetId 为空：无法作为并发限制键，也无法在诊断中定位。");
            }

            if (string.IsNullOrEmpty(location))
            {
                problems.Add("资源地址为空：运行时无法加载音频。");
            }

            if (audioType < AudioType.Sound || audioType >= AudioType.Max)
            {
                problems.Add($"声音分类非法：{audioType}。");
            }

            if (float.IsNaN(volume) || float.IsInfinity(volume) || volume < 0f || volume > 1f)
            {
                problems.Add($"音量超出范围（应为 0-1）：{volume}。");
            }

            if (useSpatialOptions && !spatialOptions.Validate(out string spatialError))
            {
                problems.Add($"空间参数非法：{spatialError}");
            }

            if (useConcurrencyOptions && !concurrencyOptions.Validate(out string concurrencyError))
            {
                problems.Add($"并发参数非法：{concurrencyError}");
            }

            return problems.Count == before;
        }

        /// <summary>
        /// 设置资源地址（编辑器解析成功后调用）。
        /// </summary>
        /// <param name="value">新的资源地址。</param>
        public void SetLocation(string value)
        {
            location = value ?? string.Empty;
        }
    }
}
