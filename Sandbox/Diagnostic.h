#pragma once
#include "Isolation.h"
#include <dbghelp.h>
#include <psapi.h>
#include <processsnapshot.h>
#include <sstream>
#include <unordered_map>
#pragma comment(lib, "dbghelp.lib")

// Development only, for the trusted offline process created by this launcher.
// Never attach to a running process or use this for downloaded assemblies.
namespace diagnostic {
constexpr DWORD marker = 0xe04d4c01;
constexpr DWORD handled = 0x53410003;

inline int fixture() {
    __try {
        RaiseException(marker, 0, 0, nullptr);
    } __except (GetExceptionCode() == marker ? EXCEPTION_EXECUTE_HANDLER : EXCEPTION_CONTINUE_SEARCH) {
        return handled;
    }
    return 1;
}

inline std::string module(HANDLE process, DWORD64 pc) {
    wchar_t path[1024]{};
    auto address = reinterpret_cast<void*>(pc);
    MEMORY_BASIC_INFORMATION memory{};
    const DWORD length = K32GetMappedFileNameW(process, address, path, 1024);
    if (!length || length >= 1024 || !VirtualQueryEx(process, address, &memory, sizeof(memory))) return "unknown";
    const auto name = fs::path(path).filename().wstring();
    std::ostringstream text;
    for (auto ch : name) text << (ch >= 32 && ch <= 126 ? static_cast<char>(ch) : '?');
    text << "+0x" << std::hex << (pc - reinterpret_cast<DWORD64>(memory.AllocationBase));
    return text.str();
}

inline bool symbols(HANDLE process) {
    wchar_t system[MAX_PATH]{};
    const auto length = GetSystemDirectoryW(system, MAX_PATH);
    if (!length || length >= MAX_PATH) return false;
    SymSetOptions(SYMOPT_DEFERRED_LOADS | SYMOPT_NO_PROMPTS | SYMOPT_FAIL_CRITICAL_ERRORS |
                  SYMOPT_IGNORE_NT_SYMPATH | SYMOPT_DISABLE_SYMSRV_AUTODETECT | SYMOPT_SECURE);
    return SymInitializeW(process, system, TRUE) != FALSE;
}

// Only module names and relative offsets leave the stack walker. No dumps or argument values.
inline unsigned walk(std::ostream& log, HANDLE process, HANDLE thread, CONTEXT context) {
    STACKFRAME64 stack{};
    stack.AddrPC = {context.Rip, 0, AddrModeFlat};
    stack.AddrStack = {context.Rsp, 0, AddrModeFlat};
    stack.AddrFrame = {context.Rbp, 0, AddrModeFlat};
    unsigned count = 0;
    while (count < 24 && StackWalk64(IMAGE_FILE_MACHINE_AMD64, process, thread, &stack, &context,
            nullptr, SymFunctionTableAccess64, SymGetModuleBase64, nullptr) && stack.AddrPC.Offset) {
        log << "  " << module(process, stack.AddrPC.Offset) << '\n';
        ++count;
    }
    return count;
}

inline unsigned frames(std::ostream& log, HANDLE process, HANDLE thread) {
    CONTEXT context{};
    context.ContextFlags = CONTEXT_FULL;
    if (!GetThreadContext(thread, &context) || !symbols(process)) return 0;
    const auto count = walk(log, process, thread, context);
    SymCleanup(process);
    return count;
}

// Some Windows hard errors leave the reporting thread waiting on a system dialog.
// They can terminate the process without a second-chance exception on dismissal.
inline BOOL CALLBACK findDialog(HWND hwnd, LPARAM data) {
    wchar_t type[32]{}, title[128]{};
    if (IsWindowVisible(hwnd) && GetClassNameW(hwnd, type, 32) && wcscmp(type, L"#32770") == 0 &&
        GetWindowTextW(hwnd, title, 128) && wcsncmp(title, L"ModLab.exe - ", 13) == 0) {
        *reinterpret_cast<bool*>(data) = true;
        return FALSE;
    }
    return TRUE;
}

struct Trace {
    // Windows owns the thread handles delivered by the debug API through the corresponding exit event.
    std::unordered_map<DWORD, HANDLE> threads;
    std::ostringstream log;
    bool initialBreak = true;
    unsigned markerFrames = 0, exceptions = 0, reports = 0;
    const ULONGLONG start = GetTickCount64();
    ULONGLONG nextCheck = 0;
    bool sampled = false;

    // Capture thread contexts only, never the virtual address space. The live stack can
    // move between capture and unwind, so these are diagnostic hints, not a crash dump.
    unsigned sample(const Child& child) {
        const auto process = child.process.get();
        HPSS snapshot = nullptr;
        HPSSWALK cursor = nullptr;
        const auto status = PssCaptureSnapshot(process, PSS_CAPTURE_THREADS | PSS_CAPTURE_THREAD_CONTEXT,
                                               CONTEXT_FULL, &snapshot);
        log << "Thread sample elapsedMs=" << GetTickCount64() - start << " status=" << status << '\n';
        if (status != ERROR_SUCCESS) return 0;
        unsigned count = 0;
        if (PssWalkMarkerCreate(nullptr, &cursor) == ERROR_SUCCESS && symbols(process)) {
            PSS_THREAD_ENTRY item{};
            while (count < 128 && log.tellp() < 65536 &&
                   PssWalkSnapshot(snapshot, PSS_WALK_THREADS, cursor, &item, sizeof(item)) == ERROR_SUCCESS) {
                const auto thread = threads.find(item.ThreadId);
                if (!item.ContextRecord || thread == threads.end() || item.ProcessId != GetProcessId(process)) continue;
                log << "thread=" << item.ThreadId << " at=" << module(process, item.ContextRecord->Rip) << '\n';
                if (walk(log, process, thread->second, *item.ContextRecord)) ++count;
            }
            SymCleanup(process);
        }
        if (cursor) PssWalkMarkerFree(cursor);
        PssFreeSnapshot(GetCurrentProcess(), snapshot);
        log << "threadsWithFrames=" << count << '\n';
        return count;
    }

    void checkPopup(const Child& child) {
        const auto now = GetTickCount64();
        if (sampled || now < nextCheck) return;
        nextCheck = now + 200;
        bool visible = false;
        EnumWindows(findDialog, reinterpret_cast<LPARAM>(&visible));
        if (!visible) return;
        sampled = true;
        sample(child);
        std::cout << "ModLab popup detected. Thread sample recorded." << std::endl;
    }

    DWORD step(const Child& child, DWORD delay) {
        DEBUG_EVENT event{};
        if (!WaitForDebugEventEx(&event, delay)) {
            if (GetLastError() == ERROR_SEM_TIMEOUT) return WAIT_TIMEOUT;
            check(FALSE, "Wait for diagnostic event");
        }
        require(event.dwProcessId == GetProcessId(child.process.get()), "Unexpected debug event owner");
        const auto tid = event.dwThreadId;
        DWORD response = DBG_CONTINUE;
        switch (event.dwDebugEventCode) {
            case CREATE_PROCESS_DEBUG_EVENT:
                if (event.u.CreateProcessInfo.hFile) CloseHandle(event.u.CreateProcessInfo.hFile);
                threads[tid] = event.u.CreateProcessInfo.hThread;
                break;
            case LOAD_DLL_DEBUG_EVENT:
                if (event.u.LoadDll.hFile) CloseHandle(event.u.LoadDll.hFile);
                break;
            case CREATE_THREAD_DEBUG_EVENT:
                threads[tid] = event.u.CreateThread.hThread;
                break;
            case EXIT_THREAD_DEBUG_EVENT:
                threads.erase(tid);
                break;
            case EXCEPTION_DEBUG_EVENT: {
                const auto& exception = event.u.Exception;
                const auto& info = exception.ExceptionRecord;
                const auto code = info.ExceptionCode;
                if (initialBreak && code == EXCEPTION_BREAKPOINT && exception.dwFirstChance) {
                    initialBreak = false;
                    break;
                }
                // Allow normal handlers and the OS to decide the outcome of every real exception.
                response = DBG_EXCEPTION_NOT_HANDLED;
                ++exceptions;
                const bool important = code == 0xc0000409 || code == 0xc0000602 ||
                    code == marker || !exception.dwFirstChance;
                if (important && reports < 6) {
                    ++reports;
                    const auto process = child.process.get();
                    log << "native elapsedMs=" << GetTickCount64() - start << " tid=" << tid
                        << " code=0x" << std::hex << code << std::dec
                        << " firstChance=" << exception.dwFirstChance;
                    if (code == 0xc0000409 && info.NumberParameters)
                        log << " fastFail=" << static_cast<DWORD>(info.ExceptionInformation[0]);
                    log << " origin=" << module(process, reinterpret_cast<DWORD64>(info.ExceptionAddress)) << '\n';
                    const auto found = threads.find(tid);
                    const auto count = found == threads.end() ? 0 : frames(log, process, found->second);
                    log << "frames=" << count << '\n';
                    if (code == marker && sample(child)) markerFrames = count;
                }
                break;
            }
        }
        check(ContinueDebugEvent(event.dwProcessId, tid, response), "Continue diagnostic event");
        return event.dwDebugEventCode == EXIT_PROCESS_DEBUG_EVENT ? WAIT_OBJECT_0 : WAIT_TIMEOUT;
    }

    void stop(const Child& child) {
        const auto deadline = GetTickCount64() + 5000;
        while (GetTickCount64() < deadline && step(child, 20) != WAIT_OBJECT_0) {}
    }
};

inline void test(const Profile& profile, const fs::path& image) {
    Trace trace;
    Child child(profile, image, L"--trace-fixture", true);
    DWORD result;
    while ((result = trace.step(child, 16)) == WAIT_TIMEOUT && GetTickCount64() - trace.start < 10000) {}
    if (result != WAIT_OBJECT_0) {
        child.job.reset();
        trace.stop(child);
        throw std::runtime_error("Diagnostic probe timeout");
    }
    require(child.finish(5000) == handled && trace.markerFrames > 0 &&
            trace.log.str().find("Probe.exe+") != std::string::npos, "Diagnostic event or module trace missing");
    std::cout << "PASS  Native exception trace and normal fixture handling\n";
}
}
