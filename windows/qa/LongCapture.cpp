// Interactive soak test. Run on a clean, unlocked test desktop.
// Records a 640x360 region inside the test chart. Audio is off by default.
// Usage: LongCapture.exe <FoxRec.Capture.exe> <new folder> [active seconds] [--audio] [--wgc]
// --audio explicitly enables the default system output and microphone.
#define NOMINMAX
#include <windows.h>
#include <algorithm>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <string>

namespace fs = std::filesystem;
static constexpr long long scale = 10000000;
static long long colorPeriod = 5 * scale;
static long long tick() {
    LARGE_INTEGER time, freq;
    QueryPerformanceCounter(&time);
    QueryPerformanceFrequency(&freq);
    return time.QuadPart / freq.QuadPart * scale + (time.QuadPart % freq.QuadPart) * scale / freq.QuadPart;
}

static void draw(HWND window, long long elapsed, bool pause) {
    // Prepare the complete chart off screen. A sequence of visible GDI
    // fills and text draws can expose an unfinished chart to the recorder.
    RECT rect{};
    if (!GetClientRect(window, &rect)) throw std::runtime_error("Cannot size chart");
    auto display = GetDC(window);
    auto dc = display ? CreateCompatibleDC(display) : nullptr;
    auto frame = dc ? CreateCompatibleBitmap(display, rect.right, rect.bottom) : nullptr;
    auto old = frame ? SelectObject(dc, frame) : nullptr;
    if (!old || old == HGDI_ERROR) {
        if (frame) DeleteObject(frame);
        if (dc) DeleteDC(dc);
        if (display) ReleaseDC(window, display);
        throw std::runtime_error("Cannot allocate chart back buffer");
    }
    auto color = pause ? RGB(245, 35, 35) : elapsed / colorPeriod % 2 ? RGB(35, 210, 65) : RGB(35, 65, 210);
    auto brush = CreateSolidBrush(color);
    bool painted = brush && FillRect(dc, &rect, brush);
    DeleteObject(brush);
    long left = 40 + static_cast<long>(elapsed * 640 / (5 * scale) % 640);
    RECT indicator{left, 362, left + 6, 387};
    painted = painted && FillRect(dc, &indicator, static_cast<HBRUSH>(GetStockObject(WHITE_BRUSH)));
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, RGB(255, 255, 255));
    std::wstring label = L"FoxRec  " + std::to_wstring(elapsed / scale) + L" s   |   Esc to stop";
    painted = painted && TextOutW(dc, 65, 58, label.data(), static_cast<int>(label.size())) &&
        BitBlt(display, 0, 0, rect.right, rect.bottom, dc, 0, 0, SRCCOPY) && GdiFlush();
    SelectObject(dc, old);
    DeleteObject(frame);
    DeleteDC(dc);
    ReleaseDC(window, display);
    if (!painted) throw std::runtime_error("Could not present chart");
}

// Verify the test surface that BitBlt actually sees. GdiFlush drains
// the drawing thread's batch but does not guarantee desktop presentation.
static void requirePresented(HWND window, long long elapsed, bool pause) {
    POINT center{360, 220};
    if (!ClientToScreen(window, &center)) throw std::runtime_error("Missing chart window");
    const auto deadline = tick() + 2 * scale;
    const bool green = elapsed / colorPeriod % 2 != 0;
    int consecutive = 0;
    COLORREF observed = CLR_INVALID;
    do {
        MSG msg{};
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&msg); DispatchMessageW(&msg); }
        auto dc = GetDC(nullptr);
        auto color = dc ? GetPixel(dc, center.x, center.y) : CLR_INVALID;
        if (dc) ReleaseDC(nullptr, dc);
        observed = color;
        bool correct = color != CLR_INVALID && (pause
            ? GetRValue(color) > 180 && GetBValue(color) < 100 && GetGValue(color) < 100
            : GetRValue(color) < 110 && (green ? GetGValue(color) > GetBValue(color) + 65 :
                                                 GetBValue(color) > GetGValue(color) + 65));
        consecutive = correct ? consecutive + 1 : 0;
        if (consecutive == 2) return;
        Sleep(10);
    } while (tick() < deadline);
    std::cerr << "Expected " << (pause ? "red" : green ? "green" : "blue")
              << " at " << center.x << "," << center.y << " observed " << static_cast<int>(GetRValue(observed))
              << "," << static_cast<int>(GetGValue(observed)) << "," << static_cast<int>(GetBValue(observed)) << "\n";
    throw std::runtime_error("Chart did not reach the desktop before the pause boundary");
}

int wmain(int argc, wchar_t** argv) {
    if (argc < 3 || argc > 6) return 2;
    bool useAudio = false, wgc = false;
    for (int i = 4; i < argc; ++i) {
        const std::wstring option(argv[i]);
        if (option == L"--audio") useAudio = true;
        else if (option == L"--wgc") wgc = true;
        else return 2;
    }
    // The high-rate chart belongs only on disposable, non-user desktops.
    // Normal runs retain all pause tests and the five-second color cycle.
    // A length query can return one for a present but empty variable
    // (the terminating NUL). Match the actual value used by the verifier.
    auto enabled = [](const wchar_t* name) {
        wchar_t value[2]{};
        return GetEnvironmentVariableW(name, value, 2) == 1 && value[0] == L'1';
    };
    const bool rapid = enabled(L"FOXREC_QA_RAPID_CHART") &&
        GetEnvironmentVariableW(L"GITHUB_ACTIONS", nullptr, 0) != 0;
    if (rapid) colorPeriod = scale / 8;
    const bool highRate = enabled(L"FOXREC_QA_60");
    const bool timed = wgc ? highRate : enabled(L"FOXREC_QA_DESKTOP_TIMING");
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    HWND window = nullptr;
    PROCESS_INFORMATION process{};
    struct Meter {
        HANDLE mapping{};
        const volatile LONG* slots{};
        ~Meter() {
            if (slots) UnmapViewOfFile(const_cast<const LONG*>(slots));
            if (mapping) CloseHandle(mapping);
        }
    } status;
    fs::path dest;
    try {
        const fs::path app = fs::absolute(argv[1]);
        dest = fs::absolute(argv[2]);
        int seconds = argc >= 4 ? std::stoi(argv[3]) : 1800;
        if (!fs::is_regular_file(app) || seconds < 5 || seconds > 6 * 3600 || !fs::create_directories(dest))
            throw std::runtime_error("Supply an executable, unused output folder and duration from 5 to 21600 s");
        HMONITOR display = MonitorFromPoint(POINT{}, MONITOR_DEFAULTTOPRIMARY);
        MONITORINFO info{sizeof(info)};
        if (!GetMonitorInfoW(display, &info)) throw std::runtime_error("Missing primary monitor");
        int x = (info.rcMonitor.right - info.rcMonitor.left - 640) / 2;
        int y = (info.rcMonitor.bottom - info.rcMonitor.top - 360) / 2;
        if (x < 40 || y < 40) throw std::runtime_error("Need a display of at least 720 x 440");
        window = CreateWindowExW(WS_EX_TOPMOST, L"STATIC", L"FoxRec test", WS_POPUP | WS_VISIBLE,
            info.rcMonitor.left + x - 40, info.rcMonitor.top + y - 40, 720, 440, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
        if (!window) throw std::runtime_error("Could not create chart");
        UpdateWindow(window);
        draw(window, 0, false);
        std::wstring statusName = L"Local\\FoxRec-status-v2-qa-" + std::to_wstring(GetCurrentProcessId());
        status.mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, 64, statusName.c_str());
        if (!status.mapping || GetLastError() == ERROR_ALREADY_EXISTS) throw std::runtime_error("Status mapping unavailable");
        status.slots = static_cast<const volatile LONG*>(MapViewOfFile(status.mapping, FILE_MAP_READ, 0, 0, 64));
        if (!status.slots) throw std::runtime_error("Status view unavailable");
        LONG systemPeak = 0, micPeak = 0;
        auto command = L"\"" + app.wstring() + L"\" \"" + dest.wstring() + (wgc ? L"\" monitor " : L"\" desktop ") +
            std::to_wstring(reinterpret_cast<uintptr_t>(display)) + L" " + std::to_wstring(x) + L" " +
            std::to_wstring(y) + L" 640 360 " + (highRate ? L"60 " : L"30 ") +
            (useAudio ? L"3 " : L"0 ") + std::to_wstring(GetCurrentProcessId()) +
            L" \"\" \"\" \"\" h264 0 \"\" " + statusName + (timed ? L" 720 source" : L"");
        STARTUPINFOW start{sizeof(start)};
        if (!CreateProcessW(app.c_str(), command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW,
                nullptr, app.parent_path().c_str(), &start, &process)) throw std::runtime_error("Could not launch recorder");
        CloseHandle(process.hThread);
        const auto begin = tick();
        long long epoch = 0, paused = 0, redFrom = 0, deadline = 0, frame = -1;
        int pauses = 0;
        enum class State { active, pausing, red, resuming };
        State state = State::active;
        int interval = std::min(60, std::max(3, seconds / 3));
        std::ofstream log(dest / L"soak.csv");
        log << "activeSeconds,wallSeconds,pausedSeconds,pauses\n";
        for (;;) {
            MSG msg{};
            while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&msg); DispatchMessageW(&msg); }
            if (!IsWindowVisible(window) || IsIconic(window) || (GetAsyncKeyState(VK_ESCAPE) & 0x8000))
                throw std::runtime_error("Test interrupted");
            if (WaitForSingleObject(process.hProcess, 10) != WAIT_TIMEOUT) throw std::runtime_error("Recorder exited early");
            const auto now = tick();
            systemPeak = std::max<LONG>(systemPeak, static_cast<LONG>(status.slots[2]));
            micPeak = std::max<LONG>(micPeak, static_cast<LONG>(status.slots[3]));
            if (!epoch) {
                if (fs::exists(dest / L".ready")) std::ifstream(dest / L"epoch.txt") >> epoch;
                if (now - begin > 25 * scale) throw std::runtime_error("First frame timeout");
                continue;
            }
            if (state != State::active) {
                if (now > deadline) throw std::runtime_error("Pause acknowledgement timeout");
                long long total = 0, at = 0;
                if (!(std::ifstream(dest / L"clock.txt") >> total >> at)) continue;
                if (state == State::pausing && at > 0) {
                    state = State::red;
                    redFrom = now;
                    draw(window, now - epoch - paused, true);
                    requirePresented(window, now - epoch - paused, true);
                } else if (state == State::red && now - redFrom >= scale) {
                    draw(window, at - epoch - paused, false);
                    // Let the desktop compositor present the new color before
                    // requesting any post-pause frame.
                    Sleep(120);
                    requirePresented(window, at - epoch - paused, false);
                    fs::remove(dest / L".pause");
                    state = State::resuming;
                } else if (state == State::resuming && at == 0 && total > paused) {
                    paused = total;
                    ++pauses;
                    state = State::active;
                }
                continue;
            }
            auto elapsed = now - epoch - paused;
            if (elapsed / (scale / 8) != frame) {
                frame = elapsed / (scale / 8);
                // Even when its color is steady, the chart normally moves a
                // progress marker every 125 ms. Deliberately leave it untouched
                // for two seconds twice a minute to exercise recovery samples.
                // Neither a 5 s color edge nor a pause can land in this span.
                bool still = timed && !rapid && frame % 240 >= 16 && frame % 240 < 32;
                if (!still) draw(window, elapsed, false);
                if (frame % 480 == 0) std::cout << elapsed / scale << " s / " << seconds << " s" << std::endl;
                if (frame % 80 == 0 || elapsed >= seconds * scale)
                    log << elapsed / 1e7 << ',' << (now - epoch) / 1e7 << ',' << paused / 1e7 << ',' << pauses << std::endl;
            }
            if (elapsed >= seconds * scale) break;
            if (!rapid && elapsed >= (pauses + 1LL) * interval * scale && (pauses + 1) * interval + 1 < seconds) {
                // Exercise a real Windows sharing violation on every pause
                // after the first. The capture clock update must be retried.
                HANDLE reader = CreateFileW((dest / L"clock.txt").c_str(), GENERIC_READ, FILE_SHARE_READ,
                    nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
                std::ofstream(dest / L".pause").put('1');
                if (reader != INVALID_HANDLE_VALUE) { Sleep(175); CloseHandle(reader); }
                deadline = now + 8 * scale;
                state = State::pausing;
            }
        }
        std::ofstream(dest / L".stop").put('1');
        DWORD exitCode = 1;
        if (WaitForSingleObject(process.hProcess, 25000) != WAIT_OBJECT_0 ||
            !GetExitCodeProcess(process.hProcess, &exitCode) || exitCode != 0)
            throw std::runtime_error("Failed to finalize video");
        auto m = status.slots;
        if (m[0] != 0x46525831 || m[1] < seconds || m[7] == 0 || m[6] <= 0)
            throw std::runtime_error("No live frame or storage data");
        if (m[8] != (wgc ? 1 : 2) || m[9] <= 0 || m[9] > m[1] || m[10] < 0 ||
            m[11] < 0 || m[12] < 0 || m[12] > 1000 || m[13] < 0)
            throw std::runtime_error("Bad live frame cadence or resource counters");
        if (m[15] != (timed ? 1 : 0) || m[14] <= 0 || m[14] > m[1])
            throw std::runtime_error("Unexpected live timing mode or sample count");
        std::cout << "Source updates " << m[9] << ", missed " << m[10] << ", queue drops " << m[11]
            << ", recorder CPU " << m[12] * .1 << "%, working set " << m[13] << " MiB\n";
        std::cout << "Live frames " << m[1] << ", disk reports " << m[7] <<
            ", system peak " << systemPeak << ", mic peak " << micPeak <<
            ", packets " << m[4] << "/" << m[5] << "\n";
        if (!useAudio && (systemPeak || micPeak || m[4] || m[5]))
            throw std::runtime_error("Disabled audio emitted a meter sample");
        if (useAudio && (!systemPeak || !micPeak || !m[4] || !m[5]))
            throw std::runtime_error("Expected both test tones on the live meters");
        DestroyWindow(window);
        CloseHandle(process.hProcess);
        std::cout << "Finalized " << seconds << " active seconds, " << pauses << " pauses. Check with CheckLongCapture.py.\n";
        return 0;
    } catch (const std::exception& error) {
        if (process.hProcess) {
            std::ofstream(dest / L".stop").put('1');
            WaitForSingleObject(process.hProcess, 15000);
            CloseHandle(process.hProcess);
        }
        if (window) DestroyWindow(window);
        std::cerr << error.what() << '\n';
        return 1;
    }
}
