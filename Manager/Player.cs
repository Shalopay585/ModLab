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
    public bool StartingScene {get;private set;}=true;
    public bool StopRequested {get;set;}
    const int SceneTimeout=120000;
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
    public Result Status()=>ReadStatus(Pending);
    Result ReadStatus(bool pending)
    {
        replies.Position=0;
        if(replies.Length!=buffer.Length || replies.Read(buffer)!=buffer.Length) return Result.None;
        var result=Wire.Parse(buffer,sequence,pending);
        // An immediate callback failure can overwrite the Resume acknowledgement.
        return pending && result==Result.None ? Wire.Parse(buffer,sequence,false) : result;
    }
    public Task Ready(Func<Task> beforeFreeze=null) => Wait(45000,true,beforeFreeze);
    public async Task<bool> Apply(Package[] packages)
    {
        var set=packages.Length==0 ? null : await Task.Run(()=>Wire.Batch(
            packages.Select(p=>new RevisionFrame{json=p.Json,program=p.Program}).ToArray()));
        bool applied=set==null ? await Command(Operation.Disable,null,SceneTimeout)
            : await Command(Operation.Activate,new Package(Guid.Empty,"set-v2",set),SceneTimeout);
        if(applied) StartingScene=true;
        return applied;
    }
    public async Task Resume(byte[] settings)
    {
        if(!await Command(Operation.Resume,new Package(Guid.Empty,"",settings),StartingScene?SceneTimeout:4000))
            throw new IOException("Could not resume.");
        if(!StartingScene) return;

        // Resume is acknowledged inside Update, before Unity draws. Ignore the old
        // signal and require two subsequent updates spanning a render opportunity.
        Pending=true;
        long until=Environment.TickCount64+SceneTimeout;
        int previous=Tick(false),changes=0;
        while(changes<2) {
            await Task.Delay(20);
            CheckRunning();
            int pulse=Tick(false);
            if(pulse<0) throw new IOException("Unity exited while starting the scene.");
            if(ReadStatus(false)==Result.Fault) throw new IOException("Gameplay failed while starting the scene.");
            if(Environment.TickCount64>=until) throw new TimeoutException("The scene did not start within two minutes.");
            if(pulse>0 && pulse!=previous) { previous=pulse; changes++; }
        }
        StartingScene=false;
        Pending=false;
    }
    void CheckRunning()
    {
        if(StopRequested) throw new OperationCanceledException("Scene loading stopped.");
        if(session==IntPtr.Zero) throw new ObjectDisposedException(nameof(Player));
    }
    public async Task<bool> Command(Operation op,Package package=null,int timeout=4000)
    {
        CheckRunning();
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
            CheckRunning();
            var result=Status();
            if(result==Result.Fault)
                throw new IOException("Gameplay failed during the transition.");
            if(result!=Result.None) {
                if(beforeFreeze!=null) await beforeFreeze();
                if(pause) Freeze(true);
                Pending=false;
                if(result==Result.Rejected && sequence==0) throw new IOException("Player rejected startup.");
                return result!=Result.Rejected;
            }
            if(Environment.TickCount64>=until) {
                if(!Frozen) Freeze(true);
                throw new TimeoutException(ms==SceneTimeout ? "Scene loading exceeded two minutes." : "Player stopped responding.");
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
