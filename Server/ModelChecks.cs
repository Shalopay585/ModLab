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
            "Make a small playable courtyard in a new scene. Press G to toggle a beacon light and score one point. Let me rebind G and tune the brightness in Mod Settings. Show a HUD counter and add a subtle custom fullscreen warm color shader. Only primitive architecture, no custom models.",
            DateTimeOffset.UtcNow,"",false,"gameplay","test",Ambition:"mid");
        void Log(string step,string detail)=>Console.WriteLine(step+" "+detail);
        var screen=await Generate<Screen>("Screen",JsonSerializer.Serialize(new {rules=Safety.ScreenRules,untrusted=job.Prompt}),token);
        string goal=Safety.Brief(screen);
        var plan=await WriteBrief(job,goal,screen,token);
        var team=StaffPlan(plan.team,screen.scope,screen.topics??[],plan.models?.Length??0,null);
        if(team is not {ui:true,environment:true,shaders:true} || Bridge(team) is not {} bridge ||
            plan.models is {Length:>0})
            throw new InvalidDataException("Expected four authors with a shared contract and no modeled assets.");
        var direction=new Direction(plan.concept,plan.play,plan.look,plan.checks,null,plan.models,team);
        var spans=new System.Collections.Concurrent.ConcurrentBag<AgentSpan>();
        using var clock=AgentTimeline.Attach(job.Started,(span,end)=>{if(end) spans.Add(span);});
        var draft=await TeamDraft(team,bridge,job,screen,goal,direction,new(false,1),"low",Console.WriteLine,Log,token);
        if(spans.Count!=4 || spans.Max(s=>s.Start)>=spans.Min(s=>s.End) || draft.views.Length==0)
            throw new InvalidDataException("Expected overlapping authors and an authored camera shader.");
        async Task<Binary> Verify(Plugin candidate) {
            var source=await Approved.Review(CompilationInput(candidate),Log,token);
            await using var guard=new StagedGuard(false,token);
            return await Compile(guard,source,token);
        }
        Binary binary;
        try {binary=await Verify(draft);}
        catch(SourceDiagnostic error) {
            var owners=AssignEdits(draft,"failed",error.Message,team);
            if(owners.Count==0)throw;
            var edit=await TeamEdits(draft,owners,job,goal,direction,error.Message,new(false,2),"low",null,Console.WriteLine,token);
            if(edit.decision!="edit" || Patch(draft,edit,false) is not {Pending.Length:0} repaired)throw;
            draft=repaired.Draft;
            binary=await Verify(draft);
        }
        if(binary.settings==null || !binary.settings.Any(x=>x.StartsWith("Tune|")) || !binary.settings.Any(x=>x.StartsWith("Binding|")))
            throw new InvalidDataException("Missing brightness or key binding in compiled settings.");
        Console.WriteLine($"PASS  {binary.settings.Length} compiled settings including a slider and binding");
        Console.WriteLine($"PASS  Four overlapping authors, {draft.files.Length} compiled units, {binary.viewShaders.Length} view programs");
    }

    static void CheckTeams(Action<bool,string> check) {
        var team=new Team(true,true,true,"Score from gameplay to HUD.",[new("Score","int")]);
        var roles=Departments(team);
        var bridge=Bridge(team)!;
        var assigned=StaffPlan(null,"complex",["ui","compute"],2,null);
        check(Departments(assigned).SequenceEqual(roles) && Bridge(assigned)!=null,"recover missing department assignments from screened topics");
        check(Departments(StaffPlan(null,"small",["movement"],0,null)).Length==1,"small edits stay lightweight");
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
        var prior=Directory.CreateTempSubdirectory("ModLab-resume-");
        try {
            var root=prior.FullName;
            const string crash="Blender exited 3221225477\r\n";
            check(CrashPhase("Blender exited 3221225477 stage 4\r\n")=="UV layout" &&
                CrashPhase("Blender exited 1 stage 9")==null,"bounded native crash phase without untrusted text");
            check(BakeFeedback(root)==null,"uninterrupted recipe can replay");
            try {
                CheckBakeExit(root,1,crash,default);
                throw new Exception("Blender crash accepted");
            } catch(PreviewUnavailable) {
                check(BakeFeedback(root)?.StartsWith("Recover:",StringComparison.Ordinal)==true,
                    "native crash selects asset fallback and requests revision on resume");
            }
            try {
                CheckBakeExit(root,1,"Blender exited 1 unexpected",default);
                throw new Exception("guard failure accepted");
            } catch(InvalidDataException) {check(true,"unexpected guard failure remains fatal");}
            try {
                CheckBakeExit(root,1,"Blender bake timed out\r\n",default);
                throw new Exception("Timed out bake accepted");
            } catch(PreviewUnavailable) {check(BakeFeedback(root)!=null,"native watchdog timeout remains local to the model");}
            try {
                CheckBakeExit(root,1,crash,new CancellationToken(true));
                throw new Exception("cancelled bake accepted");
            } catch(OperationCanceledException) {check(true,"cancelled bake skips fallback");}
            var series=Guid.NewGuid();
            var interrupted=new Job(series,"",DateTimeOffset.UtcNow,"Interrupted",true,"gameplay","test",Series:series,CanResume:true);
            var retry=interrupted with {Id=Guid.NewGuid(),Resume=series,Complete=false};
            string from=Directory.CreateDirectory(Path.Combine(root,series.ToString("N"))).FullName;
            string to=Directory.CreateDirectory(Path.Combine(root,retry.Id.ToString("N"))).FullName;
            var direction=new Direction("Relay","Keep score","Copper","Check score",null,[],team);
            const string goal="Score a point.";
            for(int i=0;i<roles.Length;i++)
                File.WriteAllText(Path.Combine(from,UnitFile(roles[i],bridge,goal,direction,team,null)),JsonSerializer.Serialize(units[i]));
            int reused=0;
            var restored=TeamDraft(team,bridge,retry,new Screen("allow",goal,"",true,"complex",["ui"]),goal,direction,
                new(false,1),"low",_=>{},(step,_)=>{if(step=="team-reused")Interlocked.Increment(ref reused);},
                default,null,to,[from]).GetAwaiter().GetResult();
            check(reused==4 && restored.files.SequenceEqual(original.files) && CompilationInput(original)==CompilationInput(restored),
                "plain continuation reassembles all saved team source without a provider call");
            var model=new ModelRequest("Beacon","1 x 2 x 1 base",["Top"],[]);
            var result=PreviewPart(model,new ModelKit());
            var folder=Directory.CreateDirectory(Path.Combine(from,"models","one")).FullName;
            File.WriteAllText(Path.Combine(folder,"request.json"),JsonSerializer.Serialize(model));
            File.WriteAllText(Path.Combine(folder,"recipe.json"),"{}");
            File.WriteAllBytes(Path.Combine(folder,"asset.bin"),result.Data);
            File.WriteAllText(Path.Combine(folder,"ready"),Receipt(result.Key,"{}",result.Data));
            var tile="texture-"+Hash("copper")+".png";
            SaveFrame(Path.Combine(from,tile),new byte[FrameBytes]);
            var checkpoint=new Checkpoint(goal,true,restored,"Stopped",0,Direction:direction,Compiled:true);
            File.WriteAllText(Path.Combine(from,"checkpoint.json"),JsonSerializer.Serialize(checkpoint));
            var archive=new RevisionArchive(retry,[interrupted],root,goal);
            var recovered=Models([model],retry,to,null,null,null,true,_=>{},(_,_)=>{},default,null,archive,null,[from]).GetAwaiter().GetResult();
            var images=Images(new(),[new("copper","",false,256)],[],null,_=>{},default,to,null,new CancellationToken(true),archive)
                .GetAwaiter().GetResult();
            check(archive.Catalog!=null && recovered[0].Data.SequenceEqual(result.Data) && images[0].SequenceEqual(File.ReadAllBytes(Path.Combine(from,tile))),
                "frozen continuation reuses exact model and texture bytes after interrupted creation");
            foreach(var foreign in new[]{interrupted with {Owner="other"},interrupted with {Series=Guid.NewGuid()},
                interrupted with {Trashed=true},interrupted with {Stage="Declined."}}) {
                var unavailable=new RevisionArchive(retry,[foreign],root,goal);
                check(unavailable.Tile(tile)==null && unavailable.Catalog==null,"foreign, trashed or declined history stays inaccessible");
            }
            File.WriteAllText(Path.Combine(folder,"ready"),"changed");
            try {
                Models([model],retry,root,null,from,null,true,_=>{},(_,_)=>{},default).GetAwaiter().GetResult();
                throw new Exception("Tampered receipt accepted");
            } catch(InvalidDataException) {check(true,"modified model receipt blocks recovery");}
        } finally {prior.Delete(true);}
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
        check(tries==2,"stalled model views use the independent CPU renderer on the same mesh");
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
        Edits[] changes=[new("context","",[]),new("edit","HUD",[new("script5","new HUD","updated HUD")])];
        var polish=CombineEdits(changes,true);
        check(polish.decision=="edit" && Patch(after,polish,false) is {Pending.Length:0} corrected &&
            corrected.Draft.files[^1]=="updated HUD" && CombineEdits(changes,false).decision=="context",
            "optional polish keeps independent specialist work while required changes retain structural recovery");
        var testDraft=original with {previewKey="click",docs="R reloads."};
        Binary testBinary=new("",[],[],[],null,[],[]);
        var tests=Scenarios(testDraft,testBinary,"click",true);
        check(tests.Any(t=>t.Action==0x5201) && tests.Any(t=>t.Clip) && tests[^1] is {Action:0,Delay:150} &&
            Scenarios(testDraft,testBinary,"click",false).Length==1,"complex playtest adds follow-up interaction and a delayed camera turn");
        PlayCheck[] trials=[new(["W+LeftShift","W+LeftCtrl","Wait"],"Slide then recover.")];
        check(ValidTrials(trials,true) && !ValidTrials([],true) && !ValidTrials([new(["Wait"],"Idle")],true) &&
            !ValidTrials([new(["Escape"],"Exit")],true) && !ValidTrials([new(["W+W"],"Duplicate")],true),
            "required gameplay trials reject missing actions, reserved or duplicate keys");
        var shooter=Scenarios(testDraft with {files=["digit1Key digit2Key digit3Key digit4Key digit5Key digit6Key"]},
            testBinary with {settings=["Binding|aim|Aim|MouseRight","Binding|fire|Fire|MouseLeft","Binding|reload|Reload|R"]},"click",true,trials);
        check(shooter.Count(t=>t.Steps is {Length:7} steps && steps[1]==Chord("MouseRight") &&
            steps[2]==Chord("MouseRight+MouseLeft") && steps[3]==Chord("R"))==6 && shooter.Count(t=>t.Clip)==2 &&
            shooter.Any(t=>t.Focus==trials[0].expect),"each weapon gets selection, aim, fire and reload along with planned checks and two clips");
        var clip=shooter.First(t=>t.Clip);
        var raw=new byte[FrameBytes*30];
        check(AnalyzeClip(raw).tiles==0,"steady lighting accepted");
        for(int i=1;i<30;i+=2)for(int y=0;y<24;y++)raw.AsSpan(i*FrameBytes+y*FrameWidth*3,48*3).Fill(255);
        var flash=AnalyzeClip(raw);
        check(flash is {tiles:>=2,reversals:>=6} && Evidence(clip,new("accept","OK","pass"),false,flash).verdict=="critical" &&
            Evidence(shooter[1],new("accept","Aim unseen","unverified"),false,null).verdict=="critical" &&
            Evidence(shooter[1],new("refine","Opaque sight","fail"),false,null).verdict=="critical" &&
            Evidence(shooter[1],new("accept","Proxy","unverified"),true,null).verdict=="accept",
            "strobing, failed and unverified evidence prevent approval despite a positive verdict");
        check(PoseArguments(["Slide","Door"],[new("Slide","slide","Z",-.05f),new("Door","hinge","Y",90)])
            .SequenceEqual(["Slide:slide:Z:-0.05","Door:hinge:Y:90"]) && PoseArguments(["Old"],null).Single()=="Old",
            "joint transport preserves units and legacy models remain still");
        foreach(Joint[] invalid in new Joint[][]{[],[new("Slide","slide","W",1)], [new("Slide","fixed","X",1)],
            [new("Slide","slide","Z",1),new("Slide","hinge","Y",2)]}) {
            try {PoseArguments(invalid.Length==2?["Slide","Door"]:["Slide"],invalid);throw new Exception("Invalid joint accepted");}
            catch(ModelIssue) {check(true,"invalid joint needs repair");}
        }
        check(CombineReviews([new("accept","OK"),new("critical","stuck"),new("refine","flat")])
            is {verdict:"critical",observations:"stuck flat OK"},"primary camera approval cannot hide an additional scenario failure");
        try {
            CombineReviews([new("accept","OK"),new("accept","")]);
            throw new Exception("Missing evidence accepted");
        } catch(InvalidDataException) {check(true,"every scenario requires a review");}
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

    // Local test only. No author, archived Python, credentials, game or network.
    internal static async Task CheckModelLoad() {
        if(File.Exists(Path.Combine(AppContext.BaseDirectory,"portable")))
            throw new InvalidOperationException("Use a staged development host.");
        const string builtIn="""
            bpy.ops.mesh.primitive_cylinder_add(vertices=48, radius=.04, depth=.24)
            obj=bpy.context.object
            obj.name="Pivot"
            obj.scale.x=-1
            obj.data.materials.append(bpy.data.materials.new("Enamel"))
            edge=obj.modifiers.new("Rim","BEVEL")
            edge.width=.004
            edge.segments=3
            edge.harden_normals=True
            """;
        const string forge="""
            import Forge as F
            m=F.weathered("Patina",(.1,.22,.28),(.42,.32,.12))
            p=F.panel("Pivot",(.3,.1,.17),(0,0,0),m,.006)
            F.fasteners("Bolts",[(-.1,-.05,0),(.1,-.05,0)],.012,m,bolts=True).parent=p
            q=F.variant("Twin",p,(0,.13,0))
            q.parent=p
            """;
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var token=stop.Token;
        var work=Directory.CreateTempSubdirectory("ModLab-load-");
        int done=0;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        async Task Run(int i) {
            NativeOnly.Value=i%2==0;
            string dir=Directory.CreateDirectory(Path.Combine(work.FullName,i.ToString())).FullName;
            string input=JsonSerializer.Serialize(new ModelRecipe(NativeOnly.Value?builtIn:forge,["Pivot"]));
            string hash=await BuildAsset(dir,input,256,token);
            foreach(string phase in new[]{"shape","material"}) {
                // Force the fallback path, including independent readback of the hash.
                string[] poses=i%2==0?["Pivot:slide:Z:-0.03"]:["Pivot:hinge:Y:35"];
                await RunStudio(dir,phase,["Pivot"],poses,hash,true,token);
                if(i%21==0)await RunStudio(dir,phase,["Pivot"],poses,hash,false,token);
            }
            if(!ModelAsset.Verify(ReadModel(dir)).Contains("Pivot"))throw new Exception("Lost part");
            int n=Interlocked.Increment(ref done);
            if(n%10==0)Console.WriteLine($"{n}/100 checked after {clock.Elapsed.TotalSeconds:F1}s");
        }
        Console.WriteLine("Submitting 100 simultaneous requests through the shared Blender queue.");
        try {
            await Task.WhenAll(Enumerable.Range(0,100).Select(Run));
            if(Studios.CurrentCount!=2 || CpuPreviews.CurrentCount!=2 || done!=100)throw new Exception("Lost a worker slot");
            Console.WriteLine($"Verified {done} Blender assets, {Directory.GetFiles(work.FullName,"guard-first.log",SearchOption.AllDirectories).Length} native retries.");
        } finally {work.Delete(true);}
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
