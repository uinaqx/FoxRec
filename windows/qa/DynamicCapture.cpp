// Only this process's animated HWND is captured. No screen, mic or camera.
// DynamicCapture.exe <FoxRec.Capture.exe> <new folder> <30|60> <seconds>
#define NOMINMAX
#include <windows.h>
#include <mmsystem.h>
#include <dwmapi.h>
#include <psapi.h>
#include <algorithm>
#include <cmath>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <string>

namespace fs = std::filesystem;
static constexpr int width = 1920, height = 1080;
static constexpr long long ticks = 10000000;
static long long now() {
    LARGE_INTEGER t, f;
    QueryPerformanceCounter(&t);
    QueryPerformanceFrequency(&f);
    return t.QuadPart / f.QuadPart * ticks + t.QuadPart % f.QuadPart * ticks / f.QuadPart;
}

static HDC backing{};
static LRESULT CALLBACK chartProc(HWND hwnd, UINT msg, WPARAM w, LPARAM l) {
    if (msg == WM_PAINT && backing) {
        PAINTSTRUCT paint{};
        auto display = BeginPaint(hwnd, &paint);
        BitBlt(display, 0, 0, width, height, backing, 0, 0, SRCCOPY);
        EndPaint(hwnd, &paint);
        return 0;
    }
    if (msg == WM_GETMINMAXINFO) {
        auto limits = reinterpret_cast<MINMAXINFO*>(l);
        limits->ptMaxSize = limits->ptMaxTrackSize = limits->ptMinTrackSize = POINT{width, height};
        return 0;
    }
    return DefWindowProcW(hwnd, msg, w, l);
}

static void draw(HDC display, HDC canvas, int frame, int fps) {
    auto rect = [&](int x, int y, int w, int h, COLORREF color) {
        RECT r{x, y, x + w, y + h};
        SetDCBrushColor(canvas, color);
        FillRect(canvas, &r, static_cast<HBRUSH>(GetStockObject(DC_BRUSH)));
    };
    rect(0, 0, width, height, RGB(21, 32, 52));
    // A scrolling list and a moving chart exercise content updates. A
    // single BitBlt presents all changes, including the Gray code strip.
    for (int i = 0; i < 34; ++i) {
        int scroll = frame * 270 / fps;
        int y = i * 36 - scroll % 36;
        int line = i + scroll / 36;
        rect(40, y, 820, 32, line % 2 ? RGB(32, 61, 83) : RGB(29, 45, 67));
        rect(244, y + 11, 200 + (line * 127) % 390, 9, line % 4 ? RGB(91, 207, 186) : RGB(237, 158, 102));
        auto label = L"Line " + std::to_wstring(line);
        TextOutW(canvas, 65, y + 6, label.data(), static_cast<int>(label.size()));
    }
    for (int i = 0; i < 49; ++i) {
        int h = 450 + static_cast<int>(330 * std::sin(i * .25 + frame * 4. / fps));
        rect(890 + i * 20, 982 - h, 14, h, RGB(128 + i * 2, 193, 248 - i * 3));
    }
    int x = frame * 520 / fps % 1830;
    rect(x, 1010, 90, 36, RGB(236, 95, 60));
    const int code = frame ^ (frame >> 1);
    for (int bit = 0; bit < 16; ++bit) {
        bool white = bit == 15 || (bit != 0 && (code & (1 << (bit - 1))));
        rect(120 * bit, 480, 120, 120, white ? RGB(238, 238, 238) : RGB(16, 16, 16));
    }
    if (!BitBlt(display, 0, 0, width, height, canvas, 0, 0, SRCCOPY)) throw std::runtime_error("Presentation failed");
    GdiFlush();
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 5) return 2;
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    PROCESS_INFORMATION pi{};
    fs::path folder;
    try {
        int fps = std::stoi(argv[3]), seconds = std::stoi(argv[4]);
        auto app = fs::absolute(argv[1]);
        folder = fs::absolute(argv[2]);
        if (!fs::is_regular_file(app) || (fps != 30 && fps != 60) || seconds < 5 || seconds > 240 ||
            !fs::create_directories(folder)) return 2;
        WNDCLASSW wc{};
        wc.hInstance = GetModuleHandleW(nullptr);
        wc.lpszClassName = L"FoxRecDynamicChart";
        wc.lpfnWndProc = chartProc;
        if (!RegisterClassW(&wc)) throw std::runtime_error("Class registration");
        auto window = CreateWindowExW(WS_EX_TOPMOST, wc.lpszClassName, L"FoxRec moving test chart", WS_POPUP | WS_VISIBLE,
            (GetSystemMetrics(SM_CXSCREEN) - width) / 2, (GetSystemMetrics(SM_CYSCREEN) - height) / 2, width, height,
            nullptr, nullptr, wc.hInstance, nullptr);
        RECT actual{};
        if (!window || !GetClientRect(window, &actual) || actual.right != width || actual.bottom != height)
            throw std::runtime_error("Test window did not fit");
        UpdateWindow(window);
        HDC display = GetDC(window), canvas = CreateCompatibleDC(display);
        auto bitmap = CreateCompatibleBitmap(display, width, height);
        if (!bitmap || !canvas) throw std::runtime_error("No drawing surface");
        auto old = SelectObject(canvas, bitmap);
        backing = canvas;
        SetBkMode(canvas, TRANSPARENT);
        SetTextColor(canvas, RGB(245, 248, 250));
        // Give the offscreen parts of this large window time to receive
        // their initial WM_PAINT before the capture session is created.
        const auto warmup = now();
        while (now() - warmup < ticks / 2) {
            MSG m{};
            while (PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&m); DispatchMessageW(&m); }
            draw(display, canvas, 0, fps);
            DwmFlush();
            Sleep(10);
        }
        for (int x : {60, 960, 1860})
            std::cout << "Preflight pixel " << x << " source " << GetPixel(canvas, x, 540) << " HWND " << GetPixel(display, x, 540) << "\n";
        auto cmd = L"\"" + app.wstring() + L"\" \"" + folder.wstring() + L"\" window " +
            std::to_wstring(reinterpret_cast<uintptr_t>(window)) + L" 0 0 0 0 " + std::to_wstring(fps) +
            L" 0 " + std::to_wstring(GetCurrentProcessId());
        STARTUPINFOW launch{sizeof(launch)};
        if (!CreateProcessW(app.c_str(), cmd.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr,
                app.parent_path().c_str(), &launch, &pi)) throw std::runtime_error("Cannot launch recorder");
        CloseHandle(pi.hThread);
        timeBeginPeriod(1);
        const auto started = now();
        int drawn = 0, last = -1;
        long long epoch = 0;
        PROCESS_MEMORY_COUNTERS memory{sizeof(memory)};
        std::ofstream events(folder / L"presented.csv");
        events << "id,time\n";
        while (true) {
            MSG m{};
            while (PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&m); DispatchMessageW(&m); }
            if (!IsWindowVisible(window) || IsIconic(window) || WaitForSingleObject(pi.hProcess, 0) != WAIT_TIMEOUT)
                throw std::runtime_error("Interrupted moving chart");
            if (!epoch) {
                if (now() - started > 25 * ticks) throw std::runtime_error("Startup timeout");
                if (fs::exists(folder / L".ready")) std::ifstream(folder / L"epoch.txt") >> epoch;
                Sleep(2); continue;
            }
            auto elapsed = now() - epoch;
            if (elapsed >= seconds * ticks) break;
            int frame = static_cast<int>(elapsed * fps / ticks);
            if (frame <= last) { Sleep(1); continue; }
            draw(display, canvas, frame, fps);
            events << frame << "," << double(now() - epoch) / ticks << "\n";
            ++drawn;
            last = frame;
        }
        std::ofstream(folder / L".stop").close();
        timeEndPeriod(1);
        bool sampled = GetProcessMemoryInfo(pi.hProcess, &memory, sizeof(memory)) != FALSE;
        if (WaitForSingleObject(pi.hProcess, 30000) != WAIT_OBJECT_0) throw std::runtime_error("Encoder shutdown timeout");
        DWORD status = 1;
        GetExitCodeProcess(pi.hProcess, &status);
        CloseHandle(pi.hProcess); pi.hProcess = nullptr;
        backing = nullptr;
        SelectObject(canvas, old); DeleteObject(bitmap); DeleteDC(canvas); ReleaseDC(window, display); DestroyWindow(window);
        if (status != 0) throw std::runtime_error("Recorder failed");
        std::cout << "Presented " << drawn << " chart frames in " << seconds << " s, " << double(drawn) / seconds << "/s\n";
        if (sampled) std::cout << "Peak recorder working set " << memory.PeakWorkingSetSize / 1048576 << " MiB\n";
        return 0;
    } catch (const std::exception& e) {
        if (pi.hProcess) {
            std::ofstream(folder / L".stop").close();
            WaitForSingleObject(pi.hProcess, 10000);
            CloseHandle(pi.hProcess);
        }
        std::cerr << e.what() << "\n";
        return 1;
    }
}
