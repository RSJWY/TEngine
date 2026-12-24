namespace TEngine
{
    /// <summary>
    /// 单次音频播放请求的运行时状态。
    /// </summary>
    /// <remarks>
    /// <see cref="Pending"/> 表示请求已排队等待通道；<see cref="Finished"/> 表示请求已结束，具体原因见 <see cref="AudioPlaybackResult"/>。
    /// 通道自身占用状态见 <see cref="AudioAgentRuntimeState"/>，两者不混用。
    /// </remarks>
    public enum AudioPlaybackState
    {
        /// <summary>
        /// 未开始。
        /// </summary>
        None = 0,

        /// <summary>
        /// 已排队，等待通道让位。
        /// </summary>
        Pending,

        /// <summary>
        /// 资源加载中。
        /// </summary>
        Loading,

        /// <summary>
        /// 播放中。
        /// </summary>
        Playing,

        /// <summary>
        /// 已暂停。
        /// </summary>
        Paused,

        /// <summary>
        /// 淡出中。
        /// </summary>
        FadingOut,

        /// <summary>
        /// 已结束。
        /// </summary>
        Finished,
    }
}
