#include "../native/software.h"

// Exercise the production MF sink without touching the desktop. Four absent
// ticks make CFR filling reproducible even when the runner is otherwise idle.
static void writeChart() {
    constexpr int width = 640, height = 360, fps = 30, ticks = 600;
    ScreenOutput movie(width, height, fps, false);
    FrameLayout layout;
    layout.reset(width, height, width, height);
    std::vector<BYTE> bgra(width * height * 4, 255);
    int sent = 0;
    for (int tick = 0; tick < ticks; ++tick) {
        if (tick == 72 || tick == 183 || tick == 184 || tick == 509) continue;
        const int gray = tick ^ (tick >> 1);
        for (int x = 0; x < width; ++x) {
            const int cell = x / (width / 16);
            const BYTE value = cell == 15 || (cell && (gray & (1 << (cell - 1)))) ? 240 : 16;
            std::fill_n(bgra.data() + x * 4, 3, value);
        }
        for (int y = 1; y < height; ++y)
            std::memcpy(bgra.data() + y * width * 4, bgra.data(), width * 4);
        const auto pts = tick * 10000000LL / fps;
        movie.update(layout, bgra.data(), width * 4);
        movie.write({}, pts, (tick + 1) * 10000000LL / fps - pts);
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
        check_hresult(MFStartup(MF_VERSION));
        writeChart();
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
