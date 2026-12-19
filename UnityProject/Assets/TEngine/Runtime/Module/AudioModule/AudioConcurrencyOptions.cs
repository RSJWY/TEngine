using System;

namespace TEngine
{
    /// <summary>
    /// 并发/冷却限制的作用域类型。
    /// </summary>
    public enum AudioLimitDomain
    {
        /// <summary>
        /// 全局：同限制键的请求在整个模块内共享上限。
        /// </summary>
        Global = 0,

        /// <summary>
        /// 播放作用域：同限制键的请求按 <see cref="AudioPlaybackScope"/> 隔离计数。
        /// </summary>
        Scope,
    }

    /// <summary>
    /// 单次播放的并发与冷却限制选项。
    /// </summary>
    /// <remarks>
    /// <para>首版语义：超额直接拒绝，不引入新的优先级或按限制键淘汰旧声音；限制与通道抢占彼此独立。</para>
    /// <para><see cref="MaxConcurrent"/> 与 <see cref="CooldownSeconds"/> 同时为 0 时表示不额外限制。</para>
    /// </remarks>
    [Serializable]
    public struct AudioConcurrencyOptions
    {
        [UnityEngine.SerializeField] private bool enabled;
        [UnityEngine.SerializeField] private string limitKey;
        [UnityEngine.SerializeField] private int maxConcurrent;
        [UnityEngine.SerializeField] private float cooldownSeconds;
        [UnityEngine.SerializeField] private AudioLimitDomain domain;

        /// <summary>
        /// 是否启用限制。
        /// </summary>
        public bool Enabled => enabled;

        /// <summary>
        /// 限制键；为空时由模块按预设标识或规范资源键补全。
        /// </summary>
        public string LimitKey => limitKey ?? string.Empty;

        /// <summary>
        /// 同时占用的最大请求数；0 表示不额外限制。
        /// </summary>
        public int MaxConcurrent => maxConcurrent;

        /// <summary>
        /// 冷却秒数（真实时间）；0 表示无冷却。
        /// </summary>
        public float CooldownSeconds => cooldownSeconds;

        /// <summary>
        /// 限制作用域。
        /// </summary>
        public AudioLimitDomain Domain => domain;

        /// <summary>
        /// 是否实际生效（已启用且至少配置了一项限制）。
        /// </summary>
        public bool IsEffective => enabled && (maxConcurrent > 0 || cooldownSeconds > 0f);

        /// <summary>
        /// 创建限制选项。
        /// </summary>
        /// <param name="maxConcurrent">并发上限；0 表示不限制。</param>
        /// <param name="cooldownSeconds">冷却秒数；0 表示无冷却。</param>
        /// <param name="limitKey">限制键；为空时由模块补全。</param>
        /// <param name="domain">限制作用域。</param>
        /// <returns>新的选项。</returns>
        public static AudioConcurrencyOptions Create(int maxConcurrent, float cooldownSeconds = 0f, string limitKey = null,
            AudioLimitDomain domain = AudioLimitDomain.Global)
        {
            return new AudioConcurrencyOptions
            {
                enabled = true,
                limitKey = limitKey,
                maxConcurrent = maxConcurrent,
                cooldownSeconds = cooldownSeconds,
                domain = domain,
            };
        }

        /// <summary>
        /// 校验限制参数。
        /// </summary>
        /// <param name="error">错误说明。</param>
        /// <returns>是否合法。</returns>
        public bool Validate(out string error)
        {
            error = null;

            if (!enabled)
            {
                return true;
            }

            if (maxConcurrent < 0)
            {
                error = $"并发上限不能为负值：{maxConcurrent}。";
                return false;
            }

            if (float.IsNaN(cooldownSeconds) || float.IsInfinity(cooldownSeconds) || cooldownSeconds < 0f)
            {
                error = $"冷却时间非法：{cooldownSeconds}。";
                return false;
            }

            if (domain != AudioLimitDomain.Global && domain != AudioLimitDomain.Scope)
            {
                error = $"限制域非法：{domain}。";
                return false;
            }

            return true;
        }

        internal AudioConcurrencyOptions WithDefaultKey(string key)
        {
            AudioConcurrencyOptions copy = this;
            if (string.IsNullOrEmpty(copy.limitKey))
            {
                copy.limitKey = key;
            }

            return copy;
        }
    }
}
