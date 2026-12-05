using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;

namespace TEngine
{
    /// <summary>
    /// 音频轨道（类别）：管理一组声源通道与按分类定义的让位策略。
    /// </summary>
    [Serializable]
    internal sealed class AudioCategory
    {
        private readonly AudioModule _module;
        private readonly AudioGroupConfig _audioGroupConfig;
        private readonly AudioMixer _audioMixer;
        private readonly AudioMixerGroup _audioMixerGroup;
        private readonly List<AudioAgent> _audioAgents = new List<AudioAgent>();

        /// <summary>
        /// 音频轨道构造函数。
        /// </summary>
        /// <param name="module">所属音频模块。</param>
        /// <param name="maxChannel">初始通道数。</param>
        /// <param name="audioMixer">音频混响器。</param>
        /// <param name="audioGroupConfig">音频轨道组配置。</param>
        public AudioCategory(AudioModule module, int maxChannel, AudioMixer audioMixer, AudioGroupConfig audioGroupConfig)
        {
            _module = module;
            _audioGroupConfig = audioGroupConfig;
            _audioMixer = audioMixer;

            if (audioMixer != null)
            {
                AudioMixerGroup[] groups = audioMixer.FindMatchingGroups(Utility.Text.Format("Master/{0}", audioGroupConfig.AudioType.ToString()));
                if (groups.Length > 0)
                {
                    _audioMixerGroup = groups[0];
                }
                else
                {
                    AudioMixerGroup[] masters = audioMixer.FindMatchingGroups("Master");
                    _audioMixerGroup = masters.Length > 0 ? masters[0] : null;
                }
            }

            if (maxChannel <= 0)
            {
                throw new GameFrameworkException($"音频分类 {audioGroupConfig.AudioType} 的通道数必须大于 0。");
            }

            string categoryName = _audioMixerGroup != null ? _audioMixerGroup.name : audioGroupConfig.AudioType.ToString();
            InstanceRoot = new GameObject(Utility.Text.Format("Audio Category - {0}", categoryName)).transform;
            InstanceRoot.SetParent(module.InstanceRoot);
            InstanceRoot.localPosition = Vector3.zero;

            try
            {
                for (int index = 0; index < maxChannel; index++)
                {
                    AudioAgent audioAgent = new AudioAgent();
                    _audioAgents.Add(audioAgent);
                    audioAgent.Init(module, this, index);
                }
            }
            catch
            {
                Destroy();
                throw;
            }
        }

        /// <summary>
        /// 音频分类类型。
        /// </summary>
        internal AudioType AudioType => _audioGroupConfig.AudioType;

        /// <summary>
        /// 音频混响器。
        /// </summary>
        internal AudioMixer AudioMixer => _audioMixer;

        /// <summary>
        /// 音频混响器组。
        /// </summary>
        internal AudioMixerGroup AudioMixerGroup => _audioMixerGroup;

        /// <summary>
        /// 音频组配置。
        /// </summary>
        internal AudioGroupConfig AudioGroupConfig => _audioGroupConfig;

        /// <summary>
        /// 实例化根节点。
        /// </summary>
        internal Transform InstanceRoot { get; }

        /// <summary>
        /// 该分类的通道集合。
        /// </summary>
        internal IReadOnlyList<AudioAgent> AudioAgents => _audioAgents;

        /// <summary>
        /// 音频轨道是否启用；等价于模块上的分类输出开关，不隐式停止播放。
        /// </summary>
        internal bool Enable
        {
            get => _module.CategoryEnabled(AudioType);
            set => _module.SetCategoryEnabled(AudioType, value);
        }

        /// <summary>
        /// 查找通道在混响器中对应的子组。
        /// </summary>
        internal AudioMixerGroup FindAgentMixerGroup(int index)
        {
            if (_audioMixer == null || _audioMixerGroup == null)
            {
                return null;
            }

            AudioMixerGroup[] groups = _audioMixer.FindMatchingGroups(
                Utility.Text.Format("Master/{0}/{1}", _audioMixerGroup.name, $"{_audioMixerGroup.name} - {index}"));
            return groups.Length > 0 ? groups[0] : null;
        }

        /// <summary>
        /// 尝试接受一次播放请求。
        /// </summary>
        /// <returns>是否有通道接受该请求；false 表示请求应被拒绝。</returns>
        internal bool TryPlay(AudioPlaybackRequest request)
        {
            AudioAgent idleAgent = FindIdleAgent();
            if (idleAgent != null)
            {
                idleAgent.StartRequest(request);
                return true;
            }

            AudioAgent preemptCandidate = FindPreemptCandidate();
            if (preemptCandidate == null)
            {
                return false;
            }

            // UISound 满通道立即抢占，其他分类沿用原有淡出时长让位
            float fadeDuration = AudioType == AudioType.UISound ? 0f : AudioAgent.FadeOutDuration;
            preemptCandidate.Enqueue(request, fadeDuration);
            return true;
        }

        /// <summary>
        /// 增加音频通道。
        /// </summary>
        internal void AddAudio(int num)
        {
            if (num <= 0)
            {
                return;
            }

            int startIndex = _audioAgents.Count;
            for (int i = 0; i < num; i++)
            {
                AudioAgent audioAgent = new AudioAgent();
                audioAgent.Init(_module, this, startIndex + i);
                _audioAgents.Add(audioAgent);
            }
        }

        /// <summary>
        /// 停止该分类的全部播放（含待播请求）。
        /// </summary>
        internal void Stop(bool fadeout)
        {
            for (int i = 0; i < _audioAgents.Count; i++)
            {
                _audioAgents[i].StopCurrent(fadeout);
            }
        }

        /// <summary>
        /// 关闭该分类：结束全部请求并释放资源租约。
        /// </summary>
        internal void Shutdown()
        {
            for (int i = 0; i < _audioAgents.Count; i++)
            {
                _audioAgents[i].Shutdown();
            }
        }

        /// <summary>
        /// 销毁该分类及其全部通道节点。
        /// </summary>
        internal void Destroy()
        {
            for (int i = 0; i < _audioAgents.Count; i++)
            {
                _audioAgents[i].Destroy();
            }

            _audioAgents.Clear();
            if (InstanceRoot != null)
            {
                UnityEngine.Object.Destroy(InstanceRoot.gameObject);
            }
        }

        /// <summary>
        /// 音频轨道轮询。
        /// </summary>
        /// <param name="realElapseSeconds">真实流逝时间；淡出按真实时间推进。</param>
        internal void Update(float realElapseSeconds)
        {
            for (int i = 0; i < _audioAgents.Count; i++)
            {
                _audioAgents[i].Update(realElapseSeconds);
            }
        }

        /// <summary>
        /// 统计各运行时状态的通道数量，供只读诊断使用。
        /// </summary>
        /// <param name="pending">待播（含作用域延迟启动）数量。</param>
        /// <param name="loading">加载中数量。</param>
        /// <param name="playing">播放中数量。</param>
        /// <param name="paused">暂停数量。</param>
        /// <param name="fadingOut">淡出中数量。</param>
        internal void CollectStateCounts(ref int pending, ref int loading, ref int playing, ref int paused, ref int fadingOut)
        {
            for (int i = 0; i < _audioAgents.Count; i++)
            {
                _audioAgents[i].CountStates(ref pending, ref loading, ref playing, ref paused, ref fadingOut);
            }
        }

        /// <summary>
        /// 应用作用域暂停门禁到本分类的通道。
        /// </summary>
        /// <param name="scope">作用域。</param>
        /// <param name="paused">是否暂停。</param>
        internal void ApplyScopePause(AudioPlaybackScope scope, bool paused)
        {
            for (int i = 0; i < _audioAgents.Count; i++)
            {
                AudioAgent agent = _audioAgents[i];
                AudioPlaybackRequest current = agent.CurrentRequest;
                if (current != null && ReferenceEquals(current.Scope, scope))
                {
                    agent.ApplyScopePause(paused);
                }
            }
        }

        private AudioAgent FindIdleAgent()
        {
            for (int i = 0; i < _audioAgents.Count; i++)
            {
                if (_audioAgents[i].IsIdle)
                {
                    return _audioAgents[i];
                }
            }

            return null;
        }

        /// <summary>
        /// 找出让位代价最低的通道：最早开始且未暂停的通道。
        /// </summary>
        private AudioAgent FindPreemptCandidate()
        {
            AudioAgent candidate = null;
            float earliest = float.MaxValue;
            for (int i = 0; i < _audioAgents.Count; i++)
            {
                AudioAgent audioAgent = _audioAgents[i];
                if (!audioAgent.IsPreemptible)
                {
                    continue;
                }

                if (audioAgent.StartTime < earliest)
                {
                    earliest = audioAgent.StartTime;
                    candidate = audioAgent;
                }
            }

            return candidate;
        }
    }
}
