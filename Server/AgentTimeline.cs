// Only server labels and validated asset identifiers enter the per-job clock.
using System.Diagnostics;
record AgentSpan(int Id,string Role,string Subject,string Task,long Start,long? End=null,string? Result=null);

static class AgentTimeline
{
    static readonly AsyncLocal<Action<AgentSpan,bool>?> sink=new();
    static readonly AsyncLocal<string?> subject=new();
    sealed class JobClock(DateTimeOffset start) {
        public int Count;
        public readonly System.Collections.Concurrent.ConcurrentDictionary<int,AgentSpan> Active=new();
        readonly long offset=Math.Max(0,(long)(DateTimeOffset.UtcNow-start).TotalMilliseconds);
        readonly Stopwatch watch=Stopwatch.StartNew();
        public long Now=>offset+watch.ElapsedMilliseconds;
    }
    static readonly AsyncLocal<JobClock?> clock=new();
    public static object[] Running()=>clock.Value?.Active.Values.Select(s=>(object)new {s.Role,s.Subject,s.Task,elapsed=(Now-s.Start)/1000}).ToArray()??[];
    static long Now=>clock.Value?.Now??0;
    sealed class Restore(Action action):IDisposable {public void Dispose()=>action();}
    public static IDisposable Attach(DateTimeOffset started,Action<AgentSpan,bool> emit) {
        var saved=sink.Value;
        var prior=clock.Value;
        var owner=subject.Value;
        clock.Value=new JobClock(started);
        subject.Value=null;
        sink.Value=emit;
        return new Restore(()=>{sink.Value=saved;clock.Value=prior;subject.Value=owner;});
    }
    public static IDisposable For(string id) {
        var saved=subject.Value;
        subject.Value=id;
        return new Restore(()=>subject.Value=saved);
    }
    public sealed class Interval(AgentSpan item,CancellationToken token):IDisposable {
        bool ended;
        public void Complete()=>Finish(true);
        public void Dispose()=>Finish(false);
        void Finish(bool done){
            if(ended)return;
            ended=true;
            clock.Value?.Active.TryRemove(item.Id,out _);sink.Value?.Invoke(item with {End=Math.Max(item.Start,Now),
            Result=done?"done":token.IsCancellationRequested?"cancelled":"failed"},true);}
    }
    public static Interval Start(string role,CancellationToken token,string? action=null) {
        var model=subject.Value??"";
        var (name,work)=role switch {
            "Privacy"=>("Privacy reviewer","Check search terms"),
            "Observation"=>("Screener","Check research"),
            "Screen"=>("Screener","Check request"),
            "Direction"=>("Art director","Plan mechanics and assets"),
            "Research"=>("Researcher","Study references"),
            "Model"=>("3D artist","Sculpt and finish"),
            "ModelEdit"=>("3D artist","Refine model"),
            "Blender"=>("Blender","Bake geometry and maps"),
            "Studio"=>("3D preview","Render model views"),
            "Review" when action=="Check mod cover"=>("Art reviewer","Check mod cover"),
            "Review" when model!=""=>("Model reviewer","Check Blender script"),
            "Review" or "DirectReview"=>("Code reviewer","Inspect source"),
            "Visual" when model!=""=>("Art reviewer","Inspect model"),
            "Visual"=>("Visual reviewer","Check gameplay frames"),
            "Texture" when action=="Illustrate mod cover"=>("Cover artist","Illustrate mod cover"),
            "Texture"=>("Texture artist","Paint maps"),
            "Compiler"=>("Compiler","Compile reviewed code"),
            "Camera"=>("Camera","Verify game view"),
            "Gameplay"=>("Gameplay author","Build game logic"),
            "UI"=>("UI author","Build interface"),
            "Environment"=>("Environment author","Build world and lighting"),
            "Shaders"=>("Shader author","Build materials and rendering"),
            "Edit"=>("Main modAI","Patch gameplay"),
            "Quick"=>("Main modAI","Write gameplay"),
            "Geometry"=>("3D artist","Construct procedural mesh"),
            "Direct"=>("Main modAI","Build gameplay"),
            _=>("Main modAI",role)
        };
        var span=new AgentSpan(clock.Value is {} timer?Interlocked.Increment(ref timer.Count):0,name,model,action??work,Now);
        if(clock.Value is {} current) current.Active[span.Id]=span;
        sink.Value?.Invoke(span,false);
        return new(span,token);
    }
}
