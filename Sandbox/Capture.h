#pragma once
#include "Isolation.h"

// The low 7 bits change every 100 ms. A stale byte, missing game focus or F12
// must release capture even if the player is hung. F12 disables it for this run.
struct CaptureState {
    int last = -1;
    ULONGLONG changed = 0;
    bool disabled = false;
    unsigned pulses = 0;

    bool update(int signal, ULONGLONG now, bool focused, bool emergency) {
        if (emergency) disabled = true;
        if (signal < 0 || signal > 255) return false;
        if (last != signal) {
            last = signal;
            changed = now;
            ++pulses;
        }
        return focused && !disabled && (signal & 128) && now - changed < 500;
    }
};

inline void testCaptureState() {
    CaptureState state;
    require(!state.update(-1, 0, true, false) && state.update(129, 1, true, false) &&
            !state.update(2, 2, true, false) && !state.update(131, 3, false, false) &&
            state.update(132, 4, true, false) && !state.update(132, 504, true, false) &&
            state.update(133, 505, true, false) && !state.update(134, 506, true, true) &&
            !state.update(135, 507, true, false), "Cursor state regression");
}

inline Handle createSignal(const Profile& profile) {
    auto file = CreateFile((profile.scratch() / "capture.bin").c_str(), GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    check(file != INVALID_HANDLE_VALUE, "Create capture signal");
    return Handle(file, CloseHandle);
}

inline int readSignal(HANDLE handle) {
    BYTE byte = 0;
    DWORD size = 0;
    if (!SetFilePointerEx(handle, {}, nullptr, FILE_BEGIN) ||
        !ReadFile(handle, &byte, 1, &size, nullptr) || size != 1) return -1;
    return byte;
}

struct Capture {
    CaptureState state;
    RECT clip{};
    bool held = false;
    unsigned acquisitions = 0;
    DWORD lastError = 0;
    LONG width = 0, height = 0;

    void release() {
        if (!held) return;
        RECT current{};
        if (GetClipCursor(&current) && EqualRect(&current, &clip)) ClipCursor(nullptr);
        held = false;
    }
    ~Capture() { release(); }

    void tick(DWORD pid, int signal, ULONGLONG now) {
        HWND window = GetForegroundWindow();
        DWORD owner = 0;
        wchar_t type[64]{};
        RECT client{};
        bool focused = window && GetWindowThreadProcessId(window, &owner) && owner == pid &&
            GetClassName(window, type, 64) && wcscmp(type, L"UnityWndClass") == 0 &&
            IsWindowVisible(window) && !IsIconic(window) && GetClientRect(window, &client) &&
            client.right > 100 && client.bottom > 100;
        if (focused) {
            width = client.right;
            height = client.bottom;
        }
        if (!state.update(signal, now, focused, focused && (GetAsyncKeyState(VK_F12) & 0x8000))) {
            release();
            return;
        }
        POINT center{width / 2, height / 2};
        if (!ClientToScreen(window, &center) || GetForegroundWindow() != window ||
            !MonitorFromPoint(center, MONITOR_DEFAULTTONULL)) {
            release();
            return;
        }
        const RECT target{center.x, center.y, center.x + 1, center.y + 1};
        if (held && EqualRect(&clip, &target)) return;
        release();
        if (!ClipCursor(&target)) {
            lastError = GetLastError();
            return;
        }
        clip = target;
        held = true;
        ++acquisitions;
    }
};
