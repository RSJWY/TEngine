using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using GameLogic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

internal static class RegressionTests
{
    private static UIModule UI => UIModule.Instance;
    private static readonly FieldInfo StackField = typeof(UIModule).GetField("_uiStack", BindingFlags.Instance | BindingFlags.NonPublic);
    private static List<UIWindow> Stack => (List<UIWindow>)StackField.GetValue(UI);
    private static FakeResource resource;
    private static int passed;

    private static void Main()
    {
        Run("old enum IDs and source-compatible constructors", () =>
        {
            Equal(0,(int)UILayer.Bottom); Equal(1,(int)UILayer.UI); Equal(2,(int)UILayer.Top);
            Equal(3,(int)UILayer.Tips); Equal(4,(int)UILayer.System);
            Equal(1,new WindowAttribute(1).WindowLayer);
            Equal(1,new WindowAttribute(UILayer.UI).WindowLayer);
            Equal(true,new WindowAttribute(UILayer.UI,true).FromResources);
            Equal("panel",new WindowAttribute(UILayer.UI,true,"panel").Location);
        });
        Run("eight semantic layers are ordered independently of IDs", () =>
        {
            var layers = new[] { UILayer.Bottom,UILayer.HUD,UILayer.UI,UILayer.Top,UILayer.Popup,UILayer.Tips,UILayer.Loading,UILayer.System };
            for (int i=0;i<layers.Length;i++) Equal(i,UILayerUtility.GetSortOrder((int)layers[i]));
            Equal(-1,UILayerUtility.GetSortOrder(-1)); Equal(8,UILayerUtility.GetSortOrder(8));
        });
        Run("mixed insertion uses semantic order and depth bands", () =>
        {
            foreach(var type in new[] { typeof(Toast),typeof(Hud),typeof(SystemWindow),typeof(Page),typeof(Popup),typeof(Bottom),typeof(Loading),typeof(Top) }) UI.ShowUI(type);
            Equal("Bottom,Hud,Page,Top,Popup,Toast,Loading,SystemWindow",string.Join(",",Stack.Select(w=>w.GetType().Name)));
            for (int i=0;i<Stack.Count;i++) Equal(i*2000,Stack[i].Depth);
        });
        Run("reopen raises only within the same layer", () =>
        {
            Show<Page>(); Show<Page2>(); var popup=Show<Popup>(); var page=Show<Page>();
            Equal(typeof(Page).FullName,UI.GetTopWindow(UILayer.UI));
            Equal(typeof(Popup).FullName,UI.GetTopWindow());
            Equal(4100,page.Depth); Equal(8000,popup.Depth); Equal(3,Stack.Count);
        });
        Run("twentieth slot fits; twenty-first rejected before loading or insertion", () =>
        {
            Type marker=typeof(int);
            for(int i=0;i<20;i++) { UI.ShowUI(typeof(CountWindow<>).MakeGenericType(marker)); marker=typeof(Slot<>).MakeGenericType(marker); }
            Equal(5900,Stack.Last().Depth); Equal(20,resource.Loads);
            Throws<ArgumentOutOfRangeException>(()=>UI.ShowUI(typeof(CountWindow<>).MakeGenericType(marker)));
            Equal(20,Stack.Count); Equal(20,resource.Loads);
            Show<Top>(); Equal(6000,Stack.Last().Depth);
        });
        Run("hidden windows still reserve capacity", () =>
        {
            Show<Page>(); UI.HideUI<Page>();
            Type marker=typeof(int);
            for(int i=0;i<19;i++) { UI.ShowUI(typeof(CountWindow<>).MakeGenericType(marker)); marker=typeof(Slot<>).MakeGenericType(marker); }
            Throws<ArgumentOutOfRangeException>(()=>UI.ShowUI<Page2>());
            Equal(20,Stack.Count);
        });
        Run("custom integer layers and full-band signed depth limits", () =>
        {
            var low=Show<CustomLow>(); var high=Show<CustomHigh>(); Show<Page>();
            Equal(-2000,low.Depth); Equal(16000,high.Depth);
            Equal(-32000,UILayerUtility.GetWindowDepth(-16,0));
            Equal(31900,UILayerUtility.GetWindowDepth(15,19));
            Throws<ArgumentOutOfRangeException>(()=>UILayerUtility.GetWindowDepth(16,0));
            Throws<ArgumentOutOfRangeException>(()=>UILayerUtility.GetWindowDepth(int.MaxValue,0));
            Throws<ArgumentOutOfRangeException>(()=>UILayerUtility.GetWindowDepth(-17,0));
            Throws<ArgumentOutOfRangeException>(()=>UILayerUtility.GetWindowDepth(1,-1));
        });
        Run("visible top filters hidden cached entries without changing old query", () =>
        {
            Show<Page>(); Show<Popup>(); UI.HideUI<Popup>();
            Equal(typeof(Popup).FullName,UI.GetTopWindow());
            Equal(typeof(Page).FullName,UI.GetTopVisibleWindow());
            Equal("",UI.GetTopVisibleWindow(UILayer.Popup));
            Equal(typeof(Page).FullName,UI.GetTopVisibleWindow((int)UILayer.UI));
        });
        Run("visible top filters unready loading entry", () =>
        {
            Show<Page>(); resource.Deferred=true; UI.ShowUIAsync<Popup>();
            Equal(typeof(Popup).FullName,UI.GetTopWindow());
            Equal(typeof(Page).FullName,UI.GetTopVisibleWindow());
            resource.Complete(0); Drain();
            Equal(typeof(Popup).FullName,UI.GetTopVisibleWindow());
        });
        Run("fullscreen hides HUD by default, preserves explicit exemption and higher tips", () =>
        {
            var hud=Show<Hud>(); var pinned=Show<PinnedHud>(); Show<FullPage>(); var toast=Show<Toast>();
            Equal(false,hud.Visible); Equal(true,pinned.Visible); Equal(true,toast.Visible);
            UI.HideUI<PinnedHud>(); UI.CloseUI<FullPage>();
            Equal(false,pinned.Visible); Equal(true,hud.Visible);
        });
        Run("loading hides tips and popup but not higher system window", () =>
        {
            var page=Show<Page>(); var popup=Show<Popup>(); var toast=Show<Toast>();
            Show<FullLoading>(); var system=Show<SystemWindow>();
            Equal(false,page.Visible); Equal(false,popup.Visible); Equal(false,toast.Visible); Equal(true,system.Visible);
            UI.CloseUI<FullLoading>(); Equal(true,page.Visible); Equal(true,popup.Visible); Equal(true,toast.Visible);
        });
        Run("both retain-window close overloads restore occluded window and compact depth", () =>
        {
            Show<Page2>(); var page=Show<Page>(); Show<FullLoading>();
            Equal(false,page.Visible); UI.CloseAllWithOut(page);
            Equal(1,Stack.Count); Equal(true,page.Visible); Equal(4000,page.Depth);
            Show<FullLoading>(); UI.CloseAllWithOut<Page>(); Equal(true,page.Visible); Equal(1,Stack.Count);
        });
        Run("hiding and timer-closing fullscreen restores lower window", () =>
        {
            var page=Show<Page>(); var loading=Show<FullLoading>(); UI.HideUI<FullLoading>();
            Equal(true,page.Visible); Equal(false,loading.Visible);
            GameModule.Timer.Fire(loading.HideTimerId); Equal(1,Stack.Count); Equal(true,page.Visible);
        });
        Run("late lower-layer load cannot overtake already loaded higher layer", () =>
        {
            resource.Deferred=true; UI.ShowUIAsync<Page>(); UI.ShowUIAsync<FullLoading>();
            resource.Complete(1); Drain(); resource.Complete(0); Drain();
            var page=Find<Page>(); var loading=Find<FullLoading>();
            Equal(4000,page.Depth); Equal(12000,loading.Depth); Equal(false,page.Visible); Equal(true,loading.Visible);
        });
        Run("loaded prefab root order reset does not leak into child offsets", () =>
        {
            resource.Factory = name => { var go=Panel(name); go.GetComponent<Canvas>().sortingOrder=9999; Child(go,"child",7); return go; };
            var page=Show<Page>(); Equal(4000,page.Depth); Equal(4007,page.FindChildComponent<Canvas>("child").sortingOrder);
        });
        Run("OnCreate and runtime widgets follow parent reorder with nested offsets", () =>
        {
            var page=Show<WidgetPage>();
            var child=Child(page.gameObject,"runtime",5); var widget=page.CreateWidget<CountingWidget>(child);
            var nested=Child(child,"nested",3); var nestedWidget=widget.CreateWidget<CountingWidget>(nested);
            Show<Page2>(); Show<WidgetPage>();
            Equal(4105,child.GetComponent<Canvas>().sortingOrder);
            Equal(4108,nested.GetComponent<Canvas>().sortingOrder);
            Equal(4111,page.FindChildComponent<Canvas>("created").sortingOrder);
            True(widget.Sorts>0); True(nestedWidget.Sorts>0);
        });
        Run("raw Canvas created during OnCreate is registered without a widget wrapper", () =>
        {
            var page=Show<RawCreatePage>(); Show<Page>(); Show<RawCreatePage>();
            Equal(4113,page.FindChildComponent<Canvas>("raw-created").sortingOrder);
        });
        Run("widgets created while hidden inherit hidden layer and disabled raycasters", () =>
        {
            var page=Show<Page>(); UI.HideUI<Page>();
            var child=Child(page.gameObject,"hidden",4); var ray=child.AddComponent<GraphicRaycaster>();
            page.CreateWidget<CountingWidget>(child);
            Equal(2,child.layer); Equal(false,ray.enabled);
            Show<Page>(); Equal(5,child.layer); Equal(true,ray.enabled);
        });
        Run("authored disabled raycaster is not forcibly enabled on re-show", () =>
        {
            var page=Show<Page>(); var child=Child(page.gameObject,"disabled",0);
            var ray=child.AddComponent<GraphicRaycaster>(); ray.enabled=false;
            page.CreateWidget<CountingWidget>(child); UI.HideUI<Page>(); Show<Page>(); Equal(false,ray.enabled);
        });
        Run("business input lock survives reorder and hide/show", () =>
        {
            var page=Show<Page>(); page.GraphicRaycaster.enabled=false;
            Show<Page2>(); Show<Page>(); Equal(false,page.GraphicRaycaster.enabled);
            UI.HideUI<Page>(); Show<Page>(); Equal(false,page.GraphicRaycaster.enabled);
        });
        Run("raw hierarchy refresh discovers and prunes components without offset drift", () =>
        {
            var page=Show<Page>(); var child=Child(page.gameObject,"raw",9); page.RefreshHierarchy();
            for(int i=0;i<3;i++) page.RefreshHierarchy();
            Show<Page2>(); Show<Page>(); Equal(4109,child.GetComponent<Canvas>().sortingOrder);
            child.transform.SetParent(null); page.RefreshHierarchy(); UI.CloseUI<Page2>();
            Equal(4109,child.GetComponent<Canvas>().sortingOrder);
        });
        Run("invalid local canvas offsets are diagnosed and clamped within slot", () =>
        {
            var page=Show<Page>(); var high=Child(page.gameObject,"high",150); var low=Child(page.gameObject,"low",-5);
            page.RefreshHierarchy(); Equal(4099,high.GetComponent<Canvas>().sortingOrder); Equal(4000,low.GetComponent<Canvas>().sortingOrder);
            True(TEngine.Log.Warnings.Count>=2);
            Throws<ArgumentOutOfRangeException>(()=>page.Depth=32700);
        });
        Run("effect renderer and sorting group follow new canvas depth and layer", () =>
        {
            var page=Show<Page>(); var child=Child(page.gameObject,"fx",10);
            var effect=child.AddComponent<UIEffectSortingOrder>(); var renderer=child.AddComponent<Renderer>();
            page.CreateWidget<CountingWidget>(child); effect.SetOrderOffset(2);
            Equal(4012,renderer.sortingOrder);
            Show<Page2>(); Show<Page>(); Equal(4112,renderer.sortingOrder);
            var group=child.AddComponent<SortingGroup>(); effect.RefreshOrder(); Equal(4112,group.sortingOrder);
            page.Canvas.sortingLayerID=3; page.RefreshHierarchy(); Equal(3,group.sortingLayerID);
        });
        Run("effect later offset updates cannot escape slot or overflow arithmetic", () =>
        {
            var page=Show<Page>(); var child=Child(page.gameObject,"fx",10);
            var effect=child.AddComponent<UIEffectSortingOrder>(); var renderer=child.AddComponent<Renderer>();
            page.CreateWidget<CountingWidget>(child);
            effect.SetOrderOffset(int.MaxValue); Equal(4099,renderer.sortingOrder);
            effect.ResetCache(); effect.RefreshOrder(); Equal(4099,renderer.sortingOrder);
            effect.SetOrderOffset(int.MinValue); Equal(4000,renderer.sortingOrder);
        });
        Run("plain effect renderer follows hidden canvas culling layer", () =>
        {
            var page=Show<Page>(); var fx=new GameObject("fx"); fx.transform.SetParent(page.transform);
            fx.AddComponent<UIEffectSortingOrder>(); var renderer=fx.AddComponent<Renderer>();
            page.RefreshHierarchy(); UI.HideUI<Page>(); Equal(2,renderer.gameObject.layer);
            Show<Page>(); Equal(5,renderer.gameObject.layer);
        });
        Run("explicit refresh rebinds moved effect to the new nearest canvas", () =>
        {
            var page=Show<Page>(); var left=Child(page.gameObject,"left",5); var right=Child(page.gameObject,"right",9);
            var fx=new GameObject("fx"); fx.transform.SetParent(left.transform);
            var effect=fx.AddComponent<UIEffectSortingOrder>(); var renderer=fx.AddComponent<Renderer>();
            page.RefreshHierarchy(); effect.SetOrderOffset(2); Equal(4007,renderer.sortingOrder);
            fx.transform.SetParent(right.transform); page.RefreshHierarchy(); Equal(4011,renderer.sortingOrder);
        });
        Run("Both mode preserves child effect offsets across repeated reorder", () =>
        {
            var page=Show<Page>(); var child=Child(page.gameObject,"fx",10);
            var renderer=child.AddComponent<Renderer>(); renderer.sortingOrder=3;
            var group=child.AddComponent<SortingGroup>(); group.sortingOrder=5;
            var effect=child.AddComponent<UIEffectSortingOrder>();
            typeof(UIEffectSortingOrder).GetField("m_keepChildOrder",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(effect,true);
            typeof(UIEffectSortingOrder).GetField("m_applyTarget",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(effect,UIEffectSortingOrder.ApplyTarget.Both);
            page.RefreshHierarchy(); Show<Page2>(); Show<Page>(); page.RefreshHierarchy();
            Equal(4113,renderer.sortingOrder); Equal(4115,group.sortingOrder);
        });
        Run("destroying widget unregisters tracked canvas raycaster and effect", () =>
        {
            var page=Show<Page>(); var child=Child(page.gameObject,"widget",3);
            child.AddComponent<GraphicRaycaster>(); child.AddComponent<UIEffectSortingOrder>();
            var widget=page.CreateWidget<CountingWidget>(child); widget.Destroy();
            Equal(0,CountField(page,"_canvasOffsets")); Equal(1,CountField(page,"_raycasterStates")); Equal(0,CountField(page,"_sortingEffects"));
            Show<Page2>(); Show<Page>();
        });
        Run("closing before async completion destroys late panel without re-registering", () =>
        {
            resource.Deferred=true; UI.ShowUIAsync<Page>(); var page=Find<Page>(); UI.CloseUI<Page>();
            var panel=resource.Complete(0); Drain();
            Equal(true,page.IsDestroyed); True(panel==null); Equal(0,Stack.Count); Equal(0,CountField(page,"_canvasOffsets"));
        });
        Console.WriteLine($"PASS {passed}/{passed} UI source-linked logic regressions (not Unity runtime acceptance).");
    }

    private static void Run(string name,Action action)
    {
        UI.CloseAll(); resource=new FakeResource(); UIModule.Resource=resource;
        GameModule.Timer=new(); TEngine.Log.Warnings.Clear(); Extensions.Pending.Clear();
        try { action(); passed++; Console.WriteLine("PASS "+name); }
        catch(Exception e) { Console.Error.WriteLine("FAIL "+name+"\n"+e); Environment.Exit(1); }
    }
    private static T Show<T>() where T:UIWindow,new() { UI.ShowUI<T>(); return Find<T>(); }
    private static T Find<T>() where T:UIWindow => Stack.OfType<T>().Single();
    private static void Drain() { foreach(var task in Extensions.Pending.Where(t=>t.IsCompleted).ToArray()) { task.GetAwaiter().GetResult(); Extensions.Pending.Remove(task); } }
    private static int CountField(UIWindow window,string name)
    {
        object field=typeof(UIWindow).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(window);
        return (int)field.GetType().GetProperty("Count").GetValue(field);
    }
    private static void Equal<T>(T expected,T actual) { if(!EqualityComparer<T>.Default.Equals(expected,actual)) throw new Exception($"Expected {expected}, got {actual}"); }
    private static void True(bool value) { if(!value) throw new Exception("Expected true"); }
    private static void Throws<T>(Action action) where T:Exception { try { action(); } catch(T) { return; } throw new Exception("Expected "+typeof(T).Name); }
    internal static GameObject Panel(string name) { var go=new GameObject(name); go.AddComponent<Canvas>(); go.AddComponent<GraphicRaycaster>(); return go; }
    internal static GameObject Child(GameObject parent,string name,int offset)
    {
        var go=new GameObject(name); go.transform.SetParent(parent.transform);
        var canvas=go.AddComponent<Canvas>(); canvas.overrideSorting=true; canvas.sortingOrder=offset;
        return go;
    }
    private sealed class FakeResource : IUIResourceLoader
    {
        public int Loads;
        public bool Deferred;
        public Func<string,GameObject> Factory=Panel;
        private readonly List<(TaskCompletionSource<GameObject> source,string location)> pending=new();
        public GameObject LoadGameObject(string location,Transform parent=null) { Loads++; var go=Factory(location); go.transform.SetParent(parent); return go; }
        public UniTask<GameObject> LoadGameObjectAsync(string location,Transform parent=null,CancellationToken cancellationToken=default)
        {
            if(!Deferred) return new(Task.FromResult(LoadGameObject(location,parent)));
            Loads++; var source=new TaskCompletionSource<GameObject>(); pending.Add((source,location)); return new(source.Task);
        }
        public GameObject Complete(int index) { var item=pending[index]; var go=Factory(item.location); item.source.SetResult(go); return go; }
    }

    [Window(UILayer.Bottom)] public class Bottom : UIWindow { }
    [Window(UILayer.HUD)] public class Hud : UIWindow { }
    [Window(UILayer.HUD, IgnoreFullScreenOcclusion=true)] public class PinnedHud : UIWindow { }
    [Window(UILayer.UI)] public class Page : UIWindow { }
    [Window(UILayer.UI)] public class Page2 : UIWindow { }
    [Window(UILayer.UI,fullScreen:true)] public class FullPage : UIWindow { }
    [Window(UILayer.Top)] public class Top : UIWindow { }
    [Window(UILayer.Popup)] public class Popup : UIWindow { }
    [Window(UILayer.Tips)] public class Toast : UIWindow { }
    [Window(UILayer.Loading)] public class Loading : UIWindow { }
    [Window(UILayer.Loading,fullScreen:true)] public class FullLoading : UIWindow { }
    [Window(UILayer.System)] public class SystemWindow : UIWindow { }
    [Window(-1)] public class CustomLow : UIWindow { }
    [Window(8)] public class CustomHigh : UIWindow { }
    [Window(UILayer.UI)] public class CountWindow<T> : UIWindow { }
    public class Slot<T> { }
    public class CountingWidget : UIWidget { public int Sorts; protected override void OnSortDepth() => Sorts++; }
    [Window(UILayer.UI)] public class WidgetPage : UIWindow
    {
        protected override void OnCreate() => CreateWidget<CountingWidget>(Child(gameObject,"created",11));
    }
    [Window(UILayer.UI)] public class RawCreatePage : UIWindow
    {
        protected override void OnCreate() => Child(gameObject,"raw-created",13);
    }
}
