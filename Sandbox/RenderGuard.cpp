// The site of execution is a disposable standard AppContainer, never the broker.
// Its only image output is a bounded RGB sequence through a pre-opened file.
#include "Isolation.h"
#include <fstream>
#include <array>
static_assert(standardContainer);
int wmain() {
    try {
        const auto input=GetStdHandle(STD_INPUT_HANDLE);
        const auto output=GetStdHandle(STD_OUTPUT_HANDLE);
        require(GetFileType(input)==FILE_TYPE_PIPE && GetFileType(output)==FILE_TYPE_PIPE,"Missing broker");
        auto connected=[&](){DWORD n=0;return PeekNamedPipe(input,nullptr,0,nullptr,&n,nullptr) && !n;};
        wchar_t exe[32768]{};
        auto n=GetModuleFileName(nullptr,exe,32768);
        require(n>0 && n<32768,"Renderer path");
        auto base=fs::path(exe).parent_path();
        const auto setup=GetTickCount64();
        Profile profile;
        const auto root=base/profile.name;
        const auto sid=sidString(profile.sid);
        directory(root,L"(A;OICI;GRGX;;;"+sid+L")");
        try {
            auto src=base/L"preview";
            require(!(GetFileAttributes(src.c_str())&FILE_ATTRIBUTE_REPARSE_POINT),"Missing player");
            for(auto& entry:fs::recursive_directory_iterator(src)) {
                require(!(GetFileAttributes(entry.path().c_str())&FILE_ATTRIBUTE_REPARSE_POINT),"Linked player file");
                auto dest=root/entry.path().lexically_relative(src);
                if(entry.is_directory()) require(fs::create_directory(dest),"Duplicate player folder");
                else require(entry.is_regular_file() && fs::copy_file(entry.path(),dest),"Invalid player file");
            }
            auto receive=[&](void* ptr,DWORD total) {
                for(DWORD count=0;count<total;) {
                    DWORD read=0;
                    require(ReadFile(input,static_cast<BYTE*>(ptr)+count,total-count,&read,nullptr) && read,"Broken input");
                    count+=read;
                }
            };
            const auto ready=GetTickCount64();
            DWORD size=0;receive(&size,sizeof size);
            const bool study=(size&0x80000000u)!=0;
            size&=0x7fffffffu;
            require(size>20 && size<=257*1024*1024,"Invalid request");
            DWORD frames=3;
            {
                std::ofstream file(root/L"preview.bin",std::ios::binary);
                if(study) {
                    DWORD spec[2]{};
                    receive(spec,sizeof spec);
                    require((spec[0]==1 && spec[1]>=1 && spec[1]<=8) ||
                            (spec[0]==2 && spec[1]==2),"Invalid playtest");
                    require(size>20+8*spec[1],"Incomplete playtest");
                    frames=spec[0]==2?30:1+spec[1];
                    file.write(reinterpret_cast<const char*>(spec),sizeof spec);
                    size-=sizeof spec;
                    auto driver=base/L"study"/L"Assembly-CSharp.dll";
                    require(fs::is_regular_file(driver) && !(GetFileAttributes(driver.c_str())&FILE_ATTRIBUTE_REPARSE_POINT),
                            "Missing playtest driver");
                    fs::copy_file(driver,root/L"ModLab_Data"/L"Managed"/L"Assembly-CSharp.dll",fs::copy_options::overwrite_existing);
                }
                std::array<char,65536> buf{};
                while(size) {
                    DWORD part=(std::min)(size,static_cast<DWORD>(buf.size()));
                    receive(buf.data(),part);
                    require(bool(file.write(buf.data(),part)),"Request staging");
                    size-=part;
                }
            }
            directory(profile.scratch(),L"(A;OICI;0x1301bf;;;"+sid+L")S:(ML;OICI;NW;;;LW)");
            Handle file(CreateFile((profile.scratch()/L"frames.rgb").c_str(),GENERIC_READ,
                FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr),CloseHandle);
            check(file.get()!=INVALID_HANDLE_VALUE,"Frame output");
            require(connected(),"Cancelled");
            const auto launch=GetTickCount64();
            Child player(profile,root/L"ModLab.exe",L"-batchmode -noaudio -screen-width 768 -screen-height 432 -screen-fullscreen 0 -logFile \""+(profile.scratch()/L"preview.log").wstring()+L"\""
#ifdef MODLAB_PRISM
                ,false,base
#endif
                );
            // Only pass a bounded count to the trusted broker. Never relay logs.
            auto count=[&](){
                LARGE_INTEGER length{};
                if(!GetFileSizeEx(file.get(),&length) || length.QuadPart<0)return 0;
                return static_cast<int>((std::min)(static_cast<LONGLONG>(frames),length.QuadPart/(768*432*3)));
            };
            const auto start=GetTickCount64();
            while(player.wait(100)==WAIT_TIMEOUT) {
                if(!connected() || GetTickCount64()-start>(study?90000u:45000u)) {
                    player.job.reset();player.wait(3000);
                    throw std::runtime_error(std::string(study?"Timeout playtest ":"Timeout frames ")+std::to_string(count()));
                }
            }
            DWORD code=player.finish(0);
            const auto done=GetTickCount64();
            if(code) throw std::runtime_error("Camera process exited "+std::to_string(code)+" frames "+std::to_string(count()));
            const DWORD bytes=768*432*3*frames;
            std::vector<BYTE> rgb(bytes+2);
            DWORD length=0;
            require(ReadFile(file.get(),rgb.data(),bytes+2,&length,nullptr) &&
                (length==bytes || (length==bytes+1 && rgb[bytes]<=127)),"Missing camera frames");
            for(DWORD i=0;i<bytes;) {
                DWORD wrote=0;
                require(WriteFile(output,rgb.data()+i,bytes-i,&wrote,nullptr) && wrote,"Frame delivery");
                i+=wrote;
            }
            std::cerr<<"stage="<<ready-setup<<" launch="<<start-launch<<" execute="<<done-start<<"ms";
            if(length==bytes+1) {
                if(rgb[bytes]&32)std::cerr<<" canvas=1";
                if(rgb[bytes]&64)std::cerr<<" binding=1";
                if(rgb[bytes]&8)std::cerr<<" dx12=1";
                if(rgb[bytes]&16)std::cerr<<" rtxpt=1";
                if(rgb[bytes]&7)std::cerr<<" ngx="<<unsigned(rgb[bytes]&7);
            }
        } catch(...) {
            std::error_code ec;fs::remove_all(root,ec);throw;
        }
        fs::remove_all(root);profile.cleanup();
        return 0;
    } catch(const std::exception& e) {std::cerr<<e.what()<<std::endl;return 1;}
}
