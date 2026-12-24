namespace TEngine
{
    /// <summary>
    /// 单次音频播放请求的结束原因。
    /// </summary>
    /// <remarks>每个请求只会产生一次结束原因，结束后再查询状态返回 <see cref="AudioPlaybackState.Finished"/>。</remarks>
    public enum AudioPlaybackResult
    {
        /// <summary>
        /// 尚未结束。
        /// </summary>
        None = 0,

        /// <summary>
        /// 正常播放到结尾。
        /// </summary>
        NaturalEnd,

        /// <summary>
        /// 被显式停止（含淡出后停止、停止分类）。
        /// </summary>
        Stopped,

        /// <summary>
        /// 被同分类的新请求抢占（含待播请求被替换）。
        /// </summary>
        Preempted,

        /// <summary>
        /// 被取消令牌取消。
        /// </summary>
        Canceled,

        /// <summary>
        /// 资源加载失败或资源类型不匹配。
        /// </summary>
        LoadFailed,

        /// <summary>
        /// 没有可用通道，请求未被接受。
        /// </summary>
        Rejected,

        /// <summary>
        /// 音频模块关闭，请求被终止。
        /// </summary>
        Shutdown,

        /// <summary>
        /// 跟随目标在使用中失效，且策略为立即停止。
        /// </summary>
        TargetLost,

        /// <summary>
        /// 同限制键的并发上限已满，请求未被接受。
        /// </summary>
        ConcurrencyLimited,

        /// <summary>
        /// 同限制键仍在冷却中，请求未被接受。
        /// </summary>
        CooldownLimited,
    }
}
