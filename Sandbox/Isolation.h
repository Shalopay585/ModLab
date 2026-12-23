#pragma once
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#define UNICODE
#define _UNICODE
#define _WIN32_WINNT 0x0A00
#include <winsock2.h>
#include <windows.h>
#include <sddl.h>
#include <userenv.h>
#include <objbase.h>
#include <filesystem>
#include <iostream>
#include <vector>
#include <memory>
#include <string>
#include <stdexcept>

namespace fs = std::filesystem;
using std::wstring;
using std::to_wstring;
using Handle = std::unique_ptr<void, decltype(&CloseHandle)>;

// Fixed at build time. A launch failure must never select a different policy.
#ifdef MODLAB_STANDARD_CONTAINER
inline constexpr bool standardContainer = true;
inline constexpr char policyName[] = "S1.3 standard AppContainer";
#else
inline constexpr bool standardContainer = false;
inline constexpr char policyName[] = "S1.2 LPAC";
#endif

inline void require(bool ok, const char* operation) {
    if (!ok) throw std::runtime_error(operation);
}
inline void check(BOOL ok, const char* operation) {
    if (!ok) throw std::system_error(static_cast<int>(GetLastError()), std::system_category(), operation);
}
inline void result(HRESULT hr, const char* operation) {
    if (FAILED(hr)) throw std::system_error(hr, std::system_category(), operation);
}

inline wstring sidString(PSID sid) {
    LPWSTR text = nullptr;
    check(ConvertSidToStringSid(sid, &text), "Format SID");
    wstring value(text);
    LocalFree(text);
    return value;
}

inline std::vector<BYTE> query(HANDLE token, TOKEN_INFORMATION_CLASS kind) {
    DWORD size = 0;
    GetTokenInformation(token, kind, nullptr, 0, &size);
    check(size != 0, "Token data length");
    std::vector<BYTE> data(size);
    check(GetTokenInformation(token, kind, data.data(), size, &size), "Token data");
    return data;
}

struct Profile {
    wstring name;
    PSID sid = nullptr;

    Profile() {
        GUID id{};
        result(CoCreateGuid(&id), "Session ID");
        wchar_t guid[40]{};
        require(StringFromGUID2(id, guid, 40) > 0, "Session name");
        name = L"ModLab.S1." + wstring(guid + 1, 36);
        result(CreateAppContainerProfile(name.c_str(), L"ModLab S1", L"Disposable compatibility check",
                                         nullptr, 0, &sid), "Create AppContainer profile");
    }
    Profile(const Profile&) = delete;
    ~Profile() {
        FreeSid(sid);
        if (!name.empty() && FAILED(DeleteAppContainerProfile(name.c_str())))
            std::wcerr << L"Profile cleanup failed for " << name << std::endl;
    }
    void cleanup() {
        result(DeleteAppContainerProfile(name.c_str()), "Delete profile");
        name.clear();
    }
    fs::path scratch() const {
        LPWSTR folder = nullptr;
        result(GetAppContainerFolderPath(sidString(sid).c_str(), &folder), "Profile directory");
        fs::path path(folder);
        CoTaskMemFree(folder);
        return path / L"ModLabTemp";
    }
};

// Apply permissions at creation, exclusively to new directories. Never grant access to the checkout.
inline void directory(const fs::path& path, const wstring& extra) {
    const auto user = query(GetCurrentProcessToken(), TokenUser);
    auto sid = reinterpret_cast<const TOKEN_USER*>(user.data())->User.Sid;
    const wstring acl = L"D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;" + sidString(sid) + L")" + extra;
    PSECURITY_DESCRIPTOR sd = nullptr;
    check(ConvertStringSecurityDescriptorToSecurityDescriptor(acl.c_str(), SDDL_REVISION_1, &sd, nullptr), "ACL");
    SECURITY_ATTRIBUTES sa{sizeof(sa), sd, FALSE};
    const BOOL created = CreateDirectory(path.c_str(), &sa);
    const DWORD error = GetLastError();
    LocalFree(sd);
    if (!created) throw std::system_error(static_cast<int>(error), std::system_category(), "Create private directory");
}

struct Attributes {
    std::vector<BYTE> bytes;
    LPPROC_THREAD_ATTRIBUTE_LIST list = nullptr;
    Attributes() {
        SIZE_T size = 0;
        constexpr DWORD count = standardContainer ? 3 : 4;
        InitializeProcThreadAttributeList(nullptr, count, 0, &size);
        bytes.resize(size);
        list = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(bytes.data());
        check(InitializeProcThreadAttributeList(list, count, 0, &size), "Create startup attributes");
    }
    Attributes(const Attributes&) = delete;
    ~Attributes() { DeleteProcThreadAttributeList(list); }
    template<class T> void set(DWORD_PTR key, T& value) {
        check(UpdateProcThreadAttribute(list, 0, key, &value, sizeof(T), nullptr, nullptr), "Set startup attribute");
    }
};

// Ask the OS to evaluate the same read grant for two different package groups.
// TokenIsLessPrivilegedAppContainer alone can return ERROR_INVALID_PARAMETER on Windows 11.
inline bool canRead(HANDLE token, const wstring& package) {
    const auto user = query(token, TokenUser);
    auto sid = reinterpret_cast<const TOKEN_USER*>(user.data())->User.Sid;
    auto acl = L"O:SYG:SYD:P(A;;FR;;;" + sidString(sid) + L")(A;;FR;;;" + package + L")";
    PSECURITY_DESCRIPTOR sd = nullptr;
    check(ConvertStringSecurityDescriptorToSecurityDescriptor(acl.c_str(), SDDL_REVISION_1, &sd, nullptr), "Test ACL");
    std::unique_ptr<void, decltype(&LocalFree)> owned(sd, LocalFree);
    GENERIC_MAPPING mapping{FILE_GENERIC_READ, FILE_GENERIC_WRITE, FILE_GENERIC_EXECUTE, FILE_ALL_ACCESS};
    PRIVILEGE_SET used{};
    DWORD size = sizeof(used), granted = 0;
    BOOL allowed = FALSE;
    check(AccessCheck(sd, token, FILE_READ_DATA, &mapping, &used, &size, &granted, &allowed), "Package ACL check");
    return allowed != FALSE;
}

#pragma comment(lib, "OneCoreUAP.lib")
struct SidArray {
    PSID* values = nullptr;
    DWORD count = 0;
    ~SidArray() {
        for (DWORD i = 0; i < count; ++i) LocalFree(values[i]);
        LocalFree(values);
    }
};

inline void verify(HANDLE process, HANDLE job, PSID expected, PSID registryRead) {
    BOOL member = FALSE;
    check(IsProcessInJob(process, job, &member), "Inspect job");
    require(member != FALSE, "Missing required job");
    HANDLE raw = nullptr;
    check(OpenProcessToken(process, TOKEN_QUERY | TOKEN_DUPLICATE, &raw), "Inspect restricted process");
    Handle token(raw, CloseHandle);
    for (auto kind : {TokenIsAppContainer, TokenIsLessPrivilegedAppContainer}) {
        DWORD flag = 0, length = 0;
        if (!GetTokenInformation(raw, kind, &flag, sizeof(flag), &length)) {
            if (kind == TokenIsLessPrivilegedAppContainer && GetLastError() == ERROR_INVALID_PARAMETER) continue;
            check(FALSE, "Inspect AppContainer flags");
        }
        const bool required = kind == TokenIsAppContainer || !standardContainer;
        require((flag != 0) == required, "Unexpected AppContainer type");
    }
    const auto app = query(raw, TokenAppContainerSid);
    const auto caps = query(raw, TokenCapabilities);
    const auto integrity = query(raw, TokenIntegrityLevel);
    require(EqualSid(expected, reinterpret_cast<const TOKEN_APPCONTAINER_INFORMATION*>(app.data())->TokenAppContainer),
            "Unexpected AppContainer identity");
    auto grants = reinterpret_cast<const TOKEN_GROUPS*>(caps.data());
    if constexpr (standardContainer) {
        require(grants->GroupCount == 0, "Standard container must have zero explicit capabilities");
    } else {
        require(grants->GroupCount == 1 && EqualSid(grants->Groups[0].Sid, registryRead), "Unexpected capabilities");
    }
    const auto label = reinterpret_cast<const TOKEN_MANDATORY_LABEL*>(integrity.data())->Label.Sid;
    require(IsWellKnownSid(label, WinLowLabelSid) != FALSE, "Unexpected integrity level");
    HANDLE duplicate = nullptr;
    check(DuplicateToken(raw, SecurityIdentification, &duplicate), "Inspect package grants");
    Handle copy(duplicate, CloseHandle);
    require(canRead(duplicate, sidString(expected)), "Missing private package grant");
    require(canRead(duplicate, L"S-1-15-2-1") == standardContainer,
            "ALL APPLICATION PACKAGES access does not match the selected policy");
}

#ifdef MODLAB_PRISM
#include "ReconstructionGuard.h"
#endif
struct Child {
    enum class Workload { Worker, Gameplay };
#ifdef MODLAB_PRISM
    ReconstructionGuard reconstruction;
#endif
    Handle job{CreateJobObject(nullptr, nullptr), CloseHandle};
    Handle process{nullptr, CloseHandle};

    Child(const Profile& profile, const fs::path& exe, const wstring& args, bool diagnose = false
#ifdef MODLAB_PRISM
          , const fs::path& gpuBase = {}
#endif
          , Workload workload = Workload::Worker
          ) {
        check(job != nullptr, "Create job");
        JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
        limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE |
            JOB_OBJECT_LIMIT_ACTIVE_PROCESS;
        limits.BasicLimitInformation.ActiveProcessLimit = 1;
        // Only the supervisor's interactive Unity instance uses normal Windows commit limits.
        if (workload == Workload::Worker) {
            limits.BasicLimitInformation.LimitFlags |= JOB_OBJECT_LIMIT_JOB_MEMORY;
            limits.JobMemoryLimit = 4ull << 30;
        }
        check(SetInformationJobObject(job.get(), JobObjectExtendedLimitInformation, &limits, sizeof(limits)), "Set job limits");
        JOBOBJECT_BASIC_UI_RESTRICTIONS ui{};
        ui.UIRestrictionsClass = JOB_OBJECT_UILIMIT_READCLIPBOARD | JOB_OBJECT_UILIMIT_WRITECLIPBOARD |
            JOB_OBJECT_UILIMIT_SYSTEMPARAMETERS | JOB_OBJECT_UILIMIT_EXITWINDOWS | JOB_OBJECT_UILIMIT_DESKTOP |
            JOB_OBJECT_UILIMIT_DISPLAYSETTINGS;
        check(SetInformationJobObject(job.get(), JobObjectBasicUIRestrictions, &ui, sizeof(ui)), "Set desktop limits");

        SECURITY_CAPABILITIES capabilities{};
        capabilities.AppContainerSid = profile.sid;
        SidArray groups, sids;
        SID_AND_ATTRIBUTES registry{};
        DWORD lpac = PROCESS_CREATION_ALL_APPLICATION_PACKAGES_OPT_OUT;
        DWORD restrictChildren = PROCESS_CREATION_CHILD_PROCESS_RESTRICTED;
        HANDLE assigned = job.get();
        Attributes attributes;
        if constexpr (!standardContainer) {
            // Only LPAC needs the explicit registry read capability for Winsock startup.
            check(DeriveCapabilitySidsFromName(L"registryRead", &groups.values, &groups.count,
                                              &sids.values, &sids.count), "Resolve registryRead");
            require(sids.count == 1, "Unexpected registry capability");
            registry = {sids.values[0], SE_GROUP_ENABLED};
            capabilities.Capabilities = &registry;
            capabilities.CapabilityCount = 1;
            attributes.set(PROC_THREAD_ATTRIBUTE_ALL_APPLICATION_PACKAGES_POLICY, lpac);
        }
        attributes.set(PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES, capabilities);
        attributes.set(PROC_THREAD_ATTRIBUTE_CHILD_PROCESS_POLICY, restrictChildren);
        attributes.set(PROC_THREAD_ATTRIBUTE_JOB_LIST, assigned);

        wchar_t windows[MAX_PATH]{};
        const UINT count = GetWindowsDirectory(windows, MAX_PATH);
        require(count && count < MAX_PATH, "Windows directory unavailable");
        const auto tmp = profile.scratch().wstring();
        wstring env;
        for (const auto& entry : {L"APPDATA=" + tmp, L"LOCALAPPDATA=" + tmp,
                                  L"MODLAB_SCRATCH=" + tmp,
                                  L"SystemDrive=" + fs::path(windows).root_name().wstring(),
                                  L"SystemRoot=" + wstring(windows), L"TEMP=" + tmp,
                                  L"TMP=" + tmp, L"USERPROFILE=" + tmp, L"windir=" + wstring(windows)}) {
            env += entry;
            env.push_back(0);
        }

        STARTUPINFOEX info{};
        info.StartupInfo.cb = sizeof(info);
        wchar_t desktop[] = L"WinSta0\\Default";
        info.StartupInfo.lpDesktop = desktop;
        info.lpAttributeList = attributes.list;
        PROCESS_INFORMATION pi{};
        auto command = L"\"" + exe.wstring() + L"\" " + args;
        check(CreateProcess(exe.c_str(), command.data(), nullptr, nullptr, FALSE,
            CREATE_SUSPENDED | DETACHED_PROCESS | EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT |
            (diagnose ? DEBUG_ONLY_THIS_PROCESS : 0),
            env.data(), exe.parent_path().c_str(), &info.StartupInfo, &pi), "Create restricted child");
        process.reset(pi.hProcess);
        Handle thread(pi.hThread, CloseHandle);
        try {
            verify(process.get(), job.get(), profile.sid, registry.Sid);
#ifdef MODLAB_PRISM
            if(!gpuBase.empty()) {
                try { reconstruction.attach(gpuBase,exe.parent_path(),process.get()); }
                catch(...) { reconstruction.job.reset(); } // Native reconstruction unavailable. Keep isolation.
            }
#endif
            require(ResumeThread(thread.get()) == 1, "Could not resume verified process");
        } catch (...) {
            TerminateProcess(process.get(), 1);
            WaitForSingleObject(process.get(), 5000);
            throw;
        }
    }

    DWORD wait(DWORD ms) const { return WaitForSingleObject(process.get(), ms); }
    DWORD finish(DWORD ms) {
        if (wait(ms) != WAIT_OBJECT_0) {
            job.reset();
            wait(5000);
            throw std::runtime_error("Child timed out or wait failed");
        }
        DWORD code = 0;
        check(GetExitCodeProcess(process.get(), &code), "Read child result");
        return code;
    }
};
