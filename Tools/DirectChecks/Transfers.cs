#if MODLAB_CHECK_LOCAL
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModLab;

// Simulate a slow network on the real signed payload. Exercise the same dispatcher continuations as the manager.
static class TransferChecks
{
    sealed class Loop : SynchronizationContext {
        readonly BlockingCollection<Action> pending=new();
        public override void Post(SendOrPostCallback callback,object state)=>pending.Add(()=>callback(state));
        public void Tick() {if(pending.TryTake(out var next,25)) next();}
    }
    sealed class Paced(byte[] data,int delay):MemoryStream(data,false) {
        public override async ValueTask<int> ReadAsync(Memory<byte> dest,CancellationToken token=default) {
            await Task.Delay(delay,token).ConfigureAwait(false);
            return await base.ReadAsync(dest,token).ConfigureAwait(false);
        }
    }
    sealed class Transport(Package package):HttpMessageHandler {
        public bool Broken=true,Altered;
        public int Delay;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) {
            var content=request.RequestUri.Segments[^1] switch {
                "manifest"=>(HttpContent)new StringContent(package.Json),
                "proof"=>new StringContent(Altered?"invalid":package.Proof),
                "logic"=>new StreamContent(new Paced(Broken?package.Program[..100]:package.Program,Delay)),
                _=>throw new InvalidOperationException()
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=content});
        }
    }
    public static void Run(string path,string library) {
        var prior=SynchronizationContext.Current;
        using var stream=File.OpenRead(path);
        var package=JsonSerializer.Deserialize<Package>(stream,Library.Format);
        var metadata=package.Verify();
        var wire=new Transport(package);
        using var host=new Host(Path.Combine(library,Guid.NewGuid().ToString("N")),wire);
        var job=new Job(package.Id,"",DateTimeOffset.UtcNow,"Ready",true,"gameplay",
            Series:Guid.ParseExact(metadata.Identity(),"N"),Revision:metadata.revision);
        host.Library.Record(job);
        var loop=new Loop();
        SynchronizationContext.SetSynchronizationContext(loop);
        try {
            void Exercise(bool valid) {
                var clock=Stopwatch.StartNew();
                long highest=0,last=0,gap=0;
                int samples=0;
                var task=host.Download(job);
                if(host.Busy || host.Download(job)!=task) throw new Exception("Global busy or duplicate transfer.");
                while(!task.IsCompleted) {
                    loop.Tick();
                    var p=host.Progress(package.Id);
                    if(p?.Stage=="Downloading" && p.Received>highest) {highest=p.Received;samples++;}
                    gap=Math.Max(gap,clock.ElapsedMilliseconds-last);last=clock.ElapsedMilliseconds;
                    if(last>130000) throw new TimeoutException();
                }
                if(task.IsCompletedSuccessfully!=valid || host.Library.Cached(job.Id)!=valid || host.Busy ||
                    host.Transferring(job.Id) || host.Library.Active()!=0) throw new Exception("Unexpected result.",task.Exception);
                if(!valid) {
                    if(host.Progress(job.Id)?.Failed!=true) throw new Exception("Missing retry.");
                    Console.WriteLine("PASS  failed transfer without cache, Apply or global busy");
                    return;
                }
                if(last<=30000 || samples<5 || highest!=package.Program.Length || gap>1500)
                    throw new Exception($"Progress {highest}, {samples} updates, worst gap {gap}ms");
                host.Library.Load(job.Id);
                Console.WriteLine($"PASS  {highest} signed bytes, {last}ms, {samples} progress samples, dispatcher gap {gap}ms");
            }
            Exercise(false);
            wire.Broken=false;wire.Altered=true;
            Exercise(false);
            wire.Altered=false;
            wire.Delay=Math.Max(1,(int)Math.Ceiling(33000d*131072/package.Program.Length));
            Exercise(true);
        } finally {SynchronizationContext.SetSynchronizationContext(prior);}
        try {
            Host.StreamPackage(new Paced([1],200),1,new Progress<int>(),default,30).GetAwaiter().GetResult();
            throw new Exception("Stall accepted.");
        } catch(OperationCanceledException) {Console.WriteLine("PASS  stalled body cancellation");}
        foreach(int length in new[]{1,3}) {
            try {
                Host.StreamPackage(new MemoryStream(new byte[length]),2,new Progress<int>(),default).GetAwaiter().GetResult();
                throw new Exception("Invalid body accepted.");
            } catch(InvalidDataException) {}
        }
        Console.WriteLine("PASS  truncated and trailing body rejection");
    }
}
#endif
