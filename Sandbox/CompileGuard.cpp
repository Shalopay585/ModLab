#include "Isolation.h"
#include <fstream>

// The trusted broker sends one JSON line. Only the compiler, its runtime,
// reference assemblies and that request enter a fresh read-only directory.
int wmain() {
    try {
        const auto input=GetStdHandle(STD_INPUT_HANDLE);
        require(GetFileType(input)==FILE_TYPE_PIPE,"Missing broker");
        auto connected=[&]() { DWORD available=0;
            return PeekNamedPipe(input,nullptr,0,nullptr,&available,nullptr) && !available;
        };
        wchar_t exe[32768]{};
        const auto n=GetModuleFileName(nullptr,exe,32768);
        require(n>0 && n<32768,"Worker path");
        const auto base=fs::path(exe).parent_path();
        const auto setup=GetTickCount64();
        Profile profile;
        const auto root=base/profile.name;
        const auto sid=sidString(profile.sid);
        directory(root,L"(A;OICI;GRGX;;;"+sid+L")");
        try {
            const auto src=base/L"compiler";
            require(!(GetFileAttributes(src.c_str()) & FILE_ATTRIBUTE_REPARSE_POINT),"Missing compiler");
            for(const auto& entry:fs::recursive_directory_iterator(src)) {
                require(!(GetFileAttributes(entry.path().c_str()) & FILE_ATTRIBUTE_REPARSE_POINT),"Linked dependency");
                auto dest=root/entry.path().lexically_relative(src);
                if(entry.is_directory()) require(fs::create_directory(dest),"Duplicate directory");
                else require(entry.is_regular_file() && fs::copy_file(entry.path(),dest),"Invalid dependency");
            }
            // Warm only the compiler runtime and immutable metadata. The worker
            // cannot write here. Publish one complete input after approval.
            require(!fs::exists(root/L"input.json") && !fs::exists(root/L"request.tmp"),"Unexpected compiler input");
            const auto ready=GetTickCount64();
            directory(profile.scratch(),L"(A;OICI;0x1301bf;;;"+sid+L")S:(ML;OICI;NW;;;LW)");
            Handle file(CreateFile((profile.scratch()/L"answer.json").c_str(),GENERIC_READ,
                FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr),CloseHandle);
            check(file.get()!=INVALID_HANDLE_VALUE,"Compiler output");
            const auto launch=GetTickCount64();
            Child worker(profile,root/L"ScriptCompiler.exe",L"--stage");
            const auto launched=GetTickCount64();
            try {
                std::string request;
                require(bool(std::getline(std::cin,request)) && request.size()<=600000,"Invalid request");
                require(connected(),"Cancelled");
                std::ofstream staged(root/L"request.tmp",std::ios::binary);
                staged<<request;
                staged.close();
                require(bool(staged),"Request staging");
                fs::rename(root/L"request.tmp",root/L"input.json");
            } catch(...) {
                worker.job.reset();
                worker.wait(3000);
                throw;
            }
            const auto start=GetTickCount64();
            while(worker.wait(100)==WAIT_TIMEOUT) {
                if(!connected() || GetTickCount64()-start>60000) {
                    worker.job.reset();
                    worker.wait(3000);
                    throw std::runtime_error("Compiler cancelled or timed out");
                }
            }
            auto code=worker.finish(0);
            const auto done=GetTickCount64();
            if(code) throw std::runtime_error("Compiler exited "+std::to_string(code));
            std::vector<char> bytes(16*1024*1024);
            DWORD length=0;
            check(ReadFile(file.get(),bytes.data(),static_cast<DWORD>(bytes.size()),&length,nullptr),"Compiler response");
            require(length && length<bytes.size(),"Invalid output length");
            std::cout.write(bytes.data(),length);
            std::cerr<<"stage="<<ready-setup<<" launch="<<launched-launch<<" execute="<<done-start<<"ms";
        } catch(...) {
            std::error_code error;
            fs::remove_all(root,error);
            throw;
        }
        fs::remove_all(root);
        profile.cleanup();
        return 0;
    } catch(const std::exception& e) { std::cerr<<e.what()<<std::endl;return 1; }
}
