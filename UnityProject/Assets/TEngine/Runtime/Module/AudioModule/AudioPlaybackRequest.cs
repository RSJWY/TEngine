using System.Threading;
using Cysharp.Threading.Tasks;

namespace TEngine
{
    /// <summary>
    /// 单次音频播放请求：播放参数、通道绑定与终态结果都由请求自身持有。
    /// </summary>
    /// <remarks>
    /// 请求不会被后续请求改写；通道复用只替换引用，旧请求对象保持既有终态，供旧播放句柄查询。
    /// </remarks>
    internal sealed class AudioPlaybackRequest
    {
        private static long _nextId;

        internal AudioPlaybackRequest(AudioType type, string location, bool bLoop, float volume, bool bAsync, bool bInPool, CancellationToken cancellationToken, int generation)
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
        /// 资源地址。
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
        /// 是否保留资源缓存。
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
    }
}
