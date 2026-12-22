using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

// Only server-discovered identifiers can reach a provider. No client URL, executable or raw argument.
record Engine(string Provider,string Model,string[] Efforts,bool Fast,bool Estimated=false);
static class Providers
{
    public static readonly string[] Levels=["low","medium","high","xhigh","max"];
    public static readonly AsyncLocal<bool?> Research=new();
    public static readonly AsyncLocal<Engine?> Current=new();
    static Engine[] catalog=[];
    static readonly object gate=new();
    static Task<Engine[]>? loading;
    static DateTimeOffset expires;
    static long generation;
    static readonly HttpClient http=new(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false}) {
        Timeout=TimeSpan.FromMinutes(28),MaxResponseContentBufferSize=16*1024*1024
    };
    // Keys entered in Connection stay in the broker and never enter a child environment.
    static string? openKey,claudeKey;
    static string? Env(string name)=> (name=="OPENAI_API_KEY"?Volatile.Read(ref openKey):Volatile.Read(ref claudeKey))
        ??Environment.GetEnvironmentVariable(name);
    public static void SetKey(string provider,string? value) {
        lock(gate) {
            if(provider=="openai") Volatile.Write(ref openKey,value);
            else if(provider=="anthropic") Volatile.Write(ref claudeKey,value);
            else return;
            Volatile.Write(ref catalog,[]);
            Refresh();
        }
    }
    public static void Refresh() {
        lock(gate) {
            expires=DateTimeOffset.MinValue;
            loading=null;
            generation++;
        }
    }
    public static string KeyStatus(string provider)=>string.IsNullOrWhiteSpace(Env(provider=="openai"?"OPENAI_API_KEY":"ANTHROPIC_API_KEY"))?"empty":"set";
    static string CliPath=>Path.Combine(AppContext.BaseDirectory,"author","cli.txt");
    static string ClaudePath=>File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"author","claude.txt")).Trim();
    public static Task<Engine[]> List() {
        lock(gate) {
            if(loading==null || loading.IsCompleted && DateTimeOffset.UtcNow>=expires) {
                expires=DateTimeOffset.UtcNow.AddMinutes(3);
                loading=Discover(generation);
            }
            return loading;
        }
    }
    public static Engine? Find(string provider,string model)=>Volatile.Read(ref catalog)
        .FirstOrDefault(e=>e.Provider==provider && e.Model==model);
    static string[] Efforts(IEnumerable<string?> choices)=>Levels.Where(choices.Contains).ToArray();
    static async Task<Engine[]> Discover(long stamp) {
        async Task<Engine[]> Probe(string name) {
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try {return await Inventory(name,limit.Token);}
            catch(Exception) {return [];}
        }
        var lists=await Task.WhenAll(new[]{"codex","claude","openai","anthropic"}.Select(Probe));
        var all=lists.SelectMany(x=>x).Where(x=>Regex.IsMatch(x.Model,@"\A[a-zA-Z0-9][a-zA-Z0-9._:-]{0,93}(?:\[1m\])?\z"))
            .DistinctBy(x=>(x.Provider,x.Model)).Take(300).ToArray();
        lock(gate) {
            if(stamp!=generation)return [];
            Volatile.Write(ref catalog,all);
            return all;
        }
    }
    static ProcessStartInfo Cli(string exe,string folder,params string[] args) {
        if(!Path.IsPathFullyQualified(exe) || !File.Exists(exe)) throw new InvalidDataException("CLI not installed.");
        var start=new ProcessStartInfo(exe){WorkingDirectory=folder,CreateNoWindow=true,UseShellExecute=false,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8};
        foreach(var name in start.Environment.Keys.ToArray())
            if(name.StartsWith("OPENAI_") || name.StartsWith("CODEX_") && name!="CODEX_HOME" ||
                name.StartsWith("ANTHROPIC_") || name.StartsWith("CLAUDE_CODE_") && name!="CLAUDE_CODE_OAUTH_TOKEN")
                start.Environment.Remove(name);
        foreach(var arg in args) start.ArgumentList.Add(arg);
        return start;
    }
    static ProcessStartInfo Claude(string dir,bool search,string output) => Cli(ClaudePath,dir,
        "-p","--input-format","stream-json","--output-format",output,"--verbose","--setting-sources","",
        "--no-session-persistence","--disable-slash-commands","--settings","{\"disableAllHooks\":true}",
        "--strict-mcp-config","--permission-mode","dontAsk","--tools",search?"WebSearch":"",
        "--allowedTools",search?"WebSearch":"");
    static async Task<string> Run(ProcessStartInfo info,string input,CancellationToken ct,bool initialize=false) {
        using var p=Process.Start(info)??throw new InvalidDataException("CLI unavailable.");
        void Stop(){try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}}
        using var stop=ct.Register(Stop);
        var drain=p.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try {
            if(input!="") await p.StandardInput.WriteLineAsync(input.AsMemory(),ct);
            if(!initialize) p.StandardInput.Close();
            var text=new StringBuilder();
            while(await p.StandardOutput.ReadLineAsync(ct) is {} line) {
                if(initialize && line.Contains("control_response")) return line;
                if(text.Length+line.Length>12000000) throw new InvalidDataException("CLI response too large.");
                text.AppendLine(line);
            }
            await p.WaitForExitAsync(ct);
            await drain;
            if(p.ExitCode!=0) throw new InvalidDataException("CLI failed. Check login, quota and model access.");
            return text.ToString();
        } finally {Stop();}
    }
    static JsonNode Parse(string s)=>JsonNode.Parse(s)??throw new InvalidDataException("No model response.");
    static async Task<Engine[]> Inventory(string provider,CancellationToken ct) {
        var models=new List<Engine>();
        if(provider is "codex" or "claude") {
            using var dir=new Scratch();
            if(provider=="codex") {
                var exe=CodexCli.Resolve(CliPath);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(5500);
                JsonArray list;
                try {list=Parse(await Run(Cli(exe,dir.Path,"debug","models"),"",timeout.Token))["models"]!.AsArray();}
                catch(Exception) when(!ct.IsCancellationRequested) {
                    list=Parse(await Run(Cli(exe,dir.Path,"debug","models","--bundled"),"",ct))["models"]!.AsArray();
                }
                foreach(var m in list.Where(m=>m?["visibility"]?.ToString()=="list")) {
                    var efforts=Efforts(m!["supported_reasoning_levels"]!.AsArray().Select(l=>l?["effort"]?.ToString()));
                    if(efforts.Length>0 && m["input_modalities"]?.AsArray().Any(x=>x?.ToString()=="image")==true)
                        models.Add(new(provider,m["slug"]!.ToString(),efforts,
                            m["service_tiers"]?.AsArray().Any(x=>x?["id"]?.ToString()=="priority")==true));
                }
            } else {
                string help=await Run(Cli(ClaudePath,dir.Path,"--help"),"",ct);
                var hints=help.Split('\n').FirstOrDefault(s=>s.Contains("--effort"))??"";
                var levels=Levels.Where(l=>Regex.IsMatch(hints,@"\b"+l+@"\b")).ToArray();
                using var quick=CancellationTokenSource.CreateLinkedTokenSource(ct);
                quick.CancelAfter(5500);
                try {
                    var response=Parse(await Run(Claude(dir.Path,false,"stream-json"),
                        """{"type":"control_request","request_id":"models","request":{"subtype":"initialize","hooks":{}}}""",quick.Token,true));
                    foreach(var m in response["response"]!["response"]!["models"]!.AsArray()) {
                        var id=m!["value"]?.ToString();
                        if(string.IsNullOrEmpty(id) || id=="default") continue;
                        var supported=m["supportedEffortLevels"]?.AsArray();
                        var canAdjust=m["supportsEffort"]?.GetValue<bool>()??(supported!=null);
                        models.Add(new(provider,id,!canAdjust?[]:supported==null?levels:Efforts(supported.Select(x=>x?.ToString())),false,canAdjust && supported==null));
                    }
                } catch(Exception) when(!ct.IsCancellationRequested) {}
                if(models.Count==0) foreach(var alias in new[]{"sonnet","opus","haiku"})
                    if(Regex.IsMatch(help,@"\b"+alias+@"\b")) models.Add(new(provider,alias,levels,false,true));
            }
        } else {
            if(string.IsNullOrWhiteSpace(Env(provider=="openai"?"OPENAI_API_KEY":"ANTHROPIC_API_KEY"))) return [];
            var list=(await Api(provider,provider=="openai"?"models":"models?limit=100",null,ct))["data"]!.AsArray();
            foreach(var m in list) {
                string id=m!["id"]!.ToString();
                if(provider=="anthropic") {
                    var cap=m["capabilities"];
                    if(cap?["image_input"]?["supported"]?.GetValue<bool>()==false ||
                       cap?["structured_outputs"]?["supported"]?.GetValue<bool>()==false) continue;
                    var efforts=Levels.Where(l=>cap?["effort"]?[l]?["supported"]?.GetValue<bool>()==true).ToArray();
                    models.Add(new(provider,id,efforts,false));
                } else if(Regex.IsMatch(id,@"^gpt-(?:[56]|4\.1|4o)") && !Regex.IsMatch(id,"audio|search|transcribe|realtime|tts|chat|pro|image")) {
                    var metadata=m["supported_reasoning_levels"]?.AsArray();
                    var efforts=metadata!=null?Efforts(metadata.Select(l=>l?["effort"]?.ToString())):
                        id.StartsWith("gpt-4")?[]:id.StartsWith("gpt-6.3")?Levels:Levels[..3];
                    models.Add(new(provider,id,efforts,false,metadata==null));
                }
            }
        }
        return models.ToArray();
    }
    sealed class Scratch:IDisposable {
        readonly DirectoryInfo dir=Directory.CreateTempSubdirectory("ModLab-Catalog-");
        public string Path=>dir.FullName;
        public void Dispose(){if(!dir.EnumerateFileSystemInfos().Any())dir.Delete();}
    }
    static async Task<JsonNode> Api(string provider,string path,object? body,CancellationToken token) {
        bool open=provider=="openai";
        using var req=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,
            (open?"https://api.openai.com/v1/":"https://api.anthropic.com/v1/")+path);
        if(open) req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",Env("OPENAI_API_KEY"));
        else {req.Headers.Add("x-api-key",Env("ANTHROPIC_API_KEY"));req.Headers.Add("anthropic-version","2023-06-01");}
        if(body!=null) req.Content=JsonContent.Create(body);
        using var result=await http.SendAsync(req,token);
        if(!result.IsSuccessStatusCode) throw new InvalidDataException($"Provider returned HTTP {(int)result.StatusCode}. Check model access, settings and quota.");
        return Parse(await result.Content.ReadAsStringAsync(token));
    }
    public static async Task<string> Generate(Engine engine,string input,string schema,string effort,string[]? frames,
        bool research,string dir,CancellationToken ct) {
        bool open=engine.Provider=="openai";
        var blocks=new List<object>{new {type=open?"input_text":"text",text=input}};
        foreach(var path in frames??[]) {
            var data=Convert.ToBase64String(await File.ReadAllBytesAsync(path,ct));
            blocks.Add(open?(object)new {type="input_image",image_url="data:image/png;base64,"+data}:
                new {type="image",source=new {type="base64",media_type="image/png",data}});
        }
        string result;
        bool searched=false;
        if(engine.Provider=="claude") {
            var cli=Claude(dir,research,"stream-json");
            foreach(var value in new[]{"--model",engine.Model,"--json-schema",schema}) cli.ArgumentList.Add(value);
            if(effort!="default"){cli.ArgumentList.Add("--effort");cli.ArgumentList.Add(effort);}
            var message=JsonSerializer.Serialize(new {type="user",message=new {role="user",content=blocks}});
            var events=await Run(cli,message,ct);
            var response=events.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
                .Reverse().Select(Parse).FirstOrDefault(x=>x["type"]?.ToString()=="result")
                ??throw new InvalidDataException("Claude CLI returned no final result.");
            if(response["is_error"]?.GetValue<bool>()==true) throw new InvalidDataException("Claude CLI rejected this generation.");
            searched=response["usage"]?["server_tool_use"]?["web_search_requests"]?.GetValue<int>()>0;
            result=response["structured_output"]?.ToJsonString()??response["result"]?.ToString()??"";
        } else {
            var format=new Dictionary<string,object>{{"type","json_schema"},{"schema",Parse(schema)}};
            var payload=new Dictionary<string,object>{{"model",engine.Model},
                {open?"input":"messages",new[]{new {role="user",content=blocks}}}};
            if(open) {
                format["name"]="job";format["strict"]=true;
                payload["store"]=false;payload["text"]=new {format};
                if(effort!="default")payload["reasoning"]=new {effort};
                if(research)payload["tools"]=new[]{new {type="web_search"}};
                var reply=await Api("openai","responses",payload,ct);
                if(reply["status"]?.ToString()!="completed")throw new InvalidDataException("Incomplete OpenAI response.");
                var output=reply["output"]!.AsArray();
                searched=output.Any(o=>o?["type"]?.ToString()=="web_search_call" && o["status"]?.ToString()=="completed");
                result=string.Concat(output.Where(o=>o?["type"]?.ToString()=="message")
                    .SelectMany(o=>o!["content"]!.AsArray()).Where(b=>b?["type"]?.ToString()=="output_text").Select(b=>b!["text"]?.ToString()));
            } else {
                var config=new Dictionary<string,object>{{"format",format}};
                if(effort!="default")config["effort"]=effort;
                payload["output_config"]=config;payload["max_tokens"]=64000;
                if(research)payload["tools"]=new[]{new {type="web_search_20250305",name="web_search",max_uses=4}};
                var reply=await Api("anthropic","messages",payload,ct);
                if(reply["stop_reason"]?.ToString()!="end_turn")throw new InvalidDataException("Incomplete Claude response.");
                var content=reply["content"]!.AsArray();
                searched=content.Any(x=>x?["type"]?.ToString()=="web_search_tool_result" && x["content"] is JsonArray);
                result=content.LastOrDefault(x=>x?["type"]?.ToString()=="text")?["text"]?.ToString()??"";
            }
        }
        if(research && !searched)throw new InvalidDataException("No verified public search.");
        if(Encoding.UTF8.GetByteCount(result)>524288)throw new InvalidDataException("Oversized author response.");
        return result;
    }
    public static string Artist=>Env("MODLAB_TEXTURE_PROVIDER") switch {
        "openai"=>"openai","codex"=>"codex","procedural"=>"procedural",
        _=>Current.Value?.Provider switch {"openai"=>"openai","claude" or "anthropic"=>"procedural",_=>"codex"}
    };
    public static async Task<byte[]> Paint(string subject,CancellationToken ct,bool cover=false) {
        var reply=await Api("openai","images/generations",new {model="gpt-image-1",n=1,size=cover?"1536x1024":"1024x1024",
            output_format="png",background="opaque",prompt=cover?subject:"One square seamless tiling photographic albedo texture. Flat orthographic lighting, no text or frame. Subject only: "+subject},ct);
        return Convert.FromBase64String(reply["data"]![0]!["b64_json"]!.ToString());
    }
    public static string Effort(Engine engine,string requested) {
        int limit=Array.IndexOf(Levels,requested);
        return engine.Efforts.LastOrDefault(x=>Array.IndexOf(Levels,x)<=limit)??engine.Efforts.FirstOrDefault()??"default";
    }
}
