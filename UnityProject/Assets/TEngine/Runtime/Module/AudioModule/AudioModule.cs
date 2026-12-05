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

        private AudioMixer _audioMixer;
        private Transform _instanceRoot;
        private bool _ownsInstanceRoot;
        private AudioGroupConfig[] _audioGroupConfigs;

        private readonly AudioCategory[] _audioCategories = new AudioCategory[(int)AudioType.Max];
        private readonly float[] _categoriesVolume = new float[(int)AudioType.Max];
        private readonly bool[] _categoryEnable = new bool[(int)AudioType.Max];
        private readonly Dictionary<long, AudioPlaybackRequest> _liveRequests = new Dictionary<long, AudioPlaybackRequest>();

        private float _userVolume = 1f;
        private bool _userEnable = true;
        private bool _unityAudioDisabled;
        private int _lifecycle;

        private IResourceModule _resourceModule;
        private AudioClipCache _clipCache;

        private string _lastUiSoundLocation;
        private int _lastUiSoundFrame = -1;
        private AudioPlaybackHandle _lastUiSoundHandle;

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

        public override void OnInit()
        {
            _resourceModule = ModuleSystem.GetModule<IResourceModule>();
            Initialize(Settings.AudioSetting.audioGroupConfigs);
        }

        public override void Shutdown()
        {
            _lifecycle++;
            CancelAllRequests(AudioPlaybackResult.Shutdown);
            DestroyCategories();
            _clipCache?.ClearAll();
            if (_ownsInstanceRoot && _instanceRoot != null)
            {
                UnityEngine.Object.Destroy(_instanceRoot.gameObject);
            }

            _instanceRoot = null;
            _ownsInstanceRoot = false;
            _audioGroupConfigs = null;
            _liveRequests.Clear();
            ClearUiSoundDedup();
        }

        /// <summary>
        /// 初始化音频模块。
        /// </summary>
        /// <param name="audioGroupConfigs">音频轨道组配置。</param>
        /// <param name="instanceRoot">实例化根节点；外部传入的根节点不会被销毁。</param>
        /// <param name="audioMixer">音频混响器。</param>
        /// <exception cref="GameFrameworkException"></exception>
        public void Initialize(AudioGroupConfig[] audioGroupConfigs, Transform instanceRoot = null, AudioMixer audioMixer = null)
        {
            InitializeInternal(audioGroupConfigs, instanceRoot, audioMixer, true);
        }

        /// <summary>
        /// 重启音频模块。
        /// </summary>
        public void Restart()
        {
            if (_audioGroupConfigs == null)
            {
                Log.Warning("[Audio] 音频模块尚未初始化，Restart 被忽略。");
                return;
            }

            _lifecycle++;
            CancelAllRequests(AudioPlaybackResult.Preempted);
            StopAllChannels();
            DestroyCategories();
            _clipCache?.CleanRetention();
            _clipCache?.ClearAll();
            ClearUiSoundDedup();

            // 用户音量与开关属于用户真值，重启后按当前值恢复输出，不回落配置默认值
            InitializeInternal(_audioGroupConfigs, _instanceRoot, _audioMixer, false);
        }

        /// <summary>
        /// 播放，如果超过最大发声数按分类策略让位。
        /// </summary>
        public AudioPlaybackHandle Play(AudioType type, string location, bool bLoop = false, float volume = 1.0f,
            bool bAsync = true, bool bInPool = false, CancellationToken cancellationToken = default)
        {
            if (_unityAudioDisabled)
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

            // UI 音效同帧同资源合并，避免同一帧内连点重复占用通道
            if (type == AudioType.UISound && TryReuseUiSound(location, out AudioPlaybackHandle reused))
            {
                return reused;
            }

            AudioPlaybackRequest request = new AudioPlaybackRequest(type, location, bLoop, Mathf.Clamp01(volume), bAsync, bInPool, cancellationToken, _lifecycle);
            _liveRequests[request.Id] = request;

            if (!category.TryPlay(request))
            {
                Log.Warning($"[Audio] 分类 {type} 没有可用通道，播放被拒绝：{location}。");
                CompleteRequest(request, AudioPlaybackResult.Rejected);
                return new AudioPlaybackHandle(this, request);
            }

            AudioPlaybackHandle handle = new AudioPlaybackHandle(this, request);
            if (type == AudioType.UISound)
            {
                _lastUiSoundLocation = location;
                _lastUiSoundFrame = Time.frameCount;
                _lastUiSoundHandle = handle;
            }

            return handle;
        }

        /// <summary>
        /// 停止某类声音播放。
        /// </summary>
        public void Stop(AudioType type, bool fadeout)
        {
            if (type < AudioType.Sound || type >= AudioType.Max)
            {
                return;
            }

            _audioCategories[(int)type]?.Stop(fadeout);
        }

        /// <summary>
        /// 停止所有声音。
        /// </summary>
        public void StopAll(bool fadeout)
        {
            for (int i = 0; i < (int)AudioType.Max; i++)
            {
                _audioCategories[i]?.Stop(fadeout);
            }
        }

        /// <summary>
        /// 预加载音频并保留缓存。
        /// </summary>
        public UniTask<bool> PreloadAsync(string location, CancellationToken cancellationToken = default)
        {
            if (_unityAudioDisabled || _clipCache == null || string.IsNullOrEmpty(location))
            {
                return UniTask.FromResult(false);
            }

            UniTaskCompletionSource<bool> completion = new UniTaskCompletionSource<bool>();
            AudioClipCache.AcquireRequest request = _clipCache.Acquire(location, true, false,
                lease =>
                {
                    lease.Release();
                    completion.TrySetResult(true);
                },
                reason =>
                {
                    Log.Warning($"[Audio] 预加载失败：{location}，原因：{reason}");
                    completion.TrySetResult(false);
                });

            if (request == null)
            {
                return completion.Task;
            }

            return WaitForPreloadAsync(completion.Task, completion, request, cancellationToken);
        }

        /// <summary>
        /// 批量预加载音频并保留缓存。
        /// </summary>
        public async UniTask<int> PreloadAsync(IReadOnlyList<string> locations, CancellationToken cancellationToken = default)
        {
            if (locations == null || locations.Count == 0)
            {
                return 0;
            }

            int successCount = 0;
            for (int i = 0; i < locations.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                if (await PreloadAsync(locations[i], cancellationToken))
                {
                    successCount++;
                }
            }

            return successCount;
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

            for (int i = 0; i < list.Count; i++)
            {
                _clipCache.SetRetained(list[i], false);
            }
        }

        /// <summary>
        /// 清空AudioClip的对象池（只解除缓存保留，正在播放的租约继续有效）。
        /// </summary>
        public void CleanSoundPool()
        {
            _clipCache?.CleanRetention();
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
        /// 音频模块轮询：淡出按真实时间推进。
        /// </summary>
        /// <param name="elapseSeconds">逻辑流逝时间，以秒为单位。</param>
        /// <param name="realElapseSeconds">真实流逝时间，以秒为单位。</param>
        public void Update(float elapseSeconds, float realElapseSeconds)
        {
            for (int i = 0; i < _audioCategories.Length; i++)
            {
                _audioCategories[i]?.Update(realElapseSeconds);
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
                && _liveRequests.ContainsKey(request.Id);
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

            AudioAgent channel = request.Channel;
            return channel != null && channel.StopRequest(request, fadeout);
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

            AudioAgent channel = request.Channel;
            return channel != null && channel.PauseRequest(request);
        }

        /// <summary>
        /// 按请求身份恢复播放。
        /// </summary>
        internal bool UnPauseRequest(AudioPlaybackRequest request)
        {
            if (!IsRequestAlive(request))
            {
                return false;
            }

            AudioAgent channel = request.Channel;
            return channel != null && channel.UnPauseRequest(request);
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
        /// 结束请求：每个请求只会结束一次，并在状态与资源归属更新后通知等待者。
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
            _liveRequests.Remove(request.Id);
            request.CompletionSource?.TrySetResult(result);
        }

        private void CancelAllRequests(AudioPlaybackResult result)
        {
            if (_liveRequests.Count == 0)
            {
                return;
            }

            long[] ids = new long[_liveRequests.Count];
            _liveRequests.Keys.CopyTo(ids, 0);
            for (int i = 0; i < ids.Length; i++)
            {
                if (_liveRequests.TryGetValue(ids[i], out AudioPlaybackRequest request) && !request.IsTerminal)
                {
                    CompleteRequest(request, result);
                }
            }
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

        private void InitializeInternal(AudioGroupConfig[] audioGroupConfigs, Transform instanceRoot, AudioMixer audioMixer, bool applyConfigDefaults)
        {
            if (audioGroupConfigs == null)
            {
                throw new GameFrameworkException("AudioGroupConfig[] is invalid.");
            }

            if (instanceRoot != null)
            {
                _instanceRoot = instanceRoot;
                _ownsInstanceRoot = false;
            }

            _audioGroupConfigs = audioGroupConfigs;

            if (_resourceModule == null)
            {
                _resourceModule = ModuleSystem.GetModule<IResourceModule>();
            }

            if (_clipCache == null)
            {
                _clipCache = new AudioClipCache(_resourceModule);
            }

            if (_instanceRoot == null)
            {
                GameObject root = new GameObject("[AudioModule Instances]");
                root.transform.localScale = Vector3.one;
                UnityEngine.Object.DontDestroyOnLoad(root);
                _instanceRoot = root.transform;
                _ownsInstanceRoot = true;
            }

            ResolveUnityAudioDisabled();

            if (audioMixer != null)
            {
                _audioMixer = audioMixer;
            }

            if (_audioMixer == null)
            {
                _audioMixer = Resources.Load<AudioMixer>("AudioMixer");
            }

            if (_audioMixer == null)
            {
                Log.Warning("[Audio] 未找到 Resources/AudioMixer，分类音量与开关不会写入混响器。");
            }

            bool[] created = new bool[(int)AudioType.Max];
            try
            {
                for (int index = 0; index < (int)AudioType.Max; index++)
                {
                    AudioType audioType = (AudioType)index;
                    AudioGroupConfig audioGroupConfig = FindConfig(audioType, audioGroupConfigs);
                    if (audioGroupConfig == null)
                    {
                        throw new GameFrameworkException($"音频配置缺少分类 {audioType}。");
                    }

                    if (audioGroupConfig.AgentHelperCount <= 0)
                    {
                        throw new GameFrameworkException($"音频分类 {audioType} 的 AgentHelperCount 必须大于 0。");
                    }

                    audioGroupConfig.ValidateDistance(audioType);
                    _audioCategories[index] = new AudioCategory(this, audioGroupConfig.AgentHelperCount, _audioMixer, audioGroupConfig);
                    created[index] = true;

                    if (applyConfigDefaults)
                    {
                        _categoriesVolume[index] = Mathf.Clamp01(audioGroupConfig.Volume);
                        _categoryEnable[index] = !audioGroupConfig.Mute;
                    }
                }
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

                throw;
            }

            ApplyAll();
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
            return FindConfig(audioType, _audioGroupConfigs);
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

        #region UI 音效去重

        private bool TryReuseUiSound(string location, out AudioPlaybackHandle handle)
        {
            handle = null;
            if (_lastUiSoundHandle == null || _lastUiSoundFrame != Time.frameCount || _lastUiSoundLocation != location)
            {
                return false;
            }

            if (!_lastUiSoundHandle.IsValid)
            {
                return false;
            }

            handle = _lastUiSoundHandle;
            return true;
        }

        private void ClearUiSoundDedup()
        {
            _lastUiSoundLocation = null;
            _lastUiSoundFrame = -1;
            _lastUiSoundHandle = null;
        }

        #endregion

        private static async UniTask<bool> WaitForPreloadAsync(UniTask<bool> task, UniTaskCompletionSource<bool> completion, AudioClipCache.AcquireRequest request, CancellationToken cancellationToken)
        {
            if (!cancellationToken.CanBeCanceled)
            {
                return await task;
            }

            using (CancellationTokenRegistration registration = cancellationToken.Register(() =>
            {
                request.Cancel();
                completion.TrySetResult(false);
            }))
            {
                return await task;
            }
        }
    }
}
