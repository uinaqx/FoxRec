// For disposable GitHub-hosted VMs only. Windows 11 ARM images can have
// first-run UI above even a topmost test chart (runner-images #14069).
// Keep this harness outside the product. Never interact with, dismiss or
// change those windows. Return to the original desktop on every exit.
#define NOMINMAX
#include <windows.h>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <string>

namespace fs = std::filesystem;

struct Desktop {
    HDESK handle{};
    ~Desktop() { if (handle) CloseDesktop(handle); }
};

struct ReturnTo {
    HDESK previous;
    ~ReturnTo() { SwitchDesktop(previous); }
};

static bool matches(const wchar_t* key, const wchar_t* value) {
    wchar_t text[64]{};
    auto n = GetEnvironmentVariableW(key, text, 64);
    return n && n < 64 && !wcscmp(text, value);
}

int wmain(int argc, wchar_t** argv) {
    bool extended = argc == 5 || argc == 6;
    const std::wstring duration = argc == 6 ? argv[5] : L"3600";
    if (duration != L"3600" && duration != L"600" && !(duration == L"180" && matches(L"FOXREC_QA_RAPID_CHART", L"1"))) return 2;
    if ((!extended && argc != 3) || !matches(L"GITHUB_ACTIONS", L"true") ||
        !matches(L"RUNNER_ENVIRONMENT", L"github-hosted")) return 2;
    const fs::path app = extended ? fs::absolute(argv[1]) : fs::absolute(argv[1]) / L"FoxRec.exe";
    const fs::path root = fs::absolute(argv[2]);
    if (!fs::is_regular_file(app) || (extended ? fs::exists(root) : !fs::create_directory(root))) return 2;
    constexpr DWORD access = DESKTOP_READOBJECTS | DESKTOP_SWITCHDESKTOP;
    Desktop original{OpenInputDesktop(0, FALSE, access)};
    wchar_t name[256]{};
    DWORD size = 0;
    if (!original.handle || !GetUserObjectInformationW(original.handle, UOI_NAME, name, sizeof(name), &size)
        || _wcsicmp(name, L"Default") != 0) {
        std::cerr << "Requires an unlocked default test session\n";
        return 3;
    }
    auto surface = L"FoxRecChart-" + std::to_wstring(GetCurrentProcessId());
    Desktop test{CreateDesktopW(surface.c_str(), nullptr, nullptr, 0,
        access | DESKTOP_CREATEWINDOW | DESKTOP_WRITEOBJECTS, nullptr)};
    if (!test.handle || !SwitchDesktop(test.handle)) {
        std::cerr << "Cannot bring up test desktop: " << GetLastError() << "\n";
        return 4;
    }
    ReturnTo cleanup{original.handle};
    if (extended) {
        // The extended checker creates its own directory. Keep the test
        // desktop active until the recorder has flushed the final frame.
        const fs::path tool = fs::absolute(argv[3]);
        const std::wstring mode(argv[4]);
        if (!fs::is_regular_file(tool) || (mode != L"wgc" && mode != L"gdi")) return 2;
        auto args = L"\"" + tool.wstring() + L"\" \"" + app.wstring() + L"\" \"" + root.wstring() +
            L"\" " + duration + (mode == L"wgc" ? L" --wgc" : L"");
        STARTUPINFOW startup{sizeof(startup)};
        startup.lpDesktop = surface.data();
        PROCESS_INFORMATION child{};
        if (!CreateProcessW(tool.c_str(), args.data(), nullptr, nullptr, FALSE, 0, nullptr,
                            tool.parent_path().c_str(), &startup, &child)) return 5;
        CloseHandle(child.hThread);
        if (WaitForSingleObject(child.hProcess, 4200000) != WAIT_OBJECT_0) TerminateProcess(child.hProcess, 1);
        DWORD status = 1;
        if (!GetExitCodeProcess(child.hProcess, &status)) status = 1;
        CloseHandle(child.hProcess);
        return status == 0 ? 0 : 1;
    }
    bool ok = true;
    // Only display capture needs an unobscured desktop. The independent
    // HWND capture test uses the shell desktop (run by VerifyWindows.ps1).
    for (auto mode : {L"gdi", L"gdi-hevc", L"gdi-source-60", L"gdi-source-hevc", L"gdi-source-half-60", L"wgc"}) {
        fs::path output = root / mode;
        auto args = L"\"" + app.wstring() + L"\" --verify-capture " + mode + L" \"" + output.wstring() + L"\"";
        STARTUPINFOW startup{sizeof(startup)};
        startup.lpDesktop = surface.data();
        PROCESS_INFORMATION child{};
        std::wcout << L"Testing " << mode << std::endl;
        if (!CreateProcessW(app.c_str(), args.data(), nullptr, nullptr, FALSE, 0, nullptr,
                            app.parent_path().c_str(), &startup, &child)) return 5;
        CloseHandle(child.hThread);
        if (WaitForSingleObject(child.hProcess, 95000) != WAIT_OBJECT_0) {
            TerminateProcess(child.hProcess, 1);
            ok = false;
        }
        DWORD status{};
        if (!GetExitCodeProcess(child.hProcess, &status) || status) ok = false;
        CloseHandle(child.hProcess);
        std::ifstream report(output / L"test.txt");
        std::string line;
        bool verified = false;
        while (std::getline(report, line)) {
            std::cout << line << std::endl;
            if (line.starts_with("PASS capture,")) verified = true;
        }
        if (!verified) ok = false;
    }
    return ok ? 0 : 1;
}
