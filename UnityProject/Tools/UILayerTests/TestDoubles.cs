// 仅用于 .NET 逻辑回归。真实 UIModule/UIWindow/UIWidget/UIBase/特效源码由 csproj 直接链接。
// 不模拟 Canvas 原生渲染、EventSystem 射线、Unity 延迟 Destroy、PlayerLoop 或资源引用计数。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace UnityEngine
{
    public class Object
    {
        public string name;
        public bool Destroyed;
        public static void Destroy(Object value)
        {
            if (ReferenceEquals(value, null)) return;
            value.Destroyed = true;
            if (value is GameObject go)
            {
                foreach (var child in go.transform.Children.ToArray()) Destroy(child.gameObject);
                foreach (var component in go.Components) component.Destroyed = true;
            }
        }
        public static void DontDestroyOnLoad(Object value) { }
        public static GameObject Instantiate(GameObject value, Transform parent) => throw new NotSupportedException("Tests use the fake resource factory, not prefab cloning.");
        public static bool operator ==(Object a, Object b) => (ReferenceEquals(a, null) || a.Destroyed)
            ? ReferenceEquals(b, null) || b.Destroyed : ReferenceEquals(a, b);
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object value) => ReferenceEquals(this, value);
        public override int GetHashCode() => base.GetHashCode();
    }
    public class Component : Object
    {
        public GameObject gameObject;
        public Transform transform => gameObject.transform;
        public T GetComponent<T>() where T : Component => gameObject.GetComponent<T>();
        public T GetComponentInParent<T>() where T : Component => gameObject.GetComponentInParent<T>();
        public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T : Component => gameObject.GetComponentsInChildren<T>(includeInactive);
    }
    public class Behaviour : Component { public bool enabled = true; }
    public class MonoBehaviour : Behaviour { }
    public class Transform : Component
    {
        public readonly List<Transform> Children = new();
        public Transform parent { get; private set; }
        public Vector3 localPosition, localScale;
        public void SetParent(Transform value)
        {
            parent?.Children.Remove(this);
            parent = value;
            value?.Children.Add(this);
        }
        public bool IsChildOf(Transform value)
        {
            for (var node = this; node != null; node = node.parent)
                if (ReferenceEquals(node, value)) return true;
            return false;
        }
        public Transform Find(string path)
        {
            Transform node = this;
            foreach (string part in path.Split('/'))
            {
                node = node.Children.FirstOrDefault(c => c.gameObject.name == part && c != null);
                if (node == null) return null;
            }
            return node;
        }
    }
    public class RectTransform : Transform { public Vector2 offsetMin, offsetMax; }
    public class GameObject : Object
    {
        public readonly List<Component> Components = new();
        public readonly RectTransform transform;
        public int layer = 5;
        public bool activeSelf = true;
        public GameObject(string value)
        {
            name = value;
            transform = new RectTransform { gameObject = this, name = value };
            Components.Add(transform);
        }
        public void SetActive(bool value) => activeSelf = value;
        public T AddComponent<T>() where T : Component, new()
        {
            T value = new() { gameObject = this, name = name };
            Components.Add(value);
            return value;
        }
        public T GetComponent<T>() where T : Component => Components.OfType<T>().FirstOrDefault(c => c != null);
        public T GetComponentInChildren<T>() where T : Component => GetComponentsInChildren<T>().FirstOrDefault();
        public T GetComponentInParent<T>() where T : Component
        {
            for (Transform node = transform; node != null; node = node.parent)
                if (node.gameObject.GetComponent<T>() is T component) return component;
            return null;
        }
        public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T : Component
        {
            var result = new List<T>();
            void Visit(Transform node)
            {
                if (node == null || node.gameObject == null || (!includeInactive && !node.gameObject.activeSelf)) return;
                result.AddRange(node.gameObject.Components.OfType<T>().Where(c => c != null));
                foreach (var child in node.Children) Visit(child);
            }
            Visit(transform);
            return result.ToArray();
        }
        public static GameObject Find(string name) => null;
    }
    public class Camera : Behaviour { }
    public class Canvas : Behaviour
    {
        public int sortingOrder, sortingLayerID;
        public bool overrideSorting;
        public string sortingLayerName;
    }
    public class Renderer : Component { public int sortingOrder, sortingLayerID; }
    public struct Vector2 { public float x, y; public Vector2(float x, float y) { this.x = x; this.y = y; } }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => default;
        public static Vector3 one => new(1, 1, 1);
    }
    public struct Rect
    {
        public Vector2 position, size;
        public float x => position.x;
        public float y => position.y;
        public float width => size.x;
        public float height => size.y;
        public Rect(float x, float y, float w, float h) { position = new(x,y); size = new(w,h); }
    }
    public static class Screen { public static int width = 1920, height = 1080; }
    public static class LayerMask { public static int NameToLayer(string name) => 5; }
    public static class Time { public static float deltaTime = 1f / 60f; }
    public static class Application { public static bool isEditor = true; }
    public static class Debug { public static bool isDebugBuild = true; }
    public static class Resources { public static T Load<T>(string location) => throw new NotSupportedException(); }
    [AttributeUsage(AttributeTargets.Field)] public sealed class SerializeField : Attribute { }
}
namespace UnityEngine.UI
{
    public class GraphicRaycaster : UnityEngine.Behaviour { }
    public class CanvasScaler : UnityEngine.Behaviour { public UnityEngine.Vector2 referenceResolution = new(1920,1080); }
}
namespace UnityEngine.Rendering { public class SortingGroup : UnityEngine.Component { public int sortingOrder, sortingLayerID; } }

namespace Cysharp.Threading.Tasks
{
    [AsyncMethodBuilder(typeof(UniTaskBuilder))]
    public readonly struct UniTask(Task task)
    {
        public TaskAwaiter GetAwaiter() => (task ?? Task.CompletedTask).GetAwaiter();
        public static UniTask Yield(CancellationToken cancellationToken = default) => new(Task.Delay(1, cancellationToken));
    }
    [AsyncMethodBuilder(typeof(UniTaskBuilder<>))]
    public readonly struct UniTask<T>(Task<T> task) { public TaskAwaiter<T> GetAwaiter() => task.GetAwaiter(); }
    [AsyncMethodBuilder(typeof(UniTaskVoidBuilder))]
    public readonly struct UniTaskVoid(Task task) { public Task Task => task; }
    public struct UniTaskBuilder
    {
        private AsyncTaskMethodBuilder builder;
        public static UniTaskBuilder Create() => new() { builder = AsyncTaskMethodBuilder.Create() };
        public UniTask Task => new(builder.Task);
        public void SetResult() => builder.SetResult();
        public void SetException(Exception e) => builder.SetException(e);
        public void SetStateMachine(IAsyncStateMachine m) => builder.SetStateMachine(m);
        public void Start<T>(ref T m) where T : IAsyncStateMachine => builder.Start(ref m);
        public void AwaitOnCompleted<TA,TS>(ref TA a,ref TS s) where TA:INotifyCompletion where TS:IAsyncStateMachine => builder.AwaitOnCompleted(ref a,ref s);
        public void AwaitUnsafeOnCompleted<TA,TS>(ref TA a,ref TS s) where TA:ICriticalNotifyCompletion where TS:IAsyncStateMachine => builder.AwaitUnsafeOnCompleted(ref a,ref s);
    }
    public struct UniTaskBuilder<T>
    {
        private AsyncTaskMethodBuilder<T> builder;
        public static UniTaskBuilder<T> Create() => new() { builder = AsyncTaskMethodBuilder<T>.Create() };
        public UniTask<T> Task => new(builder.Task);
        public void SetResult(T result) => builder.SetResult(result);
        public void SetException(Exception e) => builder.SetException(e);
        public void SetStateMachine(IAsyncStateMachine m) => builder.SetStateMachine(m);
        public void Start<TS>(ref TS m) where TS:IAsyncStateMachine => builder.Start(ref m);
        public void AwaitOnCompleted<TA,TS>(ref TA a,ref TS s) where TA:INotifyCompletion where TS:IAsyncStateMachine => builder.AwaitOnCompleted(ref a,ref s);
        public void AwaitUnsafeOnCompleted<TA,TS>(ref TA a,ref TS s) where TA:ICriticalNotifyCompletion where TS:IAsyncStateMachine => builder.AwaitUnsafeOnCompleted(ref a,ref s);
    }
    public struct UniTaskVoidBuilder
    {
        private AsyncTaskMethodBuilder builder;
        public static UniTaskVoidBuilder Create() => new() { builder = AsyncTaskMethodBuilder.Create() };
        public UniTaskVoid Task => new(builder.Task);
        public void SetResult() => builder.SetResult();
        public void SetException(Exception e) => builder.SetException(e);
        public void SetStateMachine(IAsyncStateMachine m) => builder.SetStateMachine(m);
        public void Start<T>(ref T m) where T:IAsyncStateMachine => builder.Start(ref m);
        public void AwaitOnCompleted<TA,TS>(ref TA a,ref TS s) where TA:INotifyCompletion where TS:IAsyncStateMachine => builder.AwaitOnCompleted(ref a,ref s);
        public void AwaitUnsafeOnCompleted<TA,TS>(ref TA a,ref TS s) where TA:ICriticalNotifyCompletion where TS:IAsyncStateMachine => builder.AwaitUnsafeOnCompleted(ref a,ref s);
    }
    public static class Extensions
    {
        public static readonly List<Task> Pending = new();
        public static void Forget(this UniTaskVoid task)
        {
            if (task.Task.IsCompleted) task.Task.GetAwaiter().GetResult();
            else Pending.Add(task.Task);
        }
        public static CancellationToken GetCancellationTokenOnDestroy(this UnityEngine.GameObject value) => default;
    }
}
namespace TEngine
{
    public class Singleton<T> where T:new()
    {
        public static T Instance { get; } = new();
        protected virtual void OnInit() { }
        protected virtual void OnRelease() { }
    }
    public interface IUpdate { void OnUpdate(); }
    public class GameFrameworkException(string message) : Exception(message) { }
    public static class Log
    {
        public static readonly List<string> Warnings = new();
        public static void Warning(string value) => Warnings.Add(value);
        public static void Error(string value) => throw new Exception(value);
        public static void Fatal(string value) => throw new Exception(value);
        public static void Assert(bool condition,string value) { if (!condition) throw new Exception(value); }
    }
    public interface ITimerModule { void RemoveTimer(int id); }
    public class FakeTimer : ITimerModule
    {
        private int id;
        public readonly Dictionary<int,Action<object>> Callbacks = new();
        public int AddTimer(Action<object> callback,int seconds) { Callbacks[++id]=callback; return id; }
        public void RemoveTimer(int key) => Callbacks.Remove(key);
        public void Fire(int key) { if (Callbacks.Remove(key,out var cb)) cb(null); }
    }
    public static class ModuleSystem { public static T GetModule<T>() => (T)(object)GameLogic.GameModule.Timer; }
    public static class MemoryPool { public static T Acquire<T>() where T:new() => new(); public static void Release(object value) { } }
    public sealed class GameEventMgr
    {
        public void AddEvent(int id,Action callback) { }
        public void AddEvent<T>(int id,Action<T> callback) { }
        public void AddEvent<T,U>(int id,Action<T,U> callback) { }
        public void AddEvent<T,U,V>(int id,Action<T,U,V> callback) { }
        public void AddEvent<T,U,V,W>(int id,Action<T,U,V,W> callback) { }
    }
    public enum DebuggerActiveWindowType { AlwaysOpen,OnlyOpenWhenDevelopment,OnlyOpenInEditor,HotkeyToggle }
    public class Debugger { public static Debugger Instance; public DebuggerActiveWindowType ActiveWindowType; }
}
namespace GameLogic
{
    public static class GameModule { public static UIModule UI => UIModule.Instance; public static TEngine.FakeTimer Timer = new(); }
    public class ErrorLogger { public ErrorLogger(UIModule module) { } public void Dispose() { } }
    public class SetUISafeFitHelper
    {
        public SetUISafeFitHelper() { }
        public SetUISafeFitHelper(UnityEngine.RectTransform rect,bool top,float t,bool bottom,float b) { }
        public void SetUIFit() { }
        public void SetUINotFit(UnityEngine.RectTransform rect) { }
        public void SetUINotFit(UnityEngine.RectTransform rect,UnityEngine.RectTransform other) { }
    }
    public interface IUIResourceLoader
    {
        UnityEngine.GameObject LoadGameObject(string location,UnityEngine.Transform parent = null);
        Cysharp.Threading.Tasks.UniTask<UnityEngine.GameObject> LoadGameObjectAsync(string location,UnityEngine.Transform parent = null,CancellationToken cancellationToken = default);
    }
    public class UIResourceLoader : IUIResourceLoader
    {
        public UnityEngine.GameObject LoadGameObject(string location,UnityEngine.Transform parent = null) => throw new NotSupportedException();
        public Cysharp.Threading.Tasks.UniTask<UnityEngine.GameObject> LoadGameObjectAsync(string location,UnityEngine.Transform parent = null,CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
