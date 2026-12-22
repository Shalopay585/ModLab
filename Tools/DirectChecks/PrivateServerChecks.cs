#if MODLAB_CHECK_LOCAL && MODLAB_VERSIONED
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ModLab;

// Opt-in, isolated check of the actual archive and the same launcher used by Connection.
// No real credentials, no discovery requests to API providers and no game or generation.
static class PrivateServerChecks
{
    public static async Task Run(string zip) {
        Environment.SetEnvironmentVariable("OPENAI_API_KEY",null);
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY",null);
        if(System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(a=>a.Port==48740))
            throw new InvalidOperationException("A server is already running.");
        var scratch=Directory.CreateTempSubdirectory("ModLab Service ");
        var prefix=Path.Combine(scratch.FullName,"ModLab-Server");
        try {
            ZipFile.ExtractToDirectory(zip,scratch.FullName);
            // Reuse the build's pinned dependencies instead of downloading them during the check.
            var modules=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../Host/author/modules.zip"));
            if(File.Exists(modules))File.Copy(modules,Path.Combine(prefix,"Host/author/modules.zip"));
            string first=null;
            for(int pass=0;pass<2;pass++) {
                using var control=new PrivateServer(prefix);
                var replies=Channel.CreateUnbounded<string>();
                control.KeysChanged+=()=>replies.Writer.TryWrite(control.OpenAI+"/"+control.Anthropic);
                var running=control.Run(()=>Task.CompletedTask);
                async Task Expect(string state) {
                    var response=replies.Reader.ReadAsync().AsTask();
                    var task=await Task.WhenAny(running,response,Task.Delay(60000));
                    if(task!=response || await response!=state) throw new Exception("Unexpected host state for "+state+" / "+control.Status);
                }
                try {
                    await Expect(pass==0?"empty/empty":"saved/saved");
                    using var host=Host.OpenPrivate(prefix,Path.Combine(scratch.FullName,"profile"));
                    await host.Poll();
                    if(!host.Online || !host.Private || host.Remote || control.Address!="127.0.0.1" ||
                       first!=null && first!=host.PrivateId)throw new Exception("Private identity or health check failed.");
                    first=host.PrivateId;
                    if(pass==0) {
                        var sample=Guid.NewGuid().ToString("N");
                        control.Send("key openai "+sample);
                        await Expect("saved/empty");
                        control.Send("key anthropic "+Guid.NewGuid().ToString("N"));
                        await Expect("saved/saved");
                        if(File.ReadAllText(Path.Combine(prefix,"private/openai.dpapi")).Contains(sample))throw new Exception("Plaintext detected");
                        Console.WriteLine("PASS  Signed package, managed startup, owner authentication and two encrypted settings.");
                    } else {
                        control.Send("key openai "+Guid.NewGuid().ToString("N"));
                        await Expect("saved/saved");
                        control.Send("key openai ");
                        await Expect("empty/saved");
                        control.Send("key anthropic ");
                        await Expect("empty/empty");
                        Console.WriteLine("PASS  Persistent identity and both provider keys across restart, replacement and removal.");
                    }
                } finally {
                    if(pass==0)control.Stop();else control.Dispose();
                    await running.WaitAsync(TimeSpan.FromSeconds(20));
                }
            }
            Console.WriteLine("PASS  Graceful stop and manager disconnect.");
            File.AppendAllText(Path.Combine(prefix,"Tools/Start-Server.ps1"),"\n# changed");
            try {PrivateServer.Verify(prefix,CancellationToken.None);throw new Exception("Modified package accepted");}
            catch(InvalidDataException){Console.WriteLine("PASS  Modified setup script rejected.");}
        } finally {
            if(scratch.Parent.FullName==Path.TrimEndingDirectorySeparator(Path.GetTempPath()) &&
               scratch.Name.StartsWith("ModLab Service ") && !scratch.Attributes.HasFlag(FileAttributes.ReparsePoint))
                scratch.Delete(true);
        }
    }
}
#endif
