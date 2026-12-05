using UnityEngine;

namespace TEngine
{
    /// <summary>
    /// 音频数据：通道对缓存资源的一份播放租约。
    /// </summary>
    /// <remarks>由内存池复用；回收到池时必须先释放租约，再归池。</remarks>
    internal sealed class AudioData : MemoryObject
    {
        private AudioClipLease _lease;

        /// <summary>
        /// 借用的音频资源。
        /// </summary>
        internal AudioClip Clip => _lease?.Clip;

        /// <summary>
        /// 资源地址。
        /// </summary>
        internal string Location => _lease?.Location;

        /// <summary>
        /// 该资源是否仍被缓存保留。
        /// </summary>
        internal bool InPool => _lease != null && _lease.IsRetained;

        /// <inheritdoc/>
        public override void InitFromPool()
        {
            _lease = null;
        }

        /// <inheritdoc/>
        public override void RecycleToPool()
        {
            if (_lease != null)
            {
                _lease.Release();
                _lease = null;
            }
        }

        /// <summary>
        /// 生成音频数据。
        /// </summary>
        internal static AudioData Alloc(AudioClipLease lease)
        {
            AudioData audioData = MemoryPool.Alloc<AudioData>();
            audioData._lease = lease;
            return audioData;
        }

        /// <summary>
        /// 回收音频数据：先释放租约再归还内存池。
        /// </summary>
        internal static void DeAlloc(AudioData audioData)
        {
            if (audioData == null)
            {
                return;
            }

            MemoryPool.Dealloc(audioData);
        }
    }
}
