using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TEngine;
using UnityEngine;
using UnityEngine.Audio;

internal static class RegressionTests
{
    private static int _passed;
    private static void Check(bool value,string message) { if(!value) throw new Exception(message); }
    private static void Run(string name,Action body) { body(); _passed++; Console.WriteLine("PASS " + name); }
    private static (FakeResource,AudioClipCache) Cache()
    {
        var resource=new FakeResource(); return(resource,new AudioClipCache(resource));
    }
    private static (AudioModule,AudioAgent,FakeResource) Agent()
    {
        var (resource,cache)=Cache(); var module=new AudioModule { ClipCache=cache };
        var category=new AudioCategory(module,1,new AudioMixer(),new AudioGroupConfig());
        module.Agent=category.AudioAgents[0]; return(module,module.Agent,resource);
    }
    private static AudioPlaybackRequest Request(string path="sound") => new(AudioType.Sound,path,false,1,true,false,default,0)
        { MinDistance=1,MaxDistance=500 };

    private static void Main()
    {
        Run("cancel last loader releases handle",() => {
            var(r,c)=Cache(); var a=c.Acquire("a",true,false,l=>l.Release(),_=>{});
            a.Cancel(); Check(c.Count==0 && r.Handles[0].Disposals==1,"orphan loading handle");
        });
        Run("failed load releases handle",() => {
            var(r,c)=Cache(); int failed=0; c.Acquire("a",false,false,_=>{},_=>failed++);
            r.Handles[0].Complete(null); Check(failed==1 && r.Handles[0].Disposals==1,"failed handle leaked");
        });
        Run("delivery protects later consumers",() => {
            var(r,c)=Cache(); AudioClipLease active=null;
            c.Acquire("a",false,false,l=>l.Release(),_=>{});
            c.Acquire("a",false,false,l=>active=l,_=>{});
            r.Handles[0].Complete(new AudioClip());
            Check(active?.Clip!=null && r.Handles[0].Disposals==0,"early unload during broadcast");
            active.Release(); Check(r.Handles[0].Disposals==1,"lease cleanup");
        });
        Run("canceled retention never commits",() => {
            var(r,c)=Cache(); bool canceled=false;
            c.Acquire("a",true,false,l=>l.Release(),_=>{},()=>canceled);
            canceled=true; r.Handles[0].Complete(new AudioClip());
            Check(c.Count==0 && r.Handles[0].Disposals==1,"canceled preload retained");
        });
        Run("clear during broadcast ends all waiters",() => {
            var(r,c)=Cache(); int failures=0,ready=0;
            c.Acquire("a",false,false,l=>{c.ClearAll();l.Release();},_=>{});
            c.Acquire("a",false,false,l=>{ready++;l.Release();},_=>failures++);
            r.Handles[0].Complete(new AudioClip());
            Check(ready==0 && failures==1 && r.Handles[0].Disposals==1,"stale delivery after clear");
        });
        Run("hot retained lease remains available",() => {
            var(r,c)=Cache(); c.Acquire("a",true,false,l=>l.Release(),_=>{});
            r.Handles[0].Complete(new AudioClip());
            c.Acquire("a",false,false,l=>l.Release(),_=>{});
            Check(c.Count==1 && r.Handles.Count==1 && r.Handles[0].Disposals==0,"hot cache lost");
            c.CleanRetention(); Check(r.Handles[0].Disposals==1,"retention cleanup");
        });
        Run("delivery exception isolated",() => {
            var(r,c)=Cache(); int ready=0;
            c.Acquire("a",false,false,l=>throw new Exception("consumer"),_=>{});
            c.Acquire("a",false,false,l=>{ready++;l.Release();},_=>{});
            r.Handles[0].Complete(new AudioClip());
            Check(ready==1 && r.Handles[0].Disposals==1,"consumer exception affected others");
        });
        Run("default limit key filled",() => {
            Check(AudioConcurrencyOptions.Create(1).WithDefaultKey("preset").LimitKey=="preset","missing limit key");
        });
        Run("conflicting limit policy rejected",() => {
            var limits=new AudioLimitRegistry();
            Check(limits.TryReserve("",AudioConcurrencyOptions.Create(1,0,"x"),0,out _,out _),"reserve");
            Check(!limits.TryReserve("",AudioConcurrencyOptions.Create(9,0,"x"),0,out var result,out _)
                && result==AudioPlaybackResult.Rejected,"policy bypass");
        });
        Run("global and scope keys cannot collide",() => {
            var limits=new AudioLimitRegistry();
            limits.TryReserve("",AudioConcurrencyOptions.Create(1,0,"scope:7|x"),0,out _,out _);
            Check(limits.TryReserve("scope:7",AudioConcurrencyOptions.Create(1,0,"x"),0,out _,out _),"domain collision");
        });
        Run("background scope cancellation touches no source",() => {
            var module=new AudioModule(); using var cts=new CancellationTokenSource();
            var scope=new AudioPlaybackScope(module,1,"test",cts.Token);
            Task.Run(cts.Cancel).GetAwaiter().GetResult();
            Check(scope.IsClosed && module.CloseCalls==0,"off-thread module mutation");
        });
        Run("pause during load gates start",() => {
            var(m,a,r)=Agent(); var q=Request(); a.StartRequest(q); Check(a.PauseRequest(q),"pause rejected");
            r.Handles[0].Complete(new AudioClip()); a.Update(.1f);
            Check(a.Source.Plays==0,"paused loader started");
            a.UnPauseRequest(q); Check(a.Source.Plays==1,"resume failed");
        });
        Run("scope resume preserves independent pause",() => {
            var(m,a,r)=Agent(); var scope=new AudioPlaybackScope(m,1,"s",default); var q=Request(); q.BindScope(scope);
            a.StartRequest(q); r.Handles[0].Complete(new AudioClip()); scope.PauseAll();
            Check(a.PauseRequest(q),"independent pause on paused source rejected"); scope.ResumeAll();
            Check(!a.Source.isPlaying,"scope resumed independent pause"); a.UnPauseRequest(q);
            Check(a.Source.isPlaying,"final resume failed");
        });
        Run("destroyed target never starts after loading",() => {
            var(m,a,r)=Agent(); var target=new GameObject("target").transform; var q=Request();
            q.SpatialMode=AudioSpatialMode.FollowTarget; q.BindFollowTarget(target,default); a.StartRequest(q);
            UnityEngine.Object.Destroy(target); r.Handles[0].Complete(new AudioClip());
            Check(q.Result==AudioPlaybackResult.TargetLost && a.Source.Plays==0,"destroyed target played");
        });
        Run("target loss cannot finish replacement fade",() => {
            var(m,a,r)=Agent(); var target=new GameObject("target").transform; var first=Request();
            first.SpatialMode=AudioSpatialMode.FollowTarget; first.BindFollowTarget(target,default);
            a.StartRequest(first); r.Handles[0].Complete(new AudioClip()); var next=Request("next");
            a.Enqueue(next,.2f); UnityEngine.Object.Destroy(target); a.Update(1f);
            Check(first.Result==AudioPlaybackResult.TargetLost && !next.IsTerminal,"old fade ended replacement");
            r.Handles[1].Complete(new AudioClip()); Check(a.Source.isPlaying,"replacement not playing");
        });
        Run("fixed world position survives root movement",() => {
            var(m,a,r)=Agent(); var q=Request(); q.SpatialMode=AudioSpatialMode.WorldPosition;
            q.SpawnPosition=new Vector3(10,0,0); a.StartRequest(q); r.Handles[0].Complete(new AudioClip());
            m.InstanceRoot.position=new Vector3(5,0,0); a.Update(.1f);
            Check(a.Transform.position.x==10,"world sound moved with root");
        });
        Run("spatial overrides preserve preset distances",() => {
            var defaults=AudioSpatialOptions.Create(1,AudioRolloffMode.Linear,2,40,0);
            var result=defaults.Overlay(default(AudioSpatialOptions).WithDopplerLevel(1));
            Check(result.MaxDistance==40 && result.MinDistance==2 && result.DopplerLevel==1,"preset fields erased");
        });
        Run("target loss releases unfinished load immediately",() => {
            var(m,a,r)=Agent(); var q=Request(); var target=new GameObject("target").transform;
            q.SpatialMode=AudioSpatialMode.FollowTarget; q.BindFollowTarget(target,default); a.StartRequest(q);
            UnityEngine.Object.Destroy(target); a.Update(.1f);
            Check(q.Result==AudioPlaybackResult.TargetLost && r.Handles[0].Disposals==1,"lost target still awaiting IO");
        });
        Run("keep-last-position detaches destroyed target",() => {
            var(m,a,r)=Agent(); var q=Request(); var target=new GameObject("target").transform;
            target.position=new Vector3(4,0,0); q.SpatialMode=AudioSpatialMode.FollowTarget;
            q.TargetLostPolicy=AudioTargetLostPolicy.KeepLastPosition; q.BindFollowTarget(target,default);
            a.StartRequest(q); r.Handles[0].Complete(new AudioClip()); UnityEngine.Object.Destroy(target); a.Update(.1f);
            Check(!q.IsTerminal && ReferenceEquals(q.FollowTarget,null) && a.Transform.position.x==4,"keep-position lost state");
        });
        Run("queued request independent pause survives handoff",() => {
            var(m,a,r)=Agent(); var first=Request(); a.StartRequest(first); r.Handles[0].Complete(new AudioClip());
            var queued=Request("queued"); a.Enqueue(queued,.2f); Check(a.PauseRequest(queued),"queued pause rejected");
            a.StopRequest(first,false); a.Update(.1f); Check(r.Handles.Count==1,"paused queue started loading");
            a.UnPauseRequest(queued); Check(r.Handles.Count==2,"queued resume failed");
        });
        Run("retention clear during delivery cannot be undone",() => {
            var(r,c)=Cache(); c.Acquire("a",true,false,l=>{c.CleanRetention();l.Release();},_=>{});
            r.Handles[0].Complete(new AudioClip()); Check(c.Count==0 && r.Handles[0].Disposals==1,"old retain intent revived");
        });
        Run("terminal request releases scope reference",() => {
            var(m,a,r)=Agent(); var q=Request(); q.BindScope(new AudioPlaybackScope(m,1,"s",default));
            a.StartRequest(q); a.StopRequest(q,false); Check(q.Scope==null && q.Channel==null,"ended handle retains scope");
        });
        Console.WriteLine($"{_passed} regression cases passed (test doubles; no Unity playback verification).");
    }
}
