using System;
using System.Collections.Generic;
using UnityEngine;
using YooAsset;

namespace TEngine
{
    /// <summary>
    /// 音频资源租约：一次播放对缓存资源的借用凭据。
    /// </summary>
    /// <remarks>
    /// 租约只能由通道持有并释放；缓存项必须等所有租约解除且缓存保留解除后才能释放底层句柄。
    /// </remarks>
    internal sealed class AudioClipLease
    {
        private readonly AudioClipCache _cache;
        private readonly AudioClipCache.Entry _entry;

        internal AudioClipLease(AudioClipCache cache, AudioClipCache.Entry entry)
        {
            _cache = cache;
            _entry = entry;
        }

        /// <summary>
        /// 所属缓存项。
        /// </summary>
        internal AudioClipCache.Entry Entry => _entry;

        /// <summary>
        /// 资源地址。
        /// </summary>
        internal string Location => _entry.Location;

        /// <summary>
        /// 借用的音频资源。
        /// </summary>
        internal AudioClip Clip => _entry.Clip;

        /// <summary>
        /// 该资源是否仍被缓存保留。
        /// </summary>
        internal bool IsRetained => _entry.Retained;

        /// <summary>
        /// 底层资源句柄，仅供缓存内部诊断，请勿在租约之外释放。
        /// </summary>
        internal AssetHandle Handle => _entry.Handle;

        /// <summary>
        /// 是否已释放。
        /// </summary>
        internal bool Released { get; private set; }

        /// <summary>
        /// 释放租约；重复调用安全。
        /// </summary>
        internal void Release()
        {
            if (Released)
            {
                return;
            }

            Released = true;
            _cache.ReleaseLease(this);
        }
    }

    /// <summary>
    /// 音频资源配置缓存：独占底层句柄、合并并发加载、按保留与租约数量决定释放时机。
    /// </summary>
    internal sealed class AudioClipCache
    {
        /// <summary>
        /// 缓存项：一个地址对应一个底层句柄。
        /// </summary>
        internal sealed class Entry
        {
            internal string Location;
            internal AssetHandle Handle;
            internal AudioClip Clip;
            internal bool Retained;
            internal int Leases;
            internal bool Loading;
            internal readonly List<Waiter> Waiters = new List<Waiter>();
        }

        /// <summary>
        /// 加载等待者：同键并发请求共用一次加载。
        /// </summary>
        internal sealed class Waiter
        {
            internal Action<AudioClipLease> OnReady;
            internal Action<string> OnFailed;
            internal bool Canceled;
        }

        /// <summary>
        /// 一次获取请求；取消只影响自己的等待，不取消其他请求仍需要的共享加载。
        /// </summary>
        internal sealed class AcquireRequest
        {
            private readonly Entry _entry;
            private readonly Waiter _waiter;

            internal AcquireRequest(Entry entry, Waiter waiter)
            {
                _entry = entry;
                _waiter = waiter;
            }

            /// <summary>
            /// 取消本次等待；加载本身继续服务其他等待者。
            /// </summary>
            internal void Cancel()
            {
                if (_waiter.Canceled)
                {
                    return;
                }

                _waiter.Canceled = true;
                _entry.Waiters.Remove(_waiter);
            }
        }

        private readonly IResourceModule _resourceModule;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();

        internal AudioClipCache(IResourceModule resourceModule)
        {
            _resourceModule = resourceModule;
        }

        /// <summary>
        /// 当前缓存项数量，用于诊断。
        /// </summary>
        internal int Count => _entries.Count;

        /// <summary>
        /// 获取音频资源。
        /// </summary>
        /// <param name="location">资源地址。</param>
        /// <param name="retain">是否保留缓存。</param>
        /// <param name="sync">是否使用同步加载（仅在缓存未命中时生效）。</param>
        /// <param name="onReady">资源就绪回调，参数为本次租约。</param>
        /// <param name="onFailed">失败回调，参数为失败原因。</param>
        /// <returns>进行中的获取请求；缓存命中或立即失败时返回 null。</returns>
        internal AcquireRequest Acquire(string location, bool retain, bool sync, Action<AudioClipLease> onReady, Action<string> onFailed)
        {
            if (string.IsNullOrEmpty(location))
            {
                onFailed?.Invoke("音频地址为空。");
                return null;
            }

            if (_entries.TryGetValue(location, out Entry cached))
            {
                if (retain)
                {
                    cached.Retained = true;
                }

                if (!cached.Loading && cached.Clip != null)
                {
                    onReady?.Invoke(CreateLease(cached));
                    return null;
                }

                Waiter cachedWaiter = new Waiter { OnReady = onReady, OnFailed = onFailed };
                cached.Waiters.Add(cachedWaiter);
                return new AcquireRequest(cached, cachedWaiter);
            }

            Entry entry = new Entry
            {
                Location = location,
                Loading = true,
                Retained = retain,
            };
            _entries.Add(location, entry);
            Waiter waiter = new Waiter { OnReady = onReady, OnFailed = onFailed };
            entry.Waiters.Add(waiter);
            AcquireRequest request = new AcquireRequest(entry, waiter);

            AssetHandle handle;
            try
            {
                handle = sync
                    ? _resourceModule.LoadAssetSyncHandle<AudioClip>(location)
                    : _resourceModule.LoadAssetAsyncHandle<AudioClip>(location);
            }
            catch (Exception exception)
            {
                Fail(entry, $"加载音频异常：{location}，{exception.Message}");
                return null;
            }

            if (handle == null)
            {
                Fail(entry, $"加载音频句柄为空：{location}");
                return null;
            }

            if (sync)
            {
                OnLoadCompleted(entry, handle);
                return request;
            }

            handle.Completed += completedHandle => OnLoadCompleted(entry, completedHandle);
            return request;
        }

        /// <summary>
        /// 解除或设置缓存保留；正在播放的租约继续有效。
        /// </summary>
        internal void SetRetained(string location, bool retained)
        {
            if (string.IsNullOrEmpty(location))
            {
                return;
            }

            if (!_entries.TryGetValue(location, out Entry entry))
            {
                return;
            }

            entry.Retained = retained;
            Trim(entry);
        }

        /// <summary>
        /// 解除全部缓存保留，只保留正在播放的租约。
        /// </summary>
        internal void CleanRetention()
        {
            List<Entry> entries = new List<Entry>(_entries.Values);
            for (int i = 0; i < entries.Count; i++)
            {
                entries[i].Retained = false;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                Trim(entries[i]);
            }
        }

        /// <summary>
        /// 强制清空缓存：解除保留、丢弃等待者并释放所有未借出的句柄。
        /// </summary>
        internal void ClearAll()
        {
            List<Entry> entries = new List<Entry>(_entries.Values);
            _entries.Clear();
            for (int i = 0; i < entries.Count; i++)
            {
                Entry entry = entries[i];
                entry.Retained = false;
                entry.Waiters.Clear();
                DisposeHandle(entry.Handle);
                entry.Handle = null;
                entry.Clip = null;
            }
        }

        internal void ReleaseLease(AudioClipLease lease)
        {
            if (lease == null)
            {
                return;
            }

            Entry entry = lease.Entry;
            if (entry == null)
            {
                return;
            }

            if (entry.Leases > 0)
            {
                entry.Leases--;
            }

            Trim(entry);
        }

        private AudioClipLease CreateLease(Entry entry)
        {
            entry.Leases++;
            return new AudioClipLease(this, entry);
        }

        private void OnLoadCompleted(Entry entry, AssetHandle handle)
        {
            if (!_entries.TryGetValue(entry.Location, out Entry current) || !ReferenceEquals(current, entry))
            {
                // 清理期间开始的加载不能回填缓存，也不匹配任何等待者，直接释放
                DisposeHandle(handle);
                return;
            }

            entry.Loading = false;
            AudioClip clip = handle != null && handle.IsValid ? handle.AssetObject as AudioClip : null;
            if (clip == null)
            {
                Fail(entry, $"音频资源加载失败或类型不匹配：{entry.Location}");
                return;
            }

            entry.Handle = handle;
            entry.Clip = clip;

            Waiter[] waiters = CopyWaiters(entry);
            entry.Waiters.Clear();
            for (int i = 0; i < waiters.Length; i++)
            {
                if (waiters[i].Canceled)
                {
                    continue;
                }

                waiters[i].OnReady?.Invoke(CreateLease(entry));
            }

            Trim(entry);
        }

        private void Fail(Entry entry, string reason)
        {
            entry.Loading = false;
            DisposeHandle(entry.Handle);
            entry.Handle = null;
            entry.Clip = null;
            _entries.Remove(entry.Location);

            Waiter[] waiters = CopyWaiters(entry);
            entry.Waiters.Clear();
            for (int i = 0; i < waiters.Length; i++)
            {
                if (waiters[i].Canceled)
                {
                    continue;
                }

                waiters[i].OnFailed?.Invoke(reason);
            }
        }

        private void Trim(Entry entry)
        {
            if (entry == null || entry.Loading || entry.Retained || entry.Leases > 0)
            {
                return;
            }

            if (!_entries.TryGetValue(entry.Location, out Entry current) || !ReferenceEquals(current, entry))
            {
                return;
            }

            _entries.Remove(entry.Location);
            DisposeHandle(entry.Handle);
            entry.Handle = null;
            entry.Clip = null;
        }

        private static Waiter[] CopyWaiters(Entry entry)
        {
            Waiter[] waiters = new Waiter[entry.Waiters.Count];
            entry.Waiters.CopyTo(waiters);
            return waiters;
        }

        private static void DisposeHandle(AssetHandle handle)
        {
            if (handle == null)
            {
                return;
            }

            try
            {
                if (handle.IsValid)
                {
                    handle.Dispose();
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"[Audio] 释放音频句柄失败：{exception.Message}");
            }
        }
    }
}
