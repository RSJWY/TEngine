// 仅用于普通 .NET 的确定性逻辑回归，不模拟 Unity 音频输出或 YooAsset 真正卸载。
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public class Object
    {
        public string name;
        public bool Destroyed;
        public static void Destroy(Object value) { if (!ReferenceEquals(value, null)) value.Destroyed = true; }
        public static bool operator ==(Object a, Object b) => (ReferenceEquals(a, null) || a.Destroyed)
            ? ReferenceEquals(b, null) || b.Destroyed : ReferenceEquals(a, b);
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object value) => ReferenceEquals(this, value);
        public override int GetHashCode() => base.GetHashCode();
    }
    public class Transform : Object
    {
        public GameObject gameObject;
        public Transform parent;
        public Vector3 localPosition;
        public Quaternion localRotation;
        public Vector3 position { get => (parent == null ? Vector3.zero : parent.position) + localPosition;
            set => localPosition = value - (parent == null ? Vector3.zero : parent.position); }
        public void SetParent(Transform value) => parent = value;
        public Vector3 TransformPoint(Vector3 value) => position + value;
    }
    public class GameObject : Object
    {
        public Transform transform;
        public GameObject(string value) { name = value; transform = new Transform { gameObject = this }; }
        public T AddComponent<T>() where T : new() => new T();
    }
    public class AudioClip : Object { }
    public enum AudioRolloffMode { Logarithmic, Linear, Custom }
    public class AudioSource : Object
    {
        public bool playOnAwake, loop, isPlaying;
        public float volume, minDistance, maxDistance, spatialBlend, dopplerLevel;
        public AudioRolloffMode rolloffMode;
        public AudioClip clip;
        public Audio.AudioMixerGroup outputAudioMixerGroup;
        public int Plays;
        public void Play() { isPlaying = true; Plays++; }
        public void Stop() => isPlaying = false;
        public void Pause() => isPlaying = false;
        public void UnPause() => isPlaying = clip != null;
        public int GetInstanceID() => 1;
    }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x=x; this.y=y; this.z=z; }
        public static Vector3 zero => default;
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x+b.x,a.y+b.y,a.z+b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x-b.x,a.y-b.y,a.z-b.z);
    }
    public struct Quaternion { public static Quaternion identity => default; }
    public static class Time { public static float realtimeSinceStartup; }
    public static class Mathf
    {
        public static float Clamp01(float x) => Clamp(x,0,1);
        public static float Clamp(float x, float min, float max) => Math.Clamp(x,min,max);
        public static float Max(float a,float b) => Math.Max(a,b);
    }
    [AttributeUsage(AttributeTargets.Field)] public sealed class SerializeField : Attribute { }
    [AttributeUsage(AttributeTargets.Field)] public sealed class RangeAttribute : Attribute { public RangeAttribute(float min,float max) { } }
}
namespace UnityEngine.Serialization { }
namespace UnityEngine.Audio
{
    public class AudioMixerGroup : UnityEngine.Object { }
    public class AudioMixer
    {
        public AudioMixerGroup[] FindMatchingGroups(string path) => new[] { new AudioMixerGroup { name="Sound" } };
    }
}
namespace YooAsset
{
    public sealed class AssetInfo
    {
        public string PackageName = "Game";
        public string AssetPath;
    }
    public sealed class AssetHandle
    {
        private Action<AssetHandle> _completed;
        public bool IsValid = true;
        public bool Done;
        public UnityEngine.Object AssetObject;
        public int Disposals;
        public event Action<AssetHandle> Completed
        {
            add { if (Done) value(this); else _completed += value; }
            remove { _completed -= value; }
        }
        public void Complete(UnityEngine.AudioClip clip)
        {
            Done = true; AssetObject = clip; _completed?.Invoke(this);
        }
        public void Dispose() { Disposals++; IsValid = false; }
    }
}
namespace Cysharp.Threading.Tasks { public class UniTaskCompletionSource<T> { } }
namespace TEngine
{
    public interface IAudioModule { void CleanSoundPool(); }
    public interface IResourceModule
    {
        YooAsset.AssetInfo GetAssetInfo(string location);
        YooAsset.AssetHandle LoadAssetSyncHandle<T>(string location);
        YooAsset.AssetHandle LoadAssetAsyncHandle<T>(string location);
    }
    internal sealed class FakeResource : IResourceModule
    {
        internal readonly List<YooAsset.AssetHandle> Handles = new();
        public YooAsset.AssetInfo GetAssetInfo(string location) => new() { AssetPath = location };
        public YooAsset.AssetHandle LoadAssetSyncHandle<T>(string location)
        {
            var handle = LoadAssetAsyncHandle<T>(location);
            handle.Complete(new UnityEngine.AudioClip());
            return handle;
        }
        public YooAsset.AssetHandle LoadAssetAsyncHandle<T>(string location)
        {
            var handle = new YooAsset.AssetHandle(); Handles.Add(handle); return handle;
        }
    }
    public abstract class MemoryObject { public abstract void InitFromPool(); public abstract void RecycleToPool(); }
    public static class MemoryPool
    {
        public static T Alloc<T>() where T: MemoryObject,new() { T value=new(); value.InitFromPool(); return value; }
        public static void Dealloc(MemoryObject value) => value.RecycleToPool();
    }
    public static class ListPool<T>
    {
        public static List<T> Get() => new();
        public static void Recycle(List<T> list) => list.Clear();
    }
    public static class Utility { public static class Text { public static string Format(string format,params object[] args) => string.Format(format,args); } }
    public static class Log
    {
        public static void Error(string message) { }
        public static void Warning(string message) { }
    }
    public sealed class GameFrameworkException(string message) : Exception(message) { }
    internal sealed class AudioModule
    {
        internal AudioClipCache ClipCache;
        internal UnityEngine.Transform InstanceRoot = new UnityEngine.GameObject("Audio root").transform;
        internal AudioAgent Agent;
        internal int CloseCalls;
        internal void CompleteRequest(AudioPlaybackRequest request, AudioPlaybackResult result)
        {
            if(request.IsTerminal) return;
            request.Result=result; request.State=AudioPlaybackState.Finished; request.Channel=null;
            request.Scope?.RemoveMember(request); request.ReleaseBindings();
        }
        internal bool CategoryEnabled(AudioType type) => true;
        internal void SetCategoryEnabled(AudioType type,bool enabled) { }
        internal void NotifyTargetLost(AudioPlaybackRequest request) { }
        internal IDisposable BeginOperation() => new Operation();
        private sealed class Operation : IDisposable { public void Dispose() { } }
        internal void ApplyScopePause(AudioPlaybackScope scope,bool paused) => Agent?.ApplyScopePause(paused);
        internal int StopScopeMembers(AudioPlaybackScope scope,bool fadeout) => 0;
        internal void CloseScope(AudioPlaybackScope scope,AudioPlaybackResult result) { CloseCalls++; scope.CloseFromModule(); }
    }
}
