#if MODLAB_CHECK_LOCAL && MODLAB_VERSIONED
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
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
    static async Task CheckDiscovery(string prefix) {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=deadline.Token;
        using var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,48737));
        var start=new ProcessStartInfo(Path.Combine(prefix,"runtime","dotnet.exe")) {
            WorkingDirectory=Path.Combine(prefix,"Host"),UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true
        };
        start.ArgumentList.Add("ModHost.dll");
        start.ArgumentList.Add("--standalone");
        using var process=Process.Start(start)!;
        async Task<string> ReadUntil(string marker) {
            while(await process.StandardOutput.ReadLineAsync(token) is string line) {
                if(line.StartsWith(marker,StringComparison.Ordinal))return line[marker.Length..];
            }
            throw new InvalidDataException("Standalone host stopped.");
        }
        try {
            process.StandardInput.WriteLine();
            var packet=await udp.ReceiveAsync(token);
            var beacon=System.Text.Encoding.ASCII.GetString(packet.Buffer);
            if(!beacon.StartsWith("ModLab7 ") || beacon.Length!=72)throw new InvalidDataException("Expected private beacon.");
            string code=null;
            var pairing=PeerLink.Local("127.0.0.1",beacon[8..],value=>code=value);
            var pending=await ReadUntil("Verify ");
            if(code==null || !pending.StartsWith(code+" on "))throw new InvalidDataException("Pairing code mismatch.");
            process.StandardInput.WriteLine("allow "+code);
            using var http=(await pairing.WaitAsync(token)).Connect();
            var id=await ReadUntil("Paired device ");
            http.DefaultRequestHeaders.Add(LocalProof.ReleaseHeader,LocalProof.Build(Package.Version));
            if(await http.GetStringAsync("health",token)!="modlab-author-7")throw new Exception("Guest rejected.");
            process.StandardInput.WriteLine("revoke "+id);
            await ReadUntil("Revoked ");
            using var gone=await http.GetAsync("health",token);
            if(gone.StatusCode!=HttpStatusCode.Unauthorized)throw new Exception("Revoked guest retained access.");
            process.StandardInput.WriteLine("stop");
            await process.WaitForExitAsync(token);
            if(process.ExitCode!=0)throw new Exception("Standalone host exited abnormally.");
            Console.WriteLine("PASS  Local discovery, matching approval codes, TLS guest access and revocation.");
        } finally {
            if(!process.HasExited) {process.Kill(true);await process.WaitForExitAsync();}
        }
    }

    public static async Task Run(string zip) {
        Environment.SetEnvironmentVariable("OPENAI_API_KEY",null);
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY",null);
        if(System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(a=>a.Port is 48738 or 48740))
            throw new InvalidOperationException("A server is already running.");
        var scratch=Directory.CreateTempSubdirectory("ModLab Service ");
        var prefix=Path.Combine(scratch.FullName,"ModLab-Server");
        try {
            ZipFile.ExtractToDirectory(zip,scratch.FullName);
            // Simulate launching the manager from Explorer, outside Codex Desktop.
            // The check runs in a disposable process and never changes the user PATH.
            var desktop=CodexCli.Desktop();
            if(desktop!=null) {
                Environment.SetEnvironmentVariable("PATH",Environment.SystemDirectory);
                var config=Path.Combine(scratch.FullName,"missing-cli.txt");
                if(PrivateServer.Find("codex")!=desktop || CodexCli.Resolve(config)!=desktop)
                    throw new Exception("Registered Codex Desktop was not discovered.");
                File.WriteAllText(config,Path.Combine(scratch.FullName,
                    "OpenAI.Codex_0.0.0.0_x64__2p2nqsd0c76g0","app","resources","codex.exe"));
                if(CodexCli.Resolve(config)!=desktop)throw new Exception("Stale Codex package path.");
                Console.WriteLine("PASS  Codex Desktop without PATH or saved configuration and after a package update.");
            } else Console.WriteLine("SKIP  No registered Codex Desktop installation.");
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
                    if(desktop!=null && File.ReadAllText(Path.Combine(prefix,"Host","author","cli.txt"))!=desktop)
                        throw new Exception("Server setup did not discover the same Codex as the manager.");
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
            await CheckDiscovery(prefix);
            File.AppendAllText(Path.Combine(prefix,"Start-Server.cmd"),"\n# changed");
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
