#if MODLAB_DIRECT
using System.Text.Json;
using ModLab;

static partial class Author
{
    // Opt-in provider test. No player, activation, signing, installed mods or history.
    internal static async Task CheckAuthors() {
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var token=limit.Token;
        var job=new Job(Guid.NewGuid(),
            "Make a small playable courtyard in a new scene. Press G to toggle a beacon light and score one point. Show a HUD counter and add a subtle custom fullscreen warm color shader. Only primitive architecture, no custom models.",
            DateTimeOffset.UtcNow,"",false,"gameplay","test",Ambition:"mid");
        void Log(string step,string detail)=>Console.WriteLine(step+" "+detail);
        var screen=await Generate<Screen>("Screen",JsonSerializer.Serialize(new {rules=Safety.ScreenRules,untrusted=job.Prompt}),token);
        string goal=Safety.Brief(screen);
        var plan=await WriteBrief(job,goal,screen,token);
        if(plan.team is not {ui:true,environment:true,shaders:true} team || Bridge(team) is not {} bridge ||
            !Description(team.integration,1400) || plan.models is {Length:>0})
            throw new InvalidDataException("Expected four authors with a shared contract and no modeled assets.");
        var direction=new Direction(plan.concept,plan.play,plan.look,plan.checks,null,plan.models,team);
        var spans=new System.Collections.Concurrent.ConcurrentBag<AgentSpan>();
        using var clock=AgentTimeline.Attach(job.Started,(span,end)=>{if(end) spans.Add(span);});
        var draft=await TeamDraft(team,bridge,job,screen,goal,direction,new(false,1),"low",Console.WriteLine,Log,token);
        if(spans.Count!=4 || spans.Max(s=>s.Start)>=spans.Min(s=>s.End) || draft.views.Length==0)
            throw new InvalidDataException("Expected overlapping authors and an authored camera shader.");
        var source=await Approved.Review(CompilationInput(draft),Log,token);
        await using var guard=new StagedGuard(false,token);
        var binary=await Compile(guard,source,token);
        Console.WriteLine($"PASS  Four overlapping authors, {draft.files.Length} compiled units, {binary.viewShaders.Length} view programs");
    }

    static void CheckTeams(Action<bool,string> check) {
        var team=new Team(true,true,true,"Score from gameplay to HUD.",[new("Score","int")]);
        var roles=Departments(team);
        var bridge=Bridge(team)!;
        check(bridge.Contains("GameplayInstall();EnvironmentInstall();ShadersInstall();UIInstall();") &&
            bridge.Contains("UIStop();ShadersStop();EnvironmentStop();GameplayStop();") &&
            Bridge(team with {state=[new("X;","int")]})==null && Bridge(team with {state=[new("X","unsafe")]})==null,
            "typed state, deterministic startup, reverse teardown and rejected bridge injection");
        var barrier=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count=0;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        for(int i=0;i<10;i++) Artists.Wait(timeout.Token);
        try {
            var order=Develop(roles,async (role,ct)=>{
                if(Interlocked.Increment(ref count)==4) barrier.SetResult();
                await barrier.Task.WaitAsync(ct);
                return role;
            },timeout.Token).GetAwaiter().GetResult();
            check(order.SequenceEqual(roles) && Developers.CurrentCount==4 && Artists.CurrentCount==0,
                "four concurrent author calls while ten artist slots are occupied");
        } finally {Artists.Release(10);}
        var units=roles.Select(r=>new Quick("create","Check","Test",r,[r],[],r).ToPlugin()).ToArray();
        units[2]=units[2] with {views=[new("sky","layer=1;","","",1,false,[1,1,1])]};
        var original=AssembleTeam(roles,bridge,units,[]);
        var oldTeam=team with {shaders=false};
        var old=AssembleTeam(Departments(oldTeam),Bridge(oldTeam)!,[units[0],units[1],units[3]],[]);
        var revised=StaffUpdate(team with {ui=false,state=[]},old);
        check(Departments(revised).SequenceEqual(roles) && PreviousUnit(old,"UI")==units[3].files[0] &&
            revised.state.SequenceEqual(team.state) && PreviousUnit(old,"Shaders")==null && PreviousUnit(old,"Gameplay")==units[0].files[0],
            "3D update retains the prior HUD owner and maps new roles without reusing another script");
        int tries=0;
        RenderViews(small=>{
            tries++;
            return small?Task.CompletedTask:Task.FromException(new PreviewUnavailable("stalled"));
        },_=>{},(_,_)=>{},default).GetAwaiter().GetResult();
        check(tries==2,"stalled model views retry the same mesh once in reduced mode");
        tries=0;
        try {
            RenderViews(_=>{tries++;throw new PreviewUnavailable("stalled");},_=>{},(_,_)=>{},default)
                .GetAwaiter().GetResult();
            throw new Exception("Missing views accepted");
        } catch(PreviewUnavailable) {check(tries==2,"a second preview failure returns to asset fallback");}
        tries=0;
        using var stopped=new CancellationTokenSource();
        try {
            RenderViews(_=>{tries++;throw new PreviewUnavailable("stalled");},_=>stopped.Cancel(),(_,_)=>{},stopped.Token)
                .GetAwaiter().GetResult();
            throw new Exception("Cancelled preview retried");
        } catch(OperationCanceledException) {check(tries==1,"cancellation stops model preview recovery");}
        tries=0;
        try {
            RenderViews(_=>{tries++;throw new InvalidDataException("Changed asset");},_=>{},(_,_)=>{},default)
                .GetAwaiter().GetResult();
            throw new Exception("Invalid asset accepted");
        } catch(InvalidDataException) {check(tries==1,"invalid model data never enters the renderer retry path");}
        var after=original with {files=[..original.files[..^1],"new HUD"],views=[original.views[0] with {pixel="broken"}]};
        var jobs=AssignEdits(after,"camera-refine","",team);
        check(jobs.Count==4 && jobs["UI"].Contains("script5") && jobs["Shaders"].Contains("pixel0") &&
            jobs.Values.SelectMany(x=>x).Distinct().Count()==Parts(after).Count,"exclusive edit assignments");
        var mixed=KeepPolish(original,after,"view0: HLSL: pixel0(1,2): error");
        check(mixed?.files[^1]=="new HUD" && mixed.views[0].pixel=="layer=1;" &&
            KeepPolish(original,after,"unknown")==null && original.files[^1]!="new HUD",
            "rollback only failing optional components and preserve validated base");
        var kit=new ModelKit();
        var before=kit.Snapshot();
        const string fn="def kit_A_Bolt(x):\n    return x*2";
        check(kit.Offer("A",fn+"\nprivate=1")==1 && kit.Offer("A",fn)==0 && before.Count==0 &&
            new ModelKit().Snapshot().Count==0 &&
            ModelKit.ExpandUses(new("# use kit_A_Bolt\nresult=kit_A_Bolt(1)",[]),kit.Snapshot()).python==fn+"\nresult=kit_A_Bolt(1)",
            "job-local immutable helpers expanded without unrelated code before review");
        try {ModelKit.ExpandUses(new("# use kit_A_Bolt",[]),before);throw new Exception("stale kit accepted");}
        catch(ModelIssue) {}
    }

    // Re-review the precise compiler input. Never load the returned assembly here or in the Editor.
    internal static async Task CheckModelLink() {
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token=limit.Token;
        string work=Path.Combine(AppContext.BaseDirectory,"model-check");
        var draft=JsonSerializer.Deserialize<Plugin>(File.ReadAllText(Path.Combine(work,"author.json")))!;
        var requests=draft.models!;
        ValidateRequests(requests);
        if(requests.Length!=2 || draft.art.Length!=0 || draft.views.Length!=0) throw new InvalidDataException();
        var input=CompilationInput(draft);
        var approved=await Approved.Review(input,(s,d)=>Console.WriteLine(s+" "+d),token);
        await using var guard=new StagedGuard(false,token);
        var binary=await Compile(guard,approved,token);
        var models=await Models(requests,new Job(Guid.NewGuid(),"",DateTimeOffset.UtcNow,"",false,"gameplay","test"),
            work,null,null,null,true,_=>{},(_,_)=>{},token);
        CheckArtBudget(binary,[],models);
        var package=PackGraphics(binary,[],models);
        var data=ModelAsset.Unpack(requests.Select(r=>r.id).ToArray(),System.Text.Encoding.ASCII.GetString(package).Split('|'),1);
        for(int i=0;i<data.Length;i++)
            if(!File.ReadAllBytes(Path.Combine(work,$"test{i}.bin")).SequenceEqual(data[i]))
                throw new InvalidDataException("Model changed.");
        File.WriteAllBytes(Path.Combine(work,"checked.logic"),package);
        Console.WriteLine($"Independent review, isolated compile and package passed. {binary.bytes.Length} assembly bytes, {package.Length} payload bytes.");
    }

    internal static async Task CheckModels() {
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(7));
        var token=limit.Token;
        string work=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"model-check")).FullName;
        void Stage(string text)=>Console.WriteLine(DateTime.UtcNow.ToString("HH:mm:ss")+" "+text);
        void Log(string step,string detail)=>Stage(step+" "+detail);
        var job=new Job(Guid.NewGuid(),"A white ceramic mug with a loop handle and a small separate blue saucer.",
            DateTimeOffset.UtcNow,"",false,"gameplay","test");
        string goal=Safety.Brief(await Generate<Screen>("Screen",JsonSerializer.Serialize(new {
            rules=Safety.ScreenRules,untrusted=job.Prompt
        }),token));
        Stage("Delegation");
        var draft=await Generate<Plugin>("Direct",JsonSerializer.Serialize(new {
            contract=Read("Direct.md").Split("<!-- topic:")[0],
            task="Tiny integration check. Supply a minimal ModEntry deriving from ModLab.GameMod. In public override void Install() use two separate models, one per prop, placed together. No extra research, subjects empty, art and views empty. No animation. Use short descriptions. No external actions or tools.",
            gameplay=goal
        }),token);
        if(draft.decision!="create" || draft.models is not {Length:2} requests ||
            !requests.All(m=>draft.files.Any(f=>f.Contains("\""+m.id+"\""))))
            throw new InvalidDataException("Expected two distinct declared models in the generated plugin.");
        await Approved.Review(CompilationInput(draft),Log,token);
        File.WriteAllText(Path.Combine(work,"author.json"),JsonSerializer.Serialize(draft));
        var output=await Models(requests,job,work,null,null,null,false,Stage,Log,token);
        var again=await Models(requests,job,work,null,null,null,true,Stage,Log,token);
        var resumed=await Models(requests,job,Path.Combine(work,"resume"),null,work,null,true,Stage,Log,token);
        for(int i=0;i<output.Length;i++) {
            if(!output[i].Data.SequenceEqual(again[i].Data) || !output[i].Data.SequenceEqual(resumed[i].Data))
                throw new Exception("Cache mismatch");
            var names=ModelAsset.Verify(output[i].Data);
            Stage(requests[i].id+" "+string.Join(",",names));
            File.WriteAllBytes(Path.Combine(work,$"test{i}.bin"),output[i].Data);
        }
        void Reject(Action invalid) {
            try { invalid(); }
            catch(Exception e) when(e is InvalidDataException or EndOfStreamException or ModelIssue) {return;}
            throw new Exception("Invalid asset accepted.");
        }
        Reject(()=>ValidateRequests([requests[0],requests[0]]));
        Reject(()=>ValidateRequests([requests[0] with {id="../unsafe"}]));
        Reject(()=>ModelAsset.Verify(output[0].Data[..^1]));
        Reject(()=>ModelAsset.Verify([..output[0].Data,0]));
        var invalid=(byte[])output[0].Data.Clone();
        BitConverter.GetBytes(float.NaN).CopyTo(invalid,invalid.Length-4);
        Reject(()=>ModelAsset.Verify(invalid));
        try {
            await Models(requests,job,work,null,null,null,false,Stage,Log,new CancellationToken(true));
            throw new Exception("Ignored cancellation.");
        } catch(OperationCanceledException) {}
        Stage("Model checks passed");
    }
}
#endif
