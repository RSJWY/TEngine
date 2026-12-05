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
        /// 规范资源键。
        /// </summary>
        internal string Key => _entry.Key;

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
    /// <remarks>
    /// <para>规范键由 <see cref="IResourceModule.GetAssetInfo"/> 解析为 <c>(PackageName, AssetPath)</c>；解析失败时回落调用方原始地址。</para>
    /// <para>句柄在创建时立刻由缓存项持有，加载失败、类型错误、订阅异常、最后一个使用者释放与关闭都进入同一释放逻辑。</para>
    /// <para>交付前先为整批等待者预建租约，避免第一位等待者立刻释放后卸载资源；每位等待者的异常单独隔离。</para>
    /// </remarks>
    internal sealed class AudioClipCache
    {
        /// <summary>
        /// 缓存项：一个规范键对应一个底层句柄。
        /// </summary>
        internal sealed class Entry
        {
            internal string Key;
            internal string Location;
            internal string PackageName;
            internal string LoadLocation;
            internal AssetHandle Handle;
            internal AudioClip Clip;
            internal bool Retained;
            internal int RetainGeneration;
            internal int Leases;
            internal bool Loading;
            internal bool Invalid;
            internal bool Delivering;
            internal Action<AssetHandle> CompletionHandler;
            internal readonly List<Waiter> Waiters = new List<Waiter>();
        }

        /// <summary>
        /// 加载等待者：同键并发请求共用一次加载。
        /// </summary>
        internal sealed class Waiter
        {
            internal Action<AudioClipLease> OnReady;
            internal Action<string> OnFailed;
            internal bool RetainIntent;
            internal int RetainGeneration;
            internal bool Canceled;
            internal Func<bool> IsCanceled;
        }

        /// <summary>
        /// 一次获取请求；取消只影响自己的等待，不取消其他请求仍需要的共享加载。
        /// </summary>
        internal sealed class AcquireRequest
        {
            private readonly AudioClipCache _cache;
            private readonly Entry _entry;
            private readonly Waiter _waiter;

            internal AcquireRequest(AudioClipCache cache, Entry entry, Waiter waiter)
            {
                _cache = cache;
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
                _waiter.OnReady = null;
                _waiter.OnFailed = null;
                _entry.Waiters.Remove(_waiter);
                _cache.Trim(_entry);
            }
        }

        private readonly IResourceModule _resourceModule;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);

        internal AudioClipCache(IResourceModule resourceModule)
        {
            _resourceModule = resourceModule;
        }

        /// <summary>
        /// 当前缓存项数量（含正在加载与仅被租约保护的项）。
        /// </summary>
        internal int Count => _entries.Count;

        /// <summary>
        /// 缓存命中次数（只读诊断）。
        /// </summary>
        internal long CacheHits { get; private set; }

        /// <summary>
        /// 合并到进行中加载的次数（只读诊断）。
        /// </summary>
        internal long MergedLoads { get; private set; }

        /// <summary>
        /// 正在加载的缓存项数量。
        /// </summary>
        internal int LoadingCount
        {
            get
            {
                int count = 0;
                foreach (KeyValuePair<string, Entry> pair in _entries)
                {
                    if (pair.Value.Loading)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        /// <summary>
        /// 被显式保留的缓存项数量。
        /// </summary>
        internal int RetainedCount
        {
            get
            {
                int count = 0;
                foreach (KeyValuePair<string, Entry> pair in _entries)
                {
                    if (pair.Value.Retained)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        /// <summary>
        /// 活跃租约数量。
        /// </summary>
        internal int LeaseCount
        {
            get
            {
                int count = 0;
                foreach (KeyValuePair<string, Entry> pair in _entries)
                {
                    count += pair.Value.Leases;
                }

                return count;
            }
        }

        /// <summary>
        /// 等待中的获取请求数量。
        /// </summary>
        internal int WaiterCount
        {
            get
            {
                int count = 0;
                foreach (KeyValuePair<string, Entry> pair in _entries)
                {
                    count += pair.Value.Waiters.Count;
                }

                return count;
            }
        }

        /// <summary>
        /// 解析规范资源键；解析失败时回落原始地址。
        /// </summary>
        /// <param name="location">资源地址。</param>
        /// <returns>规范键；地址为空时返回 null。</returns>
        internal string ResolveKey(string location)
        {
            if (string.IsNullOrEmpty(location))
            {
                return null;
            }

            try
            {
                AssetInfo assetInfo = _resourceModule != null ? _resourceModule.GetAssetInfo(location) : null;
                if (assetInfo != null && !string.IsNullOrEmpty(assetInfo.AssetPath))
                {
                    string packageName = assetInfo.PackageName ?? string.Empty;
                    return packageName + "/" + assetInfo.AssetPath;
                }
            }
            catch (Exception)
            {
                // 资源包未初始化或地址不在收集列表中：回落到原始地址，保持既有行为可用
            }

            return location;
        }

        /// <summary>
        /// 获取音频资源。
        /// </summary>
        /// <param name="location">资源地址。</param>
        /// <param name="retain">是否保留缓存（成功交付后才提交）。</param>
        /// <param name="sync">是否使用同步加载（仅在缓存未命中时生效）。</param>
        /// <param name="onReady">资源就绪回调，参数为本次租约。</param>
        /// <param name="onFailed">失败回调，参数为失败原因。</param>
        /// <returns>进行中的获取请求；缓存命中或立即失败时返回 null。</returns>
        internal AcquireRequest Acquire(string location, bool retain, bool sync, Action<AudioClipLease> onReady, Action<string> onFailed,
            Func<bool> isCanceled = null)
        {
            if (string.IsNullOrEmpty(location))
            {
                SafeFail(onFailed, "音频地址为空。");
                return null;
            }

            string key = ResolveKey(location);
            if (string.IsNullOrEmpty(key))
            {
                SafeFail(onFailed, $"音频地址无法解析：{location}");
                return null;
            }

            if (_entries.TryGetValue(key, out Entry cached))
            {
                if (!cached.Loading && !cached.Invalid && cached.Clip != null)
                {
                    CacheHits++;

                    AudioClipLease lease = CreateLease(cached);
                    int retainGeneration = cached.RetainGeneration;
                    bool wasDelivering = cached.Delivering;
                    cached.Delivering = true;
                    try
                    {
                        if (isCanceled?.Invoke() == true)
                        {
                            lease.Release();
                            SafeFail(onFailed, "音频获取请求已取消。");
                        }
                        else
                        {
                            if (onReady != null) onReady(lease);
                            else lease.Release();
                            if (retain && !cached.Invalid && retainGeneration == cached.RetainGeneration
                                && isCanceled?.Invoke() != true)
                            {
                                cached.Retained = true;
                            }
                        }
                    }
                    catch (Exception exception)
                    {
                        lease.Release();
                        Log.Error($"[Audio] 缓存命中交付回调异常：{location}，{exception}");
                        SafeFail(onFailed, "音频交付失败。");
                    }
                    finally
                    {
                        cached.Delivering = wasDelivering;
                        Trim(cached);
                    }

                    return null;
                }

                Waiter cachedWaiter = new Waiter
                {
                    OnReady = onReady,
                    OnFailed = onFailed,
                    RetainIntent = retain,
                    RetainGeneration = cached.RetainGeneration,
                    IsCanceled = isCanceled,
                };
                cached.Waiters.Add(cachedWaiter);
                MergedLoads++;
                return new AcquireRequest(this, cached, cachedWaiter);
            }

            Entry entry = new Entry
            {
                Key = key,
                Location = location,
                RetainGeneration = 0,
                Loading = true,
            };

            Waiter waiter = new Waiter
            {
                OnReady = onReady,
                OnFailed = onFailed,
                RetainIntent = retain,
                RetainGeneration = 0,
                IsCanceled = isCanceled,
            };
            entry.Waiters.Add(waiter);
            AcquireRequest request = new AcquireRequest(this, entry, waiter);
            _entries.Add(key, entry);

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

            // 句柄从创建时就由缓存项持有，任何失败分支都走同一释放逻辑
            entry.Handle = handle;

            if (sync)
            {
                OnLoadCompleted(entry, handle);
                return request;
            }

            Action<AssetHandle> onCompleted = completedHandle => OnLoadCompleted(entry, completedHandle);
            entry.CompletionHandler = onCompleted;
            try
            {
                // 已完成句柄可能同步回调，Entry 与 Waiter 此时都已就位
                handle.Completed += onCompleted;
            }
            catch (Exception exception)
            {
                entry.CompletionHandler = null;
                Fail(entry, $"订阅音频加载完成事件异常：{location}，{exception.Message}");
                return null;
            }

            return request;
        }

        /// <summary>
        /// 解除或设置缓存保留；正在播放的租约继续有效。
        /// </summary>
        /// <param name="location">资源地址（可按别名传入）。</param>
        /// <param name="retained">是否保留。</param>
        internal void SetRetained(string location, bool retained)
        {
            if (string.IsNullOrEmpty(location))
            {
                return;
            }

            string key = ResolveKey(location);
            if (key == null || !_entries.TryGetValue(key, out Entry entry))
            {
                return;
            }

            if (retained)
            {
                entry.Retained = true;
                return;
            }

            // 推进保留代次：清理前开始的等待者仍可拿到租约，但不能在完成后恢复旧保留
            entry.RetainGeneration++;
            entry.Retained = false;
            Trim(entry);
        }

        /// <summary>
        /// 解除全部缓存保留，只保留正在播放的租约。
        /// </summary>
        internal void CleanRetention()
        {
            if (_entries.Count == 0)
            {
                return;
            }

            List<Entry> entries = ListPool<Entry>.Get();
            entries.AddRange(_entries.Values);
            for (int i = 0; i < entries.Count; i++)
            {
                entries[i].RetainGeneration++;
                entries[i].Retained = false;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                Trim(entries[i]);
            }

            ListPool<Entry>.Recycle(entries);
        }

        /// <summary>
        /// 强制清空缓存：先使全部缓存项失效，再结束等待者，最后释放句柄。
        /// </summary>
        internal void ClearAll()
        {
            if (_entries.Count == 0)
            {
                return;
            }

            List<Entry> entries = ListPool<Entry>.Get();
            entries.AddRange(_entries.Values);
            _entries.Clear();

            for (int i = 0; i < entries.Count; i++)
            {
                Entry entry = entries[i];
                entry.Invalid = true;
                entry.Retained = false;
                entry.RetainGeneration++;
                DetachCompletion(entry);

                // 先结束悬挂的等待者（预加载任务必须收尾），再释放句柄
                Waiter[] waiters = CopyWaiters(entry);
                entry.Waiters.Clear();
                for (int j = 0; j < waiters.Length; j++)
                {
                    if (waiters[j].Canceled)
                    {
                        continue;
                    }

                    SafeFail(waiters[j].OnFailed, "音频模块已清空缓存。");
                }

                entry.Loading = false;
                Trim(entry);
            }

            ListPool<Entry>.Recycle(entries);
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
            if (entry.Invalid || !_entries.TryGetValue(entry.Key, out Entry current) || !ReferenceEquals(current, entry))
            {
                // 清理期间完成的加载不能回填缓存，也不匹配任何等待者，直接释放
                DetachCompletion(entry);
                DisposeHandle(handle);
                return;
            }

            entry.Loading = false;
            DetachCompletion(entry);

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

            // 交付保护：先为整批有效等待者预建租约，避免第一位等待者立即释放后卸载资源
            entry.Delivering = true;
            AudioClipLease[] leases = new AudioClipLease[waiters.Length];
            for (int i = 0; i < waiters.Length; i++)
            {
                if (waiters[i].Canceled)
                {
                    continue;
                }

                leases[i] = CreateLease(entry);
            }

            try
            {
                for (int i = 0; i < waiters.Length; i++)
                {
                    if (waiters[i].Canceled)
                    {
                        // 广播期间被其他回调取消：当场归还预建租约
                        leases[i]?.Release();
                        continue;
                    }

                    try
                    {
                        if (entry.Invalid || waiters[i].IsCanceled?.Invoke() == true)
                        {
                            leases[i]?.Release();
                            SafeFail(waiters[i].OnFailed, "音频获取请求已取消或所属生命周期已关闭。");
                            continue;
                        }

                        if (waiters[i].OnReady != null) waiters[i].OnReady(leases[i]);
                        else leases[i]?.Release();
                        if (waiters[i].RetainIntent && !entry.Invalid
                            && waiters[i].RetainGeneration == entry.RetainGeneration
                            && waiters[i].IsCanceled?.Invoke() != true)
                        {
                            entry.Retained = true;
                        }
                    }
                    catch (Exception exception)
                    {
                        leases[i]?.Release();
                        Log.Error($"[Audio] 音频交付回调异常：{entry.Location}，{exception}");
                        SafeFail(waiters[i].OnFailed, "音频交付失败。");
                    }
                }
            }
            finally
            {
                entry.Delivering = false;
            }
            Trim(entry);
        }

        private void Fail(Entry entry, string reason)
        {
            entry.Loading = false;
            entry.Invalid = true;
            DetachCompletion(entry);

            if (_entries.TryGetValue(entry.Key, out Entry current) && ReferenceEquals(current, entry))
            {
                _entries.Remove(entry.Key);
            }

            DisposeHandle(entry.Handle);
            entry.Handle = null;
            entry.Clip = null;

            Waiter[] waiters = CopyWaiters(entry);
            entry.Waiters.Clear();
            for (int i = 0; i < waiters.Length; i++)
            {
                if (waiters[i].Canceled)
                {
                    continue;
                }

                SafeFail(waiters[i].OnFailed, reason);
            }
        }

        private void Trim(Entry entry)
        {
            if (entry == null || entry.Delivering || entry.Retained || entry.Leases > 0 || entry.Waiters.Count > 0)
            {
                return;
            }

            entry.Invalid = true;
            entry.Loading = false;
            if (_entries.TryGetValue(entry.Key, out Entry current) && ReferenceEquals(current, entry))
            {
                _entries.Remove(entry.Key);
            }
            DetachCompletion(entry);
            DisposeHandle(entry.Handle);
            entry.Handle = null;
            entry.Clip = null;
        }

        private void DetachCompletion(Entry entry)
        {
            Action<AssetHandle> handler = entry.CompletionHandler;
            if (handler == null)
            {
                return;
            }

            entry.CompletionHandler = null;
            AssetHandle handle = entry.Handle;
            if (handle == null)
            {
                return;
            }

            try
            {
                handle.Completed -= handler;
            }
            catch (Exception exception)
            {
                Log.Warning($"[Audio] 解除音频加载完成订阅失败：{exception.Message}");
            }
        }

        private static Waiter[] CopyWaiters(Entry entry)
        {
            if (entry.Waiters.Count == 0)
            {
                return Array.Empty<Waiter>();
            }

            Waiter[] waiters = new Waiter[entry.Waiters.Count];
            entry.Waiters.CopyTo(waiters);
            return waiters;
        }

        private static void SafeFail(Action<string> onFailed, string reason)
        {
            try
            {
                onFailed?.Invoke(reason);
            }
            catch (Exception exception)
            {
                Log.Error($"[Audio] 音频失败回调异常：{reason}，{exception}");
            }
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
