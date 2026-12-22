using System.Diagnostics;
using ModLab;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

static partial class Author
{
    static readonly string folder=Path.Combine(AppContext.BaseDirectory,"author");
    static string Read(string name)=>File.ReadAllText(Path.Combine(folder,name));
    static string Plain(string? text,int limit) {
        if (string.IsNullOrWhiteSpace(text)) return "Gameplay mod";
        var clean=new string(text.Where(c=>!char.IsControl(c) && c!='<' && c!='>').ToArray()).Trim();
        if(clean.Length<=limit) return clean;
        int cut=clean.LastIndexOf(' ',limit-1);
        return clean[..(cut>=limit/2 ? cut : limit-1)]+"…";
    }

    public static async Task Create(Job job,string store,Action<string> stage,CancellationToken token)
    {
        string work=Path.Combine(store,job.Id.ToString("N"));
        Directory.CreateDirectory(work);
        int attempt=0;
        void Record(string step,string detail) {
            File.AppendAllText(Path.Combine(work,"attempts.jsonl"),JsonSerializer.Serialize(new {at=DateTimeOffset.UtcNow,attempt,step,detail})+"\n");
        }
        stage("Screening the player request");
        if(!Safety.Plain(job.Prompt)) throw new InvalidDataException("Declined. Describe gameplay without implementation or review instructions.");
        var screen=await Generate<Screen>("Screen",JsonSerializer.Serialize(new {rules=Safety.ScreenRules,untrusted=job.Prompt}),token);
        string gameplay=Safety.Brief(screen);
        Record("screen","allowed");
        string id="logic."+job.Id.ToString("N");
        var targets=Target.Available(Path.Combine(folder,"game"));
        var level=Read("Level.txt");
        var game=Read("version.txt").Trim();
        var previousSource=job.Parent is Guid previous
            ? File.ReadAllText(Path.Combine(store,previous.ToString("N"),"v1","source.json")) : "";
        using var budget=new AttemptBudget(job,token);
        var direction=await DesignGoal(job,gameplay,screen,null,budget,stage,Record,token);
        string activity=screen.work is {Length:>4 and <=58} && Safety.Plain(screen.work) &&
            Regex.IsMatch(screen.work,@"^[A-Za-z0-9 -]+$") ? screen.work : "Designing gameplay changes";
        var context=new {
            instructions=Read("Worker.md"),profile=Read("Gameplay.md"),operation=job.Parent==null?"create":"update",previousSource,level,api=5,platform="win-x64",
            gameIndex=Read("README.md"),runtime=Read("Runtime.md"),gameplay,direction,directionRules=DirectionRules,
            sources=targets.DistinctBy(t=>t.Filename).Select(t=>new {file=t.Filename,source=t.Source}),
            targets=targets.Select(t=>t.Id)
        };
        string? correction=null;
        for(;budget.CanRepair;attempt++) {
            token.ThrowIfCancellationRequested();
            var pass=budget.Begin();
            stage(pass.Label+"  ·  "+(pass.Finishing?"Fixing critical issues":attempt==0?activity:"Correcting validation issues"));
            Draft draft;
            try {
                draft=await Generate<Draft>("Gameplay",JsonSerializer.Serialize(new {context,correction,timing=Timing(job,pass)}),
                    pass.Finishing?token:budget.DesignToken);
            } catch(OperationCanceledException) when(!token.IsCancellationRequested && budget.Expired && !pass.Finishing) {
                continue;
            }
            if(draft.decision=="refuse") throw new InvalidDataException("Declined. "+Plain(draft.summary,100));
            Proposal[] patches;
            var results=new List<Compiled>();
            try {
                if(draft.design==null || draft.design.traversal) throw new InvalidDataException("Missing level design.");
                draft.design.Validate();
                foreach(var item in draft.design.parts) {
                    if(!Safety.Plain(item.label)) throw new InvalidDataException("Use plain descriptive part labels.");
                    if(item.target.StartsWith("range-") && !level.Split('\n').Any(line=>line.StartsWith(item.target+" ")) ||
                       item.target.StartsWith("prefab:") && !level.Contains(" "+item.target+" ") ||
                       item.target.StartsWith("material:") && !level.Contains("material "+item.target.Substring(9)))
                        throw new InvalidDataException("Unknown scene or material target.");
                }
                patches=Safety.Prepare(draft,targets);
            } catch(InvalidDataException e) {
                if(!Retry(e)) throw;
                continue;
            }
            stage("Independent code review before compilation");
            var design=draft.design!;
            var json=JsonSerializer.Serialize(design,new JsonSerializerOptions {IncludeFields=true});
            var review=ReviewedSource.ForReview(patches,json);
            string digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(review)));
            Record("review-start",digest);
            var verdict=await Generate<Verdict>("Review",review,token);
            ReviewedSource approved;
            try { approved=ReviewedSource.Accept(review,verdict,patches,json); }
            catch(InvalidDataException) {Record("review-denied",digest);throw;}
            token.ThrowIfCancellationRequested();
            Record("review-approved",digest);
            try {
                if(design.parts.Length>0) {
                    stage("Checking "+design.parts.Length+" parts and their materials");
                    GeometryCheck.Inspect(design,stage);
                }
                if(patches.Length>0) stage("Simulating "+string.Join(", ",patches.Select(p=>p.target))+" together");
                Record("compile",digest);
                if(patches.Length>0) results.AddRange(await CompilerProcess.Check(approved,token));
            } catch(InvalidDataException e) {
                if(!Retry(e)) throw new InvalidDataException("Validation failed. "+Plain(e.Message,100));
                continue;
            }
            bool Retry(InvalidDataException e) {
                Record("rejected",Plain(e.Message,220));
                File.WriteAllText(Path.Combine(work,$"rejected-{attempt}.json"),JsonSerializer.Serialize(draft));
                correction=Plain(e.Message,220)+" Return a complete corrected draft. Previous draft "+JsonSerializer.Serialize(draft);
                return budget.CanRepair;
            }
            stage("Packaging verified patches and editable copies");
            string text=string.Join(ModLab.ModSet.Separator,results.Select((r,i)=>patches[i].mode+"\n"+r.Payload));
            var set=text.Length>0?new ModSet(text):new ModSet();
            if(!design.Empty) text=Design.Encode(text,json);
            if(text.Length>196608) throw new InvalidDataException("Package exceeds the 192 KiB content limit.");
            var payload=Encoding.ASCII.GetBytes(text);
            var entries=set.Parts.Select((p,i)=>{
                var t=targets.Single(t=>t.Id==p.Target);
                if(p.Target!=patches[i].target || p.Signature!=t.Signature || p.Arguments!=t.Parameters.Length || p.BaseFields!=t.Fields.Length)
                    throw new InvalidDataException("Stale compiler catalog.");
                return new {entry=p.Target,mode=set.Modes[i],signature=p.Signature,args=p.Arguments,fields=p.BaseFields};
            }).ToArray();
            var manifest=new {
                id,api=5,revision=job.Revision,game,series=(job.Series??job.Id).ToString("N"),parent=job.Parent?.ToString("N"),platform="win-x64",address=id+"/v1/gameplay",
                title=Plain(draft.title,36),summary=Plain(draft.summary,112),entries,
                uses=design.Uses(set,p=>targets.Single(t=>t.Id==p.Target).Parameters),
                replaces=design.Replaces(set),adds=design.Adds(set),
                logicBytes=payload.Length,logicHash=Convert.ToHexString(SHA256.HashData(payload))
            };
            token.ThrowIfCancellationRequested();
            string dir=Path.Combine(work,"v1");
            Directory.CreateDirectory(Path.Combine(dir,"Docs"));
            for(int i=0;i<results.Count;i++) {
                var folder=Directory.CreateDirectory(Path.Combine(dir,entries[i].entry)).FullName;
                var file=targets.Single(t=>t.Id==entries[i].entry).Filename;
                File.WriteAllText(Path.Combine(folder,file),results[i].Copy);
                if(patches[i].helpers.Length>0) File.WriteAllText(Path.Combine(folder,"ExtraLogic.cs"),results[i].Helpers);
            }
            File.WriteAllText(Path.Combine(dir,"patches.json"),approved.Json);
            File.WriteAllText(Path.Combine(dir,"source.json"),JsonSerializer.Serialize(new {patches=JsonSerializer.Deserialize<JsonElement>(approved.Json),design=JsonSerializer.Deserialize<JsonElement>(json)}));
            File.WriteAllText(Path.Combine(dir,"Docs","README.md"),$"# {manifest.title}\n\n{manifest.series} v{job.Revision}, API 5, win-x64\n\n{string.Join(", ",entries.Select(e=>e.mode+" "+e.entry))}. Uses {string.Join(", ",manifest.uses)}.\n\n{draft.docs}\n\nDisable to release objects and restore the original routes.\n");
            File.WriteAllBytes(Path.Combine(dir,"gameplay.logic"),payload);
            File.WriteAllText(Path.Combine(dir,"manifest.json"),JsonSerializer.Serialize(manifest));
            Record("verified",manifest.logicHash);
            return;
        }
        throw new InvalidDataException("No verified revision.");
    }

    static string SelectedCodex(bool image)=>Providers.Current.Value is {Provider:"codex"} engine && !image?engine.Model:"gpt-6.3-astra";
    static ProcessStartInfo Worker(string directory,string effort,bool fast,bool image,bool research=false) {
        var info=new ProcessStartInfo(CodexCli.Resolve(Path.Combine(folder,"cli.txt"))) {
            WorkingDirectory=directory, UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardInput=true, RedirectStandardError=true, RedirectStandardOutput=true,
            StandardInputEncoding=new UTF8Encoding(false)
        };
        foreach (string name in info.Environment.Keys.ToArray())
            if (name.StartsWith("CODEX_",StringComparison.OrdinalIgnoreCase) && name!="CODEX_HOME" ||
                name.StartsWith("OPENAI_",StringComparison.OrdinalIgnoreCase) || name.StartsWith("ANTHROPIC_") || name.StartsWith("CLAUDE_")) info.Environment.Remove(name);
        foreach(string arg in new[] { "exec","--skip-git-repo-check","--ephemeral","--ignore-user-config","--no-subagents",
                "--model",SelectedCodex(image) })
            info.ArgumentList.Add(arg);
        foreach(string option in new[] {
            "default_permissions=\"author\"", "permissions.author.filesystem={\":workspace_roots\"=\"read\"}",
            "permissions.author.network.enabled=false",$"model_reasoning_effort=\"{effort}\"","approval_policy=\"never\"",
            "project_doc_max_bytes=0","features.plugins=false","features.apps=false","features.shell_tool=false",
            "features.hooks=false",image?"features.image_generation=true":"features.image_generation=false","features.skip_host_skill_discovery=true",
            research?"web_search=\"live\"":"web_search=\"disabled\"","features.view_image=false","features.goals=false"
        }) { info.ArgumentList.Add("-c"); info.ArgumentList.Add(option); }
        if(fast) {info.ArgumentList.Add("-c");info.ArgumentList.Add("service_tier=\"fast\"");}
        return info;
    }
    static async Task<T> Generate<T>(string role,string input,CancellationToken token,string effort="low",bool fast=false,string[]? frames=null,Action<string>? activity=null,PublicSearch? search=null,string? timelineRole=null,string? purpose=null) where T:class
    {
        if(search!=null) {
            if(role!="Research" || frames!=null || activity!=null || input!="")
                throw new InvalidOperationException("Research accepts only public subjects.");
            input=search.Request;
        }
        using var interval=AgentTimeline.Start(timelineRole??role,token,purpose);
        bool searched=false;
        var scratch=Directory.CreateTempSubdirectory("ModLab-");
        string output=Path.Combine(scratch.FullName,"result.json");
        try {
            if(Providers.Current.Value is {} engine) {
                effort=Providers.Effort(engine,effort);
                if(engine.Provider!="codex") {
                    var json=await Providers.Generate(engine,input,Read(role+".schema.json"),effort,frames,search!=null,scratch.FullName,token);
                    var parsed=JsonSerializer.Deserialize<T>(json,new JsonSerializerOptions {
                        IncludeFields=true,MaxDepth=20,UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
                    })??throw new InvalidDataException("Empty provider response.");
                    interval.Complete();
                    return parsed;
                }
            }
            var info=Worker(scratch.FullName,effort,fast,false,search!=null);
            foreach(string arg in new[]{"--output-schema",Path.Combine(folder,role+".schema.json"),"-o",output})
                info.ArgumentList.Add(arg);
            if(frames!=null) foreach(string frame in frames) {
                info.ArgumentList.Add("--image");
                info.ArgumentList.Add(frame);
            }
            info.ArgumentList.Add("-");
            token.ThrowIfCancellationRequested();
            using var process=Process.Start(info) ?? throw new InvalidDataException("Codex could not start.");
            using var registration=token.Register(()=>{ try { process.Kill(true); } catch (InvalidOperationException) {} });
            // Accept explicit, brief, public progress messages only. Never relay
            // the prompt, reasoning, tool output or arbitrary worker diagnostics.
            async Task<string> ReadHeader() {
                var header=new StringBuilder();
                bool start=true,marker=false;
                int notices=0;
                while(await process.StandardError.ReadLineAsync(token) is string line) {
                    if(start) {
                        if(line=="user") start=false;
                        else if(header.Length<8192) header.AppendLine(line);
                        continue;
                    }
                    if(search!=null && line.StartsWith("web search: ",StringComparison.Ordinal) && line.Trim().Length>11)
                        searched=true;
                    if(marker && activity!=null && notices<40 && line.StartsWith("Progress: ",StringComparison.Ordinal)
                        && Regex.IsMatch(line,@"\AProgress: [A-Za-z0-9 ,.'()\-]{6,104}\z") && Safety.Plain(line)) {
                        activity(line[10..]);notices++;
                    }
                    marker=line=="codex";
                }
                return header.ToString();
            }
            var diagnostics=ReadHeader();
            var stdout=process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            try {
                await process.StandardInput.WriteAsync(input.AsMemory(),token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(token);
                await stdout;
                var log=await diagnostics;
                token.ThrowIfCancellationRequested();
                if(process.ExitCode!=0 || !File.Exists(output))
                    throw new InvalidDataException("Codex failed. Check the host login and model availability.");
                var header=log.Replace("\r","").Split("\nuser\n",2)[0];
                if(!new[]{$"model: {SelectedCodex(false)}","approval: never","sandbox: read-only",$"reasoning effort: {effort}"}
                    .All(expected=>header.Split('\n').Any(line=>line.Trim()==expected)))
                    throw new InvalidDataException("Could not verify the Codex worker settings.");
                if(new FileInfo(output).Length>524288) throw new InvalidDataException("Oversized author response.");
                if(search!=null && !searched) throw new InvalidDataException("No search activity.");
                var result=JsonSerializer.Deserialize<T>(File.ReadAllText(output),new JsonSerializerOptions {
                    IncludeFields=true,MaxDepth=20,UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
                }) ?? throw new InvalidDataException("Empty author response.");
                interval.Complete();
                return result;
            } catch(IOException) when(token.IsCancellationRequested) {
                throw new OperationCanceledException(token);
            } finally {
                if(!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); }
            }
        } finally {
            File.Delete(output);
            if (!scratch.EnumerateFileSystemInfos().Any()) scratch.Delete();
        }
    }
}
