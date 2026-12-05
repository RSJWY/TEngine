using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace TEngine.Editor.Audio
{
    /// <summary>编辑模式使用 Unity 的 Clip 预览通道，运行模式使用专属播放作用域。</summary>
    [InitializeOnLoad]
    internal static class AudioPreviewService
    {
        private static readonly System.Type AudioUtil = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil");
        private static readonly MethodInfo PlayClip = FindMethod("PlayPreviewClip", typeof(AudioClip), typeof(int), typeof(bool));
        private static readonly MethodInfo StopClips = FindMethod("StopAllPreviewClips");
        private static readonly MethodInfo IsClipPlaying = FindMethod("IsPreviewClipPlaying");
        private static AudioPlaybackScope _scope;
        private static AudioPlaybackHandle _handle;
        private static AudioClip _clip;
        private static UnityEngine.Object _owner;
        private static bool _ownsEditorPreview;

        static AudioPreviewService()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
            EditorApplication.playModeStateChanged += _ => Stop();
        }

        internal static AudioClip CurrentClip => _clip;
        internal static string Error { get; private set; }
        internal static bool IsPlaying => Application.isPlaying
            ? _handle != null && _handle.IsValid
            : _ownsEditorPreview && EditorPreviewPlaying();

        internal static void Play(UnityEngine.Object owner, AudioPreset preset, bool loop)
        {
            Stop();
            Error = null;
            _owner = owner;
            if (Application.isPlaying)
            {
                IAudioModule audio = ModuleSystem.GetModule<IAudioModule>();
                _scope = audio?.CreateScope("Editor audio preview");
                _handle = _scope == null ? null : audio.Play2D(preset, bLoop: loop, bInPool: false,
                    concurrencyOptions: default(AudioConcurrencyOptions), scope: _scope);
                if (_handle == null || !_handle.IsValid)
                {
                    Stop();
                    Error = "运行时试听未被接受，请检查模块状态、预设和资源地址。";
                    return;
                }
            }
            else
            {
                if (preset.EditorClip == null || PlayClip == null || StopClips == null || IsClipPlaying == null)
                {
                    Error = "当前 Unity 版本的本地音频预览入口不可用，或未指定 EditorClip。";
                    return;
                }
                if (EditorPreviewPlaying())
                {
                    Error = "Unity 编辑器预览通道正在使用，请先停止其他 Clip 试听。";
                    return;
                }
                try
                {
                    PlayClip.Invoke(null, new object[] { preset.EditorClip, 0, loop });
                    _ownsEditorPreview = true;
                }
                catch (Exception exception)
                {
                    Error = "本地音频预览不可用：" + exception.GetBaseException().Message;
                    return;
                }
            }

            _clip = preset.EditorClip;
            EditorApplication.update += Tick;
        }

        internal static void StopOwned(UnityEngine.Object owner)
        {
            if (ReferenceEquals(owner, _owner)) Stop();
        }

        internal static void Stop()
        {
            EditorApplication.update -= Tick;
            _scope?.Dispose();
            _scope = null;
            _handle = null;
            if (_ownsEditorPreview)
            {
                _ownsEditorPreview = false;
                try { StopClips?.Invoke(null, null); }
                catch (Exception exception) { Error = exception.GetBaseException().Message; }
            }
            _clip = null;
            _owner = null;
        }

        private static MethodInfo FindMethod(string name, params System.Type[] types) => AudioUtil?.GetMethod(name,
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, types, null);

        private static bool EditorPreviewPlaying()
        {
            try { return IsClipPlaying != null && (bool)IsClipPlaying.Invoke(null, null); }
            catch { return false; }
        }

        private static void Tick()
        {
            if (!IsPlaying) Stop();
        }
    }
}
