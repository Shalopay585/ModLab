using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModLab;

internal sealed class Host : IDisposable
{
    public const int PromptLimit=16384;
    readonly HttpClient http;
    public readonly Library Library;
    public readonly bool Remote;
    public readonly string PrivateId,OwnerPath;
    public bool Private=>PrivateId!=null;
    static string PrivateSelection=>Path.Combine(Root,"private-profile");
    public static Host OpenSelected()=>File.Exists(PrivateSelection)
        ?new Host(false,privateId:File.ReadAllText(PrivateSelection)):new Host(Selected);
    public static Host OpenPrivate(string folder,string profileRoot=null) {
        var signer=File.ReadAllBytes(Path.Combine(folder,"publisher.der"));
        using var rsa=System.Security.Cryptography.RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(signer,out int used);
        if(used!=signer.Length || rsa.KeySize!=3072) throw new InvalidDataException("Invalid host key.");
        var id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(signer));
        var profile=Directory.CreateDirectory(Path.Combine(profileRoot??Root,"private-"+id)).FullName;
        File.WriteAllBytes(Path.Combine(profile,"signer.der"),signer);
        return new Host(false,folder:profileRoot,privateId:id,ownerPath:Path.Combine(folder,"private","owner.key"));
    }
    public bool Online {get;private set;}
    public string VersionIssue {get;private set;}
    public bool Running => Library.ActiveJobs().Any();
    public bool Busy {get;private set;}
    public string Notice {get;private set;}
#if MODLAB_DIRECT
    public static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ModLab","Direct");
#else
    public static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ModLab","Live");
#endif
    static string Device=>Path.Combine(Root,"paired.device");
    static string Local=>Path.Combine(Root,"local");
    public static bool Saved=>File.Exists(Device);
    public static bool Selected=>Saved && !File.Exists(Local);
    public static async Task Pair(string invitation)
    {
        await Trust(await PeerLink.Pair(invitation));
    }
    internal static async Task Trust(PeerLink link) {
#if MODLAB_VERSIONED
        // Pin the signer via the invited TLS host. Never accept trust material from a mod package.
        using var client=link.Connect();
        client.DefaultRequestHeaders.Add(LocalProof.ReleaseHeader,LocalProof.Build(Package.Version));
        client.MaxResponseContentBufferSize=2048;
        var signer=await client.GetByteArrayAsync("signer");
        using var key=System.Security.Cryptography.RSA.Create();
        key.ImportSubjectPublicKeyInfo(signer,out int read);
        if(read!=signer.Length || key.KeySize is <3072 or >4096)throw new InvalidDataException("Unsupported host signing identity.");
        var path=Path.Combine(Root,link.Device);
        Directory.CreateDirectory(path);
        var trust=Path.Combine(path,"signer.der");
        if(File.Exists(trust) && !File.ReadAllBytes(trust).SequenceEqual(signer))throw new InvalidDataException("Host signing identity changed.");
        File.WriteAllBytes(trust,signer);
#endif
        link.Save(Device);
    }
    public void Select()
    {
        if(Private){Library.Write(PrivateSelection,PrivateId);return;}
        File.Delete(PrivateSelection);
        if(Remote) File.Delete(Local); else Library.Write(Local,"local");
    }
    public Host(bool remote,string folder=null,string privateId=null,string ownerPath=null)
    {
        if(privateId!=null && (remote || privateId.Length!=64 || !privateId.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Invalid private profile.");
        Remote=remote;
        PrivateId=privateId;
        OwnerPath=ownerPath;
        var peer=remote ? PeerLink.Load(folder==null ? Device : Path.Combine(folder,"test.device")) : null;
        var profile=Path.Combine(folder??Root,Private?"private-"+PrivateId:peer?.Device??"local-user");
        Library=Library.Open(profile);
        if(Private) {
            var signer=File.ReadAllBytes(Path.Combine(profile,"signer.der"));
            if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(signer))!=PrivateId)
                throw new InvalidDataException("The private profile signing key changed.");
            Library.Signer=signer;
        }
        if(peer!=null && File.Exists(Path.Combine(folder??Root,peer.Device,"signer.der")))
            Library.Signer=File.ReadAllBytes(Path.Combine(folder??Root,peer.Device,"signer.der"));
        http=peer?.Connect()??LocalClient(ownerPath);
#if MODLAB_VERSIONED
        http.DefaultRequestHeaders.Add(LocalProof.ReleaseHeader,LocalProof.Build(Package.Version));
#endif
    }
#if MODLAB_CHECK_LOCAL
    internal Host(string folder,HttpMessageHandler test) {
        Library=Library.Open(folder);
        http=new HttpClient(test){BaseAddress=new Uri("http://127.0.0.1/"),Timeout=TimeSpan.FromSeconds(30)};
    }
#endif
    internal static HttpClient LocalClient(string ownerPath=null)
    {
        HttpMessageHandler handler=new HttpClientHandler {UseCookies=false,UseProxy=false,AllowAutoRedirect=false};
#if MODLAB_DIRECT
        handler=new LocalProof.Client(handler,ownerPath);
#if MODLAB_CHECK_LOCAL
        int port=ownerPath==null?48741:48740;
#else
        const int port=48740;
#endif
#else
        const int port=48739;
#endif
        var client=new HttpClient(handler) {
            BaseAddress=new Uri($"http://127.0.0.1:{port}/"),Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=Wire.MaxProgram
        };
        client.DefaultRequestHeaders.Add("X-ModLab",PeerLink.Protocol);
        return client;
    }
    public void Dispose(){ lifetime.Cancel(); http.Dispose(); }

    // The local convenience action exists only when compiled for this workstation.
#if LOCAL_HOST
    static string Exe=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Host","ModHost.exe"));
    public bool CanStart=>!Remote && !Private && !Online && VersionIssue==null && File.Exists(Exe);
    public void Start()
    {
        if(!CanStart) throw new IOException("Local host unavailable.");
        using var process=Process.Start(new ProcessStartInfo(Exe,"--parent "+Environment.ProcessId) {
            WorkingDirectory=Path.GetDirectoryName(Exe),UseShellExecute=false,CreateNoWindow=true
        });
        Notice="Starting the local server…";
    }
#else
    public bool CanStart=>false;
    public void Start()=>throw new InvalidOperationException();
#endif
    static bool ValidTimeline(Job job)=>job.Timeline==null || job.Timeline.Length<=512 &&
        job.Timeline.All(s=>s is {Id:>0,Role.Length:>0 and <=40,Subject.Length:<=40,Task.Length:>0 and <=100,
            Start:>=0 and <=86400000} && (!s.End.HasValue || s.End>=s.Start && s.End<=86400000) &&
            s.Result is null or "done" or "failed" or "cancelled");
    static async Task<Job> Read(HttpResponseMessage reply,Guid id)
    {
        reply.EnsureSuccessStatusCode();
        var result=await reply.Content.ReadFromJsonAsync<Job>(Library.Format);
        if(result?.Id!=id || id==Guid.Empty || result.Kind!="gameplay" || result.Prompt==null ||
           result.Prompt.Length>PromptLimit || !ValidTimeline(result) || string.IsNullOrEmpty(result.Stage) || result.Stage.Length>1024 ||
           (!result.Complete && result.Stage=="Ready"))
            throw new InvalidDataException("Invalid job status.");
        return result;
    }
    public Engine[] Engines {get;private set;}=[];
    public bool LoadingModels {get;private set;}
    public int CatalogVersion {get;private set;}
    public bool HasModel=>Engines.Any(e=>e.Provider==Library.Provider && e.Model==Library.Model && (e.Efforts.Length==0?Library.Effort=="default":e.Efforts.Contains(Library.Effort)) && (!Library.Fast || e.Fast));
    bool refreshAgain;
    public async Task Discover(bool refresh=false) {
        if(LoadingModels){refreshAgain|=refresh;return;}
        LoadingModels=true;
        try {
            var list=await http.GetFromJsonAsync<Engine[]>("models",lifetime.Token);
            if(list==null || list.Length>300 || list.Any(e=>e?.Provider is not ("codex" or "claude" or "openai" or "anthropic") ||
                e.Model is not {Length:>0 and <=100} || e.Efforts is not {Length:<=5} ||
                e.Efforts.Any(x=>x is not ("low" or "medium" or "high" or "xhigh" or "max")))) return;
            Engines=list;
            if(Library.Model==null && list.Length>0) Choose(list.FirstOrDefault(e=>e is {Provider:"codex",Model:"gpt-6.3-astra"})??list[0]);
        } catch(Exception) {if(!lifetime.IsCancellationRequested) Notice="Model list unavailable. Refresh in Create settings.";}
        finally {
            LoadingModels=false;CatalogVersion++;
            if(refreshAgain && !lifetime.IsCancellationRequested){refreshAgain=false;_=Discover();}
        }
    }
    public void Choose(Engine model) {
        Library.Provider=model.Provider;Library.Model=model.Model;
        if(!model.Efforts.Contains(Library.Effort)) Library.Effort=model.Efforts.FirstOrDefault()??"default";
        Library.Fast&=model.Fast;
        Library.Save();
    }
    public async Task<Job> Submit(string prompt,Guid? parent=null,Guid? resume=null,Guid? retryOf=null)
    {
        if(VersionIssue!=null)throw new InvalidOperationException(VersionIssue);
        if(Busy) throw new InvalidOperationException("A request is being sent.");
        Job origin=null;
        if(resume!=null || retryOf!=null) {
            origin=resume!=null ? Library.Draft(resume,parent) : Library.History.FirstOrDefault(j=>j.Id==retryOf &&
                j.Parent==parent && j is {Complete:true,Stage:not "Ready",CanResume:false,Resume:null,Kind:"gameplay",Trashed:false,LocalOnly:false});
            if(origin==null || Library.Trash.Contains(origin.Family()) || (resume!=null && retryOf!=null))
                throw new InvalidDataException("The original request is unavailable. Refresh History or restore the mod from Trash.");
            if(Library.FinishedCreate(origin)!=null)
                throw new InvalidDataException("This mod is ready. Open History to review or update it.");
        }
        if(prompt==null || (resume==null && string.IsNullOrWhiteSpace(prompt)) || prompt.Length>PromptLimit ||
            prompt.Contains("ML4|",StringComparison.OrdinalIgnoreCase) || prompt.Contains("ML3|",StringComparison.OrdinalIgnoreCase) ||
            prompt.Contains("DEVICE|",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Enter a gameplay request and keep connection details out of it.");
        var job=new Job(Guid.NewGuid(),prompt,DateTimeOffset.UtcNow,"Submitting",false,"gameplay",
            Effort:Library.Effort,Fast:Library.Fast,Ambition:Library.Ambition,Parent:parent,Provider:Library.Provider,Model:Library.Model,Research:Library.Research,
            Series:parent is Guid selected?Library.Family(selected):origin?.Family(),Resume:resume,
            FollowUp:resume!=null && !string.IsNullOrWhiteSpace(prompt),RetryOf:retryOf,LocalOnly:true);
        var head=parent is Guid p ? (Guid?)Library.Head(Library.Family(p)) : null;
        Busy=true;
        try {
            Library.Record(job);
            using var reply=await http.PostAsJsonAsync(origin==null?"jobs":"jobs/retry",
                new {job.Id,job.Prompt,job.Kind,parent,head,resume,retryOf,job.Effort,job.Fast,job.Ambition,job.Provider,job.Model,job.Research});
            var response=(int)reply.StatusCode is >=400 and <500
                ? job with {Complete=true,Stage=(int)reply.StatusCode switch {
                    400=>"Check the selected model and effort. Refresh models in Create settings.",
                    409=>"Host busy. Try again when a slot opens.",
                    423=>"Another attempt for this mod is running.",
                    412=>"A newer revision exists. Refresh History.",
                    404=>origin!=null?"Cannot retry here. Refresh History and check that the host supports saved work.":"The original revision is unavailable on this host.",
                    413=>"The host rejected the request size. Shorten the prompt or update the host.",
                    _=>"Request rejected."}}
                : await Read(reply,job.Id);
            Library.Record(response);
            Notice=null;
            return response;
        } finally { Busy=false; }
    }
    public async Task Cancel(Guid id)
    {
        if(Busy || !Library.ActiveJobs().Any(j=>j.Id==id)) return;
        Busy=true;
        try {
            using var reply=await http.PostAsync($"jobs/{id}/cancel",null);
            Library.Record(await Read(reply,id));
        } finally { Busy=false; }
    }
    internal record Transfer(long Received,long Total,string Stage,bool Failed=false);
    readonly System.Collections.Generic.Dictionary<Guid,Transfer> transfers=new();
    readonly System.Collections.Generic.Dictionary<Guid,Task> downloads=new();
    readonly System.Threading.CancellationTokenSource lifetime=new();
    readonly System.Threading.SemaphoreSlim slots=new(2);
    public int TransferVersion {get;private set;}
    public Transfer Progress(Guid id)=>transfers.GetValueOrDefault(id);
    public bool Transferring(Guid id)=>downloads.ContainsKey(id);
    public bool InFlight=>downloads.Count!=0;
    public double? DownloadFraction {
        get {
            var open=transfers.Values.Where(t=>!t.Failed && t.Total>0);
            long total=open.Sum(t=>t.Total);
            return total==0?null:(double)open.Sum(t=>t.Received)/total;
        }
    }
    public void BeginDownload(Job job) {
        if(!downloads.ContainsKey(job.Id)) _=Background(job);
    }
    async Task Background(Job job) {
        try {await Download(job);}
        catch(Exception) { /* Failure and a manual retry are exposed on this exact revision. */ }
    }
    public Task Download(Job job) {
        if(downloads.TryGetValue(job.Id,out var pending)) return pending;
        var task=Receive(job);
        downloads[job.Id]=task;
        return task;
    }
    async Task Receive(Job job)
    {
        void Report(Transfer update) {
            if(Progress(job.Id)?.Stage!=update.Stage) TransferVersion++;
            transfers[job.Id]=update;
        }
        Report(new(0,0,"Queued"));
        await Task.Yield();
        var token=lifetime.Token;
        try {
            await slots.WaitAsync(token);
            try {
                if(job.Stage!="Ready" || !job.Complete) throw new InvalidDataException("No published revision.");
                var uri=$"jobs/{job.Id}/";
                Report(new(0,0,"Reading manifest"));
                var manifest=await http.GetStringAsync(uri+"manifest",token);
                var metadata=System.Text.Json.JsonSerializer.Deserialize<Manifest>(manifest,Library.Format);
                if(metadata?.CompatibleWith(Package.Version)!=true) {
                    if(Library.Pending.Contains(job.Id)) Library.Dismiss(job.Id);
                    throw new InvalidDataException("Made for another game version. Use Update in History.");
                }
                int size=metadata.logicBytes;
                if(size<1 || size>Wire.MaxProgram) throw new InvalidDataException("Invalid download size.");
#if MODLAB_DIRECT
                var proof=await http.GetStringAsync(uri+"proof",token);
#endif
                Report(new(0,size,"Connecting"));
                using var response=await http.GetAsync(uri+"logic",HttpCompletionOption.ResponseHeadersRead,token);
                response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength is long length && size!=length)
                    throw new InvalidDataException("Unexpected transfer length.");
                var stream=await response.Content.ReadAsStreamAsync(token);
                var progress=new Progress<int>(n=>{
                    if(Progress(job.Id) is {Stage:"Connecting" or "Downloading"} last && n>=last.Received)
                        Report(new(n,size,"Downloading"));
                });
                var bytes=await Task.Run(()=>StreamPackage(stream,size,progress,token),token);
                Report(new(size,size,"Verifying signature"));
#if MODLAB_DIRECT
                var package=new Package(job.Id,manifest,bytes,proof){Signer=Library.Signer};
#else
                var package=new Package(job.Id,manifest,bytes);
#endif
                var meta=await Task.Run(()=>{
                    var data=package.Verify();
                    if(data.Identity()!=job.Family().ToString("N") || data.revision!=job.Revision)
                        throw new InvalidDataException("Unexpected revision.");
                    return package.Metadata();
                },token);
                async Task FetchImage(string part,string hash,string path,CancellationToken limit) {
                    try {
                        using var art=await http.GetAsync(uri+part,HttpCompletionOption.ResponseHeadersRead,limit);
                        if(art.IsSuccessStatusCode && art.Content.Headers.ContentLength is >32 and <=6291456) {
                            await art.Content.LoadIntoBufferAsync(6291456,limit);
                            var png=await art.Content.ReadAsByteArrayAsync(limit);
                            if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png))==hash)
                                await File.WriteAllBytesAsync(path,png,limit);
                        }
                    } catch(Exception) when(!token.IsCancellationRequested) { /* Optional art never blocks delivery. */ }
                }
                if(meta.coverHash is {Length:64}) {
                    using var optional=CancellationTokenSource.CreateLinkedTokenSource(token);
                    optional.CancelAfter(TimeSpan.FromSeconds(5));
                    var images=(meta.gallery??[]).Select((hash,i)=>FetchImage("frame"+i,hash,Library.Frame(job.Id,i),optional.Token)).ToList();
                    images.Add(FetchImage("cover",meta.coverHash,Library.Cover(job.Id),optional.Token));
                    await Task.WhenAll(images);
                }
                Report(new(size,size,"Saving offline"));
                var staged=await Task.Run(()=>Library.Stage(package),token);
                try {
                    token.ThrowIfCancellationRequested();
                    if(!Library.Trash.Contains(job.Family())) Library.Finish(package,staged,meta);
                } finally {if(File.Exists(staged)) File.Delete(staged);}
                transfers.Remove(job.Id);
                Notice=null;
            } finally {slots.Release();}
        } catch(Exception e) {
            var reason=e switch {
                OperationCanceledException=>"No data for 30 seconds. Retry when connected.",
                InvalidDataException=>e.Message,
                HttpRequestException=>"Connection interrupted. Retry this revision.",
                _=>"Could not verify or save this package. Retry."
            };
            Report(Progress(job.Id) with {Stage=reason,Failed=true});
            Notice=reason;
            throw;
        } finally { downloads.Remove(job.Id); TransferVersion++; }
    }
    // The HTTP timeout covers response headers. Reset the body timeout on each successful read.
    internal static async Task<byte[]> StreamPackage(Stream stream,int size,IProgress<int> progress,
        System.Threading.CancellationToken token,int idleMs=30000) {
        if(size<1 || size>Wire.MaxProgram) throw new InvalidDataException("Invalid download size.");
        using var idle=System.Threading.CancellationTokenSource.CreateLinkedTokenSource(token);
        var bytes=GC.AllocateUninitializedArray<byte>(size);
        long next=0;
        for(int n=0;n<size;) {
            idle.CancelAfter(idleMs);
            int count=await stream.ReadAsync(bytes.AsMemory(n,Math.Min(size-n,131072)),idle.Token).ConfigureAwait(false);
            if(count==0) throw new InvalidDataException("Download incomplete. Retry.");
            n+=count;
            if(Environment.TickCount64>=next || n==size) {progress.Report(n);next=Environment.TickCount64+100;}
        }
        idle.CancelAfter(idleMs);
        if(await stream.ReadAsync(new byte[1],idle.Token).ConfigureAwait(false)!=0)
            throw new InvalidDataException("Download exceeds the manifest.");
        return bytes;
    }
    bool polling,synced;
    public async Task History()
    {
        var all=new System.Collections.Generic.List<Job>();
        for(int skip=0;;skip+=32) {
            using var response=await http.GetAsync("history?skip="+skip);
            response.EnsureSuccessStatusCode();
            var jobs=await response.Content.ReadFromJsonAsync<Job[]>(Library.Format);
            if(jobs==null || jobs.Length>32 || jobs.Any(j=>j==null || j.Id==Guid.Empty || j.Kind!="gameplay" || j.Prompt==null || j.Prompt.Length>PromptLimit || j.Stage==null || !ValidTimeline(j)))
                throw new InvalidDataException("Invalid history.");
            all.AddRange(jobs);
            if(jobs.Length<32) break;
        }
        foreach(var j in all) {
            int existing=Library.History.FindIndex(item=>item.Id==j.Id);
            if(existing<0) {
                Library.History.Add(j);
                if(j is {Complete:true,Stage:"Ready",Trashed:false} && !Library.Trash.Contains(j.Family()) &&
                    !Library.Cached(j.Id) && !Library.Pending.Contains(j.Id)) Library.Pending.Add(j.Id);
            } else if(j.Complete && !Busy) {
                // Only this authenticated profile's server history can establish source ownership.
                var local=Library.History[existing];
                if((local.Kind=="gameplay" && local.Complete) ||
                   (local.Kind=="shared" && j.Stage=="Ready" && j.Family()==local.Family() && j.Revision==local.Revision))
                    Library.History[existing]=j;
            }
            if(j.Trashed && !Library.Trash.Contains(j.Family()) && !Library.Installed.ContainsKey(j.Family()) &&
               !Library.Changes.Keys.Any(k=>Library.Family(k)==j.Family())) Library.Trash.Add(j.Family());
        }
        Library.History=Library.History.OrderByDescending(j=>j.Started).ToList();
        Library.Save();
        synced=true;
    }
    public async Task Poll()
    {
        if(polling || Busy) return;
#if MODLAB_DIRECT
        if(!Remote && !File.Exists(Private?OwnerPath:Path.Combine(AppContext.BaseDirectory,"..","private","owner.key"))) {
            Online=false;
            Notice=Private?"Start your private server in Connection.":"Open Connection to start or find a private server.";
            return;
        }
#endif
        polling=true;
        try {
            using var health=await http.GetAsync("health");
            Online=health.IsSuccessStatusCode && await health.Content.ReadAsStringAsync()==PeerLink.Healthy;
            Notice=health.StatusCode==HttpStatusCode.Unauthorized ? "Pair again in Connection." : null;
#if MODLAB_VERSIONED
            VersionIssue=null;
            if(Online || (int)health.StatusCode==426 || (!Remote && health.StatusCode==HttpStatusCode.Forbidden)) {
                string server=health.Headers.TryGetValues(LocalProof.ReleaseHeader,out var values)?values.FirstOrDefault():null;
                if(server!=LocalProof.Build(Package.Version) || !Online) {
                    Online=false;
                    string label=Version.TryParse(server?.Split('/')[0],out var v) ? $"v{v}" : "an older or different installation";
                    Notice=VersionIssue=Remote
                        ? $"Host uses {label}. Install the matching client ZIP. Installed mods still work offline."
                        : $"Local server uses {label}. Let jobs finish, close that server and start this version from Connection.";
                }
            }
#endif
            if(!Online) {synced=false;return;}
            if(Busy) return;
            foreach(var entry in Library.Changes.ToArray()) {
                using var change=await http.PostAsync($"library/{entry.Key}/"+(entry.Value?"trash":"restore"),null);
                if(change.IsSuccessStatusCode && Library.Changes.TryGetValue(entry.Key,out var value) && value==entry.Value) {
                    Library.Changes.Remove(entry.Key); Library.Save();
                }
            }
#if MODLAB_VERSIONED && !MODLAB_CHECK_LOCAL
            if(!synced && !LoadingModels) _=Discover();
#endif
            if(!synced) await History();
            foreach(var job in Library.ActiveJobs().ToArray()) {
                using var reply=await http.GetAsync($"jobs/{job.Id}");
                var update=reply.StatusCode==HttpStatusCode.NotFound ?
                    job with {Complete=true,Stage="Interrupted"} : await Read(reply,job.Id);
                // Never undo a cancel or a newer response while a poll was in flight.
                if(Busy || !Library.History.Any(item=>ReferenceEquals(item,job))) continue;
                if(update.Stage!=job.Stage || update.Complete!=job.Complete || update.Started!=job.Started ||
                   update.CanResume!=job.CanResume || !(update.Timeline??[]).SequenceEqual(job.Timeline??[]) || !(update.Activity??Array.Empty<string>()).SequenceEqual(job.Activity??Array.Empty<string>()))
                    Library.Record(update);
            }
            foreach(var id in Library.Pending.ToArray()) {
                if(Busy) return;
                var result=Library.History.FirstOrDefault(j=>j.Id==id);
                if(result is not {Stage:"Ready",Complete:true,Kind:"gameplay"} ||
                   Library.Cached(id) || Library.Trash.Contains(result.Family())) continue;
                if(Progress(id)!=null) continue;
                if(System.Threading.SynchronizationContext.Current!=null) {BeginDownload(result);continue;}
                try { await Download(result); }
                catch(InvalidDataException e) { Notice=e.Message; }
                catch(HttpRequestException e) when(e.StatusCode!=null) { Notice="Package unavailable. Check History."; }
            }
        } catch(HttpRequestException) { synced=false; Online=false; if(VersionIssue!=null)Notice=VersionIssue=null; }
          catch(OperationCanceledException) { synced=false; Online=false; if(VersionIssue!=null)Notice=VersionIssue=null; }
          catch(InvalidDataException e) { Notice=e.Message; }
          catch(Exception) { Notice="Could not verify the job or save its package."; }
        finally { polling=false; }
    }
}
