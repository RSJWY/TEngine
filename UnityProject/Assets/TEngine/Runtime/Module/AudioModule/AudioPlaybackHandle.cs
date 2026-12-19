using System.Threading;
using Cysharp.Threading.Tasks;

namespace TEngine
{
    /// <summary>
    /// 单次播放句柄：把一次 Play 的控制权绑定到具体请求，通道复用后旧句柄自动失效。
    /// </summary>
    /// <remarks>
    /// <para>Stop/Pause/UnPause 只影响本句柄对应的这次播放；模块重启或通道被后续请求占用后，旧句柄上的控制调用返回 false。</para>
    /// <para><see cref="WaitForCompletionAsync"/> 只等待结束，不会取消播放；要取消本次播放请使用 Play 时传入的取消令牌。</para>
    /// </remarks>
    public sealed class AudioPlaybackHandle
    {
        private readonly AudioModule _module;
        private readonly AudioPlaybackRequest _request;

        internal AudioPlaybackHandle(AudioModule module, AudioPlaybackRequest request)
        {
            _module = module;
            _request = request;
        }

        /// <summary>
        /// 句柄是否仍然有效；通道被复用、请求结束或模块重启后为 false。
        /// </summary>
        public bool IsValid => _module != null && _module.IsRequestAlive(_request);

        /// <summary>
        /// 当前播放状态。
        /// </summary>
        public AudioPlaybackState State => _module == null ? AudioPlaybackState.None : _module.GetRequestState(_request);

        /// <summary>
        /// 结束原因；未结束时为 <see cref="AudioPlaybackResult.None"/>。
        /// </summary>
        public AudioPlaybackResult Result => _request == null ? AudioPlaybackResult.None : _request.Result;

        /// <summary>
        /// 本次播放的资源地址。
        /// </summary>
        public string Location => _request == null ? null : _request.Location;

        /// <summary>
        /// 停止本次播放。
        /// </summary>
        /// <param name="fadeout">是否淡出；淡出使用真实时间，暂停游戏时仍会收尾。</param>
        /// <returns>是否被本句柄接受；句柄失效或请求已结束时返回 false。</returns>
        public bool Stop(bool fadeout = true)
        {
            return _module != null && _module.StopRequest(_request, fadeout);
        }

        /// <summary>
        /// 暂停本次播放。
        /// </summary>
        /// <returns>是否成功暂停。</returns>
        public bool Pause()
        {
            return _module != null && _module.PauseRequest(_request);
        }

        /// <summary>
        /// 恢复本次播放。
        /// </summary>
        /// <returns>是否成功恢复。</returns>
        public bool UnPause()
        {
            return _module != null && _module.UnPauseRequest(_request);
        }

        /// <summary>
        /// 等待本次播放结束。
        /// </summary>
        /// <remarks>等待本身不取消播放；句柄失效时立即返回已记录的结束原因。</remarks>
        /// <returns>结束原因。</returns>
        public UniTask<AudioPlaybackResult> WaitForCompletionAsync()
        {
            if (_module == null)
            {
                return UniTask.FromResult(AudioPlaybackResult.None);
            }

            return _module.WaitForCompletionAsync(_request);
        }

        /// <summary>
        /// 等待本次播放结束，并允许单独取消本次等待。
        /// </summary>
        /// <remarks>
        /// 等待令牌只结束等待：不调用 Stop、不修改播放结果，也不影响其他等待者。
        /// 循环声音的等待者可以退出，声音继续播放。
        /// </remarks>
        /// <param name="cancellationToken">等待取消令牌。</param>
        /// <returns>结束原因；等待被取消时抛出 <see cref="System.OperationCanceledException"/>。</returns>
        public UniTask<AudioPlaybackResult> WaitForCompletionAsync(CancellationToken cancellationToken)
        {
            if (_module == null)
            {
                return UniTask.FromResult(AudioPlaybackResult.None);
            }

            return _module.WaitForCompletionAsync(_request, cancellationToken);
        }
    }
}
