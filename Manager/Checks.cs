using System;
using System.IO;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace ModLab;

internal static class Checks
{
    static void Assert(bool ok,string message) { if(!ok) throw new Exception(message); }
    internal static async Task HostCheck(string folder)
    {
        var invitation=File.ReadAllText(Path.Combine(folder,"private","Invite.txt"));
        var peer=await PeerLink.Pair(invitation);
        peer.Save(Path.Combine(folder,"test.device"));
        using var remote=new Host(true,folder);
        using var local=new Host(false,folder);
        await local.Poll(); await remote.Poll();
        Assert(local.Online && remote.Online,"Host availability");
        using var http=Host.LocalClient();
        var id=Guid.NewGuid();
        using var job=await http.PostAsJsonAsync("jobs",new {id,kind="fixture",prompt="Offline fixture"});
        job.EnsureSuccessStatusCode();
        for(int n=1;n<3;n++) {
            using var extra=await http.PostAsJsonAsync("jobs",new {id=Guid.NewGuid(),kind="fixture",prompt="Parallel fixture"});
            extra.EnsureSuccessStatusCode();
        }
        await remote.Submit("Busy check");
        Assert(remote.Library.Current().Stage.StartsWith("Host busy"),"Admission");
        using var cancel=await http.PostAsync($"jobs/{id}/cancel",null);
        cancel.EnsureSuccessStatusCode();
        for(int i=0;i<40;i++) {
            await Task.Delay(50);
            if((await http.GetFromJsonAsync<Job>($"jobs/{id}")).Stage=="Cancelled") break;
            Assert(i<39,"Cancel");
        }
        var p=Package.Example();
        var state=Path.Combine(folder,"state");
        var prefix=Path.Combine(state,p.Id.ToString("N"));
        var dir=Directory.CreateDirectory(Path.Combine(prefix,"v1")).FullName;
        File.WriteAllText(Path.Combine(dir,"manifest.json"),p.Json);
        File.WriteAllBytes(Path.Combine(dir,"gameplay.logic"),p.Program);
        var saved=new {id=p.Id,prompt="Wide view",started=DateTimeOffset.UtcNow,stage="Ready",complete=true,kind="gameplay",owner=peer.Device};
        File.WriteAllText(prefix+".json",JsonSerializer.Serialize(saved));
        using var denied=await http.GetAsync($"jobs/{p.Id}/logic");
        Assert((int)denied.StatusCode==404,"Cross-profile read");
        remote.Library.Record(new Job(p.Id,"Wide view",saved.started,"Pending",false,"gameplay"));
        await remote.Poll();
        Assert(remote.Library.Review==p.Id && remote.Library.Installed.Count==0 && remote.Library.Load(p.Id).Verify().title=="Wide view","Paired review");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"host-check.log"),
            "PASS  Local, paired TLS, Busy, fixture cancellation, cross-profile denial, verified paired download awaiting Apply");
    }
    public static async Task Run()
    {
        var path=Path.Combine(AppContext.BaseDirectory,"test-"+Guid.NewGuid());
        var log=Path.Combine(AppContext.BaseDirectory,"checks.log");
        void Pass(string s)=>File.AppendAllText(log,"PASS  "+s+Environment.NewLine);
        File.WriteAllText(log,"");
        try {
            Program.MakePrivate(path);
            Program.MakePrivate(path);
            Pass("Create and reopen private manager folder");
            byte[] valid=Wire.Reply(7,Result.Done);
            for(int i=0;i<valid.Length;i++) {
                var bad=(byte[])valid.Clone(); bad[i]^=1;
                Assert(Wire.Parse(bad,7,true)==Result.None,"Corruption");
                Assert(Wire.Parse(valid[..i],7,true)==Result.None,"Truncation");
            }
            Assert(Wire.Parse(valid,6,true)==Result.None && Wire.Parse(valid,7,false)==Result.None &&
                Wire.Parse(Wire.Reply(7,Result.Ready),7,true)==Result.None &&
                Wire.Parse(Wire.Reply(7,(Result)100),7,true)==Result.None &&
                Wire.Parse(new byte[50000],7,true)==Result.None,"Spoofed status");
            Pass("Reject corrupt, stale, unsolicited, oversized, unknown and truncated player traffic");
            var lib=Library.Open(path);
            var package=Package.Example();
            Package.Traversal().Verify();
            lib.Cache(package);
            var stream=new MemoryStream();
            Wire.Send(stream,1,Operation.Activate,package.Json,package.Program);
            Assert(Wire.Read(stream,0,out var json,out var bytes)==Operation.Activate,"Missing frame");
            new Package(package.Id,json,bytes).Verify();
            bytes[0]^=1;
            try { new Package(package.Id,json,bytes).Verify(); throw new Exception("Tampering accepted"); }
            catch(InvalidDataException) {}
            lib.Installed[package.Id]=new Slot(package.Id,true); lib.Review=null; lib.Save();
            lib=Library.Open(path);
            Assert(lib.Active()==1 && lib.Load(lib.Installed[package.Id].Id).Verify().title=="Wide view","Offline relaunch");
            Assert(lib.Conflict(Package.Example())!=null,"Conflicting camera patch accepted");
            lib.SetTrash(package.Id,true);
            Assert(!lib.Cached(package.Id),"Trash retained active copy");
            lib.SetTrash(package.Id,false);
            Assert(lib.Cached(package.Id),"Restore missing");
            Pass("Conflict, trash and restore");
            Pass("Offline review cache, wire round-trip, tamper rejection and installed state after reopen");
            for(int run=0;run<2;run++) {
                int pid;
                using(var player=new Player(true)) {
                    pid=player.Pid;
                    await player.Ready();
                    await Task.Delay(80);
                    int beat=player.Tick(false);
                    await Task.Delay(150);
                    Assert(beat>0 && player.Tick(false)==beat,"Job failed to freeze");
                    Assert(await player.Command(Operation.Resume),"Probe resume");
                    await Task.Delay(90);
                    Assert(player.Tick(false)!=beat,"Job failed to thaw");
                    try { await player.Command(Operation.Pause,null,250); throw new Exception("Hang missed"); }
                    catch(TimeoutException) { Assert(player.Frozen,"Unresponsive job not frozen"); }
                }
                try { using var p=Process.GetProcessById(pid); Assert(p.HasExited,"Hung job survived close"); }
                catch(ArgumentException) {}
                Pass(run==0 ? "Container probe, OS pause and resume, ignored pause timeout and termination" :
                    "Fresh session after unresponsive child, manager still responsive");
            }
            foreach(var file in Directory.GetFiles(path)) File.Delete(file);
            Directory.Delete(Path.Combine(path,"Trash",package.Id.ToString("N")));
            Directory.Delete(Path.Combine(path,"Trash"));
            Directory.Delete(path);
        } catch(Exception e) { File.AppendAllText(log,e.ToString()); throw; }
    }
}
