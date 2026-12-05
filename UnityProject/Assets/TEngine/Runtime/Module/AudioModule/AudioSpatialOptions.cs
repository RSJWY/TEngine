using System;
using UnityEngine;

namespace TEngine
{
    /// <summary>
    /// 单次播放的空间模式。
    /// </summary>
    /// <remarks>
    /// <see cref="Default"/> 保留既有 <c>Play</c> 入口的语义（沿用分类配置的 SpatialBlend，不做位置同步）；
    /// 需要确定 2D/3D 语义时使用 <see cref="TwoD"/>、<see cref="WorldPosition"/>、<see cref="FollowTarget"/>。
    /// </remarks>
    public enum AudioSpatialMode
    {
        /// <summary>
        /// 沿用分类配置（既有 Play 入口的默认行为）。
        /// </summary>
        Default = 0,

        /// <summary>
        /// 强制 2D：spatialBlend = 0，并且不跟随任何目标。
        /// </summary>
        TwoD,

        /// <summary>
        /// 定点 3D：使用提交时复制的世界坐标，默认 spatialBlend = 1。
        /// </summary>
        WorldPosition,

        /// <summary>
        /// 跟随 3D：使用目标当前世界位置加局部偏移，默认 spatialBlend = 1。
        /// </summary>
        FollowTarget,
    }

    /// <summary>
    /// 跟随目标失效（被销毁）后的处理策略。
    /// </summary>
    public enum AudioTargetLostPolicy
    {
        /// <summary>
        /// 目标丢失即停止本次播放，结果为 <see cref="AudioPlaybackResult.TargetLost"/>。
        /// </summary>
        Stop = 0,

        /// <summary>
        /// 保留最后有效世界位置继续播放，循环声音仍由句柄或取消令牌控制结束。
        /// </summary>
        KeepLastPosition,
    }

    /// <summary>
    /// 单次播放的空间参数快照。
    /// </summary>
    /// <remarks>
    /// <para>使用显式的 “是否已指定” 标记区分 “未指定” 与数值 0，避免 <c>default(struct)</c> 把 3D 播放静默降级成 2D。</para>
    /// <para>只影响本次播放，不会写回 <see cref="AudioGroupConfig"/> 或 ScriptableObject。</para>
    /// </remarks>
    [Serializable]
    public struct AudioSpatialOptions
    {
        [SerializeField] private bool hasSpatialBlend;
        [SerializeField, Range(0f, 1f)] private float spatialBlend;

        [SerializeField] private bool hasRolloffMode;
        [SerializeField] private AudioRolloffMode rolloffMode;

        [SerializeField] private bool hasMinDistance;
        [SerializeField] private float minDistance;

        [SerializeField] private bool hasMaxDistance;
        [SerializeField] private float maxDistance;

        [SerializeField] private bool hasDopplerLevel;
        [SerializeField, Range(0f, 5f)] private float dopplerLevel;

        /// <summary>
        /// 是否显式指定了空间混合。
        /// </summary>
        public bool HasSpatialBlend => hasSpatialBlend;

        /// <summary>
        /// 空间混合（0 = 2D，1 = 3D）；仅在 <see cref="HasSpatialBlend"/> 为 true 时有效。
        /// </summary>
        public float SpatialBlend => spatialBlend;

        /// <summary>
        /// 是否显式指定了衰减模式。
        /// </summary>
        public bool HasRolloffMode => hasRolloffMode;

        /// <summary>
        /// 衰减模式；仅在 <see cref="HasRolloffMode"/> 为 true 时有效。
        /// </summary>
        public AudioRolloffMode RolloffMode => rolloffMode;

        /// <summary>
        /// 是否显式指定了最小距离。
        /// </summary>
        public bool HasMinDistance => hasMinDistance;

        /// <summary>
        /// 最小距离；仅在 <see cref="HasMinDistance"/> 为 true 时有效。
        /// </summary>
        public float MinDistance => minDistance;

        /// <summary>
        /// 是否显式指定了最大距离。
        /// </summary>
        public bool HasMaxDistance => hasMaxDistance;

        /// <summary>
        /// 最大距离；仅在 <see cref="HasMaxDistance"/> 为 true 时有效。
        /// </summary>
        public float MaxDistance => maxDistance;

        /// <summary>
        /// 是否显式指定了 Doppler 系数。
        /// </summary>
        public bool HasDopplerLevel => hasDopplerLevel;

        /// <summary>
        /// Doppler 系数；仅在 <see cref="HasDopplerLevel"/> 为 true 时有效。
        /// </summary>
        public float DopplerLevel => dopplerLevel;

        /// <summary>
        /// 是否没有任何显式参数。
        /// </summary>
        public bool IsEmpty => !hasSpatialBlend && !hasRolloffMode && !hasMinDistance && !hasMaxDistance && !hasDopplerLevel;

        /// <summary>
        /// 创建只包含空间混合的选项。
        /// </summary>
        /// <param name="value">空间混合（0-1）。</param>
        /// <returns>新的选项副本。</returns>
        public static AudioSpatialOptions FromSpatialBlend(float value)
        {
            AudioSpatialOptions options = default;
            options.SetSpatialBlend(value);
            return options;
        }

        /// <summary>
        /// 创建包含 3D 常用参数的选项（混合、衰减、距离、Doppler）。
        /// </summary>
        /// <param name="blend">空间混合。</param>
        /// <param name="rolloff">衰减模式。</param>
        /// <param name="min">最小距离。</param>
        /// <param name="max">最大距离。</param>
        /// <param name="doppler">Doppler 系数。</param>
        /// <returns>新的选项副本。</returns>
        public static AudioSpatialOptions Create(float blend, AudioRolloffMode rolloff, float min, float max, float doppler)
        {
            AudioSpatialOptions options = default;
            options.SetSpatialBlend(blend);
            options.SetRolloffMode(rolloff);
            options.SetMinDistance(min);
            options.SetMaxDistance(max);
            options.SetDopplerLevel(doppler);
            return options;
        }

        /// <summary>
        /// 设置空间混合并返回自身（值类型语义，调用方需接收返回值）。
        /// </summary>
        /// <param name="value">空间混合（0-1）。</param>
        /// <returns>写入后的副本。</returns>
        public AudioSpatialOptions WithSpatialBlend(float value)
        {
            AudioSpatialOptions copy = this;
            copy.SetSpatialBlend(value);
            return copy;
        }

        /// <summary>
        /// 设置衰减模式。
        /// </summary>
        /// <param name="value">衰减模式。</param>
        /// <returns>写入后的副本。</returns>
        public AudioSpatialOptions WithRolloffMode(AudioRolloffMode value)
        {
            AudioSpatialOptions copy = this;
            copy.SetRolloffMode(value);
            return copy;
        }

        /// <summary>
        /// 设置最小距离。
        /// </summary>
        /// <param name="value">最小距离（&gt;= 0）。</param>
        /// <returns>写入后的副本。</returns>
        public AudioSpatialOptions WithMinDistance(float value)
        {
            AudioSpatialOptions copy = this;
            copy.SetMinDistance(value);
            return copy;
        }

        /// <summary>
        /// 设置最大距离。
        /// </summary>
        /// <param name="value">最大距离。</param>
        /// <returns>写入后的副本。</returns>
        public AudioSpatialOptions WithMaxDistance(float value)
        {
            AudioSpatialOptions copy = this;
            copy.SetMaxDistance(value);
            return copy;
        }

        /// <summary>
        /// 设置 Doppler 系数。
        /// </summary>
        /// <param name="value">Doppler 系数（0-5）。</param>
        /// <returns>写入后的副本。</returns>
        public AudioSpatialOptions WithDopplerLevel(float value)
        {
            AudioSpatialOptions copy = this;
            copy.SetDopplerLevel(value);
            return copy;
        }

        /// <summary>
        /// 校验显式参数是否合法；未指定的字段不参与校验。
        /// </summary>
        /// <param name="error">错误说明。</param>
        /// <returns>是否合法。</returns>
        public bool Validate(out string error)
        {
            error = null;

            if (hasSpatialBlend && (!IsFinite(spatialBlend) || spatialBlend < 0f || spatialBlend > 1f))
            {
                error = "空间混合不是有限数值。";
                return false;
            }

            if (hasMinDistance && (!IsFinite(minDistance) || minDistance < 0f))
            {
                error = $"最小距离非法：{minDistance}。";
                return false;
            }

            if (hasMaxDistance && (!IsFinite(maxDistance) || maxDistance <= 0f))
            {
                error = "最大距离不是有限数值。";
                return false;
            }

            if (hasMinDistance && hasMaxDistance && maxDistance <= minDistance)
            {
                error = $"最大距离（{maxDistance}）必须大于最小距离（{minDistance}）。";
                return false;
            }

            if (hasDopplerLevel && (!IsFinite(dopplerLevel) || dopplerLevel < 0f || dopplerLevel > 5f))
            {
                error = $"Doppler 系数非法：{dopplerLevel}。";
                return false;
            }

            if (hasRolloffMode && rolloffMode != AudioRolloffMode.Logarithmic && rolloffMode != AudioRolloffMode.Linear)
            {
                error = "当前播放选项仅支持 Logarithmic/Linear；Custom 需要明确的衰减曲线来源。";
                return false;
            }

            return true;
        }

        internal AudioSpatialOptions Overlay(AudioSpatialOptions overrides)
        {
            AudioSpatialOptions result = this;
            if (overrides.hasSpatialBlend) result = result.WithSpatialBlend(overrides.spatialBlend);
            if (overrides.hasRolloffMode) result = result.WithRolloffMode(overrides.rolloffMode);
            if (overrides.hasMinDistance) result = result.WithMinDistance(overrides.minDistance);
            if (overrides.hasMaxDistance) result = result.WithMaxDistance(overrides.maxDistance);
            if (overrides.hasDopplerLevel) result = result.WithDopplerLevel(overrides.dopplerLevel);
            return result;
        }

        private void SetSpatialBlend(float value)
        {
            hasSpatialBlend = true;
            spatialBlend = Mathf.Clamp01(value);
        }

        private void SetRolloffMode(AudioRolloffMode value)
        {
            hasRolloffMode = true;
            rolloffMode = value;
        }

        private void SetMinDistance(float value)
        {
            hasMinDistance = true;
            minDistance = Mathf.Max(0f, value);
        }

        private void SetMaxDistance(float value)
        {
            hasMaxDistance = true;
            maxDistance = value;
        }

        private void SetDopplerLevel(float value)
        {
            hasDopplerLevel = true;
            dopplerLevel = Mathf.Clamp(value, 0f, 5f);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
