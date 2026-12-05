namespace TEngine
{
    /// <summary>
    /// 音频代理辅助器（通道）运行时状态枚举。
    /// </summary>
    /// <remarks>Loading、Paused、FadingOut 都不属于空闲；只有 None 与 End 可以被立即重新分配。</remarks>
    public enum AudioAgentRuntimeState
    {
        /// <summary>
        /// 无状态（空闲）。
        /// </summary>
        None,

        /// <summary>
        /// 加载中状态。
        /// </summary>
        Loading,

        /// <summary>
        /// 播放中状态。
        /// </summary>
        Playing,

        /// <summary>
        /// 暂停状态。
        /// </summary>
        Paused,

        /// <summary>
        /// 渐渐消失状态。
        /// </summary>
        FadingOut,

        /// <summary>
        /// 结束状态（空闲）。
        /// </summary>
        End,

        /// <summary>
        /// 已销毁状态。
        /// </summary>
        Disposed,

        /// <summary>
        /// 延迟启动状态：请求已绑定该通道，但因所属播放作用域暂停而暂不加载或发声。
        /// </summary>
        Pending,
    }
}
