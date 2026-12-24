using UnityEngine;
using UnityEngine.Audio;

namespace TEngine
{
    /// <summary>
    /// 音频代理辅助器：只管理一条声源通道。
    /// </summary>
    /// <remarks>
    /// <para>通道占用状态由 <see cref="AudioAgentRuntimeState"/> 表达；一次播放的参数与终态由 <see cref="AudioPlaybackRequest"/> 持有，
    /// 后续请求不会改写正在加载或播放的请求参数。</para>
    /// <para>声源始终留在模块节点下：定点播放只改世界位置，跟随播放只在该请求真正占用通道后同步位置，
    /// 待播请求只保存描述与有效性，不提前把旧声音移到新目标。</para>
    /// </remarks>
    [System.Serializable]
    internal sealed class AudioAgent
    {
        /// <summary>
        /// 抢占让位时的淡出时长（真实时间）。
        /// </summary>
        internal const float FadeOutDuration = 0.2f;

#if UNITY_6000_1_OR_NEWER
        private EntityId _instanceId;
#else
        private int _instanceId;
#endif

        private AudioModule _module;
        private AudioCategory _category;
        private AudioSource _source;
        private Transform _transform;
        private AudioData _audioData;
        private AudioClipCache.AcquireRequest _loadRequest;
        private AudioPlaybackRequest _request;
        private AudioPlaybackRequest _pending;
        private AudioAgentRuntimeState _state = AudioAgentRuntimeState.None;
        private AudioAgentRuntimeState _stateBeforePause = AudioAgentRuntimeState.Playing;
        private AudioPlaybackResult _fadeResult = AudioPlaybackResult.Stopped;
        private float _volume = 1f;
        private float _fadeDuration;
        private float _fadeTimer;
        private float _fadeStartVolume;
        private float _startTime;
        private bool _pendingClipReady;
        private AudioClip _pendingClip;
        private int _index;

        /// <summary>
        /// 通道运行时状态。
        /// </summary>
        internal AudioAgentRuntimeState RuntimeState => _state;

        /// <summary>
        /// 通道是否空闲。
        /// </summary>
        internal bool IsIdle => _state == AudioAgentRuntimeState.None || _state == AudioAgentRuntimeState.End;

        /// <summary>
        /// 是否可作为抢占候选；暂停中与作用域延迟启动的通道不参与隐式抢占。
        /// </summary>
        internal bool IsPreemptible => _state == AudioAgentRuntimeState.Loading
            || _state == AudioAgentRuntimeState.Playing
            || _state == AudioAgentRuntimeState.FadingOut;

        /// <summary>
        /// 本次请求开始时间（真实时间），用于选取最早开始的通道让位。
        /// </summary>
        internal float StartTime => _startTime;

        /// <summary>
        /// 当前通道的声源（只读，供模块与编辑器可视化使用）。
        /// </summary>
        internal AudioSource Source => _source;

        /// <summary>
        /// 当前通道的节点。
        /// </summary>
        internal Transform Transform => _transform;

        /// <summary>
        /// 当前占用通道的请求。
        /// </summary>
        internal AudioPlaybackRequest CurrentRequest => _request;

        /// <summary>
        /// 等待让位的请求。
        /// </summary>
        internal AudioPlaybackRequest PendingRequest => _pending;

        /// <summary>
        /// 通道序号。
        /// </summary>
        internal int Index => _index;

        /// <summary>
        /// 通道对应的分类。
        /// </summary>
        internal AudioCategory Category => _category;

        /// <summary>
        /// 当前请求的资源地址。
        /// </summary>
        internal string CurrentLocation => _request?.Location ?? _pending?.Location;

        /// <summary>
        /// 初始化音频代理辅助器。
        /// </summary>
        internal void Init(AudioModule module, AudioCategory category, int index)
        {
            _module = module;
            _category = category;
            _index = index;

            string groupName = category.AudioMixerGroup != null ? category.AudioMixerGroup.name : category.AudioType.ToString();
            GameObject host = new GameObject(Utility.Text.Format("Audio Agent Helper - {0} - {1}", groupName, index));
            host.transform.SetParent(category.InstanceRoot);
            host.transform.localPosition = Vector3.zero;
            _transform = host.transform;
            RefreshSourceSettings();
        }

        /// <summary>
        /// 重新应用分类默认声源设置（模块重启或分类配置变更后）。
        /// </summary>
        internal void RefreshSourceSettings()
        {
            if (_transform == null)
            {
                return;
            }

            if (_source == null)
            {
                _source = _transform.gameObject.AddComponent<AudioSource>();
                _source.playOnAwake = false;
            }

            AudioGroupConfig config = _category.AudioGroupConfig;
            _source.rolloffMode = config.audioRolloffMode;
            _source.minDistance = config.minDistance;
            _source.maxDistance = config.maxDistance;
            _source.spatialBlend = config.SpatialBlend;
            _source.dopplerLevel = 0f;
            AudioMixerGroup group = _category.FindAgentMixerGroup(_index);
            _source.outputAudioMixerGroup = group ?? _category.AudioMixerGroup;
#if UNITY_6000_1_OR_NEWER
            _instanceId = _source.GetEntityId();
#else
            _instanceId = _source.GetInstanceID();
#endif
        }

        /// <summary>
        /// 立即开始一个请求（仅在通道空闲或已清空时调用）。
        /// </summary>
        internal void StartRequest(AudioPlaybackRequest request)
        {
            if (request == null)
            {
                return;
            }

            ResetChannel();
            _request = request;
            request.Channel = this;
            _state = AudioAgentRuntimeState.Loading;
            _startTime = Time.realtimeSinceStartup;
            BeginLoad();
        }

        /// <summary>
        /// 把一个新请求交给本通道：先让当前请求让位，再在收尾后启动；最多保留一个待播请求。
        /// </summary>
        /// <param name="request">新请求。</param>
        /// <param name="fadeDuration">当前声音的淡出时长，0 表示立即让位。</param>
        internal void Enqueue(AudioPlaybackRequest request, float fadeDuration)
        {
            if (request == null)
            {
                return;
            }

            if (_pending != null)
            {
                AudioPlaybackRequest previous = _pending;
                _pending = null;
                _module.CompleteRequest(previous, AudioPlaybackResult.Preempted);
            }

            _pending = request;
            request.Channel = this;
            request.State = AudioPlaybackState.Pending;

            switch (_state)
            {
                case AudioAgentRuntimeState.None:
                case AudioAgentRuntimeState.End:
                    StartPending();
                    break;
                case AudioAgentRuntimeState.Loading:
                    // 正在加载：立即让出通道，新请求不等待被抢占资源完成
                    CompleteCurrent(AudioPlaybackResult.Preempted);
                    StartPending();
                    break;
                case AudioAgentRuntimeState.Playing:
                    if (fadeDuration <= 0f)
                    {
                        CompleteCurrent(AudioPlaybackResult.Preempted);
                        StartPending();
                    }
                    else
                    {
                        BeginFadeOut(AudioPlaybackResult.Preempted, fadeDuration);
                    }

                    break;
                default:
                    // 淡出中：淡出结束后自然启动待播请求；延迟启动/暂停中：保持待播
                    break;
            }
        }

        /// <summary>
        /// 停止本通道当前与待播请求（分类级 Stop/StopAll 使用）。
        /// </summary>
        /// <param name="fadeout">是否淡出。</param>
        internal void StopCurrent(bool fadeout)
        {
            if (_pending != null)
            {
                AudioPlaybackRequest pending = _pending;
                _pending = null;
                _module.CompleteRequest(pending, AudioPlaybackResult.Stopped);
            }

            if (_request == null)
            {
                return;
            }

            if (fadeout && _state == AudioAgentRuntimeState.Playing && _source != null)
            {
                BeginFadeOut(AudioPlaybackResult.Stopped, FadeOutDuration);
                return;
            }

            CompleteCurrent(AudioPlaybackResult.Stopped);
        }

        /// <summary>
        /// 按请求身份停止，只有匹配本通道当前/待播请求时才生效。
        /// </summary>
        /// <remarks>单次停止只结束匹配的那一个请求，不会顺带终止另一个请求。</remarks>
        internal bool StopRequest(AudioPlaybackRequest request, bool fadeout)
        {
            if (request == null)
            {
                return false;
            }

            if (ReferenceEquals(request, _pending))
            {
                _pending = null;
                _module.CompleteRequest(request, AudioPlaybackResult.Stopped);
                return true;
            }

            if (!ReferenceEquals(request, _request))
            {
                return false;
            }

            if (fadeout && _state == AudioAgentRuntimeState.Playing && _source != null)
            {
                BeginFadeOut(AudioPlaybackResult.Stopped, FadeOutDuration);
                return true;
            }

            CompleteCurrent(AudioPlaybackResult.Stopped);

            // 当前请求被显式停止后，仍按约定启动有效的待播请求
            StartPending();
            return true;
        }

        /// <summary>
        /// 按请求身份取消，结果统一为 <see cref="AudioPlaybackResult.Canceled"/>。
        /// </summary>
        internal bool CancelRequest(AudioPlaybackRequest request)
        {
            if (request == null)
            {
                return false;
            }

            if (ReferenceEquals(request, _pending))
            {
                _pending = null;
                _module.CompleteRequest(request, AudioPlaybackResult.Canceled);
                return true;
            }

            if (!ReferenceEquals(request, _request))
            {
                return false;
            }

            CompleteCurrent(AudioPlaybackResult.Canceled);
            StartPending();
            return true;
        }

        /// <summary>
        /// 暂停指定请求。
        /// </summary>
        internal bool PauseRequest(AudioPlaybackRequest request)
        {
            if (ReferenceEquals(request, _pending))
            {
                request.PausedByUser = true;
                return true;
            }
            if (!ReferenceEquals(request, _request))
            {
                return false;
            }

            if (_state == AudioAgentRuntimeState.Pending || _state == AudioAgentRuntimeState.Loading || _state == AudioAgentRuntimeState.Paused)
            {
                // 尚未发声：只记录原因，恢复后仍不开始
                request.PausedByUser = true;
                return true;
            }

            if (_source == null)
            {
                return false;
            }

            if (_state != AudioAgentRuntimeState.Playing && _state != AudioAgentRuntimeState.FadingOut)
            {
                return false;
            }

            _source.Pause();
            _stateBeforePause = _state;
            _state = AudioAgentRuntimeState.Paused;
            request.State = AudioPlaybackState.Paused;
            request.PausedByUser = true;
            return true;
        }

        /// <summary>
        /// 恢复指定请求；作用域仍处于暂停门禁时不会真正恢复。
        /// </summary>
        internal bool UnPauseRequest(AudioPlaybackRequest request)
        {
            if (ReferenceEquals(request, _pending))
            {
                request.PausedByUser = false;
                return true;
            }
            if (!ReferenceEquals(request, _request))
            {
                return false;
            }

            if (_state == AudioAgentRuntimeState.Pending || _state == AudioAgentRuntimeState.Loading)
            {
                request.PausedByUser = false;
                TryResumeDeferredStart();
                return true;
            }

            if (_source == null || _state != AudioAgentRuntimeState.Paused)
            {
                return false;
            }

            request.PausedByUser = false;
            if (request.PausedByScope || IsScopePaused(request))
            {
                request.PausedByScope = true;
                return true;
            }

            _source.UnPause();
            _state = _stateBeforePause == AudioAgentRuntimeState.FadingOut
                ? AudioAgentRuntimeState.FadingOut
                : AudioAgentRuntimeState.Playing;
            request.State = _state == AudioAgentRuntimeState.FadingOut
                ? AudioPlaybackState.FadingOut
                : AudioPlaybackState.Playing;
            return true;
        }

        /// <summary>
        /// 应用作用域暂停门禁：暂停当前声源并阻止待播开始。
        /// </summary>
        /// <param name="paused">是否暂停。</param>
        internal void ApplyScopePause(bool paused)
        {
            AudioPlaybackRequest request = _request;
            if (request == null)
            {
                return;
            }

            request.PausedByScope = paused;

            if (paused)
            {
                if (_source != null && (_state == AudioAgentRuntimeState.Playing || _state == AudioAgentRuntimeState.FadingOut))
                {
                    _source.Pause();
                    _stateBeforePause = _state;
                    _state = AudioAgentRuntimeState.Paused;
                    request.State = AudioPlaybackState.Paused;
                }

                return;
            }

            if (!request.PausedByUser && _state == AudioAgentRuntimeState.Paused && _source != null)
            {
                _source.UnPause();
                _state = _stateBeforePause == AudioAgentRuntimeState.FadingOut
                    ? AudioAgentRuntimeState.FadingOut
                    : AudioAgentRuntimeState.Playing;
                request.State = _state == AudioAgentRuntimeState.FadingOut
                    ? AudioPlaybackState.FadingOut
                    : AudioPlaybackState.Playing;
            }

            TryResumeDeferredStart();
        }

        /// <summary>
        /// 通道轮询。
        /// </summary>
        /// <param name="realElapseSeconds">真实流逝时间；淡出与暂停不依赖逻辑时间。</param>
        internal void Update(float realElapseSeconds)
        {
            if (_source == null)
            {
                return;
            }

            if (_pending != null && !UpdateTarget(_pending))
            {
                AudioPlaybackRequest lost = _pending;
                _pending = null;
                _module.NotifyTargetLost(lost);
                _module.CompleteRequest(lost, AudioPlaybackResult.TargetLost);
            }
            if (_request != null && !UpdateTarget(_request))
            {
                _module.NotifyTargetLost(_request);
                CompleteCurrent(AudioPlaybackResult.TargetLost);
                StartPending();
                return;
            }

            switch (_state)
            {
                case AudioAgentRuntimeState.Pending:
                    UpdateDeferredPending();
                    break;
                case AudioAgentRuntimeState.Playing:
                    SyncSpatial();
                    if (_request != null && !_request.IsTerminal && !_request.Loop && !_source.isPlaying)
                    {
                        CompleteCurrent(AudioPlaybackResult.NaturalEnd);
                        StartPending();
                    }

                    break;
                case AudioAgentRuntimeState.FadingOut:
                    SyncSpatial();
                    _fadeTimer -= realElapseSeconds;
                    if (_fadeTimer <= 0f)
                    {
                        AudioPlaybackResult result = _fadeResult;
                        CompleteCurrent(result);
                        StartPending();
                    }
                    else
                    {
                        float ratio = Mathf.Clamp01(_fadeTimer / Mathf.Max(_fadeDuration, 0.0001f));
                        _source.volume = _fadeStartVolume * ratio;
                    }

                    break;
                case AudioAgentRuntimeState.Paused:
                    // 暂停冻结播放与淡出进度，但跟随位置仍保持最新
                    SyncSpatial();
                    break;
            }
        }

        /// <summary>
        /// 关闭通道：结束当前与待播请求，释放资源租约，但保留 GameObject 以便复用。
        /// </summary>
        internal void Shutdown()
        {
            if (_pending != null)
            {
                AudioPlaybackRequest pending = _pending;
                _pending = null;
                _module.CompleteRequest(pending, AudioPlaybackResult.Shutdown);
            }

            AudioPlaybackRequest current = _request;
            _request = null;
            _pendingClipReady = false;
            _pendingClip = null;
            ReleaseChannel();
            _state = AudioAgentRuntimeState.Disposed;
            if (current != null)
            {
                _module.CompleteRequest(current, AudioPlaybackResult.Shutdown);
            }
        }

        /// <summary>
        /// 创建统计用快照计数。
        /// </summary>
        /// <param name="pending">待播数量。</param>
        /// <param name="loading">加载中数量。</param>
        /// <param name="playing">播放中数量。</param>
        /// <param name="paused">暂停数量。</param>
        /// <param name="fadingOut">淡出中数量。</param>
        internal void CountStates(ref int pending, ref int loading, ref int playing, ref int paused, ref int fadingOut)
        {
            if (_pending != null)
            {
                pending++;
            }

            switch (_state)
            {
                case AudioAgentRuntimeState.Pending:
                    pending++;
                    break;
                case AudioAgentRuntimeState.Loading:
                    loading++;
                    break;
                case AudioAgentRuntimeState.Playing:
                    playing++;
                    break;
                case AudioAgentRuntimeState.Paused:
                    paused++;
                    break;
                case AudioAgentRuntimeState.FadingOut:
                    fadingOut++;
                    break;
            }
        }

        /// <summary>
        /// 销毁音频代理辅助器。
        /// </summary>
        internal void Destroy()
        {
            Shutdown();
            if (_transform != null)
            {
                Object.Destroy(_transform.gameObject);
            }

            _transform = null;
            _source = null;
            _state = AudioAgentRuntimeState.Disposed;
        }

        private void BeginLoad()
        {
            AudioPlaybackRequest request = _request;
            if (request == null)
            {
                return;
            }

            if (request.CancellationToken.IsCancellationRequested || request.Scope?.IsClosed == true)
            {
                CompleteCurrent(AudioPlaybackResult.Canceled);
                StartPending();
                return;
            }

            if (!CanStart(request))
            {
                DeferStart(request);
                return;
            }

            request.State = AudioPlaybackState.Loading;
            _state = AudioAgentRuntimeState.Loading;

            AudioClipCache.AcquireRequest loadRequest = _module.ClipCache.Acquire(
                request.Location,
                request.InPool,
                !request.Async,
                lease => { using (_module.BeginOperation()) { OnLoaded(request, lease); } },
                reason => { using (_module.BeginOperation()) { OnLoadFailed(request, reason); } },
                () => request.CancellationToken.IsCancellationRequested || request.Scope?.IsClosed == true || request.IsTerminal);

            // 缓存命中或同步加载时回调会立即执行并已改变请求状态，此时不应保存过期的加载请求
            if (ReferenceEquals(request, _request) && request.State == AudioPlaybackState.Loading)
            {
                _loadRequest = loadRequest;
            }
        }

        private void DeferStart(AudioPlaybackRequest request)
        {
            request.State = AudioPlaybackState.Pending;
            _state = AudioAgentRuntimeState.Pending;
        }

        private void UpdateDeferredPending()
        {
            AudioPlaybackRequest request = _request;
            if (request == null)
            {
                _state = AudioAgentRuntimeState.End;
                StartPending();
                return;
            }

            if (request.CancellationToken.IsCancellationRequested || request.Scope?.IsClosed == true)
            {
                CompleteCurrent(AudioPlaybackResult.Canceled);
                StartPending();
                return;
            }

            if (!CanStart(request))
            {
                return;
            }

            if (_pendingClipReady && _pendingClip != null)
            {
                _pendingClipReady = false;
                AudioClip clip = _pendingClip;
                _pendingClip = null;
                StartPlayback(request, clip);
                return;
            }

            BeginLoad();
        }

        private void TryResumeDeferredStart()
        {
            if (_state != AudioAgentRuntimeState.Pending)
            {
                return;
            }

            UpdateDeferredPending();
        }

        private void StartPending()
        {
            if (_pending == null)
            {
                return;
            }

            AudioPlaybackRequest next = _pending;
            _pending = null;
            StartRequest(next);
        }

        private void OnLoaded(AudioPlaybackRequest request, AudioClipLease lease)
        {
            if (!ReferenceEquals(request, _request) || request.IsTerminal)
            {
                lease.Release();
                if (ReferenceEquals(request, _request) && request.IsTerminal)
                {
                    _request = null;
                    _loadRequest = null;
                    ReleaseChannel();
                    _state = AudioAgentRuntimeState.End;
                    StartPending();
                }

                return;
            }

            _loadRequest = null;

            if (request.CancellationToken.IsCancellationRequested || request.Scope?.IsClosed == true)
            {
                lease.Release();
                CompleteCurrent(AudioPlaybackResult.Canceled);
                StartPending();
                return;
            }

            AudioClip clip = lease.Clip;
            if (_source == null || clip == null)
            {
                lease.Release();
                _module.CompleteRequest(request, AudioPlaybackResult.LoadFailed);
                _request = null;
                _state = AudioAgentRuntimeState.End;
                StartPending();
                return;
            }

            // 资源就绪但作用域仍暂停：继续持有租约，等恢复后再发声
            if (!CanStart(request))
            {
                _audioData = AudioData.Alloc(lease);
                _pendingClip = clip;
                _pendingClipReady = true;
                DeferStart(request);
                return;
            }

            _audioData = AudioData.Alloc(lease);
            StartPlayback(request, clip);
        }

        private void StartPlayback(AudioPlaybackRequest request, AudioClip clip)
        {
            if (request.CancellationToken.IsCancellationRequested || request.Scope?.IsClosed == true)
            {
                CompleteCurrent(AudioPlaybackResult.Canceled);
                StartPending();
                return;
            }
            if (!UpdateTarget(request))
            {
                _module.NotifyTargetLost(request);
                CompleteCurrent(AudioPlaybackResult.TargetLost);
                StartPending();
                return;
            }
            if (_source == null || clip == null)
            {
                CompleteCurrent(AudioPlaybackResult.LoadFailed);
                StartPending();
                return;
            }

            _source.Stop();
            _source.clip = clip;
            _volume = Mathf.Clamp01(request.Volume);
            _source.volume = _volume;
            _source.loop = request.Loop;
            ApplySpatialSettings(request);
            _source.Play();
            _state = AudioAgentRuntimeState.Playing;
            request.State = AudioPlaybackState.Playing;
            _startTime = Time.realtimeSinceStartup;
        }

        private void OnLoadFailed(AudioPlaybackRequest request, string reason)
        {
            if (!ReferenceEquals(request, _request))
            {
                return;
            }

            _loadRequest = null;
            if (!request.IsTerminal)
            {
                Log.Warning($"[Audio] 播放失败：{request.Location}，原因：{reason}");
                _module.CompleteRequest(request, request.CancellationToken.IsCancellationRequested || request.Scope?.IsClosed == true
                    ? AudioPlaybackResult.Canceled : AudioPlaybackResult.LoadFailed);
            }

            _request = null;
            _state = AudioAgentRuntimeState.End;
            StartPending();
        }

        /// <summary>
        /// 结束当前请求（若有），释放资源并进入空闲。
        /// </summary>
        private void CompleteCurrent(AudioPlaybackResult result)
        {
            AudioPlaybackRequest current = _request;
            _request = null;
            ReleaseChannel();
            _state = AudioAgentRuntimeState.End;
            if (current != null)
            {
                _module.CompleteRequest(current, result);
            }
        }

        private void BeginFadeOut(AudioPlaybackResult result, float duration)
        {
            if (_source == null)
            {
                CompleteCurrent(result);
                return;
            }

            _fadeDuration = Mathf.Max(duration, 0.0001f);
            _fadeTimer = _fadeDuration;
            _fadeStartVolume = _source.volume;
            _fadeResult = result;
            _state = AudioAgentRuntimeState.FadingOut;
            if (_request != null)
            {
                _request.State = AudioPlaybackState.FadingOut;
            }
        }

        /// <summary>
        /// 应用本次请求的空间参数快照并同步位置。
        /// </summary>
        private void ApplySpatialSettings(AudioPlaybackRequest request)
        {
            if (_source == null)
            {
                return;
            }

            _source.spatialBlend = request.SpatialBlend;
            _source.rolloffMode = request.RolloffMode;
            _source.minDistance = request.MinDistance;
            _source.maxDistance = request.MaxDistance;
            _source.dopplerLevel = request.DopplerLevel;
            ApplyPosition(request);
        }

        /// <summary>
        /// 按空间模式写入世界位置；模块根或外部根平移后仍处于指定世界坐标。
        /// </summary>
        private void ApplyPosition(AudioPlaybackRequest request)
        {
            if (_transform == null)
            {
                return;
            }

            _transform.localRotation = Quaternion.identity;

            switch (request.SpatialMode)
            {
                case AudioSpatialMode.FollowTarget:
                {
                    Vector3 world = request.FollowTarget != null
                        ? request.FollowTarget.TransformPoint(request.LocalOffset)
                        : request.WorldPosition;
                    request.WorldPosition = world;
                    _transform.position = world;
                    break;
                }
                case AudioSpatialMode.WorldPosition:
                    request.WorldPosition = request.SpawnPosition;
                    _transform.position = request.SpawnPosition;
                    break;
                default:
                    _transform.localPosition = Vector3.zero;
                    break;
            }
        }

        /// <summary>
        /// 跟随位置持续同步与目标有效性检查。
        /// </summary>
        private void SyncSpatial()
        {
            AudioPlaybackRequest request = _request;
            if (request == null || _transform == null)
            {
                return;
            }

            ApplyPosition(request);
        }

        private static bool UpdateTarget(AudioPlaybackRequest request)
        {
            if (request.SpatialMode != AudioSpatialMode.FollowTarget) return true;
            if (request.FollowTarget != null)
            {
                request.WorldPosition = request.FollowTarget.TransformPoint(request.LocalOffset);
                return true;
            }
            if (request.TargetLostPolicy == AudioTargetLostPolicy.KeepLastPosition)
            {
                request.ClearFollowTarget();
                request.SpatialMode = AudioSpatialMode.WorldPosition;
                request.SpawnPosition = request.WorldPosition;
                return true;
            }
            return false;
        }

        private static bool CanStart(AudioPlaybackRequest request) => !request.PausedByUser && !IsScopePaused(request);

        private static bool IsScopePaused(AudioPlaybackRequest request)
        {
            AudioPlaybackScope scope = request.Scope;
            return scope != null && !scope.IsClosed && scope.IsPaused;
        }

        /// <summary>
        /// 清掉通道上的声源与租约，但不改变请求归属。
        /// </summary>
        private void ResetChannel()
        {
            ReleaseChannel();
            _state = AudioAgentRuntimeState.None;
        }

        private void ReleaseChannel()
        {
            if (_loadRequest != null)
            {
                _loadRequest.Cancel();
                _loadRequest = null;
            }

            _pendingClipReady = false;
            _pendingClip = null;

            if (_source != null)
            {
                _source.Stop();
                _source.clip = null;
                _source.loop = false;
                _source.volume = _volume;
                _source.spatialBlend = 0f;
                _source.dopplerLevel = 0f;
            }

            if (_transform != null)
            {
                _transform.localPosition = Vector3.zero;
                _transform.localRotation = Quaternion.identity;
            }

            if (_audioData != null)
            {
                AudioData.DeAlloc(_audioData);
                _audioData = null;
            }
        }
    }
}
