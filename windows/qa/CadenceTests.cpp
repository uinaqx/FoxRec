#include "../native/software.h"
#include "../native/presentation.h"
#include "../native/planar_gpu.h"
#include "../native/camera_output.h"
#include "../native/capture_shutdown.h"

static void testGraphicsRelease() {
    struct Signals {
        winrt::handle resume{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
        winrt::handle done{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    };
    auto signals = std::make_shared<Signals>();
    if (!signals->resume || !signals->done) throw std::runtime_error("No graphics test events");
    if (!releaseAfterSave([] {})) throw std::runtime_error("Normal graphics cleanup timed out");
    bool sawError = false;
    try { releaseAfterSave([] { throw std::runtime_error("release test"); }); }
    catch (const std::runtime_error& e) { sawError = std::string_view(e.what()) == "release test"; }
    if (!sawError) throw std::runtime_error("Missing failed graphics release");
    auto now = clock100();
    bool finished = releaseAfterSave([signals] {
        if (WaitForSingleObject(signals->resume.get(), 5000) == WAIT_OBJECT_0)
            SetEvent(signals->done.get());
    }, 120);
    auto elapsed = clock100() - now;
    SetEvent(signals->resume.get());
    if (finished || elapsed >= 25000000 || WaitForSingleObject(signals->done.get(), 5000) != WAIT_OBJECT_0)
        throw std::runtime_error("Blocking post-save service call");
    std::cout << "PASS normal, exceptional and blocked final graphics service calls in " << elapsed / 1e4 << " ms\n";
}

static void testBufferReuse() {
    com_ptr<IMFMediaBuffer> retained;
    {
        MediaBuffers buffers;
        auto a = buffers.acquire(64);
        BYTE* p = nullptr;
        check_hresult(a->Lock(&p, nullptr, nullptr));
        p[0] = 42;
        check_hresult(a->Unlock());
        check_hresult(a->SetCurrentLength(1));
        retained = a; a = nullptr;
        auto b = buffers.acquire(64);
        BYTE* q = nullptr;
        check_hresult(b->Lock(&q, nullptr, nullptr));
        if (q == p) throw std::runtime_error("Published pixels overwritten");
        q[0] = 19;
        check_hresult(b->Unlock());
        check_hresult(b->SetCurrentLength(1));
        // Sink callbacks can run on a different thread.
        std::thread release([s = std::move(b)]() mutable { s = nullptr; });
        release.join();
        auto c = buffers.acquire(64);
        DWORD length = 1;
        BYTE* r = nullptr;
        check_hresult(c->Lock(&r, nullptr, &length));
        if (q != r || length || buffers.allocated != 2 || buffers.reused != 1)
            throw std::runtime_error("Buffer was not recycled correctly");
        check_hresult(c->Unlock());
        auto large = buffers.acquire(4096);
        DWORD capacity = 0;
        check_hresult(large->GetMaxLength(&capacity));
        if (capacity < 4096) throw std::runtime_error("Reused a different buffer size");
    }
    BYTE* still = nullptr;
    DWORD n = 0;
    check_hresult(retained->Lock(&still, nullptr, &n));
    if (n != 1 || still[0] != 42) throw std::runtime_error("Invalid media lifetime");
    check_hresult(retained->Unlock());
    std::cout << "PASS retained sink reference, cross-thread recycling, size changes and release after stream end\n";
}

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
static void writeChart(bool source, bool mixed = false, bool delayed = false, bool halfTick = false) {
    const int width = mixed ? 642 : 640;
    constexpr int height = 360, ticks = 600;
    const int fps = source || delayed ? 60 : 30;
    ScreenOutput movie(width, height, fps, false, source);
    if (source && !movie.followsSource()) throw std::runtime_error("No NV12 source timing");
    FrameLayout layout;
    layout.reset(width, height, width, height);
    std::vector<BYTE> bgra(width * height * 4, 255);
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    std::unique_ptr<gpu420::Converter> gpu;
    if (mixed) {
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, context.put()));
        gpu = gpu420::Converter::create(device.get(), context.get(), width, height);
        if (!gpu) throw std::runtime_error("GPU self-check failed");
    }
    int sent = 0;
    for (int tick = 0; tick < ticks; ++tick) {
        if (delayed && tick % 3 == 1) continue;
        if (!source && !delayed && (tick == 72 || tick == 183 || tick == 184 || tick == 509)) continue;
        // Duplicate every second input image. Also hold a still in the
        // middle and at the very end, spanning several recovery checkpoints.
        int id = source && !halfTick ? ((tick >= 96 && tick < 267) ? 96 : std::min(548, tick / 2 * 2)) : tick;
        const int gray = id ^ (id >> 1);
        for (int x = 0; x < width; ++x) {
            const int cell = x / (width / 16);
            const BYTE value = cell == 15 || (cell && (gray & (1 << (cell - 1)))) ? 240 : 16;
            std::fill_n(bgra.data() + x * 4, 3, value);
        }
        for (int y = 1; y < height; ++y)
            std::memcpy(bgra.data() + y * width * 4, bgra.data(), width * 4);
        const auto pts = tick * 10000000LL / fps;
        bool changed;
        // Alternate between GPU and CPU versions of identical pictures.
        // A conversion or row-padding discrepancy would defeat deduplication.
        if (gpu && !(tick & 1)) {
            context->UpdateSubresource(gpu->image.get(), 0, nullptr, bgra.data(), width * 4, 0);
            gpu->convert(context.get());
            D3D11_MAPPED_SUBRESOURCE map{};
            check_hresult(context->Map(gpu->staging.get(), 0, D3D11_MAP_READ, 0, &map));
            changed = movie.update(layout, static_cast<const BYTE*>(map.pData), gpu->stride, true);
            context->Unmap(gpu->staging.get(), 0);
        } else changed = movie.update(layout, bgra.data(), width * 4);
        auto delivery = halfTick ? (tick * 64LL / fps) * 156250 : pts - (tick % 7) * 1000;
        movie.write({}, pts, (tick + 1) * 10000000LL / fps - pts, changed, delivery);
        ++sent;
    }
    CaptureTiming timing; timing.missed = ticks - sent;
    movie.close(sent, ticks * 10000000LL / fps, fps, false, sent, 0, 0, {}, timing);
    std::cout << "Sent " << sent << " numbered samples across " << ticks << " ticks.\n";
}

// Use the actual camera sink with controlled frame timing and no camera.
static void cameraChart(int rate) {
    constexpr int w = 320, h = 180;
    auto movie = openMovie(folder / (rate == 30 ? L"camera30.mp4" : L"camera60.mp4"),
        w, h, rate, MFVideoFormat_NV12, true);
    CameraOutput stream;
    MediaBuffers pool;
    const int count = 10 * rate;
    const DWORD bytes = w * h * 3 / 2;
    auto when = [rate](int i) { return i * 10010000LL / rate; };
    // Deliver at the source cadence. An unthrottled producer can enqueue
    // all 600 pictures before the asynchronous MF encoder has released its
    // first input. Retaining those samples is correct and defeats this test
    // of steady-state recycling on a real-time camera stream.
    using Ticks = std::chrono::duration<long long, std::ratio<1, 10000000>>;
    const auto started = std::chrono::steady_clock::now();
    for (int i = 0; i < count; ++i) {
        if (i == 13 || i == 14 || i == count - 5) continue;
        std::this_thread::sleep_until(started + Ticks(when(i)));
        auto buffer = pool.acquire(bytes);
        BYTE* data = nullptr;
        check_hresult(buffer->Lock(&data, nullptr, nullptr));
        const int gray = i ^ (i >> 1);
        for (int cell = 0; cell < 16; ++cell) {
            auto bright = cell == 15 || (cell && (gray & (1 << (cell - 1))));
            std::memset(data + cell * (w / 16), bright ? 235 : 16, w / 16);
        }
        for (int y = 1; y < h; y++) std::memcpy(data + y * w, data, w);
        std::memset(data + w * h, 128, w * h / 2);
        check_hresult(buffer->Unlock());
        check_hresult(buffer->SetCurrentLength(bytes));
        stream.append(*movie, std::move(buffer), when(i));
    }
    stream.close(*movie, when(count));
    movie->close();
    if (!pool.reused) throw std::runtime_error("No camera buffers reused");
    std::cout << "Camera " << rate << ": " << pool.allocated << " allocated, " << pool.reused << " reused.\n";
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 2) return 2;
    try {
        folder = fs::absolute(argv[1]);
        if (!fs::create_directories(folder)) return 2;
        winrt::init_apartment();
        testPresentation();
        testGraphicsRelease();
        check_hresult(MFStartup(MF_VERSION));
        testBufferReuse();
        cameraChart(30); cameraChart(60);
        writeChart(false);
        folder /= L"source";
        fs::create_directory(folder);
        writeChart(true);
        folder = folder.parent_path() / L"gpu";
        fs::create_directory(folder);
        writeChart(true, true);
        folder = folder.parent_path() / L"delayed";
        fs::create_directory(folder);
        writeChart(false, false, true);
        folder = folder.parent_path() / L"half-tick";
        fs::create_directory(folder);
        writeChart(true, false, false, true);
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
