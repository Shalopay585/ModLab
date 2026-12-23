#define MODLAB_STANDARD_CONTAINER
#include "Isolation.h"
#include <fstream>
#include <fcntl.h>
#include <io.h>

// The only output channel is a pinned file handle. Never traverse artist-controlled paths.
int wmain(int argc,wchar_t** argv) {
    try {
        const bool recovery=argc>=4 && !wcscmp(argv[3],L"--serial");
        const bool native=argc>=4 && !wcscmp(argv[argc-1],L"--native");
        require(argc==3+int(recovery)+int(native) && fs::path(argv[1]).is_absolute() &&
            !_wcsicmp(fs::path(argv[1]).filename().c_str(),L"blender.exe"),"Blender path");
        const wstring size=argv[2];
        require(size==L"256" || size==L"512" || size==L"1024","Map size");
        const auto input=GetStdHandle(STD_INPUT_HANDLE);
        require(GetFileType(input)==FILE_TYPE_PIPE,"Missing broker");
        std::string request;
        require(bool(std::getline(std::cin,request)) && request.size()<=180000,"Missing model");
        wchar_t exe[32768]{};
        const auto n=GetModuleFileName(nullptr,exe,32768);
        require(n>0 && n<32768,"Worker path");
        const auto base=fs::path(exe).parent_path();
        Profile profile;
        const auto sid=sidString(profile.sid);
        const auto root=base/profile.name;
        directory(root,L"(A;OICI;GRGX;;;"+sid+L")");
        try {
            for (auto name : {L"Artist.py", L"Forge.py"})
                fs::copy_file(base/L"author"/name,root/name);
            if(!native)fs::copy_file(base/L"author"/L"modules.zip",root/L"modules.zip");
            std::ofstream spec(root/L"model.json",std::ios::binary);
            spec<<request;
            spec.close();
            require(bool(spec),"Model staging");
            directory(profile.scratch(),L"(A;OICI;0x1301bf;;;"+sid+L")S:(ML;OICI;NW;;;LW)");
            auto pin=[&](const wchar_t* name) {
                Handle h(CreateFile((profile.scratch()/name).c_str(),GENERIC_READ,
                    FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr),CloseHandle);
                check(h.get()!=INVALID_HANDLE_VALUE,"Model output");
                return h;
            };
            auto asset=pin(L"asset.bin"), issue=pin(L"issue.txt"), phase=pin(L"phase.bin");
            const wstring threads=recovery?L"1":L"4";
            Child worker(profile,argv[1],L"-b --factory-startup --disable-autoexec -t "+threads+L" --python-exit-code 1 -P \""+
                (root/L"Artist.py").wstring()+L"\" -- "+size);
            const auto start=GetTickCount64();
            while(worker.wait(100)==WAIT_TIMEOUT) {
                DWORD extra=0;
                const bool cancelled=!PeekNamedPipe(input,nullptr,0,nullptr,&extra,nullptr) || extra;
                if(cancelled || GetTickCount64()-start>150000) {
                    worker.job.reset();
                    worker.wait(5000);
                    throw std::runtime_error(cancelled?"Blender cancelled":"Blender bake timed out");
                }
            }
            auto code=worker.finish(0);
            std::vector<char> bytes(code ? 1024 : 24*1024*1024+1);
            DWORD length=0;
            check(ReadFile(code ? issue.get() : asset.get(),bytes.data(),static_cast<DWORD>(bytes.size()),&length,nullptr),"Read result");
            if(code) {
                if(!length) {
                    // The worker is untrusted. Accept a single diagnostic index only.
                    BYTE step=0;
                    DWORD count=0;
                    if(!ReadFile(phase.get(),&step,1,&count,nullptr) || !count || step>7)step=0;
                    throw std::runtime_error("Blender exited "+std::to_string(code)+" stage "+std::to_string(step));
                }
                std::cerr.write(bytes.data(),length);
            } else {
                require(length && length<bytes.size(),"Invalid model length");
                require(_setmode(_fileno(stdout),_O_BINARY)!=-1,"Output mode");
                std::cout.write(bytes.data(),length);
            }
            fs::remove_all(root);
            asset.reset();
            issue.reset();
            phase.reset();
            profile.cleanup();
            return code ? 2 : 0;
        } catch(...) {
            std::error_code error;
            fs::remove_all(root,error);
            throw;
        }
    } catch(const std::exception& e) { std::cerr<<e.what()<<std::endl;return 1; }
}
