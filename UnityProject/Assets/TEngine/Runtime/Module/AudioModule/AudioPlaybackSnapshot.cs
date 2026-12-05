using System.Collections.Generic;
using UnityEngine;

namespace TEngine
{
    /// <summary>
    /// 单个播放请求的只读快照。
    /// </summary>
    /// <remarks>按需生成，不保存历史请求，也不暴露可修改的 <see cref="AudioSource"/>。</remarks>
    public sealed class AudioRequestSnapshot
    {
        /// <summary>请求编号。</summary>
        public long Id { get; internal set; }

        /// <summary>声音分类。</summary>
        public AudioType AudioType { get; internal set; }

        /// <summary>调用方原始资源地址。</summary>
        public string Location { get; internal set; }

        /// <summary>请求状态。</summary>
        public AudioPlaybackState State { get; internal set; }

        /// <summary>空间模式。</summary>
        public AudioSpatialMode SpatialMode { get; internal set; }

        /// <summary>当前有效世界位置（定点为提交坐标，跟随为最近一次同步位置）。</summary>
        public Vector3 WorldPosition { get; internal set; }

        /// <summary>实际占用声源的 GameObject 标识；尚在排队的请求为 0。</summary>
        public int SourceInstanceId { get; internal set; }

        /// <summary>最近一次快照中的有效跟随目标世界位置。</summary>
        public Vector3 FollowTargetPosition { get; internal set; }

        /// <summary>是否仍持有跟随目标。</summary>
        public bool HasFollowTarget { get; internal set; }

        /// <summary>跟随目标是否仍然有效（仅 HasFollowTarget 为 true 时有意义）。</summary>
        public bool FollowTargetValid { get; internal set; }

        /// <summary>本次播放的空间混合。</summary>
        public float SpatialBlend { get; internal set; }

        /// <summary>本次播放的最小距离。</summary>
        public float MinDistance { get; internal set; }

        /// <summary>本次播放的最大距离。</summary>
        public float MaxDistance { get; internal set; }

        /// <summary>本次播放的 Doppler 系数。</summary>
        public float DopplerLevel { get; internal set; }

        /// <summary>预设标识；按地址播放时为空。</summary>
        public string PresetId { get; internal set; }

        /// <summary>所属作用域编号；无作用域为 0。</summary>
        public long ScopeId { get; internal set; }

        /// <summary>所属作用域名称。</summary>
        public string ScopeName { get; internal set; }

        /// <summary>并发限制键；未启用限制时为空。</summary>
        public string LimitKey { get; internal set; }

        /// <summary>结束原因；未结束时为 <see cref="AudioPlaybackResult.None"/>。</summary>
        public AudioPlaybackResult Result { get; internal set; }
    }

    /// <summary>
    /// 单个分类的只读快照。
    /// </summary>
    public sealed class AudioCategorySnapshot
    {
        /// <summary>分类。</summary>
        public AudioType AudioType { get; internal set; }

        /// <summary>通道总数。</summary>
        public int Channels { get; internal set; }

        /// <summary>待播（含作用域暂停而延迟启动）数量。</summary>
        public int Pending { get; internal set; }

        /// <summary>加载中的通道数量。</summary>
        public int Loading { get; internal set; }

        /// <summary>播放中的通道数量。</summary>
        public int Playing { get; internal set; }

        /// <summary>暂停的通道数量。</summary>
        public int Paused { get; internal set; }

        /// <summary>淡出中的通道数量。</summary>
        public int FadingOut { get; internal set; }
    }

    /// <summary>
    /// 缓存只读快照。
    /// </summary>
    public sealed class AudioCacheSnapshot
    {
        /// <summary>缓存项总数（不是纯常驻缓存数）。</summary>
        public int Entries { get; internal set; }

        /// <summary>正在加载的缓存项数量。</summary>
        public int Loading { get; internal set; }

        /// <summary>被显式保留的缓存项数量。</summary>
        public int Retained { get; internal set; }

        /// <summary>活跃租约数量。</summary>
        public int Leases { get; internal set; }

        /// <summary>等待中的获取请求数量。</summary>
        public int Waiters { get; internal set; }
    }

    /// <summary>
    /// 累计计数器快照；不持有历史请求。
    /// </summary>
    public sealed class AudioStatisticsSnapshot
    {
        /// <summary>播放请求接受数。</summary>
        public long PlayAccepted { get; internal set; }

        /// <summary>分类拒绝（无可用通道）数。</summary>
        public long PlayRejected { get; internal set; }

        /// <summary>缓存命中数。</summary>
        public long CacheHits { get; internal set; }

        /// <summary>合并到进行中加载的次数。</summary>
        public long CacheMergedLoads { get; internal set; }

        /// <summary>加载失败数。</summary>
        public long LoadFailures { get; internal set; }

        /// <summary>抢占让位数（含待播替换）。</summary>
        public long Preemptions { get; internal set; }

        /// <summary>取消令牌生效数。</summary>
        public long Cancellations { get; internal set; }

        /// <summary>跟随目标丢失数。</summary>
        public long TargetLosses { get; internal set; }

        /// <summary>并发超限拒绝数。</summary>
        public long ConcurrencyLimited { get; internal set; }

        /// <summary>冷却命中拒绝数。</summary>
        public long CooldownLimited { get; internal set; }

        /// <summary>UI 同帧去重抑制数。</summary>
        public long UiSuppressed { get; internal set; }
    }

    /// <summary>
    /// 音频模块的只读诊断快照。
    /// </summary>
    /// <remarks>按需生成，不每帧分配；不暴露可 Dispose 的底层句柄。</remarks>
    public sealed class AudioModuleSnapshot
    {
        /// <summary>是否已初始化。</summary>
        public bool Initialized { get; internal set; }

        /// <summary>Mixer 是否可用（不可用时分类音量与开关无法写入混音器）。</summary>
        public bool MixerReady { get; internal set; }

        /// <summary>是否可播放。</summary>
        public bool Playable { get; internal set; }

        /// <summary>用户总音量。</summary>
        public float Volume { get; internal set; }

        /// <summary>用户总开关。</summary>
        public bool Enable { get; internal set; }

        /// <summary>活跃请求数量。</summary>
        public int LiveRequests { get; internal set; }

        /// <summary>仍可用（未关闭）的作用域数量。</summary>
        public int LiveScopes { get; internal set; }

        /// <summary>并发限制状态条目数量。</summary>
        public int LimitStates { get; internal set; }

        /// <summary>分类快照。</summary>
        public List<AudioCategorySnapshot> Categories { get; internal set; }

        /// <summary>缓存快照。</summary>
        public AudioCacheSnapshot Cache { get; internal set; }

        /// <summary>累计计数快照。</summary>
        public AudioStatisticsSnapshot Statistics { get; internal set; }

        /// <summary>活跃请求快照。</summary>
        public List<AudioRequestSnapshot> Requests { get; internal set; }
    }
}
