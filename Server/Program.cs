using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

// Local author plus an optional, explicitly selected private interface.
var root = AppContext.BaseDirectory;
if(args is ["--prepare"] or ["--standalone"]) {
    Portable.Prepare();
    if(args[0]=="--prepare") return;
    Console.Write("Press Enter for this PC or type the private LAN or VPN adapter name: ");
    string network=Console.ReadLine()?.Trim()??"";
    args=["--share",network.Length==0?"loopback-test":network];
}
var export=Path.Combine(root,"author","game");
#if MODLAB_DIRECT
if(args is ["--model-views",..]) {Environment.ExitCode=Author.CpuViews(args);return;}
if(args is ["--check-iteration"]) {Author.CheckIteration();return;}
if(args is ["--check-authors"]) {await Author.CheckAuthors();return;}
if(args is ["--check-models"]) {await Author.CheckModels();return;}
if(args is ["--check-model-load"]) {await Author.CheckModelLoad();return;}
if(args is ["--check-model-link"]) {await Author.CheckModelLink();return;}
if(args is ["--check-ambition"]) {await Author.CheckAmbition();return;}
if(args is ["--check-direction"]) {await Author.CheckDirection();return;}
if(args is ["--check-plan"]) {await Author.CheckPlan();return;}
#endif
if(args is ["--compile"]) {CompilerProcess.Run(export,Path.Combine(root,"author","refs"));return;}
if(args is ["--weave-direct",var destination]) {Target.Weave(destination,export,true);return;}
if(args is ["--weave",var directory]) {Target.Weave(directory,export);return;}
if(args is ["--check"]) {GameplayChecks.Run(export,Path.Combine(root,"author","refs"));return;}
var fixturePath=Path.Combine(root,"fixture","strafe.bundle");
var bundle = File.Exists(fixturePath)?File.ReadAllBytes(fixturePath):Array.Empty<byte>();
var logic = File.ReadAllBytes(Path.Combine(root, "fixture", "strafe.logic"));
var descriptor = new {
    id = "lab.strafe", revision = 1, api = 1, platform = "win-x64",
    address = "lab.strafe/v1/description", uses = new[] { "input.q", "movement.impulse" },
    replaces = Array.Empty<string>(), bundleBytes = bundle.Length, logicBytes = logic.Length,
    bundleHash = Convert.ToHexString(SHA256.HashData(bundle)),
    logicHash = Convert.ToHexString(SHA256.HashData(logic))
};
#if MODLAB_DIRECT
// Exercise the staged host while a player is connected to the installed one.
bool checkOnly=args is ["--check-local"];
int localPort=checkOnly ? 48741 : 48740;
if(checkOnly) args=Array.Empty<string>();
var seenRequests=new Dictionary<string,long>();
#else
const int localPort=48739;
#endif
// Side-by-side builds share the owner's source history, TLS identity and exclusive
// store lock. Keep author exports, compiler references and signing keys build-local.
var storage=root;
#if MODLAB_SCENES
if(!checkOnly) storage=File.Exists(Path.Combine(root,"portable"))?
    Path.GetFullPath(Path.Combine(root,"..","Data")):Path.GetFullPath(Path.Combine(root,"..","..","Direct","Host"));
#endif
var stateDir = Path.Combine(storage, "state");
Directory.CreateDirectory(stateDir);
if(File.Exists(Path.Combine(root,"portable")))PrivateKeys.Load();
bool managed=args is ["--managed",_] && Console.IsInputRedirected && File.Exists(Path.Combine(root,"portable"));
if(!managed && args.Length!=0 && args is not ["--share" or "--parent",_]) {
    Console.Error.WriteLine("Usage: ModHost [--share \"adapter name\"]");return;
}
using var exclusive=new FileStream(Path.Combine(stateDir,"running.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
using var sharing=args is ["--share",_] || managed && args[1]!="loopback-test"?new Sharing(storage,args[1]):null;
var parent = args is ["--parent", var pid] ? Process.GetProcessById(int.Parse(pid)) : null;
var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseKestrelHttpsConfiguration();
builder.WebHost.ConfigureKestrel(options => {
    options.Listen(IPAddress.Loopback, localPort);
    if(sharing!=null) options.Listen(sharing.Address,Sharing.Port,listen=>listen.UseHttps(sharing.Certificate));
    options.Limits.MaxConcurrentConnections=48;
    options.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(10);
    options.Limits.MaxRequestBodySize = 128*1024;
});
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
var gate = new object();
var serializer = new JsonSerializerOptions(JsonSerializerDefaults.Web);
const int capacity=3;
var active=new Dictionary<Guid,(Guid Family,CancellationTokenSource Cancel)>();
bool InProgress(Guid family)=>active.Values.Any(j=>j.Family==family);
bool stopping = false;
string Record(Guid id) => Path.Combine(stateDir, id.ToString("N") + ".json");
void Save(Job job)
{
    var target = Record(job.Id);
    File.WriteAllText(target + ".tmp", JsonSerializer.Serialize(job, serializer));
    File.Move(target + ".tmp", target, true);
}
Job? Find(Guid id) => File.Exists(Record(id))
    ? JsonSerializer.Deserialize<Job>(File.ReadAllText(Record(id)), serializer) : null;

bool Resumable(Guid id)=>File.Exists(Path.Combine(stateDir,id.ToString("N"),"checkpoint.json"));
foreach (var path in Directory.EnumerateFiles(stateDir, "*.json")) {
    var old = JsonSerializer.Deserialize<Job>(File.ReadAllText(path), serializer);
    if (old is { Complete: false }) Save(old with { Complete = true, Stage = "Interrupted", CanResume=Resumable(old.Id) });
}

async Task Prepare(Job job, CancellationTokenSource cancellation,Engine? engine)
{
    var stop=cancellation.Token;
    Providers.Current.Value=engine;
    Providers.Research.Value=job.Research;
    var target=job.Started+Author.DesignWindow(job.Ambition);
    var events=new List<string>();
    string currentStage=job.Stage;
    var spans=new List<AgentSpan>();
    using var timeline=AgentTimeline.Attach(job.Started,(span,end)=>{
        lock(gate) {
            if(end) {
                int index=spans.FindIndex(s=>s.Id==span.Id);
                if(index>=0) spans[index]=span;
            } else {
                if(spans.Count>=512) {
                    int oldest=spans.FindIndex(s=>s.End!=null);
                    if(oldest<0) return;
                    spans.RemoveAt(oldest);
                }
                spans.Add(span);
            }
            Save(job with {Stage=stop.IsCancellationRequested?"Cancelling":
                DateTimeOffset.UtcNow>=target?currentStage+"  ·  finishing only":currentStage,
                Activity=events.ToArray(),Timeline=spans.ToArray()});
        }
    });
    Job Report(string stage,bool complete=false,string? activity=null) {
        currentStage=stage;
        var elapsed=(int)(DateTimeOffset.UtcNow-job.Started).TotalSeconds;
        events.Add($"{elapsed,3}s    {activity??stage}");
        if(events.Count>160)events.RemoveAt(0);
        var status=!complete && DateTimeOffset.UtcNow>=target ? $"{stage}  ·  finishing only" : stage;
        return job with {Stage=status,Complete=complete,Activity=events.ToArray(),Timeline=spans.ToArray()};
    }
    // The author stops design work independently. Keep checks and delivery live.
    var remaining=target-DateTimeOffset.UtcNow;
    using var notice=new Timer(_=>{
        lock(gate) {
            if(stop.IsCancellationRequested || !active.ContainsKey(job.Id)) return;
            try {
                Save(Report(currentStage,activity:$"{Author.DesignWindow(job.Ambition).TotalMinutes} minutes reached. Integrating assets, fixing blockers and validating."));
            } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
                app.Logger.LogWarning("Could not record the design cutoff for job {JobId}",job.Id);
            }
        }
    },null,remaining>TimeSpan.Zero?remaining:TimeSpan.Zero,Timeout.InfiniteTimeSpan);
    void Progress(string stage) {
        lock (gate) {
            stop.ThrowIfCancellationRequested();
            Save(Report(stage));
        }
    }
    string outcome="Ready";
    try {
        await Task.Yield();
        if (job.Kind=="gameplay") {
#if MODLAB_DIRECT
            Job[] family=[];
            if(job.Parent!=null || job.Resume!=null) lock(gate)
                family=Jobs(job.Owner).Where(j=>(j.Series??j.Id)==job.Series && j.Complete && !j.Trashed).ToArray();
            await Author.Direct(job,stateDir,Progress,stop,family);
#else
            await Author.Create(job,stateDir,Progress,stop);
#endif
        } else {
            foreach (var stage in new[] { "Checking movement inputs", "Reading the prebuilt fixture", "Checking bundle and logic hashes" }) {
                Progress(stage);
                await Task.Delay(1700,stop);
            }
        }
    }
    catch (OperationCanceledException) { outcome=stop.IsCancellationRequested?"Cancelled":"A generation step timed out before it returned a result."; }
    catch (InvalidDataException error) { outcome=error.Message; }
    catch (HttpRequestException error) {
        outcome=error.StatusCode switch {
            System.Net.HttpStatusCode.TooManyRequests=>"Provider usage limit reached. Check quota or wait for the rate limit to reset.",
            System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden=>"Provider denied access. Check the host login and selected model.",
            _=>"The host lost contact with the provider during generation."
        };
    }
    catch (TimeoutException) {outcome="The current authoring step did not finish before its timeout.";}
    catch (IOException) {outcome="The host could not read or save generation files. Check available disk space and access.";}
    catch (Exception error) { app.Logger.LogError("Authoring failed ({Type})",error.GetType().Name); outcome="Generation stopped unexpectedly. The installed version is unchanged."; }
    if(outcome!="Ready" && !outcome.StartsWith("Declined.",StringComparison.Ordinal)) {
        lock(gate) {
            events.Add("Stopped during "+currentStage);
#if MODLAB_DIRECT
            events.Add(Author.SavedWork(Path.Combine(stateDir,job.Id.ToString("N"))));
#endif
        }
    }
    lock (gate) {
        if (stop.IsCancellationRequested) outcome="Cancelled";
        try { Save(Report(outcome,true) with {CanResume=outcome!="Ready" && !outcome.StartsWith("Declined.",StringComparison.Ordinal) && Resumable(job.Id)}); }
        finally {
            active.Remove(job.Id);
            cancellation.Dispose();
            if (stopping && active.Count==0) app.Lifetime.StopApplication();
        }
    }
}

string Identity(HttpContext ctx)=>(string)ctx.Items["owner"]!;
Job? Owned(HttpContext ctx,Guid id)=>Find(id) is Job j && j.Owner==Identity(ctx)?j:null;
#if MODLAB_VERSIONED
string appBuild=ModLab.LocalProof.Build(File.ReadAllText(Path.Combine(root,"author","version.txt")));
#endif
app.Use(async (context, next) => {
    var req=context.Request;
    context.Response.Headers.CacheControl="no-store";
    if(req.Headers.ContainsKey("Origin") || req.Headers["X-ModLab"]!="author-7") {
        context.Response.StatusCode=403;
        return;
    }
    if(!req.IsHttps) {
        if(context.Connection.LocalPort!=localPort || req.Host.Host!="127.0.0.1" ||
           context.Connection.RemoteIpAddress is not IPAddress remote || !IPAddress.IsLoopback(remote)) {
            context.Response.StatusCode=403;
            return;
        }
#if MODLAB_DIRECT
        var proof=req.Headers[ModLab.LocalProof.Header].ToString().Split('.');
        var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        context.Response.StatusCode=403;
        if(proof.Length!=3 || !long.TryParse(proof[0],out long issued) || issued<now-45 || issued>now+45 ||
            !Guid.TryParseExact(proof[1],"N",out _)) return;
        req.EnableBuffering();
        using var reader=new StreamReader(req.Body,System.Text.Encoding.UTF8,false,1024,true);
        var body=await reader.ReadToEndAsync(context.RequestAborted);
        req.Body.Position=0;
        if(!ModLab.LocalProof.Matches(proof[2],ModLab.LocalProof.Request(req.Method,req.Path+req.QueryString.ToString(),body,proof[0]+"."+proof[1]))) return;
        lock(seenRequests) {
            foreach(var key in seenRequests.Where(p=>p.Value<now-45).Select(p=>p.Key).ToArray()) seenRequests.Remove(key);
            if(!seenRequests.TryAdd(proof[1],issued)) return;
        }
        context.Response.StatusCode=200;
#endif
        context.Items["owner"]="local";
    } else {
        if(sharing==null || context.Connection.LocalPort!=Sharing.Port || req.Host.Host!=sharing.Address.ToString()) {
            context.Response.StatusCode=403;
            return;
        }
        if(req.Path=="/local-pair" && HttpMethods.IsPost(req.Method) && context.Connection.RemoteIpAddress is {} client) {
            var ticket=await sharing.Request(req.Headers["X-Pair-Nonce"].ToString(),client,managed,context.RequestAborted);
            if(ticket==null) {context.Response.StatusCode=403;return;}
            await context.Response.WriteAsync(ticket);
            return;
        }
        if(req.Path=="/pair" && HttpMethods.IsPost(req.Method)) {
            var token=sharing.Pair(req.Headers["X-Invite"].ToString());
            if(token==null) {context.Response.StatusCode=403;return;}
            await context.Response.WriteAsync(token);
            return;
        }
        string auth=req.Headers.Authorization.ToString();
        string? user=auth.StartsWith("Bearer ",StringComparison.Ordinal)?sharing.Identify(auth[7..]):null;
        if(user==null) {context.Response.StatusCode=401;return;}
        context.Items["owner"]=user;
    }
#if MODLAB_VERSIONED
    // Authenticate before disclosing build metadata or checking compatibility.
    const string releaseHeader=ModLab.LocalProof.ReleaseHeader;
    context.Response.Headers[releaseHeader]=appBuild;
    if(req.Headers[releaseHeader]!=appBuild){
        context.Response.StatusCode=StatusCodes.Status426UpgradeRequired;
        return;
    }
#endif
    await next();
});
#if MODLAB_VERSIONED
app.MapGet("/signer",(HttpContext ctx)=>ctx.Request.IsHttps?
    Results.Bytes(File.ReadAllBytes(Path.Combine(root,"..","publisher.der"))):Results.NotFound());
#endif
app.MapGet("/models",async ()=>Results.Json(await Providers.List()));
app.MapGet("/health", () => Results.Text("modlab-author-7"));
// Older hosts gave each continuation of an unfinished create its own series.
// Project stopped attempts back onto the original draft without changing signed revisions.
Job Linked(Job job) {
    if(job.Parent!=null || job.Stage=="Ready" || job.Resume==null || job.Series!=job.Id) return job;
    var seen=new HashSet<Guid>{job.Id};
    var source=job;
    while(source.Resume is Guid id && seen.Add(id) && Find(id) is {Parent:null,Kind:"gameplay",CanResume:true} prior
        && prior.Owner==job.Owner) source=prior;
    return job with {Series=source.Series??source.Id};
}
IEnumerable<Job> Jobs(string owner)=>Directory.EnumerateFiles(stateDir,"*.json")
    .Select(path=>JsonSerializer.Deserialize<Job>(File.ReadAllText(path),serializer)!)
    .Where(j=>j.Owner==owner && j.Kind=="gameplay").Select(Linked);
string Archive(Guid series)=>Path.Combine(stateDir,"trash",series.ToString("N"));
// Only enrich authenticated owner history. Older API 6 releases wrote a
// generated implementation narrative to the host, outside the signed package.
Job WithNotes(Job job) {
    if(job is not {Stage:"Ready",Complete:true,Trashed:false}) return job;
    string dir=Path.Combine(stateDir,job.Id.ToString("N"),"v1");
    string path=Path.Combine(dir,"Docs","README.md");
    try {
        if(new FileInfo(path) is not {Exists:true,Length:>0 and <=65536}) return job;
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(dir,"manifest.json")));
        if(doc.RootElement.TryGetProperty("implementation",out var text) && !string.IsNullOrWhiteSpace(text.GetString())) return job;
        string notes=File.ReadAllText(path).Replace("\r\n","\n");
        // The generated preface and use/replace footer have their own UI.
        int start=notes.IndexOf("See art.json and Surface files.\n\n",StringComparison.Ordinal);
        int end=notes.LastIndexOf("\n\nUses ",StringComparison.Ordinal);
        if(start<0 || end<=start) return job;
        start=notes.IndexOf("\n\n",start,StringComparison.Ordinal)+2;
        if(end>start) return job with {LegacyNotes=notes.Substring(start,Math.Min(end-start,5000)).Trim()};
    } catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { }
    return job;
}
app.MapGet("/history",(HttpContext ctx,int? skip)=>{
    lock(gate) return Results.Json(Jobs(Identity(ctx)).OrderByDescending(j=>j.Started)
        .Skip(Math.Max(skip??0,0)).Take(32).Select(WithNotes).ToArray());
});
app.MapPost("/library/{id:guid}/{action}",(Guid id,string action,HttpContext ctx)=>{
    lock(gate) {
        if(Owned(ctx,id) is not {Stage:"Ready",Complete:true,Kind:"gameplay"} source ||
           action is not ("trash" or "restore")) return Results.NotFound();
        var series=source.Series??id;
        if(InProgress(series)) return Results.Conflict();
        bool trash=action=="trash";
        var archive=Directory.CreateDirectory(Archive(series)).FullName;
        foreach(var item in Jobs(Identity(ctx)).Where(j=>(j.Series??j.Id)==series).ToArray()) {
            var name=item.Id.ToString("N");
            var from=Path.Combine(trash?stateDir:archive,name);
            var to=Path.Combine(trash?archive:stateDir,name);
            if(Directory.Exists(from) && !Directory.Exists(to)) Directory.Move(from,to);
            Save(item with {Trashed=trash});
        }
        return Results.Ok();
    }
});
// A dedicated route prevents an older host from ignoring a retry link and
// interpreting an edited prompt as an unrelated create.
app.MapPost("/jobs",Submit);
app.MapPost("/jobs/retry",Submit);
IResult Submit(Submission request,HttpContext ctx) {
    if((request.Resume!=null && request.RetryOf!=null) ||
       (ctx.Request.Path=="/jobs/retry" && request.Resume==null && request.RetryOf==null))
        return Results.BadRequest();
    var engine=request.Provider==null && request.Model==null?null:Providers.Find(request.Provider??"",request.Model??"");
    if((request.Provider!=null || request.Model!=null) && (engine==null || request.Fast && !engine.Fast ||
        (engine.Efforts.Length==0?request.Effort!="default":!engine.Efforts.Contains(request.Effort)))) return Results.BadRequest();
    if(request.Ambition is not ("low" or "mid" or "high") || engine==null && request.Effort is not ("low" or "medium" or "high" or "xhigh" or "max"))
        return Results.BadRequest();
    if (request.Kind is not (null or "gameplay" or "fixture") || request.Id == Guid.Empty || request.Prompt==null || (request.Resume==null && string.IsNullOrWhiteSpace(request.Prompt)) || request.Prompt.Length > 16384 || request.Prompt.Contains("ML4|",StringComparison.OrdinalIgnoreCase) ||
        request.Prompt.Contains("ML3|",StringComparison.OrdinalIgnoreCase) || request.Prompt.Contains("DEVICE|",StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest();
    lock (gate) {
        if (Find(request.Id) is Job prior) return prior.Owner==Identity(ctx)?Results.Json(prior):Results.NotFound();
        if (stopping || active.Count>=capacity) return Results.Conflict();
        string prompt=request.Prompt;
        Guid series=request.Id;
        if((request.Resume??request.RetryOf) is Guid source) {
            if(request.Kind!="gameplay" || Owned(ctx,source) is not {Complete:true,Stage:not "Ready",Trashed:false,Kind:"gameplay"} old
                || old.Parent!=request.Parent) return Results.NotFound();
            if(request.Resume!=null) {
                if(!old.CanResume || !Resumable(source)) return Results.NotFound();
                if(string.IsNullOrWhiteSpace(prompt)) prompt=old.Prompt;
            } else if(old.CanResume || old.Resume!=null) {
                // A retry without saved work may inherit identity only. Never
                // drop an existing draft or read a declined attempt's files.
                return Results.NotFound();
            }
            series=Linked(old).Series??old.Id;
            if(InProgress(series)) return Results.StatusCode(423);
            if(request.Parent==null && Jobs(Identity(ctx)).Any(j=>(j.Series??j.Id)==series && j.Stage=="Ready"))
                return Results.StatusCode(412);
        }
#if MODLAB_DIRECT
        if(request.Kind!="gameplay")return Results.BadRequest();
#endif
        int revision=1;
        if(request.Parent is Guid previous) {
            if(request.Kind!="gameplay" || Owned(ctx,previous) is not {Complete:true,Stage:"Ready",Trashed:false,Kind:"gameplay"} saved)
                return Results.NotFound();
            series=saved.Series??saved.Id;
            if(InProgress(series)) return Results.StatusCode(423);
            var latest=Jobs(Identity(ctx)).Where(j=>(j.Series??j.Id)==series && j.Stage=="Ready").MaxBy(j=>j.Revision)!;
            if(latest.Id!=(request.Head??previous)) return Results.StatusCode(412);
            revision=latest.Revision+1;
        }
        var job = new Job(request.Id, prompt, DateTimeOffset.UtcNow, "Accepted", false, request.Kind ?? "fixture",Identity(ctx),
            Resume:request.Resume,FollowUp:request.Resume!=null && !string.IsNullOrWhiteSpace(request.Prompt),RetryOf:request.RetryOf,
            Parent:request.Parent,Series:series,Revision:revision,Effort:request.Effort,Fast:request.Fast,Ambition:request.Ambition,Provider:engine?.Provider,Model:engine?.Model,Research:request.Research);
        Save(job);
        var cancel=new CancellationTokenSource();
        active.Add(job.Id,(series,cancel));
        _ = Prepare(job,cancel,engine);
        return Results.Json(job);
    }
}
app.MapGet("/jobs/{id:guid}", (Guid id,HttpContext ctx) => {
    lock (gate) return Owned(ctx,id) is Job job ? Results.Json(Linked(job)) : Results.NotFound();
});
app.MapPost("/jobs/{id:guid}/cancel", (Guid id,HttpContext ctx) => {
    lock (gate) {
        if(Owned(ctx,id) is not Job current) return Results.NotFound();
        if (active.TryGetValue(id,out var running)) {
            Save(current with {Stage="Cancelling"});
            running.Cancel.Cancel();
        }
        return Owned(ctx,id) is Job job ? Results.Json(job) : Results.NotFound();
    }
});
app.MapGet("/jobs/{id:guid}/{part}", (Guid id, string part,HttpContext ctx) => {
    lock (gate) {
        if (Owned(ctx,id) is not { Stage: "Ready", Complete:true, Trashed:false } result) return Results.NotFound();
        if (result.Kind=="gameplay") {
            var dir=Path.Combine(stateDir,id.ToString("N"),"v1");
            return part switch {
#if MODLAB_DIRECT
                "proof" => Results.Text(File.ReadAllText(Path.Combine(dir,"proof.txt"))),
#endif
                ['f','r','a','m','e',>= '0' and <= '7'] when File.Exists(Path.Combine(dir,part+".png")) =>
                    Results.Bytes(File.ReadAllBytes(Path.Combine(dir,part+".png")),"image/png"),
                "cover" when File.Exists(Path.Combine(dir,"cover.png")) => Results.Bytes(File.ReadAllBytes(Path.Combine(dir,"cover.png")),"image/png"),
                "manifest" => Results.Bytes(File.ReadAllBytes(Path.Combine(dir,"manifest.json")),"application/json"),
                "logic" => Results.Stream(new FileStream(Path.Combine(dir,"gameplay.logic"),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,131072,FileOptions.Asynchronous|FileOptions.SequentialScan),"application/octet-stream"),
                _ => Results.NotFound()
            };
        }
        return part switch {
            "manifest" => Results.Json(descriptor),
            "bundle" => Results.Bytes(bundle),
            "logic" => Results.Bytes(logic),
            _ => Results.NotFound()
        };
    }
});
if (parent != null) {
    _ = Task.Run(async () => {
        await parent.WaitForExitAsync();
        lock (gate) {
            stopping = true;
            if(active.Count==0) app.Lifetime.StopApplication();
        }
    });
}
if(sharing!=null) app.Lifetime.ApplicationStarted.Register(()=>{_=sharing.Advertise(app.Lifetime.ApplicationStopping);});
if(managed) {
    // The manager owns the only control pipe. No HTTP route accepts provider credentials.
    void Reply(string text)=>Console.WriteLine("MODLAB "+text);
    void KeyStatus()=>Reply("keys "+PrivateKeys.Status("openai")+" "+PrivateKeys.Status("anthropic"));
    app.Lifetime.ApplicationStarted.Register(()=>{
        Reply("ready "+(sharing?.Address.ToString()??"127.0.0.1"));
        KeyStatus();
        _=Task.Run(async ()=>{
            while(!app.Lifetime.ApplicationStopping.IsCancellationRequested) {
                await Task.Delay(5000);
                sharing?.Expire();
            }
        });
        _=Task.Run(()=>{
            try {
                while(Console.ReadLine() is string line) {
                    if(line=="stop") break;
                    if(line=="refresh"){Providers.Refresh();KeyStatus();}
                    if(line.Split(' ') is ["allow" or "deny",var code]) sharing?.Decide(code,line.StartsWith("allow "));
                    if(line=="invite" && sharing!=null){sharing.Invite();Reply("invite");}
                    if(line=="devices" && sharing!=null)Reply("devices "+sharing.Devices());
                    if(line.StartsWith("revoke ") && sharing!=null && Guid.TryParseExact(line[7..],"N",out _)) {
                        sharing.Revoke(line[7..]);Reply("devices "+sharing.Devices());
                    }
                    if(line.Split(' ',3) is ["key","openai" or "anthropic",var value] fields &&
                       value.Length<=1024 && value.All(c=>c>32 && c<127)) {
                        lock(gate) {
                            if(active.Count!=0){Reply("busy");continue;}
                            try {PrivateKeys.Save(fields[1],value);}
                            catch(Exception){Reply("save-failed");continue;}
                        }
                        KeyStatus();
                    }
                }
            } finally {
                lock(gate) {
                    stopping=true;
                    if(active.Count==0) app.Lifetime.StopApplication();
                }
            }
        });
    });
}
else if(sharing!=null) {
    app.Lifetime.ApplicationStarted.Register(()=>{
        Console.WriteLine($"ModLab shared host online at {sharing.Address} TCP {Sharing.Port}.");
        Console.WriteLine("Design limits are Low 10, Mid 20 and High 30 minutes. Only critical fixes and checks follow.");
        Console.WriteLine("Keep this window open. Commands: allow CODE, list, revoke DEVICE_ID, stop");
        sharing.Show();
        _=Task.Run(async ()=>{
            while(!app.Lifetime.ApplicationStopping.IsCancellationRequested) {
                await Task.Delay(5000);
                sharing.Expire();
            }
        });
        _=Task.Run(()=>{
            while(Console.ReadLine() is string command) {
                command=command.Trim();
                if(command.StartsWith("allow ")) sharing.Decide(command[6..],true);
                if(command=="invite") sharing.Invite();
                if(command=="list") sharing.Show();
                if(command.StartsWith("revoke ",StringComparison.Ordinal)) sharing.Revoke(command[7..].Trim());
                if(command=="stop") {
                    lock(gate) {
                        stopping=true;
                        if(active.Count==0) app.Lifetime.StopApplication();
                        else Console.WriteLine("Finishing all accepted jobs before shutdown.");
                    }
                    return;
                }
            }
        });
    });
}
await app.RunAsync();

record Submission(Guid Id, string Prompt,string? Kind,Guid? Parent=null,Guid? Head=null,string Effort="low",bool Fast=false,string Ambition="low",Guid? Resume=null,Guid? RetryOf=null,string? Provider=null,string? Model=null,bool Research=true);
record Job(Guid Id, string Prompt, DateTimeOffset Started, string Stage, bool Complete,string Kind,string Owner,string[]? Activity=null,Guid? Parent=null,Guid? Series=null,int Revision=1,bool Trashed=false,string Effort="low",bool Fast=false,[property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Minutes=null,bool CanResume=false,Guid? Resume=null,bool FollowUp=false,string? LegacyNotes=null,Guid? RetryOf=null,string? Ambition=null,AgentSpan[]? Timeline=null,string? Provider=null,string? Model=null,bool Research=true);
