using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace ModLab;

internal sealed class Player : IDisposable
{
    const string Guard="ModLabGuard.dll";
    [DllImport(Guard)] static extern IntPtr GuardStart(int fixture,out IntPtr commands,out IntPtr replies,out int pid,StringBuilder error);
    [DllImport(Guard)] static extern int GuardTick(IntPtr session,int playing);
    [DllImport(Guard)] static extern int GuardFreeze(IntPtr session,int freeze);
    [DllImport(Guard)] static extern void GuardStop(IntPtr session);
    IntPtr session;
    FileStream commands,replies;
    int sequence;
    public int Pid {get;}
    public bool Frozen {get;private set;}
    public bool Pending {get;private set;}=true;
    public Player(bool fixture=false)
    {
        var error=new StringBuilder(512);
        session=GuardStart(fixture?1:0,out var input,out var output,out int pid,error);
        if(session==IntPtr.Zero) throw new IOException(error.ToString());
        Pid=pid;
        try {
            commands=new FileStream(new SafeFileHandle(input,false),FileAccess.Write,1);
            replies=new FileStream(new SafeFileHandle(output,false),FileAccess.Read,1);
        } catch { Dispose(); throw; }
    }
    public int Tick(bool capture) => session==IntPtr.Zero ? -2 : GuardTick(session,capture?1:0);

    public void Freeze(bool freeze)
    {
        if(session==IntPtr.Zero || GuardFreeze(session,freeze?1:0)==0)
            throw new IOException("Windows could not change the player pause state.");
        Frozen=freeze;
    }
    readonly byte[] buffer=new byte[Wire.ReplySize];
    public Result Status()
    {
        replies.Position=0;
        return replies.Length==buffer.Length && replies.Read(buffer)==buffer.Length
            ? Wire.Parse(buffer,sequence,Pending) : Result.None;
    }
    public Task Ready(Func<Task> beforeFreeze=null) => Wait(45000,true,beforeFreeze);
    public Task<bool> Apply(Package[] packages)
    {
        if(packages.Length==0) return Command(Operation.Disable,null,15000);
        var set=Wire.Batch(packages.Select(p=>new RevisionFrame{json=p.Json,program=p.Program}).ToArray());
        return Command(Operation.Activate,new Package(Guid.Empty,"set-v2",set),30000);
    }
    public async Task<bool> Command(Operation op,Package package=null,int timeout=4000)
    {
        if(Pending || (Frozen ? op==Operation.Pause : op!=Operation.Pause))
            throw new InvalidOperationException("Unexpected supervisor transition.");
        Pending=true;
        Wire.Send(commands,checked(++sequence),op,package?.Json??"",package?.Program);
        if(Frozen) Freeze(false);
        return await Wait(timeout,op!=Operation.Resume);
    }
    async Task<bool> Wait(int ms,bool pause,Func<Task> beforeFreeze=null)
    {
        long until=Environment.TickCount64+ms;
        while(Tick(false)>=0) {
            var result=Status();
            if(result!=Result.None) {
                if(beforeFreeze!=null) await beforeFreeze();
                if(pause) Freeze(true);
                Pending=false;
                if(result==Result.Rejected && sequence==0) throw new IOException("Player rejected startup.");
                return result!=Result.Rejected;
            }
            if(Environment.TickCount64>=until) {
                if(!Frozen) Freeze(true);
                throw new TimeoutException("Player stopped responding.");
            }
            await Task.Delay(16);
        }
        throw new IOException("Player exited before confirming the change.");
    }
    public void Dispose()
    {
        if(session==IntPtr.Zero) return;
        try { commands?.Dispose(); replies?.Dispose(); }
        finally { GuardStop(session); session=IntPtr.Zero; }
    }
}
