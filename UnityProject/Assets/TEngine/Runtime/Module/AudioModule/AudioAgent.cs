using UnityEngine;
using UnityEngine.Audio;

namespace TEngine
{
    /// <summary>
    /// 音频代理辅助器：只管理一条声源通道。
    /// </summary>
    /// <remarks>
    /// 通道占用状态由 <see cref="AudioAgentRuntimeState"/> 表达；一次播放的参数与终态由 <see cref="AudioPlaybackRequest"/> 持有，
    /// 后续请求不会改写正在加载或播放的请求参数。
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
        /// 是否可作为抢占候选；暂停中的通道不参与隐式抢占。
        /// </summary>
        internal bool IsPreemptible => _state == AudioAgentRuntimeState.Loading
            || _state == AudioAgentRuntimeState.Playing
            || _state == AudioAgentRuntimeState.FadingOut;

        /// <summary>
        /// 本次请求开始时间（真实时间），用于选取最早开始的通道让位。
        /// </summary>
        internal float StartTime => _startTime;

        /// <summary>
        /// 当前通道的声源。
        /// </summary>
        internal AudioSource Source => _source;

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

        private void RefreshSourceSettings()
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
            request.State = AudioPlaybackState.Loading;
            _state = AudioAgentRuntimeState.Loading;
            _startTime = Time.realtimeSinceStartup;

            if (request.CancellationToken.IsCancellationRequested)
            {
                CompleteCurrent(AudioPlaybackResult.Canceled);
                StartPending();
                return;
            }

            AudioClipCache.AcquireRequest loadRequest = _module.ClipCache.Acquire(
                request.Location,
                request.InPool,
                !request.Async,
                lease => OnLoaded(request, lease),
                reason => OnLoadFailed(request, reason));

            // 缓存命中或同步加载时回调会立即执行并已改变请求状态，此时不应保存过期的加载请求
            if (request.State == AudioPlaybackState.Loading)
            {
                _loadRequest = loadRequest;
            }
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
                _module.CompleteRequest(_pending, AudioPlaybackResult.Preempted);
                _pending = null;
            }

            _pending = request;
            request.State = AudioPlaybackState.Pending;

            switch (_state)
            {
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
                case AudioAgentRuntimeState.Loading:
                    // 正在加载：当前请求不再需要，加载完成后再启动待播请求
                    if (_request != null && !_request.IsTerminal)
                    {
                        _module.CompleteRequest(_request, AudioPlaybackResult.Preempted);
                    }

                    break;
                default:
                    // 淡出中：淡出结束后自然启动待播请求
                    break;
            }
        }

        /// <summary>
        /// 停止当前通道。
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

            StopCurrent(fadeout);
            return true;
        }

        /// <summary>
        /// 暂停指定请求。
        /// </summary>
        internal bool PauseRequest(AudioPlaybackRequest request)
        {
            if (!ReferenceEquals(request, _request) || _source == null)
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
            return true;
        }

        /// <summary>
        /// 恢复指定请求。
        /// </summary>
        internal bool UnPauseRequest(AudioPlaybackRequest request)
        {
            if (!ReferenceEquals(request, _request) || _source == null || _state != AudioAgentRuntimeState.Paused)
            {
                return false;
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
        /// 通道轮询。
        /// </summary>
        /// <param name="realElapseSeconds">真实流逝时间；淡出与暂停不依赖逻辑时间。</param>
        internal void Update(float realElapseSeconds)
        {
            if (_source == null)
            {
                return;
            }

            switch (_state)
            {
                case AudioAgentRuntimeState.Playing:
                    if (_request != null && !_request.IsTerminal && !_request.Loop && !_source.isPlaying)
                    {
                        CompleteCurrent(AudioPlaybackResult.NaturalEnd);
                        StartPending();
                    }

                    break;
                case AudioAgentRuntimeState.FadingOut:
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
            ReleaseChannel();
            _state = AudioAgentRuntimeState.Disposed;
            if (current != null)
            {
                _module.CompleteRequest(current, AudioPlaybackResult.Shutdown);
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

        private void BeginFadeOut(AudioPlaybackResult result, float duration)
        {
            if (_source == null)
            {
                CompleteCurrent(result);
                return;
            }

            _fadeDuration = Mathf.Max(duration, 0.0001f);
            _fadeTimer = _fadeDuration;
            _fadeStartVolume = _volume;
            _fadeResult = result;
            _state = AudioAgentRuntimeState.FadingOut;
            if (_request != null)
            {
                _request.State = AudioPlaybackState.FadingOut;
            }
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

            _source.Stop();
            _source.clip = clip;
            _volume = Mathf.Clamp01(request.Volume);
            _source.volume = _volume;
            _source.loop = request.Loop;
            _source.spatialBlend = _category.AudioGroupConfig.SpatialBlend;
            _audioData = AudioData.Alloc(lease);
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
                _module.CompleteRequest(request, AudioPlaybackResult.LoadFailed);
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

            if (_source != null)
            {
                _source.Stop();
                _source.clip = null;
                _source.loop = false;
                _source.volume = _volume;
            }

            if (_audioData != null)
            {
                AudioData.DeAlloc(_audioData);
                _audioData = null;
            }
        }
    }
}
