#pragma once
#include "ReconstructionWire.h"
#include <fstream>

// One trusted, fixed-function GPU worker per guarded session. The player remains
// the only process in its original job. Nothing passed by the player selects a
// worker, executable, path, handle to import, destination process or command line.
struct ReconstructionGuard {
    Handle job{nullptr,CloseHandle},worker{nullptr,CloseHandle};
    ~ReconstructionGuard() {
        job.reset();
        if(worker) WaitForSingleObject(worker.get(),2000);
    }
    void attach(const fs::path& base,const fs::path& stage,HANDLE child) {
        const auto exe=base/L"ModLabReconstruction.exe";
        SECURITY_ATTRIBUTES sa{sizeof(sa),nullptr,TRUE};
        Handle map(CreateFileMappingW(INVALID_HANDLE_VALUE,&sa,PAGE_READWRITE,0,sizeof(reconstruction::Channel),nullptr),CloseHandle);
        Handle send(CreateEventW(&sa,FALSE,FALSE,nullptr),CloseHandle);
        Handle receive(CreateEventW(&sa,FALSE,FALSE,nullptr),CloseHandle);
        require(map && send && receive,"Reconstruction channel");
        const auto self=GetCurrentProcess();
        auto duplicate=[&](HANDLE h,HANDLE dest,DWORD rights,BOOL inherit=FALSE) {
            HANDLE other=nullptr;
            check(DuplicateHandle(self,h,dest,&other,rights,inherit,0),"GPU channel");
            return other;
        };
        Handle target(duplicate(child,self,SYNCHRONIZE|PROCESS_DUP_HANDLE,TRUE),CloseHandle);
        HANDLE handles[]={map.get(),send.get(),receive.get(),target.get()};
        auto args=L"\""+exe.wstring()+L"\"";
        for(auto h:handles) args+=L" "+to_wstring(reinterpret_cast<UINT_PTR>(h));
        job.reset(CreateJobObjectW(nullptr,nullptr));
        JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
        limits.BasicLimitInformation.LimitFlags=JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE |
            JOB_OBJECT_LIMIT_ACTIVE_PROCESS | JOB_OBJECT_LIMIT_JOB_MEMORY;
        limits.BasicLimitInformation.ActiveProcessLimit=1;
        limits.JobMemoryLimit=4ull<<30;
        check(SetInformationJobObject(job.get(),JobObjectExtendedLimitInformation,&limits,sizeof(limits)),"GPU job");
        Attributes attrs;
        auto assigned=job.get();
        attrs.set(PROC_THREAD_ATTRIBUTE_JOB_LIST,assigned);
        attrs.set(PROC_THREAD_ATTRIBUTE_HANDLE_LIST,handles);
        STARTUPINFOEXW start{};
        start.StartupInfo.cb=sizeof start;
        start.lpAttributeList=attrs.list;
        PROCESS_INFORMATION info{};
        check(CreateProcessW(exe.c_str(),args.data(),nullptr,nullptr,TRUE,
            EXTENDED_STARTUPINFO_PRESENT|CREATE_NO_WINDOW,nullptr,base.c_str(),&start.StartupInfo,&info),"GPU worker");
        worker.reset(info.hProcess);
        CloseHandle(info.hThread);
        reconstruction::Link link{
            duplicate(map.get(),child,FILE_MAP_READ|FILE_MAP_WRITE),
            duplicate(send.get(),child,EVENT_MODIFY_STATE),
            duplicate(receive.get(),child,SYNCHRONIZE)};
        // Written before the verified child resumes to the read-only staging area.
        std::ofstream file(stage/L"reconstruction.bin",std::ios::binary);
        require(bool(file.write(reinterpret_cast<const char*>(&link),sizeof link)),"GPU session");
    }
};
