#include "media.h"
#include "audio_clock.h"
#include "status.h"
#include "software.h"
#include "resume.h"
#include "presentation.h"
#include "capture_shutdown.h"
#include "planar_gpu.h"
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <avrt.h>
#include <iomanip>
#include <utility>
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

struct Target {
    HWND window{}; HMONITOR monitor{};
    int x{}, y{}, width{}, height{};
    RECT bounds() const {
        RECT r{};
        if (window) {
            if (FAILED(DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, &r, sizeof(r))))
                GetWindowRect(window, &r);
        } else {
            MONITORINFO m{sizeof(m)};
            if (GetMonitorInfoW(monitor, &m)) r = m.rcMonitor;
        }
        return r;
    }
};

std::string cursorName(HCURSOR c) {
    struct Entry { HCURSOR cursor; const char* shape; };
    static const Entry shapes[] = {
        {LoadCursorW(nullptr, IDC_ARROW), "arrow"}, {LoadCursorW(nullptr, IDC_HAND), "hand"},
        {LoadCursorW(nullptr, IDC_IBEAM), "text"}, {LoadCursorW(nullptr, IDC_CROSS), "cross"},
        {LoadCursorW(nullptr, IDC_SIZEALL), "move"}, {LoadCursorW(nullptr, IDC_SIZENS), "ns"},
        {LoadCursorW(nullptr, IDC_SIZEWE), "ew"}, {LoadCursorW(nullptr, IDC_SIZENESW), "nesw"},
        {LoadCursorW(nullptr, IDC_SIZENWSE), "nwse"}, {LoadCursorW(nullptr, IDC_NO), "no"},
        {LoadCursorW(nullptr, IDC_WAIT), "wait"}, {LoadCursorW(nullptr, IDC_APPSTARTING), "busy"},
        {LoadCursorW(nullptr, IDC_HELP), "help"}
    };
    if (c) for (const auto& entry : shapes) if (entry.cursor == c) return entry.shape;
    return "arrow";
}

bool shouldStop(HANDLE parent) {
    if (parent && WaitForSingleObject(parent, 0) == WAIT_OBJECT_0) {
        report("Editor closed. Recording saved.");
        return true;
    }
    std::error_code ec;
    return fs::exists(folder / L".stop", ec);
}

// One clock drives screen, WASAPI, camera, markers and manual focus. Publish
// only acknowledged changes, so short pauses cannot accumulate UI clock drift.
struct Take {
    long long epoch{}, pauseStart{}, nextClockRetry{};
    bool clockPending{};
    ResumeWindow resume;
    unsigned clockFailures{};
    std::vector<std::thread> tracks;
    void prepareAudio(int mask, HANDLE parent) {
        if (mask & 1) tracks.emplace_back(audioTrack, true);
        if (mask & 2) tracks.emplace_back(audioTrack, false);
        // Start WASAPI in parallel before accepting the first video frame.
        // A slow or absent input must not hold up the screen indefinitely.
        const auto deadline = clock100() + AudioWarmup::overall;
        while (audioReady.load() < static_cast<int>(tracks.size()) && !shouldStop(parent) && clock100() < deadline) Sleep(5);
        if (audioApplication && !applicationReady.load())
            throw std::runtime_error("Selected application audio unavailable. Other applications were not recorded.");
    }
    void start(int mask, long long now) {
        epoch = now;
        audioEpoch.store(epoch);
        if ((mask & 4) && !cameraOnly) tracks.emplace_back(cameraTrack, epoch);
    }
    bool checkPause(int desktopFps = 0) {
        std::error_code ec;
        bool requested = fs::exists(folder / L".pause", ec);
        if (paused.load()) requested = resume.hold(true, requested || ec, clock100(), desktopFps);
        if (!ec && requested != paused.load()) {
            const auto now = clock100();
            if (requested) pauseStart = now;
            else pausedTotal100.fetch_add(now - pauseStart);
            paused.store(requested);
            clockPending = true;
            nextClockRetry = 0;
            clockFailures = 0;
        }

        // A file scanner or another reader may briefly block replacement.
        // Retry publishing the last acknowledged timestamp on later ticks,
        // without ever changing the actual pause time or blocking capture.
        if (clockPending && clock100() >= nextClockRetry) {
            auto tmp = folder / L"clock.tmp";
            std::ofstream output(tmp);
            output << pausedTotal100.load() << " " << (paused.load() ? pauseStart : 0);
            output.close();
            if (output && MoveFileExW(tmp.c_str(), (folder / L"clock.txt").c_str(), MOVEFILE_REPLACE_EXISTING)) {
                clockPending = false;
            } else {
                if (++clockFailures == 50) report("Pause clock file is busy. Capture timing is preserved.");
                nextClockRetry = clock100() + (clockFailures < 50 ? 200000 : 2500000);
            }
        }
        return paused.load();
    }
    void stop() {
        if (!stopping.load()) {
            endTime100.store(paused.load() ? pauseStart : clock100());
            stopping.store(true);
        }
        for (auto& thread : tracks) if (thread.joinable()) thread.join();
    }
    ~Take() { stop(); }
};

void recordCamera(int mask, HANDLE parent) {
    Take take;
    take.prepareAudio(mask, parent);
    take.tracks.emplace_back([] { cameraTrack(0); cameraDone.store(true); });
    auto deadline = clock100() + 150000000;
    while (!cameraDone.load() && !shouldStop(parent)) {
        if (!take.epoch) {
            if (auto epoch = cameraEpoch.load()) take.start(mask, epoch);
            else if (clock100() > deadline) throw std::runtime_error("No frames from the camera");
        }
        if (take.epoch) take.checkPause();
        Sleep(8);
    }
    take.stop();
    if (!cameraEpoch.load() || !fs::exists(folder / L"screen.mp4"))
        throw std::runtime_error("No camera recording was produced");
}

// Sleep(1) can wake a full display tick late. Give this recorder a private
// one-shot timer instead of changing the timer resolution of the desktop.
// Values have the same 100 ns units as the capture clock.
class FrameWait {
    winrt::handle timer{CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                                               TIMER_MODIFY_STATE | SYNCHRONIZE)};
public:
    bool untilNext(long long remaining, HANDLE arrival = nullptr) {
        if (timer) {
            LARGE_INTEGER delay{};
            // Bound stop and pause response time even for a 30 Hz recording.
            delay.QuadPart = -std::clamp<long long>(remaining, 1, 100000);
            HANDLE waits[]{timer.get(), arrival};
            if (SetWaitableTimer(timer.get(), &delay, 0, nullptr, nullptr, FALSE)) {
                auto result = WaitForMultipleObjects(arrival ? 2 : 1, waits, FALSE, 30);
                if (result == WAIT_OBJECT_0) return false;
                if (arrival && result == WAIT_OBJECT_0 + 1) return true;
            }
            timer.close();
        }
        auto delay = static_cast<DWORD>(std::clamp<long long>(remaining / 10000 - 1, 1, 6));
        if (arrival) return WaitForSingleObject(arrival, delay) == WAIT_OBJECT_0;
        Sleep(delay); return false;
    }
};

struct CaptureScheduling {
    DWORD task{};
    HANDLE handle = AvSetMmThreadCharacteristicsW(L"Capture", &task);
    ~CaptureScheduling() { if (handle) AvRevertMmThreadCharacteristics(handle); }
};

// Pull presentations out of the WGC queue while Map, conversion or the
// encoder occupies the recorder thread. Only agile frame references travel
// between threads. The immediate D3D context stays on the recorder thread.
// Two frames in the inbox leave headroom in the four-buffer pool even while
// the recorder is copying one texture.
struct PresentationInbox {
    std::mutex mutex;
    Direct3D11CaptureFrame first{nullptr}, second{nullptr};
    std::atomic_llong replaced{0};
    bool accepting = true;

    void receive(const Direct3D11CaptureFramePool& from) noexcept {
        try {
            std::lock_guard lock(mutex);
            if (!accepting) return;
            auto frame = from.TryGetNextFrame();
            if (!frame) return;
            if (second) {
                first.Close();
                first = std::move(second);
                ++replaced;
            }
            if (first) second = std::move(frame);
            else first = std::move(frame);
        } catch (const winrt::hresult_error&) {
            // A closed pool can finish its last callback during a resize.
            // The capture thread retries TryGetNextFrame and handles errors.
        }
    }

    Direct3D11CaptureFrame take(const Direct3D11CaptureFramePool& from) {
        std::lock_guard lock(mutex);
        if (!first) return from.TryGetNextFrame();
        auto result = std::move(first);
        first = std::move(second);
        return result;
    }
    long long stop() {
        std::lock_guard lock(mutex);
        accepting = false;
        for (auto* f : {&first, &second}) {
            if (*f) { f->Close(); *f = nullptr; }
        }
        return replaced.load();
    }
};

void record(Target t, int fps, int mask, HANDLE parent, bool compatibility, bool followSource, unsigned presentation, bool gpuColor, bool halfSize) {
    DWORD originalPID = 0;
    if (t.window) GetWindowThreadProcessId(t.window, &originalPID);
    GraphicsCaptureItem item{nullptr};
    com_ptr<ID3D11Device> gpu;
    com_ptr<ID3D11DeviceContext> context;
    IDirect3DDevice device{nullptr};
    Direct3D11CaptureFramePool pool{nullptr};
    Direct3D11CaptureFrame early{nullptr};
    bool staged = false;
    long long stagedTime = 0;
    long long copyCost = 0;
    GraphicsCaptureSession session{nullptr};
    winrt::Windows::Graphics::SizeInt32 size{};
    auto closed = std::make_shared<std::atomic_bool>(false);
    GraphicsCaptureItem::Closed_revoker handler;
    // In-flight callbacks keep their event and inbox alive independently
    // of a pause, resize or shutdown. Each new session has a fresh inbox.
    std::shared_ptr<winrt::handle> arrival;
    std::shared_ptr<PresentationInbox> inbox;
    long long superseded = 0;
    auto buffers = [&] { return fps == 60 && int64_t(size.Width) * size.Height <= 4096 * 2160 ? 4 : 3; };
    Direct3D11CaptureFramePool::FrameArrived_revoker notification;
    if (!compatibility) arrival = std::make_shared<winrt::handle>(CreateEventW(nullptr, FALSE, FALSE, nullptr));
    auto watchFrames = [&] {
        if (arrival && *arrival) {
            if (buffers() == 4) inbox = std::make_shared<PresentationInbox>();
            notification = pool.FrameArrived(winrt::auto_revoke, [arrival, inbox](auto&& sender, auto&&) noexcept {
                if (inbox) inbox->receive(sender);
                SetEvent(arrival->get());
            });
        }
    };
    auto stopWatching = [&] {
        notification.revoke();
        if (inbox) { superseded += inbox->stop(); inbox.reset(); }
    };
    auto nextFrame = [&] { return inbox ? inbox->take(pool) : pool.TryGetNextFrame(); };
    auto startGraphics = [&] {
        watchFrames();
        session.StartCapture();
    };
    RECT originalBounds = t.bounds();
    auto configureSession = [fps](const auto& stream) {
        stream.IsCursorCaptureEnabled(false);
        // Recent WGC implementations can filter a compositor update that
        // lands just before the application sampling deadline. Allow nearby
        // updates without changing the requested output rate.
        if constexpr (requires { stream.MinUpdateInterval(8ms); }) {
            try { stream.MinUpdateInterval(fps == 60 ? 0ms : 4ms); }
            catch (const winrt::hresult_error&) { /* Older OS: use WGC defaults. */ }
        }
    };
    auto createGraphicsDevice = [&] {
        device = nullptr;
        auto createDevice = [&](D3D_DRIVER_TYPE type) {
            gpu = nullptr; context = nullptr;
            return D3D11CreateDevice(nullptr, type, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0,
                                     D3D11_SDK_VERSION, gpu.put(), nullptr, context.put());
        };
        if (FAILED(createDevice(D3D_DRIVER_TYPE_HARDWARE))) check_hresult(createDevice(D3D_DRIVER_TYPE_WARP));
        winrt::com_ptr<::IInspectable> inspect;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(gpu.as<IDXGIDevice>().get(), inspect.put()));
        device = inspect.as<IDirect3DDevice>();
    };
    if (compatibility) {
        if (t.window || !t.monitor) throw std::runtime_error("Compatibility mode requires a monitor.");
        size.Width = originalBounds.right - originalBounds.left;
        size.Height = originalBounds.bottom - originalBounds.top;
    } else {
        if (!GraphicsCaptureSession::IsSupported()) throw std::runtime_error("Windows Graphics Capture unavailable. Select compatibility mode for monitor or region capture.");
        auto api = winrt::get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        if (t.window) check_hresult(api->CreateForWindow(t.window, winrt::guid_of<GraphicsCaptureItem>(), winrt::put_abi(item)));
        else check_hresult(api->CreateForMonitor(t.monitor, winrt::guid_of<GraphicsCaptureItem>(), winrt::put_abi(item)));
        createGraphicsDevice();
        size = item.Size();
        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(device, DirectXPixelFormat::B8G8R8A8UIntNormalized, buffers(), size);
        session = pool.CreateCaptureSession(item);
        configureSession(session);
        handler = item.Closed(winrt::auto_revoke, [closed](auto&&, auto&&) { *closed = true; });
    }
    const int selectedW = (t.width > 0 ? t.width : size.Width) & ~1;
    const int selectedH = (t.height > 0 ? t.height : size.Height) & ~1;
    if (selectedW < 2 || selectedH < 2 || selectedW > 16384 || selectedH > 16384 ||
        t.x < 0 || t.y < 0 || t.x > size.Width - selectedW || t.y > size.Height - selectedH)
        throw std::runtime_error("Invalid source rectangle");
    const int w = halfSize ? FrameLayout::reducedDimension(selectedW) : selectedW;
    const int h = halfSize ? FrameLayout::reducedDimension(selectedH) : selectedH;

    desktop_sample::Statistics checks;
    std::unique_ptr<DesktopCopy> desktop;
    if (compatibility) desktop = std::make_unique<DesktopCopy>();
    FrameLayout layout;
    com_ptr<ID3D11Texture2D> staging, spare;
    std::unique_ptr<gpu420::Converter> compact;
    bool stagedPlanar = false;
    bool overlapAvailable = true;
    const bool region = t.width > 0 || t.height > 0;
    auto prepare = [&] {
        int sw = region ? selectedW : (size.Width & ~1);
        int sh = region ? selectedH : (size.Height & ~1);
        if (sw < 2 || sh < 2 || t.x > size.Width - sw || t.y > size.Height - sh)
            throw std::runtime_error("Region no longer fits this display");
        if (compatibility) { layout.reset(sw, sh, w, h); return; }
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = sw; desc.Height = sh; desc.MipLevels = 1; desc.ArraySize = 1;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM; desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_STAGING; desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        staging = nullptr; spare = nullptr;
        check_hresult(gpu->CreateTexture2D(&desc, nullptr, staging.put()));
        if (overlapAvailable && !compact && overlapReadback(fps, sw, sh))
            overlapAvailable = SUCCEEDED(gpu->CreateTexture2D(&desc, nullptr, spare.put()));
        layout.reset(sw, sh, w, h);
    };
    prepare();
    // Issue the readback immediately after an early presentation, returning
    // the WGC buffer to Windows while the transfer overlaps the timer wait.
    // The CPU staging texture also handles in-flight resize and GPU fallback.
    auto stage = [&](const Direct3D11CaptureFrame& frame, long long due = 0) {
        com_ptr<ID3D11Texture2D> tex;
        check_hresult(frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>()
            ->GetInterface(__uuidof(ID3D11Texture2D), tex.put_void()));
        D3D11_TEXTURE2D_DESC actual{};
        tex->GetDesc(&actual);
        if (!fitsCaptureTexture(actual.Width, actual.Height, t.x, t.y, layout.srcW, layout.srcH) ||
            actual.SampleDesc.Count != 1 || actual.Format != DXGI_FORMAT_B8G8R8A8_UNORM) {
            tex = nullptr;
            frame.Close();
            ++superseded;
            return false;
        }
        D3D11_BOX box{UINT(t.x), UINT(t.y), 0, UINT(t.x + layout.srcW), UINT(t.y + layout.srcH), 1};
        stagedTime = frame.SystemRelativeTime().count();
        auto beginCopy = clock100();
        stagedPlanar = compact && compact->accepts(layout);
        ID3D11Texture2D* input = stagedPlanar ? compact->image.get() : staging.get();
        context->CopySubresourceRegion(input, 0, 0, 0, 0, tex.get(), 0, &box);
        if (stagedPlanar) compact->convert(context.get());
        // With a complete early frame and at least 2 ms before the next
        // sample, submit the queued copy before sleeping. A near-deadline
        // Map already flushes the context, so do not pay for a second flush.
        if (spare || due - beginCopy >= 20000) context->Flush();
        copyCost = clock100() - beginCopy;
        tex = nullptr;
        frame.Close();
        staged = true;
        return true;
    };
    auto closeGraphics = [&] {
        stopWatching();
        if (early) { early.Close(); early = nullptr; }
        staged = false;
        // Only the capture thread touches the immediate context. All mapped
        // frames and temporary textures are out of scope when we get here.
        if (context) { context->ClearState(); context->Flush(); }
        closeCaptureObject(session);
        closeCaptureObject(pool);
    };
    CaptureTiming timing;
    ScreenOutput movie(w, h, fps, compatibility, followSource, selectedW, selectedH);
    const bool exactScale = !halfSize || (selectedW == w * 2 && selectedH == h * 2);
    if (gpuColor && exactScale && movie.acceptsNV12() && gpu420::hardware(gpu.get()) &&
        int64_t(w) * h >= 1280 * 720 && int64_t(selectedW) * selectedH <= 4096 * 2304) {
        try {
            compact = gpu420::Converter::create(gpu.get(), context.get(), w, h, halfSize);
            if (compact) {
                timing.color = compact->benchmark(context.get(), staging.get());
                if (!timing.color.worthUsing(fps)) compact.reset();
            } else report("GPU colour self-test did not match. Using CPU conversion.");
        } catch (const winrt::hresult_error&) {
            compact.reset();
            report("GPU colour conversion unavailable. Using CPU conversion.");
        } catch (const std::bad_alloc&) {
            compact.reset();
            report("GPU colour conversion unavailable. Using CPU conversion.");
        }
    }
    if (compact) spare = nullptr;
    std::ofstream csv(folder / L"pointer.csv");
    csv << "time,x,y,buttons,visible,shape\n" << std::fixed << std::setprecision(6);
    // One aggregate per active second. No wall clock, window titles, device
    // information or input coordinates. Diagnostics must never stop a take.
    std::ofstream cadence(folder / L"capture-cadence.csv");
    cadence << "ticks,samples,updated,submitted,identical,checkpoints,missed,writerDropped\n";
    FrameWait wait;
    Take take;
    CaptureResources resources;
    take.prepareAudio(mask, parent);
    Presentation desktopItems;
    if (t.monitor && parent && presentation > 0 && presentation <= 3) {
        if (!desktopItems.begin(presentation))
            report("Explorer could not hide all requested desktop items.");
        DwmFlush();
    }
    long long frames = 0, samples = 0, nextDue = 0, lastFlush = 0;
    long long reported = 0;
    if (session) startGraphics();
    CaptureScheduling schedule;
    auto deadline = clock100() + 80000000;
    bool resumeCapture = false;
    int deviceRestarts = 0;
    long long delivered = 0, resized = 0;
    auto trace = [&] {
        if (!cadence || frames <= reported) return;
        cadence << frames << ',' << samples << ',' << (compatibility ? samples : delivered) << ','
                << movie.accepted(samples) << ',' << movie.identical() << ',' << movie.checkpoints() << ','
                << timing.missed << ',' << movie.dropped() << '\n';
        reported = frames;
    };
    while (!closed->load() && !shouldStop(parent)) {
        DWORD pid = 0;
        if (t.window && (!IsWindow(t.window) || !GetWindowThreadProcessId(t.window, &pid) || pid != originalPID)) {
            *closed = true;
            break;
        }
        if (!take.epoch && clock100() > deadline) throw std::runtime_error("No frames from Windows Graphics Capture");
        if (take.epoch && take.checkPause(compatibility ? fps : 0)) {
            // Drop the old DC while paused. Any in-flight encoder writes
            // retain their own DIBs via shared ownership.
            desktop.reset();
            timing.lastUpdate = -1;
            timing.currentHold = 0;
            if (pool && !resumeCapture) {
                // No frame from the pause interval may become the first
                // frame after resume. Static windows do not send another
                // image after a paused repaint, so restart the session too.
                closeGraphics();
                resumeCapture = true;
            }
            Sleep(10);
            continue;
        }
        if (compatibility && !desktop) desktop = std::make_unique<DesktopCopy>();
        std::shared_ptr<BYTE> surface;
        bool fresh = false, waited = false, changed = false;
        long long sourceTime = -1;
        long long now, elapsed;
        try {
        if (resumeCapture) {
            auto current = item.Size();
            if (current.Width > 1 && current.Height > 1) size = current;
            prepare();
            pool = Direct3D11CaptureFramePool::CreateFreeThreaded(device, DirectXPixelFormat::B8G8R8A8UIntNormalized, buffers(), size);
            session = pool.CreateCaptureSession(item);
            configureSession(session);
            startGraphics();
            resumeCapture = false;
        }
        now = clock100();
        elapsed = take.epoch ? now - take.epoch - pausedTotal100.load() : 0;
        if (elapsed < nextDue) {
            // Claim the presentation as soon as WGC signals it. Keep one
            // image ahead so it cannot be overwritten by the next repaint.
            // Memory is bounded even on displays faster than the output.
            auto wake = arrival && !early && !staged ? arrival->get() : nullptr;
            if (wait.untilNext(nextDue - elapsed, wake)) {
                early = nextFrame();
                if (early) {
                    ++timing.prefetched;
                    auto content = early.ContentSize();
                    if (content.Width == size.Width && content.Height == size.Height &&
                        keepCaptureFrame(fps, now + nextDue - elapsed, early.SystemRelativeTime().count())) {
                        stage(early, now + nextDue - elapsed);
                        early = nullptr;
                    }
                }
            }
            continue;
        }
        // Publish the clock only when the first complete frame is available.
        // Reusing the time sampled before a cold BitBlt or GPU map would
        // backdate the epoch into packets already discarded during warm-up.
        auto acquire = [&] {
            if (early) return std::exchange(early, Direct3D11CaptureFrame{nullptr});
            if (arrival && *arrival) ResetEvent(arrival->get());
            auto frame = nextFrame();
            if (!frame && arrival && *arrival && take.epoch) {
                auto budget = arrivalBudget(fps, nextDue, elapsed, timing.lastUpdate);
                if (budget > 0) {
                    wait.untilNext(budget, arrival->get());
                    waited = true;
                    frame = nextFrame();
                    now = clock100();
                    elapsed = now - take.epoch - pausedTotal100.load();
                }
            }
            return frame;
        };
        if (desktop) {
            auto bounds = t.bounds();
            if (!EqualRect(&originalBounds, &bounds)) {
                report("Monitor layout changed. Recording stopped and saved."); break;
            }
            surface = desktop->capture(bounds.left + t.x, bounds.top + t.y, layout, checks);
            fresh = true;
            if (!take.epoch) take.start(mask, clock100());
        } else if (!staged) {
            auto latest = acquire();
            for (int i = 1; i < buffers(); i++) {
                if (!latest) break;
                if (take.epoch && keepCaptureFrame(fps, now, latest.SystemRelativeTime().count())) break;
                auto next = nextFrame();
                if (!next) break;
                ++superseded;
                latest.Close();
                latest = std::move(next);
            }
            auto content = latest ? latest.ContentSize() : winrt::Windows::Graphics::SizeInt32{};
            if (content.Width > 1 && content.Height > 1 && (content.Width != size.Width || content.Height != size.Height)) {
                // A growing window may have been clipped to the old pool. Drop
                // that frame, release all surfaces, then request its new size.
                latest.Close(); latest = nullptr;
                // Recreate can retain an old-size WGC presentation while a
                // free-threaded callback is finishing. Give the same item
                // a fresh pool and session, just as on pause and resume.
                closeGraphics();
                ++resized; size = content;
                resumeCapture = true;
                continue;
            }
            if (content.Width >= t.x + layout.srcW && content.Height >= t.y + layout.srcH) stage(latest);
        }
        if (staged) {
            D3D11_MAPPED_SUBRESOURCE map{};
            auto beginMap = clock100();
            ID3D11Resource* resource = staging.get();
            if (stagedPlanar) resource = compact->staging.get();
            const auto timestamp = stagedTime, transfer = copyCost;
            const bool overlap = spare && !compact && take.epoch && !early;
            bool queued = false;
            auto mapped = context->Map(resource, 0, D3D11_MAP_READ, overlap ? D3D11_MAP_FLAG_DO_NOT_WAIT : 0, &map);
            if (overlap && mapped == DXGI_ERROR_WAS_STILL_DRAWING) {
                // Use a pending DMA transfer to acquire the next WGC frame.
                // Only this thread touches the D3D context. Keep the mapped
                // texture (now spare) alive until the current image is done.
                const auto until = beginMap + 150000;
                while (clock100() < until) {
                    if (auto frame = nextFrame()) {
                        auto content = frame.ContentSize();
                        if (content.Width != size.Width || content.Height != size.Height ||
                            !keepCaptureFrame(fps, clock100(), frame.SystemRelativeTime().count())) {
                            // The normal acquisition path handles a resize
                            // or an old presentation after we finish this one.
                            early = std::move(frame);
                        } else {
                            std::swap(staging, spare);
                            queued = stage(frame);
                            if (queued) {
                                ++timing.prefetched;
                                ++timing.overlapped;
                            } else std::swap(staging, spare);
                        }
                        break;
                    }
                    mapped = context->Map(resource, 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &map);
                    if (mapped != DXGI_ERROR_WAS_STILL_DRAWING) break;
                    wait.untilNext(8000, arrival ? arrival->get() : nullptr);
                }
            }
            if (overlap && FAILED(mapped)) {
                // Some drivers cannot service a non-blocking read. Retry
                // the original texture, without advancing its timestamp.
                if (!queued && mapped != DXGI_ERROR_WAS_STILL_DRAWING) {
                    overlapAvailable = false;
                    spare = nullptr;
                }
                mapped = context->Map(resource, 0, D3D11_MAP_READ, 0, &map);
            }
            if (FAILED(mapped) && stagedPlanar) {
                // The private input still contains this presentation. Retry
                // the very same pixels on the CPU, then stay on that path.
                context->CopyResource(staging.get(), compact->image.get());
                compact.reset();
                timing.color.fallback = true;
                stagedPlanar = false;
                report("GPU colour readback failed. Using CPU conversion.");
                resource = staging.get();
                mapped = context->Map(resource, 0, D3D11_MAP_READ, 0, &map);
            }
            check_hresult(mapped);
            auto mappedAt = clock100();
            timing.readback.add(transfer + mappedAt - beginMap - (queued ? copyCost : 0));
            try { changed = movie.update(layout, static_cast<const BYTE*>(map.pData),
                                         stagedPlanar ? compact->stride : map.RowPitch, stagedPlanar); }
            catch (...) { context->Unmap(resource, 0); throw; }
            context->Unmap(resource, 0);
            auto convertedAt = clock100();
            timing.conversion.add(convertedAt - mappedAt);
            if (stagedPlanar && timing.color.overloaded(copyCost + convertedAt - beginMap, fps)) {
                // This picture is complete. Switch the next one, retaining
                // the same NV12 queue, source clock and comparison buffer.
                compact.reset();
            }
            staged = queued;
            ++delivered;
            fresh = true;
            if (!take.epoch) take.start(mask, clock100());
            if (movie.followsSource()) sourceTime = timestamp - take.epoch - pausedTotal100.load();
        }
        } catch (const winrt::hresult_error& failure) {
            // Recover only the acquisition device. Never switch to capturing
            // the full desktop, reset audio, or reopen the encoder.
            if (!gpu || compatibility || deviceRestarts >= 2 || closed->load()) throw;
            auto reason = gpu->GetDeviceRemovedReason();
            if (SUCCEEDED(reason) && failure.code().value != DXGI_ERROR_DEVICE_REMOVED &&
                failure.code().value != DXGI_ERROR_DEVICE_RESET) throw;
            ++deviceRestarts;
            report("Capture device lost (" + std::to_string(reason) + "). Restoring the same source.");
            try { closeGraphics(); }
            catch (const winrt::hresult_error&) {
                notification.revoke();
                inbox.reset(); early = nullptr; session = nullptr; pool = nullptr;
            }
            staged = false; stagedPlanar = false;
            staging = nullptr; spare = nullptr;
            overlapAvailable = false;
            if (compact) { compact.reset(); timing.color.fallback = true; }
            createGraphicsDevice();
            resumeCapture = true;
            continue;
        }
        // Start the clock on the first real frame, never write a black lead-in.
        if (!take.epoch) { Sleep(2); continue; }
        auto frame = std::max(frames, elapsed * fps / 10000000);
        long long pts = frame * 10000000 / fps;
        nextDue = (frame + 1) * 10000000 / fps;
        timing.sampled(fresh, waited, elapsed, frame - frames);
        auto beforeWrite = clock100();
        movie.write(std::move(surface), pts, nextDue - pts, changed, sourceTime);
        timing.writeTime(clock100() - beforeWrite, fps);
        ++samples;
        liveStatus.screen(compatibility, compatibility ? samples : delivered, timing.missed, movie.dropped(),
                          movie.accepted(samples), movie.followsSource());
        liveStatus.frame();
        if (!frames) { signalReady(take.epoch, w, h); resources.sample(); }
        frames = frame + 1;
        if (frames / fps > reported / fps) trace();

        CURSORINFO ci{sizeof(ci)};
        bool visible = GetCursorInfo(&ci) && (ci.flags & CURSOR_SHOWING);
        RECT r = t.bounds();
        double sx = ci.ptScreenPos.x - r.left - t.x, sy = ci.ptScreenPos.y - r.top - t.y;
        visible = visible && sx >= 0 && sx < layout.srcW && sy >= 0 && sy < layout.srcH && (!t.window || !IsIconic(t.window));
        int buttons = ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) ? 1 : 0) | ((GetAsyncKeyState(VK_RBUTTON) & 0x8000) ? 2 : 0);
        csv << elapsed / 1e7 << ',' << (visible ? layout.x(sx) : 0) << ',' << (visible ? layout.y(sy) : 0)
            << ',' << (visible ? buttons : 0) << ',' << visible << ',' << cursorName(ci.hCursor) << '\n';
        if (elapsed - lastFlush > 10000000) {
            resources.sample();
            lastFlush = elapsed;
            csv.flush();
            if (!csv) throw std::runtime_error("Unable to save pointer data. Check disk space.");
            std::error_code ec;
            if (auto space = fs::space(folder, ec); !ec) {
                liveStatus.storage(space.available);
                if (space.available < 64ULL * 1024 * 1024) {
                    report("Low disk space. Recording stopped and saved.");
                    break;
                }
            }
        }
    }
    // All submitted frames own their storage. Finalize the recording and
    // its index before asking the graphics service to tear down the session.
    // A delayed service reply must not hold the last video fragment open.
    take.stop();
    trace();
    cadence.close();
    csv.close();
    desktopItems.restore();
    if (inbox) superseded += inbox->replaced.load();
    movie.close(samples, nextDue, fps, compatibility, delivered, resized, superseded, checks, timing, resources);
    if (!frames) throw std::runtime_error("No screen frames were recorded.");
    if (closed->load()) report("Capture source closed. Recording saved.");
    if (!compatibility) {
        // The free-threaded frame pool, session and device are agile. Transfer
        // the last references together. Neither callback refers to the stack.
        auto finishGraphics = [notification = std::move(notification), handler = std::move(handler),
            inbox = std::move(inbox), early = std::move(early), staging = std::move(staging), spare = std::move(spare),
            compact = std::move(compact), context = std::move(context), gpu = std::move(gpu),
            device = std::move(device), session = std::move(session), pool = std::move(pool),
            item = std::move(item)]() mutable {
            notification.revoke();
            handler.revoke();
            if (inbox) inbox->stop();
            closeCaptureObject(early);
            staging = nullptr; spare = nullptr;
            compact.reset();
            if (context) { context->ClearState(); context->Flush(); }
            closeCaptureObject(session);
            closeCaptureObject(pool);
            item = nullptr; context = nullptr; device = nullptr; gpu = nullptr;
        };
        if (!releaseAfterSave(std::move(finishGraphics)))
            report("Recording saved. Windows graphics cleanup is still pending.");
    }
}

// A private stop event and the editor process both bound the preview
// lifetime. This path has no microphone, writer, recording or project folder.
static int runPreview(wchar_t** args) {
    previewMap = args[2];
    if (!std::wstring_view(previewMap).starts_with(L"Local\\FoxRec-preview-")) return 2;
    winrt::handle parent(OpenProcess(SYNCHRONIZE, FALSE, std::stoul(args[3])));
    winrt::handle finished(OpenEventW(SYNCHRONIZE, FALSE, (previewMap + L"-stop").c_str()));
    if (!parent || !finished) return 2;
    cameraId = args[4];
    cameraHeight = _wtoi(args[5]);
    cameraFps = _wtoi(args[6]);
    if (cameraFps != 30 && cameraFps != 60) return 2;
    HANDLE ends[]{parent.get(), finished.get()};
    if (WaitForMultipleObjects(2, ends, FALSE, 0) != WAIT_TIMEOUT) return 0;
    std::thread camera([] { cameraTrack(0); cameraDone.store(true); });
    while (!cameraDone.load() && WaitForMultipleObjects(2, ends, FALSE, 40) == WAIT_TIMEOUT) {}
    stopping.store(true);
    camera.join();
    return previewDelivered.load() ? 0 : 1;
}

int wmain(int argc, wchar_t** argv) {
    bool devices = argc == 2 && std::wstring(argv[1]) == L"--devices";
    demoPreview = argc == 7 && std::wstring_view(argv[1]) == L"--demo-preview";
    previewOnly = demoPreview || (argc == 7 && std::wstring_view(argv[1]) == L"--camera-preview");
    if (!devices && !previewOnly && (argc < 10 || argc > 22)) return 2;
    if (!devices && !previewOnly) folder = argv[1];
    try {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        winrt::init_apartment();
        check_hresult(MFStartup(MF_VERSION));
        if (devices) { listDevices(); MFShutdown(); return 0; }
        if (previewOnly) { auto result = runPreview(argv); MFShutdown(); return result; }
        // Every take must start in a new folder. Never truncate existing footage.
        for (const auto name : {L"screen.mp4", L"pointer.csv", L"system.wav", L"mic.wav", L"camera.mp4", L"camera-recording.mp4",
                                L"mic-stats.json", L"system-stats.json", L"capture-stats.json"})
            if (fs::exists(folder / name)) throw std::runtime_error("This recording folder already contains media.");
        Target t;
        auto handle = std::stoull(argv[3]);
        auto kind = std::wstring(argv[2]);
        if (kind == L"window") t.window = reinterpret_cast<HWND>(handle);
        else if (kind == L"monitor" || kind == L"desktop") t.monitor = reinterpret_cast<HMONITOR>(handle);
        else if (kind == L"camera") cameraOnly = true;
        else return 2;
        t.x = _wtoi(argv[4]); t.y = _wtoi(argv[5]); t.width = _wtoi(argv[6]); t.height = _wtoi(argv[7]);
        auto rate = _wtoi(argv[8]);
        if (rate != 30 && rate != 60) throw std::runtime_error("Unsupported capture rate");
        winrt::handle parent;
        if (argc >= 11) {
            parent.attach(OpenProcess(SYNCHRONIZE, FALSE, std::stoul(argv[10])));
            if (!parent) throw std::runtime_error("Recording controller unavailable");
        }
        if (argc >= 12) renderId = argv[11];
        if (argc >= 13) micId = argv[12];
        if (argc >= 14) cameraId = argv[13];
        useHevc = argc >= 15 && std::wstring(argv[14]) == L"hevc";
        compactWindow = t.window && argc >= 16 && _wtoi(argv[15]);
        cameraFps = cameraOnly ? rate : 30;
        if (argc >= 17 && std::wstring_view(argv[16]).starts_with(L"Local\\FoxRec-preview-")) previewMap = argv[16];
        if (argc >= 18) liveStatus.connect(argv[17]);
        if (argc >= 19) cameraHeight = _wtoi(argv[18]);
        winrt::handle selectedApplication;
        if (argc >= 22) {
            const DWORD expected = std::stoul(argv[21]);
            DWORD observed{};
            if (!t.window || !(_wtoi(argv[9]) & 1) || !expected ||
                !GetWindowThreadProcessId(t.window, &observed) || observed != expected)
                throw std::runtime_error("Selected window has changed. Choose the window again.");
            selectedApplication.attach(OpenProcess(SYNCHRONIZE, FALSE, expected));
            if (!selectedApplication || WaitForSingleObject(selectedApplication.get(), 0) != WAIT_TIMEOUT ||
                !GetWindowThreadProcessId(t.window, &observed) || observed != expected)
                throw std::runtime_error("Selected window has changed. Choose the window again.");
            audioApplication = observed;
        }
        SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
        auto mode = argc >= 20 ? std::wstring_view(argv[19]) : std::wstring_view{};
        const bool halfSize = mode.ends_with(L"-half");
        if (halfSize) mode.remove_suffix(5);
        if (cameraOnly) recordCamera(_wtoi(argv[9]), parent.get());
        else record(t, rate, _wtoi(argv[9]), parent.get(), kind == L"desktop",
                    mode == L"source" || mode == L"source-cpu", argc >= 21 ? _wtoi(argv[20]) : 0,
                    mode != L"fixed-cpu" && mode != L"source-cpu", halfSize);
        SetThreadExecutionState(ES_CONTINUOUS);
        MFShutdown();
        return 0;
    } catch (winrt::hresult_error const& e) {
        if (!devices) report(winrt::to_string(e.message()) + " HRESULT " + std::to_string(e.code().value));
    } catch (std::exception const& e) { if (!devices) report(e.what()); }
    return 1;
}
