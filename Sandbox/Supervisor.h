#pragma once
// Compiled into the manager's private DLL. Launch only the fixed probe, staged
// Unity player and Prism's optional GPU helper. Unity selects no paths or handles.
namespace supervisor {
struct Session {
    Profile profile;
    fs::path root;
    Handle input{nullptr,CloseHandle}, output{nullptr,CloseHandle}, pulse{nullptr,CloseHandle};
    Handle log{nullptr,CloseHandle};
    std::unique_ptr<Child> child;
    Capture cursor;
    DWORD pid=0;

    void start(bool fixture) {
        const auto base=executable().parent_path();
        const auto path=base / profile.name;
        directory(path,L"");
        root=path;
        const auto stage=root / "Game";
        const auto sid=sidString(profile.sid);
        directory(stage,L"(A;OICI;GRGX;;;"+sid+L")");
        directory(profile.scratch(),L"(A;OICI;0x1301bf;;;"+sid+L")S:(ML;OICI;NW;;;LW)");
        require(bool(std::ofstream(root/"private.txt")<<"private"),"Private marker");
        require(bool(std::ofstream(stage/"readonly.txt")<<"public"),"Game marker");
        auto probe=stage/"Probe.exe";
        fs::copy_file(base/"ModLabSandbox.exe",probe);
        stagePlayer(base/"ModLab",stage);
        pulse=createSignal(profile);
        test(profile,probe,true,pulse.get());
        auto in=stage/"session.in";
        require(bool(std::ofstream(in,std::ios::binary).write("\0\0\0\0",4)), "Initialize channel");
        input.reset(CreateFile(in.c_str(),GENERIC_WRITE,FILE_SHARE_READ,nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr));
        check(input.get()!=INVALID_HANDLE_VALUE,"Command file");
        output.reset(CreateFile((profile.scratch()/"session.out").c_str(),GENERIC_READ,
            FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr));
        check(output.get()!=INVALID_HANDLE_VALUE,"Reply file");
        if (fixture) child=std::make_unique<Child>(profile,probe,L"--session-probe");
        else {
            const auto name=profile.scratch()/"Player.log";
            log.reset(CreateFile(name.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,
                                 CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr));
            check(log.get()!=INVALID_HANDLE_VALUE,"Player log");
            child=std::make_unique<Child>(profile,stage/"ModLab.exe",
                L"-screen-fullscreen 0 -screen-width 1280 -screen-height 720 -logFile \""+
                name.wstring()+L"\"",false
#ifdef MODLAB_PRISM
                ,base
#endif
                ,Child::Workload::Gameplay
                );
        }
        pid=GetProcessId(child->process.get());
        require(pid!=0,"Player PID");
    }

    ~Session() {
        cursor.release();
        if (child) {
            child->job.reset();
            child->wait(5000);
            child.reset();
        }
        if (log && log.get()!=INVALID_HANDLE_VALUE) {
            // Capture only a bounded prefix through the pre-opened handle, never a child path.
            try {
                std::vector<char> bytes(1024*1024);
                DWORD n=0;
                if (ReadFile(log.get(),bytes.data(),static_cast<DWORD>(bytes.size()),&n,nullptr)) {
                    auto name=root.parent_path()/(profile.name+L".log");
                    Handle dest(CreateFile(name.c_str(),GENERIC_WRITE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr),CloseHandle);
                    DWORD written=0;
                    if (dest.get()!=INVALID_HANDLE_VALUE) WriteFile(dest.get(),bytes.data(),n,&written,nullptr);
                }
            } catch(...) {}
        }
        log.reset(); input.reset(); output.reset(); pulse.reset();
        if (!root.empty()) {
            std::error_code error;
            fs::remove_all(root,error);
        }
    }
};
}

#define GUARD extern "C" __declspec(dllexport)
using supervisor::Session;
GUARD Session* GuardStart(int fixture,HANDLE* commands,HANDLE* replies,DWORD* pid,char* error) noexcept {
    try {
        auto session=std::make_unique<Session>();
        session->start(fixture!=0);
        *commands=session->input.get();
        *replies=session->output.get();
        *pid=session->pid;
        return session.release();
    } catch(const std::exception& e) { strncpy_s(error,512,e.what(),_TRUNCATE); }
      catch(...) { strcpy_s(error,512,"Isolation setup failed"); }
    return nullptr;
}
GUARD void GuardStop(Session* session) noexcept { delete session; }
GUARD int GuardFreeze(Session* session,int freeze) noexcept {
    session->cursor.release();
    // Windows private job freeze information (class 18). Require support at
    // startup, and exercise the ABI with a separate heartbeat probe at build time.
    struct FreezeInfo { ULONG flags; BYTE freeze,swap,reserved[2]; ULONG high,low; };
    FreezeInfo info{1,static_cast<BYTE>(freeze),0,{},0,0};
    return SetInformationJobObject(session->child->job.get(),static_cast<JOBOBJECTINFOCLASS>(18),&info,sizeof(info));
}
GUARD int GuardTick(Session* session,int playing) noexcept {
    if (session->child->wait(0)!=WAIT_TIMEOUT) {
        session->cursor.release();
        DWORD code=1;
        return GetExitCodeProcess(session->child->process.get(),&code) && code==0 ? -1 : -2;
    }
    int signal=readSignal(session->pulse.get());
    if (playing) session->cursor.tick(session->pid,signal,GetTickCount64());
    else session->cursor.release();
    return signal+1;
}
