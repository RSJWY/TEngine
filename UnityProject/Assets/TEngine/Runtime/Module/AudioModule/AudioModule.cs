using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Audio;

namespace TEngine
{
    internal class AudioModule : Module, IAudioModule, IUpdateModule
    {
        public const string MUSIC_VOLUME_NAME = "MusicVolume";
        public const string UI_SOUND_VOLUME_NAME = "UISoundVolume";
        public const string SOUND_VOLUME_NAME = "SoundVolume";
        public const string VOICE_VOLUME_NAME = "VoiceVolume";

        private const float MIN_VOLUME_DB = -80f;
        private const float VOLUME_EPSILON = 0.0001f;
        private const int MAX_PRELOAD_CONCURRENCY = 4;

        private AudioMixer _audioMixer;
        private Transform _instanceRoot;
        private bool _ownsInstanceRoot;
        private AudioGroupConfig[] _sourceGroupConfigs;
        private AudioGroupConfig[] _audioGroupConfigs;

        private readonly AudioCategory[] _audioCategories = new AudioCategory[(int)AudioType.Max];
        private readonly float[] _categoriesVolume = new float[(int)AudioType.Max];
        private readonly bool[] _categoryEnable = new bool[(int)AudioType.Max];
        private readonly Dictionary<long, AudioPlaybackRequest> _liveRequests = new Dictionary<long, AudioPlaybackRequest>();
        private readonly Dictionary<long, AudioPlaybackScope> _scopes = new Dictionary<long, AudioPlaybackScope>();
        private readonly AudioLimitRegistry _limits = new AudioLimitRegistry();
        private readonly List<CompletionNotification> _notifications = new List<CompletionNotification>();
        private readonly List<string> _limitPurgeBuffer = new List<string>();

        private float _userVolume = 1f;
        private bool _userEnable = true;
        private bool _unityAudioDisabled;
        private bool _initialized;
        private bool _acceptingRequests = true;
        private bool _mixerReady;
        private int _lifecycle;
        private int _operationDepth;
        private bool _publishingNotifications;
        private bool _notificationFlushScheduled;
        private long _nextScopeId;

        private int _uiFrame = -1;
        private readonly HashSet<UiSoundKey> _uiDedupKeys = new HashSet<UiSoundKey>();

        private long _statPlayAccepted;
        private long _statPlayRejected;
        private long _statLoadFailures;
        private long _statPreemptions;
        private long _statCancellations;
        private long _statTargetLosses;
        private long _statConcurrencyLimited;
        private long _statCooldownLimited;
        private long _statUiSuppressed;

        private IResourceModule _resourceModule;
        private AudioClipCache _clipCache;

        #region Public Propreties

        /// <summary>
        /// 音频混响器。
        /// </summary>
        public AudioMixer AudioMixer => _audioMixer;

        /// <summary>
        /// 实例化根节点。
        /// </summary>
        public Transform InstanceRoot => _instanceRoot;

        /// <summary>
        /// 当前缓存项数量（只读诊断）。
        /// </summary>
        public int CachedClipCount => _clipCache?.Count ?? 0;

        /// <summary>
        /// 总音量控制（用户真值）。
        /// </summary>
        public float Volume
        {
            get => _userVolume;
            set
            {
                _userVolume = Mathf.Clamp01(value);
                ApplyMasterVolume();
            }
        }

        /// <summary>
        /// 总开关（用户真值）。
        /// </summary>
        public bool Enable
        {
            get => _userEnable;
            set
            {
                _userEnable = value;
                ApplyMasterVolume();
            }
        }

        /// <summary>
        /// 音乐音量。
        /// </summary>
        public float MusicVolume
        {
            get => GetCategoryVolume(AudioType.Music);
            set => SetCategoryVolume(AudioType.Music, value);
        }

        /// <summary>
        /// 音效音量。
        /// </summary>
        public float SoundVolume
        {
            get => GetCategoryVolume(AudioType.Sound);
            set => SetCategoryVolume(AudioType.Sound, value);
        }

        /// <summary>
        /// UI音效音量。
        /// </summary>
        public float UISoundVolume
        {
            get => GetCategoryVolume(AudioType.UISound);
            set => SetCategoryVolume(AudioType.UISound, value);
        }

        /// <summary>
        /// 语音音量。
        /// </summary>
        public float VoiceVolume
        {
            get => GetCategoryVolume(AudioType.Voice);
            set => SetCategoryVolume(AudioType.Voice, value);
        }

        /// <summary>
        /// 音乐开关。
        /// </summary>
        public bool MusicEnable
        {
            get => CategoryEnabled(AudioType.Music);
            set => SetCategoryEnabled(AudioType.Music, value);
        }

        /// <summary>
        /// 音效开关。
        /// </summary>
        public bool SoundEnable
        {
            get => CategoryEnabled(AudioType.Sound);
            set => SetCategoryEnabled(AudioType.Sound, value);
        }

        /// <summary>
        /// UI音效开关。
        /// </summary>
        public bool UISoundEnable
        {
            get => CategoryEnabled(AudioType.UISound);
            set => SetCategoryEnabled(AudioType.UISound, value);
        }

        /// <summary>
        /// 语音开关。
        /// </summary>
        public bool VoiceEnable
        {
            get => CategoryEnabled(AudioType.Voice);
            set => SetCategoryEnabled(AudioType.Voice, value);
        }

        #endregion

        /// <summary>
        /// 音频资源配置缓存。
        /// </summary>
        internal AudioClipCache ClipCache => _clipCache;

        /// <summary>
        /// 是否已初始化。
        /// </summary>
        internal bool Initialized => _initialized;

        /// <summary>
        /// Mixer 是否可用。
        /// </summary>
        internal bool MixerReady => _mixerReady;

        public override void OnInit()
        {
            _resourceModule = ModuleSystem.GetModule<IResourceModule>();
#if UNITY_SERVER && !UNITY_EDITOR
            // DS 构建剥离音频模块，AudioMixer/FindMatchingGroups 不可用，跳过初始化避免崩溃
            // 客户端流程也不应调用 PlaySound/StopSound，DS 下 AudioModule 仅作空桩
            Log.Warning("[AudioModule] Dedicated Server 模式，跳过音频初始化（音频模块被剥离）。");
            return;
#else
            Initialize(Settings.AudioSetting.audioGroupConfigs);
#endif
        }

        public override void Shutdown()
        {
            using (BeginOperation())
            {
                _lifecycle++;
                _acceptingRequests = false;
                CancelAllRequests(AudioPlaybackResult.Shutdown);
                CloseAllScopes(AudioPlaybackResult.Shutdown, true);
                DestroyCategories();
                _clipCache?.ClearAll();
                _limits.Clear();
                ClearUiSoundDedup();
                if (_ownsInstanceRoot && _instanceRoot != null)
                {
                    UnityEngine.Object.Destroy(_instanceRoot.gameObject);
                }

                _instanceRoot = null;
                _ownsInstanceRoot = false;
                _sourceGroupConfigs = null;
                _audioGroupConfigs = null;
                _initialized = false;
                _mixerReady = false;
                _liveRequests.Clear();
            }
        }

        /// <summary>
        /// 初始化音频模块。
        /// </summary>
        /// <param name="audioGroupConfigs">音频轨道组配置。</param>
        /// <param name="instanceRoot">实例化根节点；外部传入的根节点不会被销毁。</param>
        /// <param name="audioMixer">音频混响器。</param>
        /// <exception cref="GameFrameworkException">配置非法，或模块已经初始化（此时应调用 Restart）。</exception>
        public void Initialize(AudioGroupConfig[] audioGroupConfigs, Transform instanceRoot = null, AudioMixer audioMixer = null)
        {
            if (_initialized)
            {
                throw new GameFrameworkException("[Audio] 音频模块已经初始化，如需重建请调用 Restart()。");
            }

            using (BeginOperation())
            {
                InitializeInternal(audioGroupConfigs, instanceRoot, audioMixer, true, false);
            }
        }

        /// <summary>
        /// 重启音频模块。
        /// </summary>
        public void Restart()
        {
            using (BeginOperation())
            {
                if (!_initialized || _sourceGroupConfigs == null)
                {
                    Log.Warning("[Audio] 音频模块尚未初始化，Restart 被忽略。");
                    return;
                }

                _lifecycle++;
                _acceptingRequests = false;

                // 先推进生命周期并完成内部拆除，再让外部等待者看到终态
                CancelAllRequests(AudioPlaybackResult.Preempted);
                CloseAllScopes(AudioPlaybackResult.Canceled, true);
                StopAllChannels();
                DestroyCategories();
                _clipCache?.CleanRetention();
                _clipCache?.ClearAll();
                _limits.Clear();
                ClearUiSoundDedup();

                AudioGroupConfig[] source = _sourceGroupConfigs;
                Transform root = _instanceRoot;
                AudioMixer mixer = _audioMixer;

                // 用户音量与开关属于用户真值，重启后按当前值恢复输出，不回落配置默认值
                InitializeInternal(source, root, mixer, false, true);
                _acceptingRequests = true;
            }
        }

        #region 播放入口

        /// <summary>
        /// 播放，如果超过最大发声数按分类策略让位。
        /// </summary>
        public AudioPlaybackHandle Play(AudioType type, string location, bool bLoop = false, float volume = 1.0f,
            bool bAsync = true, bool bInPool = false, CancellationToken cancellationToken = default,
            AudioPlaybackScope scope = null, AudioConcurrencyOptions? concurrencyOptions = null)
        {
            return PlayInternal(type, location, bLoop, volume, bAsync, bInPool, cancellationToken,
                AudioSpatialMode.Default, Vector3.zero, null, Vector3.zero, AudioTargetLostPolicy.Stop,
                null, concurrencyOptions, null, scope);
        }

        /// <summary>
        /// 显式 2D 播放。
        /// </summary>
        public AudioPlaybackHandle Play2D(AudioType type, string location, bool bLoop = false, float volume = 1.0f,
            bool bAsync = true, bool bInPool = false, AudioSpatialOptions? spatialOptions = null,
            CancellationToken cancellationToken = default, AudioPlaybackScope scope = null,
            AudioConcurrencyOptions? concurrencyOptions = null)
        {
            return PlayInternal(type, location, bLoop, volume, bAsync, bInPool, cancellationToken,
                AudioSpatialMode.TwoD, Vector3.zero, null, Vector3.zero, AudioTargetLostPolicy.Stop,
                spatialOptions, concurrencyOptions, null, scope);
        }

        /// <summary>
        /// 定点 3D 播放。
        /// </summary>
        public AudioPlaybackHandle PlayAt(AudioType type, string location, Vector3 worldPosition, bool bLoop = false,
            float volume = 1.0f, bool bAsync = true, bool bInPool = false, AudioSpatialOptions? spatialOptions = null,
            CancellationToken cancellationToken = default, AudioPlaybackScope scope = null,
            AudioConcurrencyOptions? concurrencyOptions = null)
        {
            return PlayInternal(type, location, bLoop, volume, bAsync, bInPool, cancellationToken,
                AudioSpatialMode.WorldPosition, worldPosition, null, Vector3.zero, AudioTargetLostPolicy.Stop,
                spatialOptions, concurrencyOptions, null, scope);
        }

        /// <summary>
        /// 跟随 3D 播放。
        /// </summary>
        public AudioPlaybackHandle PlayFollow(AudioType type, string location, Transform target, Vector3 localOffset,
            bool bLoop = false, float volume = 1.0f, bool bAsync = true, bool bInPool = false,
            AudioTargetLostPolicy targetLostPolicy = AudioTargetLostPolicy.Stop,
            AudioSpatialOptions? spatialOptions = null, CancellationToken cancellationToken = default,
            AudioPlaybackScope scope = null, AudioConcurrencyOptions? concurrencyOptions = null)
        {
            return PlayInternal(type, location, bLoop, volume, bAsync, bInPool, cancellationToken,
                AudioSpatialMode.FollowTarget, Vector3.zero, target, localOffset, targetLostPolicy,
                spatialOptions, concurrencyOptions, null, scope);
        }

        /// <summary>
        /// 使用预设播放：空间模式取预设默认值。
        /// </summary>
        public AudioPlaybackHandle Play(AudioPreset preset, float? volume = null, bool? bLoop = null, bool? bInPool = null,
            AudioSpatialOptions? spatialOptions = null, AudioConcurrencyOptions? concurrencyOptions = null,
            CancellationToken cancellationToken = default, AudioPlaybackScope scope = null)
        {
            if (!TryResolvePreset(preset, volume, bLoop, bInPool, spatialOptions, concurrencyOptions,
                    out AudioPresetPlaybackArgs args))
            {
                return null;
            }

            if (args.SpatialMode == AudioSpatialMode.WorldPosition || args.SpatialMode == AudioSpatialMode.FollowTarget)
            {
                Log.Warning($"[Audio] 预设 {args.PresetId} 需要位置或目标，请使用 PlayAt/PlayFollow。");
                return null;
            }

            return PlayInternal(args.AudioType, args.Location, args.Loop, args.Volume, args.Async, args.InPool,
                cancellationToken, args.SpatialMode, Vector3.zero, null, Vector3.zero, AudioTargetLostPolicy.Stop,
                args.SpatialOptions, args.ConcurrencyOptions, args.PresetId, scope);
        }

        /// <summary>
        /// 使用预设做显式 2D 播放。
        /// </summary>
        public AudioPlaybackHandle Play2D(AudioPreset preset, float? volume = null, bool? bLoop = null, bool? bInPool = null,
            AudioSpatialOptions? spatialOptions = null, AudioConcurrencyOptions? concurrencyOptions = null,
            CancellationToken cancellationToken = default, AudioPlaybackScope scope = null)
        {
            if (!TryResolvePreset(preset, volume, bLoop, bInPool, spatialOptions, concurrencyOptions,
                    out AudioPresetPlaybackArgs args))
            {
                return null;
            }

            return PlayInternal(args.AudioType, args.Location, args.Loop, args.Volume, args.Async, args.InPool,
                cancellationToken, AudioSpatialMode.TwoD, Vector3.zero, null, Vector3.zero, AudioTargetLostPolicy.Stop,
                args.SpatialOptions, args.ConcurrencyOptions, args.PresetId, scope);
        }

        /// <summary>
        /// 使用预设做定点 3D 播放。
        /// </summary>
        public AudioPlaybackHandle PlayAt(AudioPreset preset, Vector3 worldPosition, float? volume = null, bool? bLoop = null,
            bool? bInPool = null, AudioSpatialOptions? spatialOptions = null,
            AudioConcurrencyOptions? concurrencyOptions = null, CancellationToken cancellationToken = default,
            AudioPlaybackScope scope = null)
        {
            if (!TryResolvePreset(preset, volume, bLoop, bInPool, spatialOptions, concurrencyOptions,
                    out AudioPresetPlaybackArgs args))
            {
                return null;
            }

            return PlayInternal(args.AudioType, args.Location, args.Loop, args.Volume, args.Async, args.InPool,
                cancellationToken, AudioSpatialMode.WorldPosition, worldPosition, null, Vector3.zero,
                AudioTargetLostPolicy.Stop, args.SpatialOptions, args.ConcurrencyOptions, args.PresetId, scope);
        }

        /// <summary>
        /// 使用预设做跟随 3D 播放。
        /// </summary>
        public AudioPlaybackHandle PlayFollow(AudioPreset preset, Transform target, Vector3 localOffset,
            AudioTargetLostPolicy targetLostPolicy = AudioTargetLostPolicy.Stop, float? volume = null, bool? bLoop = null,
            bool? bInPool = null, AudioSpatialOptions? spatialOptions = null,
            AudioConcurrencyOptions? concurrencyOptions = null, CancellationToken cancellationToken = default,
            AudioPlaybackScope scope = null)
        {
            if (!TryResolvePreset(preset, volume, bLoop, bInPool, spatialOptions, concurrencyOptions,
                    out AudioPresetPlaybackArgs args))
            {
                return null;
            }

            return PlayInternal(args.AudioType, args.Location, args.Loop, args.Volume, args.Async, args.InPool,
                cancellationToken, AudioSpatialMode.FollowTarget, Vector3.zero, target, localOffset, targetLostPolicy,
                args.SpatialOptions, args.ConcurrencyOptions, args.PresetId, scope);
        }

        /// <summary>
        /// UI 点击音效专用入口：固定非循环、异步、允许缓存，并按规范资源键与音量做同帧去重。
        /// </summary>
        public bool PlayUiSound(string location, float volume = 1.0f)
        {
            using (BeginOperation())
            {
                if (!CheckPlayable(location, true))
                {
                    return false;
                }

                if (!TryEnterUiDedup(location, volume))
                {
                    _statUiSuppressed++;
                    return false;
                }

                AudioPlaybackHandle handle = PlayInternal(AudioType.UISound, location, false, volume, true, true,
                    default, AudioSpatialMode.TwoD, Vector3.zero, null, Vector3.zero, AudioTargetLostPolicy.Stop,
                    null, null, null, null);

                if (handle == null || (handle.Result != AudioPlaybackResult.None && handle.Result != AudioPlaybackResult.NaturalEnd))
                {
                    // 未能提交的调用不占去重名额，允许同帧后续调用重试
                    RemoveUiDedup(location, volume);
                    return false;
                }

                return true;
            }
        }

        /// <summary>
        /// 创建播放作用域。
        /// </summary>
        public AudioPlaybackScope CreateScope(string name = null, CancellationToken lifetimeToken = default)
        {
            using (BeginOperation())
            {
                if (!_initialized || !_acceptingRequests)
                {
                    Log.Warning("[Audio] 音频模块尚未初始化，无法创建播放作用域。");
                    return null;
                }

                AudioPlaybackScope scope = new AudioPlaybackScope(this, ++_nextScopeId, name, lifetimeToken);
                if (scope.IsClosed)
                {
                    // 生命周期令牌已取消：作用域创建即关闭，不登记
                    return scope;
                }

                _scopes[scope.Id] = scope;
                return scope;
            }
        }

        #endregion

        /// <summary>
        /// 停止某类声音播放。
        /// </summary>
        public void Stop(AudioType type, bool fadeout)
        {
            if (type < AudioType.Sound || type >= AudioType.Max)
            {
                return;
            }

            using (BeginOperation())
            {
                _audioCategories[(int)type]?.Stop(fadeout);
            }
        }

        /// <summary>
        /// 停止所有声音。
        /// </summary>
        public void StopAll(bool fadeout)
        {
            using (BeginOperation())
            {
                for (int i = 0; i < (int)AudioType.Max; i++)
                {
                    _audioCategories[i]?.Stop(fadeout);
                }
            }
        }

        /// <summary>
        /// 预加载音频并保留缓存。
        /// </summary>
        public UniTask<bool> PreloadAsync(string location, CancellationToken cancellationToken = default)
        {
            if (!_initialized || !_acceptingRequests || _clipCache == null || string.IsNullOrEmpty(location))
            {
                return UniTask.FromResult(false);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromResult(false);
            }

            int lifecycle = _lifecycle;
            UniTaskCompletionSource<bool> completion = new UniTaskCompletionSource<bool>();
            AudioClipCache.AcquireRequest request = _clipCache.Acquire(location, true, false,
                lease =>
                {
                    lease.Release();
                    completion.TrySetResult(!cancellationToken.IsCancellationRequested && lifecycle == _lifecycle && _acceptingRequests);
                },
                reason =>
                {
                    _statLoadFailures++;
                    Log.Warning($"[Audio] 预加载失败：{location}，原因：{reason}");
                    completion.TrySetResult(false);
                }, () => cancellationToken.IsCancellationRequested || lifecycle != _lifecycle || !_acceptingRequests);

            if (request == null)
            {
                return completion.Task;
            }

            return WaitForPreloadAsync(completion.Task, completion, request, cancellationToken);
        }

        /// <summary>
        /// 批量预加载音频并保留缓存：按规范键去重，使用有上限的并发。
        /// </summary>
        public UniTask<int> PreloadAsync(IReadOnlyList<string> locations, CancellationToken cancellationToken = default)
        {
            return PreloadBatchAsync(locations, cancellationToken);
        }

        /// <summary>
        /// 将部分AudioClip从对象池移出（只解除缓存保留，正在播放的租约继续有效）。
        /// </summary>
        public void RemoveClipFromPool(List<string> list)
        {
            if (list == null || _clipCache == null)
            {
                return;
            }

            using (BeginOperation())
            {
                for (int i = 0; i < list.Count; i++)
                {
                    _clipCache.SetRetained(list[i], false);
                }
            }
        }

        /// <summary>
        /// 清空AudioClip的对象池（只解除缓存保留，正在播放的租约继续有效）。
        /// </summary>
        public void CleanSoundPool()
        {
            using (BeginOperation())
            {
                _clipCache?.CleanRetention();
            }
        }

        /// <summary>
        /// 获取分类的配置默认音量。
        /// </summary>
        public float GetCategoryDefaultVolume(AudioType type)
        {
            AudioGroupConfig config = FindConfig(type);
            return config == null ? 1f : Mathf.Clamp01(config.Volume);
        }

        /// <summary>
        /// 获取分类的配置默认开关。
        /// </summary>
        public bool GetCategoryDefaultEnable(AudioType type)
        {
            AudioGroupConfig config = FindConfig(type);
            return config == null || !config.Mute;
        }

        /// <summary>
        /// 音频模块轮询：取消收尾、淡出与空间同步都按真实时间推进。
        /// </summary>
        /// <param name="elapseSeconds">逻辑流逝时间，以秒为单位。</param>
        /// <param name="realElapseSeconds">真实流逝时间，以秒为单位。</param>
        public void Update(float elapseSeconds, float realElapseSeconds)
        {
            using (BeginOperation())
            {
                CheckCancellations();

                for (int i = 0; i < _audioCategories.Length; i++)
                {
                    _audioCategories[i]?.Update(realElapseSeconds);
                }

                PurgeLimitStates(realElapseSeconds);
            }
        }

        #region 请求身份

        /// <summary>
        /// 请求是否仍属于当前生命周期且未结束。
        /// </summary>
        internal bool IsRequestAlive(AudioPlaybackRequest request)
        {
            return request != null
                && !request.IsTerminal
                && request.Generation == _lifecycle
                && request.Registered;
        }

        /// <summary>
        /// 查询请求状态。
        /// </summary>
        internal AudioPlaybackState GetRequestState(AudioPlaybackRequest request)
        {
            return request == null ? AudioPlaybackState.None : request.State;
        }

        /// <summary>
        /// 按请求身份停止播放。
        /// </summary>
        internal bool StopRequest(AudioPlaybackRequest request, bool fadeout)
        {
            if (!IsRequestAlive(request))
            {
                return false;
            }

            using (BeginOperation())
            {
                AudioAgent channel = request.Channel;
                return channel != null && channel.StopRequest(request, fadeout);
            }
        }

        /// <summary>
        /// 按请求身份暂停播放。
        /// </summary>
        internal bool PauseRequest(AudioPlaybackRequest request)
        {
            if (!IsRequestAlive(request))
            {
                return false;
            }

            using (BeginOperation())
            {
                AudioAgent channel = request.Channel;
                return channel != null && channel.PauseRequest(request);
            }
        }

        /// <summary>
        /// 按请求身份恢复播放；作用域仍暂停时不会真正恢复。
        /// </summary>
        internal bool UnPauseRequest(AudioPlaybackRequest request)
        {
            if (!IsRequestAlive(request))
            {
                return false;
            }

            using (BeginOperation())
            {
                AudioAgent channel = request.Channel;
                return channel != null && channel.UnPauseRequest(request);
            }
        }

        /// <summary>
        /// 等待请求结束；等待本身不取消播放。
        /// </summary>
        internal UniTask<AudioPlaybackResult> WaitForCompletionAsync(AudioPlaybackRequest request)
        {
            if (request == null)
            {
                return UniTask.FromResult(AudioPlaybackResult.None);
            }

            if (request.IsTerminal)
            {
                return UniTask.FromResult(request.Result);
            }

            if (request.CompletionSource == null)
            {
                request.CompletionSource = new UniTaskCompletionSource<AudioPlaybackResult>();
            }

            return request.CompletionSource.Task;
        }

        /// <summary>
        /// 等待请求结束，并允许单独取消本次等待。
        /// </summary>
        /// <remarks>等待令牌只结束等待，不调用 Stop、不修改播放结果，也不影响其他等待者。</remarks>
        internal UniTask<AudioPlaybackResult> WaitForCompletionAsync(AudioPlaybackRequest request, CancellationToken cancellationToken)
        {
            UniTask<AudioPlaybackResult> completion = WaitForCompletionAsync(request);
            return cancellationToken.CanBeCanceled ? completion.AttachExternalCancellation(cancellationToken) : completion;
        }

        /// <summary>
        /// 记录目标丢失的计数（供诊断与统一口径）。
        /// </summary>
        /// <param name="request">发生目标丢失的请求。</param>
        internal void NotifyTargetLost(AudioPlaybackRequest request)
        {
            _statTargetLosses++;
            Log.Warning($"[Audio] 跟随目标已失效，按策略停止：{request?.Location}。");
        }

        /// <summary>
        /// 结束请求：每个请求只会结束一次，并在状态与资源归属更新后登记完成通知。
        /// </summary>
        internal void CompleteRequest(AudioPlaybackRequest request, AudioPlaybackResult result)
        {
            if (request == null || request.IsTerminal)
            {
                return;
            }

            request.Result = result;
            request.State = AudioPlaybackState.Finished;
            request.Channel = null;

            if (result == AudioPlaybackResult.Preempted)
            {
                _statPreemptions++;
            }
            else if (result == AudioPlaybackResult.LoadFailed)
            {
                _statLoadFailures++;
            }

            if (request.Registered)
            {
                request.Registered = false;
                _liveRequests.Remove(request.Id);
            }

            AudioPlaybackScope scope = request.Scope;
            if (scope != null)
            {
                scope.RemoveMember(request);
            }

            _limits.RecordTerminal(request);
            request.ReleaseBindings();

            if (request.CompletionSource != null)
            {
                _notifications.Add(new CompletionNotification(request.CompletionSource, result));
            }
        }

        private void CancelAllRequests(AudioPlaybackResult result)
        {
            if (_liveRequests.Count == 0)
            {
                return;
            }

            List<AudioPlaybackRequest> snapshot = ListPool<AudioPlaybackRequest>.Get();
            snapshot.AddRange(_liveRequests.Values);
            for (int i = 0; i < snapshot.Count; i++)
            {
                AudioPlaybackRequest request = snapshot[i];
                if (request != null && !request.IsTerminal)
                {
                    CompleteRequest(request, result);
                }
            }

            ListPool<AudioPlaybackRequest>.Recycle(snapshot);
        }

        private void CheckCancellations()
        {
            List<AudioPlaybackScope> scopes = ListPool<AudioPlaybackScope>.Get();
            scopes.AddRange(_scopes.Values);
            for (int i = 0; i < scopes.Count; i++)
            {
                if (scopes[i].LifetimeCanceled)
                {
                    CloseScope(scopes[i], AudioPlaybackResult.Canceled);
                }
            }
            ListPool<AudioPlaybackScope>.Recycle(scopes);

            if (_liveRequests.Count == 0)
            {
                return;
            }

            List<AudioPlaybackRequest> targets = ListPool<AudioPlaybackRequest>.Get();
            foreach (KeyValuePair<long, AudioPlaybackRequest> pair in _liveRequests)
            {
                AudioPlaybackRequest request = pair.Value;
                if (request != null && !request.IsTerminal && request.CancellationToken.IsCancellationRequested)
                {
                    targets.Add(request);
                }
            }

            for (int i = 0; i < targets.Count; i++)
            {
                AudioPlaybackRequest request = targets[i];
                _statCancellations++;
                AudioAgent channel = request.Channel;
                if (channel != null)
                {
                    channel.CancelRequest(request);
                }
                else
                {
                    CompleteRequest(request, AudioPlaybackResult.Canceled);
                }
            }

            ListPool<AudioPlaybackRequest>.Recycle(targets);
        }

        #endregion

        #region 完成通知

        /// <summary>
        /// 进入一次音频操作；最外层退出时才发布完成通知。
        /// </summary>
        internal AudioOperationToken BeginOperation()
        {
            _operationDepth++;
            return new AudioOperationToken(this);
        }

        private void EndOperation()
        {
            if (_operationDepth <= 0)
            {
                _operationDepth = 0;
                return;
            }

            _operationDepth--;
            if (_operationDepth == 0)
            {
                FlushNotifications();
            }
        }

        private void FlushNotifications()
        {
            if (_publishingNotifications || _notifications.Count == 0)
            {
                return;
            }

            _publishingNotifications = true;
            try
            {
                // 一次发布只处理进入本批次时已有的通知；回调产生的新通知留到下一批
                int count = _notifications.Count;
                List<CompletionNotification> batch = ListPool<CompletionNotification>.Get();
                try
                {
                    batch.AddRange(_notifications);
                    _notifications.Clear();
                    for (int i = 0; i < count; i++)
                    {
                        CompletionNotification notification = batch[i];
                        notification.Source?.TrySetResult(notification.Result);
                    }
                }
                finally
                {
                    ListPool<CompletionNotification>.Recycle(batch);
                }
            }
            finally
            {
                _publishingNotifications = false;
                if (_notifications.Count > 0 && !_notificationFlushScheduled)
                {
                    // 即使回调关闭了模块，也由 PlayerLoop 交付剩余通知，避免依赖已停用的模块 Update。
                    _notificationFlushScheduled = true;
                    PlayerLoopHelper.AddContinuation(PlayerLoopTiming.Update, FlushScheduledNotifications);
                }
            }
        }

        private void FlushScheduledNotifications()
        {
            _notificationFlushScheduled = false;
            FlushNotifications();
        }

        #endregion

        #region 播放作用域

        /// <summary>
        /// 应用作用域的暂停门禁。
        /// </summary>
        /// <param name="scope">作用域。</param>
        /// <param name="paused">是否暂停。</param>
        internal void ApplyScopePause(AudioPlaybackScope scope, bool paused)
        {
            if (scope == null)
            {
                return;
            }

            using (BeginOperation())
            {
                for (int i = 0; i < _audioCategories.Length; i++)
                {
                    _audioCategories[i]?.ApplyScopePause(scope, paused);
                }
            }
        }

        /// <summary>
        /// 停止作用域内当前已有的成员；作用域仍然有效。
        /// </summary>
        /// <param name="scope">作用域。</param>
        /// <param name="fadeout">是否淡出。</param>
        /// <returns>本次作用到的成员数量。</returns>
        internal int StopScopeMembers(AudioPlaybackScope scope, bool fadeout)
        {
            if (scope == null)
            {
                return 0;
            }

            using (BeginOperation())
            {
                AudioPlaybackRequest[] members = scope.CopyMembers();
                // 先清待播，避免停止当前请求时把同批次待播短暂启动。
                Array.Sort(members, (a, b) => IsQueuedRequest(a).CompareTo(IsQueuedRequest(b)));
                int stopped = 0;
                for (int i = 0; i < members.Length; i++)
                {
                    AudioPlaybackRequest request = members[i];
                    if (request == null || request.IsTerminal)
                    {
                        continue;
                    }

                    AudioAgent channel = request.Channel;
                    if (channel != null && channel.StopRequest(request, fadeout))
                    {
                        stopped++;
                    }
                }

                return stopped;
            }
        }

        /// <summary>
        /// 关闭作用域：立即终止全部成员与待播并拒绝后续请求。
        /// </summary>
        /// <param name="scope">作用域。</param>
        /// <param name="result">成员结束原因。</param>
        internal void CloseScope(AudioPlaybackScope scope, AudioPlaybackResult result)
        {
            if (scope == null)
            {
                return;
            }

            using (BeginOperation())
            {
                AudioPlaybackRequest[] members = scope.CopyMembers();
                Array.Sort(members, (a, b) => IsQueuedRequest(a).CompareTo(IsQueuedRequest(b)));
                for (int i = 0; i < members.Length; i++)
                {
                    AudioPlaybackRequest request = members[i];
                    if (request == null || request.IsTerminal)
                    {
                        continue;
                    }

                    AudioAgent channel = request.Channel;
                    if (channel == null)
                    {
                        CompleteRequest(request, result);
                        continue;
                    }

                    if (result == AudioPlaybackResult.Canceled)
                    {
                        channel.CancelRequest(request);
                    }
                    else
                    {
                        channel.StopRequest(request, false);
                    }
                }

                scope.CloseFromModule();
                _scopes.Remove(scope.Id);
            }
        }

        private void CloseAllScopes(AudioPlaybackResult result, bool closeScopeObjects)
        {
            if (_scopes.Count == 0)
            {
                return;
            }

            List<AudioPlaybackScope> scopes = ListPool<AudioPlaybackScope>.Get();
            scopes.AddRange(_scopes.Values);
            _scopes.Clear();
            for (int i = 0; i < scopes.Count; i++)
            {
                AudioPlaybackScope scope = scopes[i];
                if (scope == null)
                {
                    continue;
                }

                if (closeScopeObjects)
                {
                    scope.CloseFromModule();
                }
            }

            ListPool<AudioPlaybackScope>.Recycle(scopes);
        }

        private static int IsQueuedRequest(AudioPlaybackRequest request) =>
            request != null && ReferenceEquals(request.Channel?.PendingRequest, request) ? 0 : 1;

        #endregion

        #region 并发与冷却

        private void PurgeLimitStates(float realElapseSeconds)
        {
            if (_limits.Count == 0)
            {
                return;
            }

            _limits.Purge(Time.realtimeSinceStartup, _limitPurgeBuffer);
        }

        #endregion

        #region 音量与开关

        /// <summary>
        /// 分类是否启用（内部真值，供 AudioCategory 代理）。
        /// </summary>
        internal bool CategoryEnabled(AudioType type)
        {
            return type >= AudioType.Sound && type < AudioType.Max && _categoryEnable[(int)type];
        }

        /// <summary>
        /// 设置分类开关（内部真值，供 AudioCategory 代理）。
        /// </summary>
        internal void SetCategoryEnabled(AudioType type, bool enabled)
        {
            if (type < AudioType.Sound || type >= AudioType.Max)
            {
                return;
            }

            _categoryEnable[(int)type] = enabled;
            ApplyCategoryVolume(type);
        }

        private float GetCategoryVolume(AudioType type)
        {
            return type >= AudioType.Sound && type < AudioType.Max ? _categoriesVolume[(int)type] : 0f;
        }

        private void SetCategoryVolume(AudioType type, float volume)
        {
            if (type < AudioType.Sound || type >= AudioType.Max)
            {
                return;
            }

            _categoriesVolume[(int)type] = Mathf.Clamp01(volume);
            ApplyCategoryVolume(type);
        }

        private void ApplyMasterVolume()
        {
            if (_unityAudioDisabled)
            {
                return;
            }

            AudioListener.volume = _userEnable ? _userVolume : 0f;
        }

        private void ApplyCategoryVolume(AudioType type)
        {
            if (_unityAudioDisabled || _audioMixer == null)
            {
                return;
            }

            string parameterName = GetVolumeParameterName(type);
            if (string.IsNullOrEmpty(parameterName))
            {
                return;
            }

            float volume = _categoryEnable[(int)type] ? _categoriesVolume[(int)type] : 0f;
            float decibel = volume <= VOLUME_EPSILON ? MIN_VOLUME_DB : Mathf.Log10(volume) * 20f;
            if (!_audioMixer.SetFloat(parameterName, decibel))
            {
                Log.Warning($"[Audio] AudioMixer 缺少参数：{parameterName}（分类 {type}），分类音量未能应用。");
            }
        }

        private void ApplyAll()
        {
            ApplyMasterVolume();
            for (int i = 0; i < (int)AudioType.Max; i++)
            {
                ApplyCategoryVolume((AudioType)i);
            }
        }

        private static string GetVolumeParameterName(AudioType type)
        {
            switch (type)
            {
                case AudioType.Music:
                    return MUSIC_VOLUME_NAME;
                case AudioType.Sound:
                    return SOUND_VOLUME_NAME;
                case AudioType.UISound:
                    return UI_SOUND_VOLUME_NAME;
                case AudioType.Voice:
                    return VOICE_VOLUME_NAME;
                default:
                    return null;
            }
        }

        #endregion

        #region 初始化与销毁

        private void InitializeInternal(AudioGroupConfig[] audioGroupConfigs, Transform instanceRoot, AudioMixer audioMixer,
            bool applyConfigDefaults, bool isRestart)
        {
            if (audioGroupConfigs == null)
            {
                throw new GameFrameworkException("AudioGroupConfig[] is invalid.");
            }

            if (instanceRoot != null)
            {
                // 只有真正接收调用方传入的新根时才标记为外部所有；Restart 复用自己的根时保持原有归属
                bool sameRoot = ReferenceEquals(instanceRoot, _instanceRoot);
                _instanceRoot = instanceRoot;
                if (!sameRoot)
                {
                    _ownsInstanceRoot = false;
                }
            }

            _sourceGroupConfigs = audioGroupConfigs;
            AudioGroupConfig[] runtimeConfigs = BuildRuntimeConfigs(audioGroupConfigs);

            if (_resourceModule == null)
            {
                _resourceModule = ModuleSystem.GetModule<IResourceModule>();
            }

            if (_clipCache == null)
            {
                _clipCache = new AudioClipCache(_resourceModule);
            }

            if (audioMixer != null)
            {
                _audioMixer = audioMixer;
            }

            if (_audioMixer == null)
            {
                _audioMixer = Resources.Load<AudioMixer>("AudioMixer");
            }

            _mixerReady = _audioMixer != null;
            if (!_mixerReady)
            {
                Log.Error("[Audio] 未找到 Resources/AudioMixer，音频模块处于不可播放状态（分类音量与开关无法写入混响器）。");
            }

            ResolveUnityAudioDisabled();

            if (_mixerReady)
            {
                for (int i = 0; i < (int)AudioType.Max; i++)
                {
                    string groupName = ((AudioType)i).ToString();
                    AudioMixerGroup[] groups = _audioMixer.FindMatchingGroups("Master/" + groupName);
                    if (!Array.Exists(groups, group => group != null && group.name == groupName))
                    {
                        throw new GameFrameworkException($"AudioMixer 缺少必需分类组 Master/{groupName}。");
                    }
                }
            }

            bool createdRoot = false;
            if (_instanceRoot == null)
            {
                GameObject root = new GameObject("[AudioModule Instances]");
                root.transform.localScale = Vector3.one;
                UnityEngine.Object.DontDestroyOnLoad(root);
                _instanceRoot = root.transform;
                _ownsInstanceRoot = true;
                createdRoot = true;
            }

            bool[] created = new bool[(int)AudioType.Max];
            try
            {
                if (_mixerReady && !HasRequiredMixerParameters(_audioMixer))
                {
                    throw new GameFrameworkException("AudioMixer 缺少必需的分类音量参数，模块无法按开关静音。");
                }

                _audioGroupConfigs = runtimeConfigs;

                for (int index = 0; index < (int)AudioType.Max; index++)
                {
                    AudioType audioType = (AudioType)index;
                    AudioGroupConfig audioGroupConfig = runtimeConfigs[index];
                    if (audioGroupConfig == null)
                    {
                        throw new GameFrameworkException($"音频配置缺少分类 {audioType}。");
                    }

                    _audioCategories[index] = new AudioCategory(this, audioGroupConfig.AgentHelperCount, _audioMixer, audioGroupConfig);
                    created[index] = true;

                    if (applyConfigDefaults)
                    {
                        _categoriesVolume[index] = Mathf.Clamp01(audioGroupConfig.Volume);
                        _categoryEnable[index] = !audioGroupConfig.Mute;
                    }
                }

                _initialized = true;
                _acceptingRequests = true;
            }
            catch (Exception)
            {
                for (int i = 0; i < created.Length; i++)
                {
                    if (created[i] && _audioCategories[i] != null)
                    {
                        _audioCategories[i].Destroy();
                        _audioCategories[i] = null;
                    }
                }

                _audioGroupConfigs = null;
                _initialized = false;

                if (createdRoot && _instanceRoot != null)
                {
                    UnityEngine.Object.Destroy(_instanceRoot.gameObject);
                    _instanceRoot = null;
                    _ownsInstanceRoot = false;
                }

                throw;
            }

            ApplyAll();

            if (isRestart)
            {
                Log.Info("[Audio] 音频模块已重启。");
            }
        }

        private static AudioGroupConfig[] BuildRuntimeConfigs(AudioGroupConfig[] source)
        {
            AudioGroupConfig[] runtime = new AudioGroupConfig[(int)AudioType.Max];
            for (int index = 0; index < (int)AudioType.Max; index++)
            {
                AudioType audioType = (AudioType)index;
                AudioGroupConfig found = null;
                int matched = 0;
                for (int i = 0; i < source.Length; i++)
                {
                    if (source[i] != null && source[i].AudioType == audioType)
                    {
                        matched++;
                        if (found == null)
                        {
                            found = source[i];
                        }
                    }
                }

                if (found == null)
                {
                    throw new GameFrameworkException($"音频配置缺少分类 {audioType}。");
                }

                if (matched > 1)
                {
                    throw new GameFrameworkException($"音频配置存在重复分类 {audioType}（{matched} 项），无法确定使用哪一项。");
                }

                if (found.AgentHelperCount <= 0)
                {
                    throw new GameFrameworkException($"音频分类 {audioType} 的 AgentHelperCount 必须大于 0。");
                }

                if (!IsFinite(found.SpatialBlend))
                {
                    throw new GameFrameworkException($"音频分类 {audioType} 的 SpatialBlend 不是有限数值。");
                }
                if (!IsFinite(found.Volume) || !IsFinite(found.minDistance) || !IsFinite(found.maxDistance))
                {
                    throw new GameFrameworkException($"音频分类 {audioType} 的音量/距离不是有限数值。");
                }

                AudioGroupConfig copy = found.CreateRuntimeCopy();
                copy.ValidateDistance(audioType);
                runtime[index] = copy;
            }

            return runtime;
        }

        private static bool HasRequiredMixerParameters(AudioMixer mixer)
        {
            if (mixer == null)
            {
                return false;
            }

            float ignored;
            return mixer.GetFloat(MUSIC_VOLUME_NAME, out ignored)
                && mixer.GetFloat(SOUND_VOLUME_NAME, out ignored)
                && mixer.GetFloat(UI_SOUND_VOLUME_NAME, out ignored)
                && mixer.GetFloat(VOICE_VOLUME_NAME, out ignored);
        }

        private void ResolveUnityAudioDisabled()
        {
#if UNITY_EDITOR
            try
            {
                TypeInfo typeInfo = typeof(AudioSettings).GetTypeInfo();
                PropertyInfo propertyInfo = typeInfo.GetDeclaredProperty("unityAudioDisabled");
                if (propertyInfo != null)
                {
                    _unityAudioDisabled = (bool)propertyInfo.GetValue(null);
                }
            }
            catch (Exception e)
            {
                Log.Error(e.ToString());
            }
#endif
        }

        private static AudioGroupConfig FindConfig(AudioType audioType, AudioGroupConfig[] audioGroupConfigs = null)
        {
            if (audioGroupConfigs == null)
            {
                return null;
            }

            for (int i = 0; i < audioGroupConfigs.Length; i++)
            {
                if (audioGroupConfigs[i] != null && audioGroupConfigs[i].AudioType == audioType)
                {
                    return audioGroupConfigs[i];
                }
            }

            return null;
        }

        private AudioGroupConfig FindConfig(AudioType audioType)
        {
            if (_audioGroupConfigs != null && (int)audioType >= 0 && (int)audioType < _audioGroupConfigs.Length)
            {
                return _audioGroupConfigs[(int)audioType];
            }

            return FindConfig(audioType, _sourceGroupConfigs);
        }

        private void StopAllChannels()
        {
            for (int i = 0; i < (int)AudioType.Max; i++)
            {
                _audioCategories[i]?.Stop(false);
            }
        }

        private void DestroyCategories()
        {
            for (int i = 0; i < (int)AudioType.Max; i++)
            {
                if (_audioCategories[i] != null)
                {
                    _audioCategories[i].Destroy();
                    _audioCategories[i] = null;
                }
            }
        }

        #endregion

        #region 播放实现

        private AudioPlaybackHandle PlayInternal(AudioType type, string location, bool loop, float volume, bool async,
            bool inPool, CancellationToken cancellationToken, AudioSpatialMode spatialMode, Vector3 spawnPosition,
            Transform followTarget, Vector3 localOffset, AudioTargetLostPolicy targetLostPolicy,
            AudioSpatialOptions? spatialOptions, AudioConcurrencyOptions? concurrencyOptions, string presetId,
            AudioPlaybackScope scope)
        {
            using (BeginOperation())
            {
                if (!CheckPlayable(location, false))
                {
                    return null;
                }

                if (type < AudioType.Sound || type >= AudioType.Max)
                {
                    Log.Error($"[Audio] 无效的音频分类：{type}。");
                    return null;
                }

                if (string.IsNullOrEmpty(location))
                {
                    Log.Warning("[Audio] 播放地址为空，播放被忽略。");
                    return null;
                }

                if (spatialMode < AudioSpatialMode.Default || spatialMode > AudioSpatialMode.FollowTarget
                    || (targetLostPolicy != AudioTargetLostPolicy.Stop && targetLostPolicy != AudioTargetLostPolicy.KeepLastPosition))
                {
                    Log.Warning($"[Audio] 空间模式或目标丢失策略非法：{location}。");
                    return null;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    Log.Warning($"[Audio] 播放请求已被取消：{location}。");
                    return null;
                }

                AudioCategory category = _audioCategories[(int)type];
                if (category == null)
                {
                    Log.Error($"[Audio] 音频分类 {type} 未初始化，播放被忽略：{location}。");
                    return null;
                }

                if (scope != null && (scope.IsClosed || !scope.BelongsTo(this)
                    || !_scopes.TryGetValue(scope.Id, out AudioPlaybackScope registeredScope) || !ReferenceEquals(scope, registeredScope)))
                {
                    Log.Warning($"[Audio] 播放作用域已关闭，播放被拒绝：{location}。");
                    return null;
                }

                AudioConcurrencyOptions options = concurrencyOptions ?? default;
                if (!options.Validate(out string limitError))
                {
                    Log.Error($"[Audio] 并发限制参数非法（{location}）：{limitError}");
                    return null;
                }

                if (!IsFinite(volume) || !IsFinite(spawnPosition.x) || !IsFinite(spawnPosition.y) || !IsFinite(spawnPosition.z)
                    || !IsFinite(localOffset.x) || !IsFinite(localOffset.y) || !IsFinite(localOffset.z))
                {
                    Log.Warning($"[Audio] 播放音量或空间坐标不是有限数值：{location}。");
                    return null;
                }

                if (options.IsEffective && options.Domain == AudioLimitDomain.Scope && scope == null)
                {
                    Log.Warning($"[Audio] 按作用域限流必须传入有效 scope：{location}。");
                    return null;
                }
                options = options.WithDefaultKey(string.IsNullOrEmpty(presetId) ? _clipCache.ResolveKey(location) : presetId);

                string domainKey = options.Domain == AudioLimitDomain.Scope && scope != null
                    ? "scope:" + scope.Id
                    : string.Empty;

                AudioLimitRegistry.State limitState = null;
                bool cooldownCommitted = false;
                if (options.IsEffective)
                {
                    if (!_limits.TryReserve(domainKey, options, Time.realtimeSinceStartup,
                            out AudioPlaybackResult failure, out limitState))
                    {
                        if (failure == AudioPlaybackResult.CooldownLimited)
                        {
                            _statCooldownLimited++;
                        }
                        else if (failure == AudioPlaybackResult.ConcurrencyLimited)
                        {
                            _statConcurrencyLimited++;
                        }

                        AudioPlaybackRequest limited = new AudioPlaybackRequest(type, location, loop,
                            Mathf.Clamp01(volume), async, inPool, cancellationToken, _lifecycle);
                        limited.PresetId = presetId;
                        limited.SpatialMode = spatialMode;
                        CompleteRequest(limited, failure);
                        return new AudioPlaybackHandle(this, limited);
                    }

                    cooldownCommitted = options.CooldownSeconds > 0f;
                }

                if (spatialOptions.HasValue && !spatialOptions.Value.Validate(out string spatialError))
                {
                    Log.Error($"[Audio] 空间参数非法（{location}）：{spatialError}");
                    if (limitState != null)
                    {
                        _limits.Rollback(limitState, cooldownCommitted);
                    }

                    return null;
                }

                if (spatialMode == AudioSpatialMode.FollowTarget && followTarget == null)
                {
                    if (limitState != null)
                    {
                        _limits.Rollback(limitState, cooldownCommitted);
                    }

                    Log.Warning($"[Audio] 跟随目标无效，播放被拒绝：{location}。");
                    return null;
                }

                AudioGroupConfig config = category.AudioGroupConfig;
                ResolveSpatial(spatialMode, spatialOptions, config,
                    out float blend, out AudioRolloffMode rolloff, out float minDistance, out float maxDistance,
                    out float doppler);

                AudioPlaybackRequest request = new AudioPlaybackRequest(type, location, loop, Mathf.Clamp01(volume),
                    async, inPool, cancellationToken, _lifecycle)
                {
                    SpatialMode = spatialMode,
                    SpatialBlend = blend,
                    RolloffMode = rolloff,
                    MinDistance = minDistance,
                    MaxDistance = maxDistance,
                    DopplerLevel = doppler,
                    TargetLostPolicy = targetLostPolicy,
                    PresetId = presetId,
                    LimitKey = options.IsEffective ? options.LimitKey : null,
                    LimitState = limitState,
                    CooldownCommitted = cooldownCommitted,
                };

                switch (spatialMode)
                {
                    case AudioSpatialMode.WorldPosition:
                        request.SpawnPosition = spawnPosition;
                        request.WorldPosition = spawnPosition;
                        break;
                    case AudioSpatialMode.FollowTarget:
                        request.BindFollowTarget(followTarget, localOffset);
                        request.WorldPosition = followTarget.TransformPoint(localOffset);
                        break;
                }

                request.Registered = true;
                _liveRequests[request.Id] = request;

                if (scope != null)
                {
                    request.BindScope(scope);
                    scope.AddMember(request);
                }

                if (!category.TryPlay(request))
                {
                    Log.Warning($"[Audio] 分类 {type} 没有可用通道，播放被拒绝：{location}。");
                    _statPlayRejected++;
                    if (limitState != null)
                    {
                        _limits.Rollback(limitState, cooldownCommitted);
                        request.LimitState = null;
                        request.CooldownCommitted = false;
                    }

                    CompleteRequest(request, AudioPlaybackResult.Rejected);
                    return new AudioPlaybackHandle(this, request);
                }

                _statPlayAccepted++;
                return new AudioPlaybackHandle(this, request);
            }
        }

        private bool CheckPlayable(string location, bool logWhenUnavailable)
        {
            if (!_initialized)
            {
                if (logWhenUnavailable)
                {
                    Log.Warning($"[Audio] 音频模块尚未初始化，播放被忽略：{location}。");
                }

                return false;
            }

            if (!_acceptingRequests)
            {
                Log.Warning($"[Audio] 音频模块正在关闭或重启，暂不接收播放请求：{location}。");
                return false;
            }

            if (_unityAudioDisabled)
            {
                return false;
            }

            if (!_mixerReady)
            {
                if (logWhenUnavailable)
                {
                    Log.Error($"[Audio] 音频模块处于不可播放状态（缺少 AudioMixer），播放被忽略：{location}。");
                }

                return false;
            }

            return true;
        }

        private static void ResolveSpatial(AudioSpatialMode mode, AudioSpatialOptions? options, AudioGroupConfig config,
            out float blend, out AudioRolloffMode rolloff, out float minDistance, out float maxDistance, out float doppler)
        {
            switch (mode)
            {
                case AudioSpatialMode.TwoD:
                    blend = 0f;
                    break;
                case AudioSpatialMode.WorldPosition:
                case AudioSpatialMode.FollowTarget:
                    blend = 1f;
                    break;
                default:
                    blend = Mathf.Clamp01(config != null ? config.SpatialBlend : 0f);
                    break;
            }

            rolloff = config != null ? config.audioRolloffMode : AudioRolloffMode.Logarithmic;
            minDistance = config != null ? config.minDistance : 1f;
            maxDistance = config != null ? config.maxDistance : 500f;
            doppler = 0f;

            if (options.HasValue)
            {
                AudioSpatialOptions value = options.Value;
                if (value.HasSpatialBlend && mode != AudioSpatialMode.TwoD)
                {
                    blend = value.SpatialBlend;
                }

                if (value.HasRolloffMode)
                {
                    rolloff = value.RolloffMode;
                }

                if (value.HasMinDistance)
                {
                    minDistance = value.MinDistance;
                }

                if (value.HasMaxDistance)
                {
                    maxDistance = value.MaxDistance;
                }

                if (value.HasDopplerLevel)
                {
                    doppler = value.DopplerLevel;
                }
            }

            // 安全默认值
            if (!IsFinite(blend))
            {
                blend = 0f;
            }

            if (!IsFinite(minDistance) || minDistance < 0f)
            {
                minDistance = 0f;
            }

            if (!IsFinite(maxDistance) || maxDistance <= minDistance)
            {
                maxDistance = minDistance + 1f;
            }

            if (!IsFinite(doppler) || doppler < 0f)
            {
                doppler = 0f;
            }
        }

        private bool TryResolvePreset(AudioPreset preset, float? volume, bool? loop, bool? inPool,
            AudioSpatialOptions? spatialOptions, AudioConcurrencyOptions? concurrencyOptions,
            out AudioPresetPlaybackArgs args)
        {
            args = default;

            if (preset == null)
            {
                Log.Warning("[Audio] 音效预设为空，播放被忽略。");
                return false;
            }

            if (string.IsNullOrWhiteSpace(preset.PresetId))
            {
                Log.Warning($"[Audio] 音效预设 {preset.name} 缺少稳定 PresetId，播放被拒绝。");
                return false;
            }

            if (string.IsNullOrEmpty(preset.Location))
            {
                Log.Warning($"[Audio] 音效预设 {preset.name} 未配置资源地址，播放被忽略。");
                return false;
            }

            if (preset.AudioType < AudioType.Sound || preset.AudioType >= AudioType.Max)
            {
                Log.Error($"[Audio] 音效预设 {preset.name} 的分类非法：{preset.AudioType}。");
                return false;
            }

            AudioSpatialOptions? resolvedSpatial = preset.UseSpatialOptions ? preset.SpatialOptions : (AudioSpatialOptions?)null;
            if (spatialOptions.HasValue)
            {
                resolvedSpatial = (resolvedSpatial ?? default).Overlay(spatialOptions.Value);
            }

            AudioConcurrencyOptions? resolvedConcurrency = concurrencyOptions;
            if (!resolvedConcurrency.HasValue && preset.UseConcurrencyOptions)
            {
                resolvedConcurrency = preset.ConcurrencyOptions;
            }

            args = new AudioPresetPlaybackArgs
            {
                AudioType = preset.AudioType,
                Location = preset.Location,
                Loop = loop ?? preset.Loop,
                Volume = volume ?? preset.Volume,
                Async = preset.Async,
                InPool = inPool ?? preset.RetainInPool,
                SpatialMode = preset.SpatialMode,
                SpatialOptions = resolvedSpatial,
                ConcurrencyOptions = resolvedConcurrency,
                PresetId = preset.PresetId,
            };

            return true;
        }

        #endregion

        #region UI 音效去重

        private bool TryEnterUiDedup(string location, float volume)
        {
            EnsureUiDedupFrame();
            return _uiDedupKeys.Add(new UiSoundKey(_clipCache?.ResolveKey(location) ?? location, Mathf.Clamp01(volume)));
        }

        private void RemoveUiDedup(string location, float volume)
        {
            if (_uiFrame != Time.frameCount)
            {
                return;
            }

            _uiDedupKeys.Remove(new UiSoundKey(_clipCache?.ResolveKey(location) ?? location, Mathf.Clamp01(volume)));
        }

        private void EnsureUiDedupFrame()
        {
            int frame = Time.frameCount;
            if (_uiFrame == frame)
            {
                return;
            }

            _uiFrame = frame;
            if (_uiDedupKeys.Count > 0)
            {
                _uiDedupKeys.Clear();
            }
        }

        private void ClearUiSoundDedup()
        {
            _uiFrame = -1;
            _uiDedupKeys.Clear();
        }

        #endregion

        #region 只读诊断

        /// <summary>
        /// 生成只读诊断快照；按需调用，不每帧分配。
        /// </summary>
        public AudioModuleSnapshot CreateSnapshot()
        {
            AudioModuleSnapshot snapshot = new AudioModuleSnapshot
            {
                Initialized = _initialized,
                MixerReady = _mixerReady,
                Playable = _initialized && _acceptingRequests && _mixerReady && !_unityAudioDisabled,
                Volume = _userVolume,
                Enable = _userEnable,
                LiveRequests = _liveRequests.Count,
                LiveScopes = _scopes.Count,
                LimitStates = _limits.Count,
                Categories = new List<AudioCategorySnapshot>((int)AudioType.Max),
                Cache = new AudioCacheSnapshot
                {
                    Entries = _clipCache?.Count ?? 0,
                    Loading = _clipCache?.LoadingCount ?? 0,
                    Retained = _clipCache?.RetainedCount ?? 0,
                    Leases = _clipCache?.LeaseCount ?? 0,
                    Waiters = _clipCache?.WaiterCount ?? 0,
                },
                Statistics = new AudioStatisticsSnapshot
                {
                    PlayAccepted = _statPlayAccepted,
                    PlayRejected = _statPlayRejected,
                    CacheHits = _clipCache?.CacheHits ?? 0,
                    CacheMergedLoads = _clipCache?.MergedLoads ?? 0,
                    LoadFailures = _statLoadFailures,
                    Preemptions = _statPreemptions,
                    Cancellations = _statCancellations,
                    TargetLosses = _statTargetLosses,
                    ConcurrencyLimited = _statConcurrencyLimited,
                    CooldownLimited = _statCooldownLimited,
                    UiSuppressed = _statUiSuppressed,
                },
                Requests = new List<AudioRequestSnapshot>(_liveRequests.Count),
            };

            for (int i = 0; i < (int)AudioType.Max; i++)
            {
                AudioCategory category = _audioCategories[i];
                AudioCategorySnapshot categorySnapshot = new AudioCategorySnapshot
                {
                    AudioType = (AudioType)i,
                    Channels = category?.AudioAgents.Count ?? 0,
                };

                if (category != null)
                {
                    int pending = 0;
                    int loading = 0;
                    int playing = 0;
                    int paused = 0;
                    int fadingOut = 0;
                    category.CollectStateCounts(ref pending, ref loading, ref playing, ref paused, ref fadingOut);
                    categorySnapshot.Pending = pending;
                    categorySnapshot.Loading = loading;
                    categorySnapshot.Playing = playing;
                    categorySnapshot.Paused = paused;
                    categorySnapshot.FadingOut = fadingOut;
                }

                snapshot.Categories.Add(categorySnapshot);
            }

            foreach (KeyValuePair<long, AudioPlaybackRequest> pair in _liveRequests)
            {
                AudioPlaybackRequest request = pair.Value;
                if (request == null)
                {
                    continue;
                }

                Transform target = request.FollowTarget;
                snapshot.Requests.Add(new AudioRequestSnapshot
                {
                    Id = request.Id,
                    AudioType = request.AudioType,
                    Location = request.Location,
                    State = request.State,
                    SpatialMode = request.SpatialMode,
                    WorldPosition = request.WorldPosition,
                    SourceInstanceId = ReferenceEquals(request.Channel?.CurrentRequest, request) && request.Channel.Transform != null
                        ? request.Channel.Transform.gameObject.GetInstanceID() : 0,
                    FollowTargetPosition = target != null ? target.position : request.WorldPosition,
                    HasFollowTarget = !ReferenceEquals(target, null),
                    FollowTargetValid = target != null,
                    SpatialBlend = request.SpatialBlend,
                    MinDistance = request.MinDistance,
                    MaxDistance = request.MaxDistance,
                    DopplerLevel = request.DopplerLevel,
                    PresetId = request.PresetId,
                    ScopeId = request.Scope?.Id ?? 0,
                    ScopeName = request.Scope?.Name,
                    LimitKey = request.LimitKey,
                    Result = request.Result,
                });
            }

            return snapshot;
        }

        #endregion

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private async UniTask<int> PreloadBatchAsync(IReadOnlyList<string> locations, CancellationToken cancellationToken)
        {
            if (locations == null || locations.Count == 0)
            {
                return 0;
            }

            int count = locations.Count;
            bool[] success = new bool[count];
            int[] cursor = { 0 };
            int workers = Mathf.Clamp(count, 1, MAX_PRELOAD_CONCURRENCY);
            UniTask[] tasks = new UniTask[workers];
            for (int i = 0; i < workers; i++)
            {
                tasks[i] = RunPreloadWorkerAsync(locations, success, cursor, cancellationToken);
            }

            await UniTask.WhenAll(tasks);

            int successCount = 0;
            for (int i = 0; i < count; i++)
            {
                if (success[i])
                {
                    successCount++;
                }
            }

            return successCount;
        }

        private async UniTask RunPreloadWorkerAsync(IReadOnlyList<string> locations, bool[] success, int[] cursor,
            CancellationToken cancellationToken)
        {
            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                int index = cursor[0]++;
                if (index >= locations.Count)
                {
                    return;
                }

                success[index] = await PreloadAsync(locations[index], cancellationToken);
            }
        }

        private static async UniTask<bool> WaitForPreloadAsync(UniTask<bool> task, UniTaskCompletionSource<bool> completion,
            AudioClipCache.AcquireRequest request, CancellationToken cancellationToken)
        {
            if (!cancellationToken.CanBeCanceled)
            {
                return await task;
            }

            while (completion.Task.Status == UniTaskStatus.Pending)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    // 仅在 Unity 主线程取消等待，后台 token 回调不能直接改缓存集合。
                    request.Cancel();
                    completion.TrySetResult(false);
                    break;
                }
                await UniTask.Yield(PlayerLoopTiming.Update);
            }
            return await task;
        }

        internal readonly struct AudioOperationToken : IDisposable
        {
            private readonly AudioModule _module;

            internal AudioOperationToken(AudioModule module)
            {
                _module = module;
            }

            public void Dispose()
            {
                _module?.EndOperation();
            }
        }

        private readonly struct CompletionNotification
        {
            internal readonly UniTaskCompletionSource<AudioPlaybackResult> Source;
            internal readonly AudioPlaybackResult Result;

            internal CompletionNotification(UniTaskCompletionSource<AudioPlaybackResult> source, AudioPlaybackResult result)
            {
                Source = source;
                Result = result;
            }
        }

        private readonly struct UiSoundKey : IEquatable<UiSoundKey>
        {
            private readonly string _key;
            private readonly float _volume;

            internal UiSoundKey(string key, float volume)
            {
                _key = key;
                _volume = volume;
            }

            public bool Equals(UiSoundKey other)
            {
                return _volume.Equals(other._volume) && string.Equals(_key, other._key, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is UiSoundKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return ((_key != null ? _key.GetHashCode() : 0) * 397) ^ _volume.GetHashCode();
                }
            }
        }

        private struct AudioPresetPlaybackArgs
        {
            internal AudioType AudioType;
            internal string Location;
            internal bool Loop;
            internal float Volume;
            internal bool Async;
            internal bool InPool;
            internal AudioSpatialMode SpatialMode;
            internal AudioSpatialOptions? SpatialOptions;
            internal AudioConcurrencyOptions? ConcurrencyOptions;
            internal string PresetId;
        }
    }
}
