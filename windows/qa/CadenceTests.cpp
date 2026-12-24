#include "../native/software.h"
#include "../native/presentation.h"

// Exercise window lifetime on two private off-screen windows. Never enumerate
// or change the runner's real desktop, taskbars or Explorer preferences.
static void testPresentation() {
    auto create = [] {
        return CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, L"STATIC", L"Presentation test",
            WS_POPUP, -20000, -20000, 60, 40, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
    };
    HWND original = create(), hidden = create();
    if (!original || !hidden) throw std::runtime_error("Unable to start visibility fixture");
    ShowWindow(original, SW_SHOWNA);
    auto pump = [] {
        MSG message;
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
    };
    for (bool abort : {false, true}) {
        try {
            Presentation session;
            session.hide(original);
            session.hide(hidden);
            pump();
            if (IsWindowVisible(original) || IsWindowVisible(hidden)) throw std::runtime_error("Visibility change failed");
            if (abort) throw 1;
        } catch (int) {}
        pump();
        if (!IsWindowVisible(original) || IsWindowVisible(hidden) || GetPropW(original, L"FoxRec.Presentation.Owner.v1"))
            throw std::runtime_error("Incorrect restored visibility");
    }
    DestroyWindow(original); DestroyWindow(hidden);
    std::cout << "PASS visibility on normal and exceptional exits, pre-hidden item unchanged\n";
}

// Exercise the production MF sink without touching the desktop. Four absent
// ticks make CFR filling reproducible even when the runner is otherwise idle.
static void writeChart(bool source) {
    constexpr int width = 640, height = 360, ticks = 600;
    const int fps = source ? 60 : 30;
    ScreenOutput movie(width, height, fps, false, source);
    if (source && !movie.followsSource()) throw std::runtime_error("No NV12 source timing");
    FrameLayout layout;
    layout.reset(width, height, width, height);
    std::vector<BYTE> bgra(width * height * 4, 255);
    int sent = 0;
    for (int tick = 0; tick < ticks; ++tick) {
        if (!source && (tick == 72 || tick == 183 || tick == 184 || tick == 509)) continue;
        // Duplicate every second input image. Also hold a still in the
        // middle and at the very end, spanning several recovery checkpoints.
        int id = source ? ((tick >= 96 && tick < 267) ? 96 : std::min(548, tick / 2 * 2)) : tick;
        const int gray = id ^ (id >> 1);
        for (int x = 0; x < width; ++x) {
            const int cell = x / (width / 16);
            const BYTE value = cell == 15 || (cell && (gray & (1 << (cell - 1)))) ? 240 : 16;
            std::fill_n(bgra.data() + x * 4, 3, value);
        }
        for (int y = 1; y < height; ++y)
            std::memcpy(bgra.data() + y * width * 4, bgra.data(), width * 4);
        const auto pts = tick * 10000000LL / fps;
        bool changed = movie.update(layout, bgra.data(), width * 4);
        movie.write({}, pts, (tick + 1) * 10000000LL / fps - pts, changed, pts - (tick % 7) * 1000);
        ++sent;
    }
    movie.close(sent, ticks * 10000000LL / fps, fps, false, sent, 0, 0, {});
    std::cout << "Sent " << sent << " numbered samples across " << ticks << " ticks.\n";
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 2) return 2;
    try {
        folder = fs::absolute(argv[1]);
        if (!fs::create_directories(folder)) return 2;
        winrt::init_apartment();
        testPresentation();
        check_hresult(MFStartup(MF_VERSION));
        writeChart(false);
        folder /= L"source";
        fs::create_directory(folder);
        writeChart(true);
        check_hresult(MFShutdown());
        winrt::uninit_apartment();
        return 0;
    } catch (const winrt::hresult_error& e) {
        std::wcerr << e.message().c_str() << L"\n";
    } catch (const std::exception& e) {
        std::cerr << e.what() << "\n";
    }
    return 1;
}
