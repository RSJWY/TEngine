using System;
using System.Collections.Generic;
using UnityEngine;

namespace TEngine
{
    /// <summary>
    /// 并发与冷却限制的记账表。
    /// </summary>
    /// <remarks>
    /// <para>每个被接受的请求在 Pending/Loading/Playing/Paused/FadingOut 期间占一份并发，直到实际终态才释放。</para>
    /// <para>冷却从请求被接受时开始，防止尚未加载完成时大量重复提交；分类最终拒绝时回滚本次提交。</para>
    /// <para>只保留有活跃请求或尚未过期冷却的条目，过期后移除，避免动态角色 ID 导致字典无限增长。</para>
    /// </remarks>
    internal sealed class AudioLimitRegistry
    {
        /// <summary>
        /// 单个限制键的记账状态。
        /// </summary>
        internal sealed class State
        {
            internal string Key;
            internal int Active;
            internal float CooldownUntil;
            internal float PreviousCooldownUntil;
            internal int MaxConcurrent;
            internal float CooldownSeconds;
        }

        private readonly Dictionary<string, State> _states = new Dictionary<string, State>(StringComparer.Ordinal);

        /// <summary>
        /// 当前记账条目数。
        /// </summary>
        internal int Count => _states.Count;

        /// <summary>
        /// 尝试为一次请求占位并提交冷却。
        /// </summary>
        /// <param name="domainKey">域标识（全局作用域下为空串）。</param>
        /// <param name="options">限制选项。</param>
        /// <param name="now">当前真实时间。</param>
        /// <param name="failure">失败原因；成功时为 <see cref="AudioPlaybackResult.None"/>。</param>
        /// <param name="state">占位对应的记账状态；未启用限制时为 null。</param>
        /// <returns>是否占位成功。</returns>
        internal bool TryReserve(string domainKey, AudioConcurrencyOptions options, float now,
            out AudioPlaybackResult failure, out State state)
        {
            failure = AudioPlaybackResult.None;
            state = null;

            if (!options.IsEffective)
            {
                return true;
            }

            string key = BuildKey(domainKey, options);
            if (string.IsNullOrEmpty(key))
            {
                return true;
            }

            if (!_states.TryGetValue(key, out State target))
            {
                target = new State { Key = key, MaxConcurrent = options.MaxConcurrent, CooldownSeconds = options.CooldownSeconds };
                _states.Add(key, target);
            }

            if (target.MaxConcurrent != options.MaxConcurrent || target.CooldownSeconds != options.CooldownSeconds)
            {
                failure = AudioPlaybackResult.Rejected;
                Log.Warning($"[Audio] 同一限制键使用了冲突的并发/冷却参数：{options.LimitKey}。");
                return false;
            }

            if (options.CooldownSeconds > 0f && now < target.CooldownUntil)
            {
                failure = AudioPlaybackResult.CooldownLimited;
                return false;
            }

            if (options.MaxConcurrent > 0 && target.Active >= options.MaxConcurrent)
            {
                failure = AudioPlaybackResult.ConcurrencyLimited;
                return false;
            }

            target.Active++;
            if (options.CooldownSeconds > 0f)
            {
                target.PreviousCooldownUntil = target.CooldownUntil;
                target.CooldownUntil = now + options.CooldownSeconds;
            }

            state = target;
            return true;
        }

        /// <summary>
        /// 释放一次占位（终态恰好一次）。
        /// </summary>
        /// <param name="state">记账状态。</param>
        internal void Release(State state)
        {
            if (state == null)
            {
                return;
            }

            if (state.Active > 0)
            {
                state.Active--;
            }
        }

        /// <summary>
        /// 回滚一次占位与本次冷却提交。
        /// </summary>
        /// <param name="state">记账状态。</param>
        /// <param name="hasCooldown">本次是否提交过冷却。</param>
        internal void Rollback(State state, bool hasCooldown)
        {
            if (state == null)
            {
                return;
            }

            if (state.Active > 0)
            {
                state.Active--;
            }

            if (hasCooldown)
            {
                state.CooldownUntil = state.PreviousCooldownUntil;
            }
        }

        /// <summary>
        /// 请求到达终态时释放占位；恰好一次。
        /// </summary>
        /// <param name="request">到达终态的请求。</param>
        internal void RecordTerminal(AudioPlaybackRequest request)
        {
            if (request == null)
            {
                return;
            }

            State state = request.LimitState;
            if (state == null)
            {
                return;
            }

            if (state.Active > 0)
            {
                state.Active--;
            }

            request.LimitState = null;
            request.CooldownCommitted = false;
        }

        /// <summary>
        /// 清理没有活跃请求且冷却已过期的条目。
        /// </summary>
        /// <param name="now">当前真实时间。</param>
        /// <param name="buffer">复用的键缓冲。</param>
        internal void Purge(float now, List<string> buffer)
        {
            if (_states.Count == 0 || buffer == null)
            {
                return;
            }

            buffer.Clear();
            foreach (KeyValuePair<string, State> pair in _states)
            {
                State state = pair.Value;
                if (state.Active <= 0 && now >= state.CooldownUntil)
                {
                    buffer.Add(pair.Key);
                }
            }

            for (int i = 0; i < buffer.Count; i++)
            {
                _states.Remove(buffer[i]);
            }

            buffer.Clear();
        }

        /// <summary>
        /// 清空全部限制状态（模块关闭或重启时）。
        /// </summary>
        internal void Clear()
        {
            _states.Clear();
        }

        private static string BuildKey(string domainKey, AudioConcurrencyOptions options)
        {
            string limitKey = options.LimitKey;
            if (string.IsNullOrEmpty(limitKey))
            {
                return null;
            }

            string domain = domainKey ?? string.Empty;
            return domain.Length + ":" + domain + limitKey;
        }
    }
}
