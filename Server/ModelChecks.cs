#if MODLAB_DIRECT
using System.Text.Json;
using ModLab;

static partial class Author
{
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
