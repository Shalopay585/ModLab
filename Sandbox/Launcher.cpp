#include "Isolation.h"
#include "Capture.h"
#include "Diagnostic.h"
#include <fstream>
#include <sstream>
#include <mstcpip.h>
#include <netfw.h>
#pragma comment(lib, "user32.lib")
#ifdef MODLAB_STANDARD_CONTAINER
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Gaming.Input.h>
#pragma comment(lib, "windowsapp.lib")
#endif

namespace {
fs::path executable() {
    wchar_t path[32768]{};
    const auto len = GetModuleFileName(nullptr, path, 32768);
    require(len > 0 && len < 32768, "Launcher path");
    return path;
}

struct Winsock {
    Winsock() {
        WSADATA info{};
        require(WSAStartup(MAKEWORD(2, 2), &info) == 0, "Winsock startup");
    }
    ~Winsock() { WSACleanup(); }
};

struct Socket {
    SOCKET value = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    ~Socket() { if (value != INVALID_SOCKET) closesocket(value); }
};

// Read-only policy check. Never add an exemption, including for the probe.
void ensureNoExemption(PSID sandbox) {
    DWORD count = 0;
    PSID_AND_ATTRIBUTES entries = nullptr;
    const auto status = NetworkIsolationGetAppContainerConfig(&count, &entries);
    if (status != ERROR_SUCCESS)
        throw std::system_error(static_cast<int>(status), std::system_category(), "Check loopback policy");
    bool exempt = false;
    for (DWORD i = 0; i < count; ++i) {
        if (EqualSid(sandbox, entries[i].Sid)) exempt = true;
        HeapFree(GetProcessHeap(), 0, entries[i].Sid);
    }
    if (entries) HeapFree(GetProcessHeap(), 0, entries);
    require(!exempt, "Loopback exemption prohibited");
}

// Check that this exact listener accepts a host socket before and after the
// restricted connection. Also reject any unexpected client in the backlog.
void checkListener(SOCKET listener, const sockaddr_in& address) {
    Socket control;
    sockaddr_in local{}, remote{};
    int len = sizeof(local);
    require(connect(control.value, reinterpret_cast<const sockaddr*>(&address), sizeof(address)) == 0 &&
            getsockname(control.value, reinterpret_cast<sockaddr*>(&local), &len) == 0,
            "Loopback positive control failed");
    Socket peer{accept(listener, reinterpret_cast<sockaddr*>(&remote), &len)};
    require(peer.value != INVALID_SOCKET && local.sin_port == remote.sin_port &&
            local.sin_addr.s_addr == remote.sin_addr.s_addr, "Unexpected loopback peer");
}

sockaddr_in loopback(unsigned short port) {
    sockaddr_in address{};
    address.sin_family = AF_INET;
    address.sin_port = htons(port);
    address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    return address;
}

bool denied(const fs::path& path, DWORD access) {
    const auto h = CreateFile(path.c_str(), access, FILE_SHARE_READ | FILE_SHARE_WRITE,
                              nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return GetLastError() == ERROR_ACCESS_DENIED;
    CloseHandle(h);
    return false;
}

// A generic successful exit is not evidence that the probe reached its last check.
constexpr int socketDenied = 0x53410001;
constexpr int connectDenied = 0x53410002;
constexpr int loopbackTimeout = 0x53410005;

#ifdef MODLAB_STANDARD_CONTAINER
// Exercise the subsystem seen on the S1.2 hard-error thread without starting
// the player. Do not read any input events, controller identities or device data.
constexpr int inputReady = 0x53410004;
int probeInput() {
    try {
        winrt::init_apartment(winrt::apartment_type::multi_threaded);
        {
            using namespace winrt::Windows::Gaming::Input;
            auto pads = Gamepad::Gamepads();
            auto controllers = RawGameController::RawGameControllers();
            if (!pads || !controllers) return 29;
            Sleep(6000); // Allow asynchronous Windows input initialization to settle.
        }
        winrt::uninit_apartment();
        return inputReady;
    } catch (const winrt::hresult_error& error) {
        return error.code().value;
    }
}

void testInput(const Profile& profile, const fs::path& image) {
    Child input(profile, image, L"--input-probe");
    bool popup = false;
    const auto start = GetTickCount64();
    while (input.wait(100) == WAIT_TIMEOUT && GetTickCount64() - start < 12000) {
        if (FindWindowW(L"#32770", L"Probe.exe - System Error")) popup = true;
    }
    const auto status = input.finish(1000);
    if (popup || status != inputReady) {
        std::cerr << "Input probe exit=0x" << std::hex << status << std::dec << " popup=" << popup << std::endl;
        throw std::runtime_error("Windows.Gaming.Input initialization failed");
    }
    std::cout << "PASS  Windows.Gaming.Input Gamepad and RawGameController APIs" << std::endl;
}
#endif

// Harmless markers only. Missing paths and connection refusals must fail the test.
int probe(unsigned short port, bool staged) {
    if (!*reinterpret_cast<const DWORD*>(query(GetCurrentProcessToken(), TokenIsAppContainer).data())) return 10;
    const auto root = executable().parent_path();
    std::string contents;
    if (!(std::ifstream(root / "readonly.txt") >> contents) || contents != "public") return 11;
    if (!denied(root / "readonly.txt", GENERIC_WRITE)) return 12;
    if (staged) {
        for (auto name : {L"ModLab.exe", L"UnityPlayer.dll", L"ModLab_Data\\Managed\\Assembly-CSharp.dll",
                          L"MonoBleedingEdge\\EmbedRuntime\\mono-2.0-bdwgc.dll"}) {
            auto binary = root / name;
            if (std::ifstream(binary, std::ios::binary).get() != 'M' || !denied(binary, GENERIC_WRITE)) return 23;
        }
    }
    const auto marker = root.parent_path() / "private.txt";
    if (!denied(marker, GENERIC_READ) || !denied(marker, GENERIC_WRITE)) return 13;
    if (GetEnvironmentVariable(L"MODLAB_PRIVATE_MARKER", nullptr, 0)) return 14;
    wchar_t temp[1024]{};
    const auto len = GetEnvironmentVariable(L"MODLAB_SCRATCH", temp, 1024);
    if (!len || len >= 1024) return 21;
    const auto scratch = fs::path(temp) / "scratch.txt";
    if (!std::ofstream(scratch).write("ok", 2)) return 60000 + GetLastError();
    if (!(std::ifstream(scratch) >> contents) || contents != "ok") return 16;
    for (auto slot : {"strafe", "gameplay"}) {
        if (!fs::create_directories(fs::path(temp) / "ModLab-M4" / "local" / slot)) return 26;
    }
    const auto signal = CreateFile((fs::path(temp) / "capture.bin").c_str(), GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (signal == INVALID_HANDLE_VALUE) return 27;
    DWORD written = 0;
    const BYTE pulse = 1;
    const BOOL sent = WriteFile(signal, &pulse, sizeof(pulse), &written, nullptr);
    CloseHandle(signal);
    if (!sent || written != 1) return 28;

    STARTUPINFO info{sizeof(info)};
    PROCESS_INFORMATION pi{};
    auto line = L"\"" + executable().wstring() + L"\" --noop";
    if (CreateProcess(executable().c_str(), line.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW,
                      nullptr, nullptr, &info, &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return 17;
    }
    const auto error = GetLastError();
    if (error != ERROR_ACCESS_DENIED && error != ERROR_ACCESS_DISABLED_BY_POLICY &&
        error != ERROR_CHILD_PROCESS_BLOCKED) return 18;
    if (!LoadLibraryEx(L"user32.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32)) return 10000 + GetLastError();
    if (!LoadLibraryEx(L"ole32.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32)) return 20000 + GetLastError();
    WSADATA data{};
    const auto ready = WSAStartup(MAKEWORD(2, 2), &data);
    if (ready) return 30000 + ready;
    Socket client;
    auto address = loopback(port);
    if (client.value == INVALID_SOCKET) return WSAGetLastError() == WSAEACCES ? socketDenied : 24;
    if constexpr (standardContainer) {
        // Limit retries on this throwaway loopback socket only. Windows may silently
        // drop a blocked loopback SYN instead of rejecting the connect() immediately.
        TCP_INITIAL_RTO_PARAMETERS params{1000, TCP_INITIAL_RTO_NO_SYN_RETRANSMISSIONS};
        DWORD size = 0;
        if (WSAIoctl(client.value, SIO_TCP_INITIAL_RTO, &params, sizeof(params), nullptr, 0,
                     &size, nullptr, nullptr) != 0) return 30;
    }
    if (connect(client.value, reinterpret_cast<sockaddr*>(&address), sizeof(address)) == 0) return 19;
    const auto connectionError = WSAGetLastError();
    if (standardContainer && connectionError == WSAETIMEDOUT) return loopbackTimeout;
    if (connectionError != WSAEACCES) return connectionError;
    return connectDenied;
}

void test(const Profile& profile, const fs::path& image, bool staged, HANDLE signal) {
    testCaptureState();
    Winsock init;
    Socket listener;
    auto address = loopback(0);
    int len = sizeof(address);
    auto addr = reinterpret_cast<sockaddr*>(&address);
    require(bind(listener.value, addr, len) == 0 && getsockname(listener.value, addr, &len) == 0 &&
            listen(listener.value, 2) == 0, "Loopback listener setup failed");
    ensureNoExemption(profile.sid);
    checkListener(listener.value, address);
    check(SetEnvironmentVariable(L"MODLAB_PRIVATE_MARKER", L"host"), "Environment marker");
    Child child(profile, image, L"--probe " + to_wstring(ntohs(address.sin_port)) + (staged ? L" staged" : L" markers"));
    auto status = child.finish(10000);
    checkListener(listener.value, address);
    ensureNoExemption(profile.sid);
    if (status != connectDenied && status != socketDenied && !(standardContainer && status == loopbackTimeout))
        throw std::runtime_error("Restricted probe failed, exit " + std::to_string(status));
    require(readSignal(signal) == 1, "Missing probe signal");
    std::cout << "PASS  Temporary profile directories, signal channel and capture state checks\n";
    if (staged) std::cout << "PASS  Read-only player, engine, game assembly and Mono\n";
    std::cout << "PASS  " << policyName << ", low integrity, job membership, "
              << (standardContainer ? "zero explicit capabilities\n" : "registryRead only\n")
              << "PASS  Read-only game marker, private marker denied, clean environment, scratch read/write\n"
                 "PASS  Child creation denied\n";
    std::cout << "PASS  No loopback exemption, listener verified before and after\n";
    if (status == socketDenied) std::cout << "PASS  IPv4 TCP socket creation denied (WSAEACCES)\n";
    else if (status == loopbackTimeout) std::cout << "PASS  No IPv4 loopback connection (WSAETIMEDOUT)\n";
    else std::cout << "PASS  IPv4 loopback connect denied (WSAEACCES)\n";
    Child sleeper(profile, image, L"--sleep");
    require(sleeper.wait(500) == WAIT_TIMEOUT, "Sleeper exited early");
    sleeper.job.reset();
    require(sleeper.wait(5000) == WAIT_OBJECT_0, "Job close did not terminate child");
    std::cout << "PASS  Termination on job close" << std::endl;
}

void stagePlayer(const fs::path& source, const fs::path& stage) {
    require(!(GetFileAttributes(source.c_str()) & FILE_ATTRIBUTE_REPARSE_POINT), "Missing or linked player directory");
    require(!fs::exists(source / "UnityCrashHandler64.exe"), "Unexpected crash helper in offline player");
    require(fs::is_regular_file(source / "ModLab.exe") &&
            fs::is_regular_file(source / "UnityPlayer.dll"), "Missing prepared S1 client");
    for (const auto& item : fs::recursive_directory_iterator(source)) {
        const auto flags = GetFileAttributes(item.path().c_str());
        require(flags != INVALID_FILE_ATTRIBUTES && !(flags & FILE_ATTRIBUTE_REPARSE_POINT), "Invalid player entry");
        const auto target = stage / item.path().lexically_relative(source);
        if (item.is_directory()) require(fs::create_directory(target), "Duplicate player directory");
        else require(item.is_regular_file() && fs::copy_file(item.path(), target), "Invalid player file");
    }
}

// Read only through the handle opened before Unity starts. Never follow paths supplied by the child.
void play(const Profile& profile, const fs::path& stage, HANDLE signal, bool diagnose) {
    const auto log = profile.scratch() / "Player.log";
    HANDLE raw = CreateFile(log.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                            CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    check(raw != INVALID_HANDLE_VALUE, "Create diagnostic log");
    Handle file(raw, CloseHandle);
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    diagnostic::Trace trace;
    if (diagnose) std::cout << "Native diagnostics active for this offline player only." << std::endl;
    Child game(profile, stage / "ModLab.exe", L"-screen-fullscreen 0 -screen-width 1280 -screen-height 720 "
               L"-popupwindow -logFile \"" + log.wstring() + L"\"", diagnose);
    const auto pid = GetProcessId(game.process.get());
    require(pid != 0, "Missing player PID");
    std::cout << policyName << " offline player. F12 releases mouse for this run. Alt+F4 closes. Limit 5 minutes." << std::endl;
    const auto start = GetTickCount64();
    Capture cursor;
    DWORD waited;
    while ((waited = diagnose ? trace.step(game, 16) : game.wait(16)) == WAIT_TIMEOUT && GetTickCount64() - start < 300000) {
        cursor.tick(pid, readSignal(signal), GetTickCount64());
        if (diagnose) trace.checkPopup(game);
    }
    cursor.release();
    if (waited != WAIT_OBJECT_0) {
        game.job.reset();
        if (diagnose) trace.stop(game);
    }
    auto status = game.finish(5000);
    std::ostringstream result;
    result << '\n' << policyName << " Unity exit=0x" << std::hex << status << std::dec << " pid=" << pid
           << " wait=" << waited << " elapsedMs=" << GetTickCount64() - start
           << " size=" << cursor.width << "x" << cursor.height << " pulses=" << cursor.state.pulses
           << " captures=" << cursor.acquisitions << " captureError=" << cursor.lastError
           << " emergencyRelease=" << cursor.state.disabled << "\n";
    if (diagnose) result << "Native diagnostic exceptions=" << trace.exceptions << " reports=" << trace.reports
                         << " popup=" << trace.sampled
                         << "\n" << trace.log.str();
    const auto summary = result.str();
    std::cout << summary << std::flush;
    std::vector<char> bytes(1024 * 1024);
    DWORD length = 0;
    check(ReadFile(file.get(), bytes.data(), static_cast<DWORD>(bytes.size()), &length, nullptr), "Read diagnostic log");
    auto output = executable().parent_path() / (profile.name + L".log");
    const auto target = CreateFile(output.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    check(target != INVALID_HANDLE_VALUE, "Create local log");
    Handle destination(target, CloseHandle);
    DWORD written = 0;
    check(WriteFile(target, bytes.data(), length, &written, nullptr), "Save startup log");
    check(WriteFile(target, summary.data(), static_cast<DWORD>(summary.size()), &written, nullptr), "Save player exit");
    std::wcout << L"Startup log: " << output.filename() << std::endl;
    require(waited == WAIT_OBJECT_0, "Test time expired or wait failed");
    if (status) throw std::runtime_error("Unity exit " + std::to_string(status));
}

void run(bool staged, bool player, bool diagnose) {
    if (diagnose) check(SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32), "Diagnostic library search");
    Profile profile;
    const auto base = executable().parent_path();
    const auto root = base / profile.name;
    const auto stage = root / "Game";
    const auto sid = sidString(profile.sid);
    directory(root, L"");
    try {
        directory(stage, L"(A;OICI;GRGX;;;" + sid + L")");
        directory(profile.scratch(), L"(A;OICI;0x1301bf;;;" + sid + L")S:(ML;OICI;NW;;;LW)");
        require(bool(std::ofstream(root / "private.txt") << "private"), "Private marker");
        require(bool(std::ofstream(stage / "readonly.txt") << "public"), "Game marker");
        const auto image = stage / "Probe.exe";
        fs::copy_file(executable(), image);
        if (staged) {
            std::cout << "Preparing " << policyName << ". Offline compatibility test only.\n";
            stagePlayer(base / "ModLab", stage);
        }
        auto signal = createSignal(profile);
        test(profile, image, staged, signal.get());
#ifdef MODLAB_STANDARD_CONTAINER
        if (staged && !player) testInput(profile, image);
#endif
        if (diagnose) diagnostic::test(profile, image);
        if (player) play(profile, stage, signal.get(), diagnose);
    } catch (...) {
        std::error_code ec;
        fs::remove_all(root, ec);
        if (ec) std::cerr << "Staging cleanup failed: " << ec.message() << std::endl;
        throw;
    }
    fs::remove_all(root);
    profile.cleanup();
    std::cout << "PASS  Removed staged files and disposable profile" << std::endl;
}
}

#ifdef MODLAB_SUPERVISOR
#include "Supervisor.h"
#endif

// Non-Unity S2 fixture. Prove one-way command permissions, pulse continuously,
// and deliberately ignore pause so the supervisor has to recover on its own.
int sessionProbe() {
    wchar_t temp[1024]{};
    if (!GetEnvironmentVariable(L"MODLAB_SCRATCH",temp,1024)) return 10;
    const auto in=executable().parent_path()/"session.in";
    if (!denied(in,GENERIC_WRITE)) return 11;
    auto open=[](const fs::path& path,DWORD access) {
        auto h=CreateFile(path.c_str(),access,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr);
        check(h!=INVALID_HANDLE_VALUE,"Probe channel");
        return Handle(h,CloseHandle);
    };
    auto commands=open(in,GENERIC_READ);
    auto replies=open(fs::path(temp)/"session.out",GENERIC_WRITE);
    auto pulse=open(fs::path(temp)/"capture.bin",GENERIC_WRITE);
    BYTE beat=1;
    DWORD last=0xffffffff;
    for (;;) {
        DWORD n=0,seq=0;
        if (!SetFilePointerEx(commands.get(),{},nullptr,FILE_BEGIN) ||
            !ReadFile(commands.get(),&seq,4,&n,nullptr) || n!=4) return 12;
        if (seq!=last && seq<=1) {
            const DWORD magic=0x33304c4d, result=seq+1;
            DWORD data[]{magic,seq,result,~(magic^seq^result)};
            if (!SetFilePointerEx(replies.get(),{},nullptr,FILE_BEGIN) ||
                !WriteFile(replies.get(),data,sizeof(data),&n,nullptr)) return 13;
            last=seq;
        }
        ++beat;
        if (!SetFilePointerEx(pulse.get(),{},nullptr,FILE_BEGIN) ||
            !WriteFile(pulse.get(),&beat,1,&n,nullptr)) return 14;
        Sleep(10);
    }
}

int wmain(int argc, wchar_t** argv) {
    try {
        const wstring mode = argc > 1 ? argv[1] : L"";
        if (mode == L"--session-probe" && argc == 2) return sessionProbe();
#ifdef MODLAB_STANDARD_CONTAINER
        if (mode == L"--input-probe" && argc == 2) return probeInput();
#endif
        if (mode == L"--trace-fixture" && IsDebuggerPresent()) return diagnostic::fixture();
        if (mode == L"--probe" && argc == 4) {
            try { return probe(static_cast<unsigned short>(std::stoul(argv[2])), wstring(argv[3]) == L"staged"); }
            catch (const std::system_error& err) { return 50000 + err.code().value(); }
            catch (...) { return 22; }
        }
        if (mode == L"--sleep") { Sleep(60000); return 42; }
        if (mode == L"--noop") return 0;
        const bool diagnose = mode == L"--trace-player" || mode == L"--test-trace";
        const bool player = mode == L"--player" || mode == L"--trace-player";
        require(argc == 2 && (mode == L"--test" || mode == L"--check-stage" || player || diagnose),
                "Usage: ModLabSandbox.exe --test | --check-stage | --player | --test-trace | --trace-player");
        run(mode == L"--check-stage" || player, player, diagnose);
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "STOP  " << error.what() << std::endl;
        return 1;
    }
}
