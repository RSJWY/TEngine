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
        /// 当前缓存项数量（只读诊断，不暴露句柄所有权）。
        /// </summary>
        public int CachedClipCount { get; }

        /// <summary>
        /// 初始化音频模块。
        /// </summary>
        /// <param name="audioGroupConfigs">音频轨道组配置。</param>
        /// <param name="instanceRoot">实例化根节点；传入的根节点由调用方负责销毁。</param>
        /// <param name="audioMixer">音频混响器。</param>
        /// <exception cref="GameFrameworkException"></exception>
        public void Initialize(AudioGroupConfig[] audioGroupConfigs, Transform instanceRoot = null, AudioMixer audioMixer = null);

        /// <summary>
        /// 重启音频模块：结束全部请求、销毁自有节点并按原配置重建，保留用户音量与开关。
        /// </summary>
        public void Restart();

        /// <summary>
        /// 播放音频接口。
        /// </summary>
        /// <remarks>
        /// 超过最大发声数时按分类策略让位：UISound 立即抢占最早开始的有效通道，其他分类沿用淡出让位。
        /// 返回句柄绑定本次播放，通道复用后旧句柄失效；不再直接暴露可复用的通道对象。
        /// </remarks>
        /// <param name="type">声音类型。</param>
        /// <param name="location">声音资源地址。</param>
        /// <param name="bLoop">是否循环播放。</param>
        /// <param name="volume">音量（0-1.0）。</param>
        /// <param name="bAsync">是否异步加载；默认 true。</param>
        /// <param name="bInPool">是否保留资源缓存。</param>
        /// <param name="cancellationToken">取消令牌：取消只结束本次播放。</param>
        /// <returns>播放句柄；模块未初始化或音频后端被禁用时返回 null。</returns>
        public AudioPlaybackHandle Play(AudioType type, string location, bool bLoop = false, float volume = 1.0f,
            bool bAsync = true, bool bInPool = false, CancellationToken cancellationToken = default);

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
        /// 批量预加载音频并保留缓存。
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
    }
}
