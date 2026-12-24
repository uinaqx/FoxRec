#pragma once
#include <windows.h>
#include <array>
#include <string_view>

// Temporary visibility only. Don't edit shell preferences, move desktop files
// or change appbar state. A property lives on the exact window we hid, so a
// recycled HWND, restarted Explorer or pre-hidden item is never shown later.
class Presentation {
    static constexpr auto marker = L"FoxRec.Presentation.Owner.v1";
    std::array<HWND, 64> changed{};
    size_t count = 0;
    DWORD shell = 0;
    unsigned options = 0;
    bool complete = true;
    static HANDLE owner() noexcept {
        return reinterpret_cast<HANDLE>(static_cast<ULONG_PTR>(GetCurrentProcessId()));
    }
    static DWORD pid(HWND w) noexcept {
        DWORD process{};
        if (w) GetWindowThreadProcessId(w, &process);
        return process;
    }
    static BOOL CALLBACK visit(HWND window, LPARAM arg) noexcept {
        auto& self = *reinterpret_cast<Presentation*>(arg);
        if (pid(window) != self.shell) return TRUE;
        wchar_t name[64]{};
        if (!GetClassNameW(window, name, 64)) return TRUE;
        std::wstring_view kind(name);
        if ((self.options & 2) && (kind == L"Shell_TrayWnd" || kind == L"Shell_SecondaryTrayWnd"))
            self.hide(window);
        if ((self.options & 1) && (kind == L"WorkerW" || kind == L"Progman")) {
            auto view = FindWindowExW(window, nullptr, L"SHELLDLL_DefView", nullptr);
            if (view) {
                auto list = FindWindowExW(view, nullptr, L"SysListView32", nullptr);
                if (list && pid(list) == self.shell) self.hide(list);
            }
        }
        return TRUE;
    }
public:
    Presentation() = default;
    Presentation(const Presentation&) = delete;
    Presentation& operator=(const Presentation&) = delete;
    void hide(HWND window) noexcept {
        if (!IsWindowVisible(window) || GetPropW(window, marker)) return;
        if (count == changed.size() || !SetPropW(window, marker, owner())) { complete = false; return; }
        changed[count++] = window;
        // Don't block on Explorer's UI thread.
        if (!ShowWindowAsync(window, SW_HIDE)) complete = false;
    }
    bool begin(unsigned mask) noexcept {
        if (!mask) return true;
        shell = pid(GetShellWindow());
        if (!shell) return false;
        options = mask;
        EnumWindows(visit, reinterpret_cast<LPARAM>(this));
        for (int n = 0; n < 30; ++n) {
            bool visible = false;
            for (size_t i = 0; i < count; ++i) visible |= IsWindowVisible(changed[i]) != FALSE;
            if (!visible) return complete;
            Sleep(10);
        }
        return false;
    }
    void restore() noexcept {
        while (count) {
            auto hwnd = changed[--count];
            if (GetPropW(hwnd, marker) != owner()) continue;
            if (ShowWindowAsync(hwnd, SW_SHOWNA)) RemovePropW(hwnd, marker);
        }
    }
    ~Presentation() { restore(); }
};
