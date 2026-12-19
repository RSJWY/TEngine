using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace TEngine
{
    /// <summary>
    /// 单次音频播放请求：播放参数、通道绑定与终态结果都由请求自身持有。
    /// </summary>
    /// <remarks>
    /// <para>请求不会被后续请求改写；通道复用只替换引用，旧请求对象保持既有终态，供旧播放句柄查询。</para>
    /// <para>空间参数在提交时复制，跟随目标属于活跃运行绑定，结束后清除；公开句柄只保留结果与必要只读信息。</para>
    /// </remarks>
    internal sealed class AudioPlaybackRequest
    {
        private static long _nextId;

        internal AudioPlaybackRequest(AudioType type, string location, bool bLoop, float volume, bool bAsync, bool bInPool,
            CancellationToken cancellationToken, int generation)
        {
            Id = ++_nextId;
            AudioType = type;
            Location = location;
            Loop = bLoop;
            Volume = volume;
            Async = bAsync;
            InPool = bInPool;
            CancellationToken = cancellationToken;
            Generation = generation;
            State = AudioPlaybackState.Pending;
            SpatialMode = AudioSpatialMode.Default;
            TargetLostPolicy = AudioTargetLostPolicy.Stop;
            SpatialBlend = 1f;
        }

        /// <summary>
        /// 请求唯一编号。
        /// </summary>
        internal long Id { get; }

        /// <summary>
        /// 声音分类。
        /// </summary>
        internal AudioType AudioType { get; }

        /// <summary>
        /// 调用方原始资源地址（用于日志上下文）。
        /// </summary>
        internal string Location { get; }

        /// <summary>
        /// 是否循环。
        /// </summary>
        internal bool Loop { get; }

        /// <summary>
        /// 请求音量。
        /// </summary>
        internal float Volume { get; }

        /// <summary>
        /// 是否异步加载。
        /// </summary>
        internal bool Async { get; }

        /// <summary>
        /// 是否保留资源缓存（成功交付后才提交保留）。
        /// </summary>
        internal bool InPool { get; }

        /// <summary>
        /// 取消令牌：取消后本次播放结束，结果为 <see cref="AudioPlaybackResult.Canceled"/>。
        /// </summary>
        internal CancellationToken CancellationToken { get; }

        /// <summary>
        /// 创建请求时的模块生命周期代次。
        /// </summary>
        internal int Generation { get; }

        /// <summary>
        /// 当前状态。
        /// </summary>
        internal AudioPlaybackState State { get; set; }

        /// <summary>
        /// 结束原因，未结束时为 <see cref="AudioPlaybackResult.None"/>。
        /// </summary>
        internal AudioPlaybackResult Result { get; set; }

        /// <summary>
        /// 是否已结束。
        /// </summary>
        internal bool IsTerminal => Result != AudioPlaybackResult.None;

        /// <summary>
        /// 当前占用该请求的通道。
        /// </summary>
        internal AudioAgent Channel { get; set; }

        /// <summary>
        /// 结束等待源，仅在调用方等待时创建。
        /// </summary>
        internal UniTaskCompletionSource<AudioPlaybackResult> CompletionSource { get; set; }

        /// <summary>
        /// 空间模式。
        /// </summary>
        internal AudioSpatialMode SpatialMode { get; set; }

        /// <summary>
        /// 定点播放的提交世界坐标。
        /// </summary>
        internal Vector3 SpawnPosition { get; set; }

        /// <summary>
        /// 最近一次有效的世界位置（跟随模式持续更新，供保留位置策略使用）。
        /// </summary>
        internal Vector3 WorldPosition { get; set; }

        /// <summary>
        /// 跟随目标；结束时清除，不长期持有场景对象。
        /// </summary>
        internal Transform FollowTarget { get; private set; }

        /// <summary>
        /// 跟随目标局部坐标偏移。
        /// </summary>
        internal Vector3 LocalOffset { get; set; }

        /// <summary>
        /// 目标丢失策略。
        /// </summary>
        internal AudioTargetLostPolicy TargetLostPolicy { get; set; }

        /// <summary>
        /// 本次播放解析后的空间混合。
        /// </summary>
        internal float SpatialBlend { get; set; }

        /// <summary>
        /// 本次播放解析后的衰减模式。
        /// </summary>
        internal AudioRolloffMode RolloffMode { get; set; }

        /// <summary>
        /// 本次播放解析后的最小距离。
        /// </summary>
        internal float MinDistance { get; set; }

        /// <summary>
        /// 本次播放解析后的最大距离。
        /// </summary>
        internal float MaxDistance { get; set; }

        /// <summary>
        /// 本次播放解析后的 Doppler 系数。
        /// </summary>
        internal float DopplerLevel { get; set; }

        /// <summary>
        /// 预设标识快照；按地址播放时为空。
        /// </summary>
        internal string PresetId { get; set; }

        /// <summary>
        /// 所属播放作用域。
        /// </summary>
        internal AudioPlaybackScope Scope { get; private set; }

        /// <summary>
        /// 是否被作用域暂停门禁挂起。
        /// </summary>
        internal bool PausedByScope { get; set; }

        /// <summary>
        /// 是否被调用方通过句柄独立暂停。
        /// </summary>
        internal bool PausedByUser { get; set; }

        /// <summary>
        /// 并发限制键快照。
        /// </summary>
        internal string LimitKey { get; set; }

        /// <summary>
        /// 并发限制记账状态。
        /// </summary>
        internal AudioLimitRegistry.State LimitState { get; set; }

        /// <summary>
        /// 本次是否提交过冷却（用于分类拒绝时回滚）。
        /// </summary>
        internal bool CooldownCommitted { get; set; }

        /// <summary>
        /// 是否仍处于活动请求表内。
        /// </summary>
        internal bool Registered { get; set; }

        /// <summary>
        /// 绑定跟随目标。
        /// </summary>
        /// <param name="target">目标；为 null 表示不跟随。</param>
        /// <param name="localOffset">目标局部坐标偏移。</param>
        internal void BindFollowTarget(Transform target, Vector3 localOffset)
        {
            FollowTarget = target;
            LocalOffset = localOffset;
        }

        /// <summary>
        /// 绑定播放作用域。
        /// </summary>
        /// <param name="scope">作用域。</param>
        internal void BindScope(AudioPlaybackScope scope)
        {
            Scope = scope;
        }

        /// <summary>
        /// 结束请求时解除运行绑定：清除目标引用与作用域暂停标记。
        /// </summary>
        internal void ReleaseBindings()
        {
            FollowTarget = null;
            Scope = null;
            PausedByScope = false;
            PausedByUser = false;
        }

        /// <summary>
        /// 清除跟随目标引用但保留最后位置（保留位置策略使用）。
        /// </summary>
        internal void ClearFollowTarget()
        {
            FollowTarget = null;
        }
    }
}
