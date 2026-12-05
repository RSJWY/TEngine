using System;
using System.Collections.Generic;
using System.Threading;

namespace TEngine
{
    /// <summary>
    /// 播放作用域：由角色、窗口或场景业务持有，用于批量管理一组播放请求的生命周期。
    /// </summary>
    /// <remarks>
    /// <para>首版为平级作用域，不引入父子树；身份由模块分配的稳定编号决定，显示名只用于调试。</para>
    /// <para>作用域只组织播放请求：成员结束即自动移除，不持有共享 Clip 的释放权，也不会自动
    /// <see cref="IAudioModule.CleanSoundPool"/>。</para>
    /// </remarks>
    public sealed class AudioPlaybackScope : IDisposable
    {
        private readonly AudioModule _module;
        private readonly HashSet<AudioPlaybackRequest> _members = new HashSet<AudioPlaybackRequest>();
        private readonly CancellationToken _lifetimeToken;
        private bool _closed;
        private bool _paused;

        internal AudioPlaybackScope(AudioModule module, long id, string name, CancellationToken lifetimeToken)
        {
            _module = module;
            _lifetimeToken = lifetimeToken;
            Id = id;
            Name = string.IsNullOrEmpty(name) ? $"Scope-{id}" : name;

            _closed = lifetimeToken.IsCancellationRequested;
        }

        /// <summary>
        /// 模块分配的稳定身份。
        /// </summary>
        public long Id { get; }

        /// <summary>
        /// 调试用显示名。
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// 是否已关闭；关闭后拒绝新请求，旧成员不再受控。
        /// </summary>
        public bool IsClosed => _closed || _lifetimeToken.IsCancellationRequested;

        internal bool LifetimeCanceled => _lifetimeToken.IsCancellationRequested;
        internal bool BelongsTo(AudioModule module) => ReferenceEquals(_module, module);

        /// <summary>
        /// 是否处于作用域暂停门禁状态。
        /// </summary>
        public bool IsPaused => _paused;

        /// <summary>
        /// 当前成员数量。
        /// </summary>
        public int MemberCount => _members.Count;

        /// <summary>
        /// 暂停作用域内的全部成员：已播放的声源暂停，加载中的继续准备但不发声，
        /// 待播与暂停期间新加入的请求也不会开始。
        /// </summary>
        /// <returns>是否由本次调用改变了状态。</returns>
        public bool PauseAll()
        {
            if (IsClosed || _paused)
            {
                return false;
            }

            _paused = true;
            _module.ApplyScopePause(this, true);
            return true;
        }

        /// <summary>
        /// 恢复作用域暂停门禁；不会恢复调用方通过句柄独立暂停的声音。
        /// </summary>
        /// <returns>是否由本次调用改变了状态。</returns>
        public bool ResumeAll()
        {
            if (IsClosed || !_paused)
            {
                return false;
            }

            _paused = false;
            _module.ApplyScopePause(this, false);
            return true;
        }

        /// <summary>
        /// 停止作用域内当前已有的全部成员；作用域仍然有效，可继续接受新请求。
        /// </summary>
        /// <param name="fadeout">是否淡出。</param>
        /// <returns>本次作用到的成员数量。</returns>
        public int StopAll(bool fadeout = true)
        {
            if (IsClosed)
            {
                return 0;
            }

            return _module.StopScopeMembers(this, fadeout);
        }

        /// <summary>
        /// 关闭作用域：立即终止全部成员与待播，并拒绝后续请求；重复调用安全。
        /// </summary>
        public void Dispose()
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _paused = false;
            _module.CloseScope(this, _lifetimeToken.IsCancellationRequested ? AudioPlaybackResult.Canceled : AudioPlaybackResult.Stopped);
        }

        internal void AddMember(AudioPlaybackRequest request)
        {
            if (request == null)
            {
                return;
            }

            _members.Add(request);
        }

        internal void RemoveMember(AudioPlaybackRequest request)
        {
            if (request == null)
            {
                return;
            }

            _members.Remove(request);
        }

        internal AudioPlaybackRequest[] CopyMembers()
        {
            if (_members.Count == 0)
            {
                return Array.Empty<AudioPlaybackRequest>();
            }

            AudioPlaybackRequest[] members = new AudioPlaybackRequest[_members.Count];
            _members.CopyTo(members);
            return members;
        }

        internal void CloseFromModule()
        {
            _closed = true;
            _paused = false;
            _members.Clear();
        }
    }
}
