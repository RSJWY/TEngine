using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Audio;

namespace TEngine
{
    public interface IAudioModule
    {
        /// <summary>
        /// 总音量控制（用户真值，不受后端可用性影响）。
        /// </summary>
        public float Volume { get; set; }

        /// <summary>
        /// 总开关（用户真值）；实际输出为 Enable ? Volume : 0。
        /// </summary>
        public bool Enable { get; set; }

        /// <summary>
        /// 音乐音量
        /// </summary>
        public float MusicVolume { get; set; }

        /// <summary>
        /// 音效音量。
        /// </summary>
        public float SoundVolume { get; set; }

        /// <summary>
        /// UI音效音量。
        /// </summary>
        public float UISoundVolume { get; set; }

        /// <summary>
        /// 语音音量。
        /// </summary>
        public float VoiceVolume { get; set; }

        /// <summary>
        /// 音乐开关；作为输出静音开关使用，不会隐式停止已有播放。
        /// </summary>
        public bool MusicEnable { get; set; }

        /// <summary>
        /// 音效开关；作为输出静音开关使用，不会隐式停止已有播放。
        /// </summary>
        public bool SoundEnable { get; set; }

        /// <summary>
        /// UI音效开关；作为输出静音开关使用，不会隐式停止已有播放。
        /// </summary>
        public bool UISoundEnable { get; set; }

        /// <summary>
        /// 语音开关；作为输出静音开关使用，不会隐式停止已有播放。
        /// </summary>
        public bool VoiceEnable { get; set; }

        /// <summary>
        /// 音频混响器。
        /// </summary>
        public AudioMixer AudioMixer { get; }

        /// <summary>
        /// 实例化根节点。
        /// </summary>
        public Transform InstanceRoot { get; }

        /// <summary>
        /// 当前缓存项数量（只读诊断，不是纯常驻缓存数，也不暴露句柄所有权）。
        /// </summary>
        public int CachedClipCount { get; }

        /// <summary>
        /// 初始化音频模块。
        /// </summary>
        /// <param name="audioGroupConfigs">音频轨道组配置。</param>
        /// <param name="instanceRoot">实例化根节点；传入的根节点由调用方负责销毁。</param>
        /// <param name="audioMixer">音频混响器；为空时尝试从 Resources/AudioMixer 加载。</param>
        /// <exception cref="GameFrameworkException">配置非法或已经初始化（此时应使用 Restart）。</exception>
        public void Initialize(AudioGroupConfig[] audioGroupConfigs, Transform instanceRoot = null, AudioMixer audioMixer = null);

        /// <summary>
        /// 重启音频模块：结束全部请求、销毁自有节点并按原配置重建，保留用户音量与开关。
        /// </summary>
        public void Restart();

        /// <summary>
        /// 播放音频接口。
        /// </summary>
        /// <remarks>
        /// 这是分类默认播放的兼容入口，空间语义沿用分类配置；需要确定的 2D/3D 语义时使用
        /// <see cref="Play2D"/>、<see cref="PlayAt"/>、<see cref="PlayFollow"/>。
        /// 超过最大发声数时按分类策略让位：UISound 立即抢占最早开始的有效通道，其他分类沿用淡出让位。
        /// 返回句柄绑定本次播放，通道复用后旧句柄失效。
        /// </remarks>
        /// <param name="type">声音类型。</param>
        /// <param name="location">声音资源地址。</param>
        /// <param name="bLoop">是否循环播放。</param>
        /// <param name="volume">音量（0-1.0）。</param>
        /// <param name="bAsync">是否异步加载；默认 true。</param>
        /// <param name="bInPool">是否保留资源缓存。</param>
        /// <param name="cancellationToken">取消令牌：取消只结束本次播放。</param>
        /// <returns>播放句柄；模块未初始化或不可播放时返回 null。</returns>
        public AudioPlaybackHandle Play(AudioType type, string location, bool bLoop = false, float volume = 1.0f,
            bool bAsync = true, bool bInPool = false, CancellationToken cancellationToken = default,
            AudioPlaybackScope scope = null, AudioConcurrencyOptions? concurrencyOptions = null);

        /// <summary>
        /// 显式 2D 播放：强制 spatialBlend = 0，不跟随目标；UI、背景音乐与非空间语音使用。
        /// </summary>
        /// <param name="type">声音类型。</param>
        /// <param name="location">资源地址。</param>
        /// <param name="bLoop">是否循环。</param>
        /// <param name="volume">音量（0-1）。</param>
        /// <param name="bAsync">是否异步加载。</param>
        /// <param name="bInPool">是否保留资源缓存。</param>
        /// <param name="spatialOptions">可选的显式空间参数；2D 入口的空间混合固定为 0。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <param name="scope">所属播放作用域。</param>
        /// <returns>播放句柄。</returns>
        public AudioPlaybackHandle Play2D(AudioType type, string location, bool bLoop = false, float volume = 1.0f,
            bool bAsync = true, bool bInPool = false, AudioSpatialOptions? spatialOptions = null,
            CancellationToken cancellationToken = default, AudioPlaybackScope scope = null,
            AudioConcurrencyOptions? concurrencyOptions = null);

        /// <summary>
        /// 定点 3D 播放：使用提交时复制的世界坐标，默认 spatialBlend = 1；爆炸、落地、撞击使用。
        /// </summary>
        /// <param name="type">声音类型。</param>
        /// <param name="location">资源地址。</param>
        /// <param name="worldPosition">提交时的世界坐标；加载期间发起者移动不影响该坐标。</param>
        /// <param name="bLoop">是否循环。</param>
        /// <param name="volume">音量（0-1）。</param>
        /// <param name="bAsync">是否异步加载。</param>
        /// <param name="bInPool">是否保留资源缓存。</param>
        /// <param name="spatialOptions">可选的显式空间参数。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <param name="scope">所属播放作用域。</param>
        /// <returns>播放句柄。</returns>
        public AudioPlaybackHandle PlayAt(AudioType type, string location, Vector3 worldPosition, bool bLoop = false,
            float volume = 1.0f, bool bAsync = true, bool bInPool = false, AudioSpatialOptions? spatialOptions = null,
            CancellationToken cancellationToken = default, AudioPlaybackScope scope = null,
            AudioConcurrencyOptions? concurrencyOptions = null);

        /// <summary>
        /// 跟随 3D 播放：使用目标当前世界位置 + 局部偏移，默认 spatialBlend = 1；脚步、载具引擎使用。
        /// </summary>
        /// <param name="type">声音类型。</param>
        /// <param name="location">资源地址。</param>
        /// <param name="target">跟随目标；提交时已无效将被拒绝。</param>
        /// <param name="localOffset">目标局部坐标偏移（含目标旋转与缩放）。</param>
        /// <param name="bLoop">是否循环。</param>
        /// <param name="volume">音量（0-1）。</param>
        /// <param name="bAsync">是否异步加载。</param>
        /// <param name="bInPool">是否保留资源缓存。</param>
        /// <param name="targetLostPolicy">目标丢失策略。</param>
        /// <param name="spatialOptions">可选的显式空间参数。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <param name="scope">所属播放作用域。</param>
        /// <returns>播放句柄。</returns>
        public AudioPlaybackHandle PlayFollow(AudioType type, string location, Transform target, Vector3 localOffset,
            bool bLoop = false, float volume = 1.0f, bool bAsync = true, bool bInPool = false,
            AudioTargetLostPolicy targetLostPolicy = AudioTargetLostPolicy.Stop,
            AudioSpatialOptions? spatialOptions = null, CancellationToken cancellationToken = default,
            AudioPlaybackScope scope = null, AudioConcurrencyOptions? concurrencyOptions = null);

        /// <summary>
        /// 使用音效预设播放；空间模式取预设默认值。
        /// </summary>
        /// <param name="preset">预设；参数在提交时复制。</param>
        /// <param name="volume">音量覆盖；null 表示使用预设值。</param>
        /// <param name="bLoop">循环覆盖；null 表示使用预设值。</param>
        /// <param name="bInPool">缓存保留覆盖；null 表示使用预设值。</param>
        /// <param name="spatialOptions">空间参数覆盖。</param>
        /// <param name="concurrencyOptions">并发/冷却覆盖。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <param name="scope">所属播放作用域。</param>
        /// <returns>播放句柄。</returns>
        public AudioPlaybackHandle Play(AudioPreset preset, float? volume = null, bool? bLoop = null, bool? bInPool = null,
            AudioSpatialOptions? spatialOptions = null, AudioConcurrencyOptions? concurrencyOptions = null,
            CancellationToken cancellationToken = default, AudioPlaybackScope scope = null);

        /// <summary>
        /// 使用音效预设做显式 2D 播放。
        /// </summary>
        /// <param name="preset">预设。</param>
        /// <param name="volume">音量覆盖。</param>
        /// <param name="bLoop">循环覆盖。</param>
        /// <param name="bInPool">缓存保留覆盖。</param>
        /// <param name="spatialOptions">空间参数覆盖。</param>
        /// <param name="concurrencyOptions">并发/冷却覆盖。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <param name="scope">所属播放作用域。</param>
        /// <returns>播放句柄。</returns>
        public AudioPlaybackHandle Play2D(AudioPreset preset, float? volume = null, bool? bLoop = null, bool? bInPool = null,
            AudioSpatialOptions? spatialOptions = null, AudioConcurrencyOptions? concurrencyOptions = null,
            CancellationToken cancellationToken = default, AudioPlaybackScope scope = null);

        /// <summary>
        /// 使用音效预设做定点 3D 播放。
        /// </summary>
        /// <param name="preset">预设。</param>
        /// <param name="worldPosition">提交时的世界坐标。</param>
        /// <param name="volume">音量覆盖。</param>
        /// <param name="bLoop">循环覆盖。</param>
        /// <param name="bInPool">缓存保留覆盖。</param>
        /// <param name="spatialOptions">空间参数覆盖。</param>
        /// <param name="concurrencyOptions">并发/冷却覆盖。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <param name="scope">所属播放作用域。</param>
        /// <returns>播放句柄。</returns>
        public AudioPlaybackHandle PlayAt(AudioPreset preset, Vector3 worldPosition, float? volume = null, bool? bLoop = null,
            bool? bInPool = null, AudioSpatialOptions? spatialOptions = null,
            AudioConcurrencyOptions? concurrencyOptions = null, CancellationToken cancellationToken = default,
            AudioPlaybackScope scope = null);

        /// <summary>
        /// 使用音效预设做跟随 3D 播放。
        /// </summary>
        /// <param name="preset">预设。</param>
        /// <param name="target">跟随目标。</param>
        /// <param name="localOffset">目标局部坐标偏移。</param>
        /// <param name="targetLostPolicy">目标丢失策略。</param>
        /// <param name="volume">音量覆盖。</param>
        /// <param name="bLoop">循环覆盖。</param>
        /// <param name="bInPool">缓存保留覆盖。</param>
        /// <param name="spatialOptions">空间参数覆盖。</param>
        /// <param name="concurrencyOptions">并发/冷却覆盖。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <param name="scope">所属播放作用域。</param>
        /// <returns>播放句柄。</returns>
        public AudioPlaybackHandle PlayFollow(AudioPreset preset, Transform target, Vector3 localOffset,
            AudioTargetLostPolicy targetLostPolicy = AudioTargetLostPolicy.Stop, float? volume = null, bool? bLoop = null,
            bool? bInPool = null, AudioSpatialOptions? spatialOptions = null,
            AudioConcurrencyOptions? concurrencyOptions = null, CancellationToken cancellationToken = default,
            AudioPlaybackScope scope = null);

        /// <summary>
        /// UI 点击音效专用入口：固定非循环、异步、允许缓存，并按规范资源键与音量做同帧去重。
        /// </summary>
        /// <remarks>
        /// 该入口不提供独立播放取消令牌，也不返回可共享的控制句柄；需要停止、取消、等待或循环的调用请使用
        /// <see cref="Play"/> 系列入口。
        /// </remarks>
        /// <param name="location">资源地址。</param>
        /// <param name="volume">音量（0-1）。</param>
        /// <returns>本次是否提交了播放请求；同帧重复调用返回 false。</returns>
        public bool PlayUiSound(string location, float volume = 1.0f);

        /// <summary>
        /// 创建播放作用域：由角色、窗口或场景业务持有，用于批量管理一组请求的生命周期。
        /// </summary>
        /// <param name="name">调试用显示名。</param>
        /// <param name="lifetimeToken">业务已有生命周期令牌；取消等同关闭作用域。</param>
        /// <returns>作用域；模块未初始化时返回 null。</returns>
        public AudioPlaybackScope CreateScope(string name = null, CancellationToken lifetimeToken = default);

        /// <summary>
        /// 停止某类声音播放。
        /// </summary>
        /// <param name="type">声音类型。</param>
        /// <param name="fadeout">是否渐消。</param>
        public void Stop(AudioType type, bool fadeout);

        /// <summary>
        /// 停止所有声音。
        /// </summary>
        /// <param name="fadeout">是否渐消。</param>
        public void StopAll(bool fadeout);

        /// <summary>
        /// 预加载音频并保留缓存。
        /// </summary>
        /// <param name="location">资源地址。</param>
        /// <param name="cancellationToken">取消令牌：取消只停止等待，不取消其他请求仍需要的加载。</param>
        /// <returns>是否可用；加载失败或取消均为 false。</returns>
        public UniTask<bool> PreloadAsync(string location, CancellationToken cancellationToken = default);

        /// <summary>
        /// 批量预加载音频并保留缓存；按规范键去重并使用有上限的并发。
        /// </summary>
        /// <param name="locations">资源地址集合。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>成功预加载的数量。</returns>
        public UniTask<int> PreloadAsync(IReadOnlyList<string> locations, CancellationToken cancellationToken = default);

        /// <summary>
        /// 解除指定资源的缓存保留；正在播放的租约继续有效。
        /// </summary>
        /// <param name="list">AudioClip的AssetPath集合。</param>
        public void RemoveClipFromPool(List<string> list);

        /// <summary>
        /// 清除全部缓存保留；正在播放的租约继续有效。
        /// </summary>
        public void CleanSoundPool();

        /// <summary>
        /// 获取分类的配置默认音量。
        /// </summary>
        public float GetCategoryDefaultVolume(AudioType type);

        /// <summary>
        /// 获取分类的配置默认开关。
        /// </summary>
        public bool GetCategoryDefaultEnable(AudioType type);

        /// <summary>
        /// 生成只读诊断快照；按需调用，不每帧分配。
        /// </summary>
        /// <returns>当前音频模块快照。</returns>
        public AudioModuleSnapshot CreateSnapshot();
    }
}
