#pragma once
#include "media.h"
#include "status.h"
#include "source_clock.h"
#include "desktop_sample.h"
#include "raw_stream.h"
#include "planar.h"
#include "media_buffers.h"
#include <condition_variable>
#include <deque>
#include <exception>
#include <iomanip>

// Live software encoder for explicitly selected GDI capture and for WGC
// devices without a usable Media Foundation sink. Keep the recording clock,
// file layout, pause behavior and pointer CSV identical to the default path.
class SoftwareEncoder {
    winrt::handle input, process;
    struct PendingFrame {
        std::vector<BYTE> bytes;
        std::shared_ptr<BYTE> surface;
        long long pts{};
    };
    long long submitted{}, overwritten{};
    int width, height, rate;
    bool timed;
    long long endpoint = 0;
    std::mutex mutex;
    std::condition_variable ready;
    std::deque<PendingFrame> frames;
    std::vector<BYTE> spare;
    std::thread encoder;
    std::exception_ptr failure;
    bool closing = false, primed = false, drained = false;

    void pump() noexcept {
        try {
            // Flush only from the writer side. A synchronous PeekNamedPipe
            // on the child's read handle can block behind FFmpeg's first
            // blocking read on Windows, before any video frame exists.
            FlushFileBuffers(input.get());
            { std::lock_guard lock(mutex); primed = true; }
            ready.notify_all();
            std::vector<BYTE> yuv(size_t(width) * height * 3 / 2);
            long long previous = -1;
            auto emit = [&](long long first, long long end) {
                raw_stream::Buffer packet;
                if (timed) {
                    // GDI has no presentation timestamp. Its input PTS is a
                    // sampled 30/60 Hz tick. Encode the actual span between
                    // two surviving samples, including any overwritten slots.
                    auto index = [this](long long pts) { return (pts * rate + 5000000) / 10000000; };
                    auto start = index(first), stop = index(end);
                    if (start >= stop || stop > INT_MAX) throw std::runtime_error("Invalid timed screen sample");
                    packet = raw_stream::timedFrame(static_cast<int>(start), static_cast<int>(stop - start), rate, yuv.size());
                } else packet = raw_stream::frame(first, yuv.size());
                send(packet.data(), packet.size());
                send(yuv.data(), yuv.size());
                ++submitted;
            };
            for (;;) {
                PendingFrame next;
                {
                    std::unique_lock lock(mutex);
                    ready.wait(lock, [&] { return closing || !frames.empty(); });
                    if (frames.empty()) break;
                    next = std::move(frames.front()); frames.pop_front();
                }
                if (timed && previous >= 0) emit(previous, next.pts);
                planar::convert(next.surface ? next.surface.get() : next.bytes.data(), width, height, yuv.data());
                next.surface.reset();
                previous = next.pts;
                if (!timed) emit(previous, 0);
                std::lock_guard lock(mutex);
                spare = std::move(next.bytes);
            }
            if (timed && previous >= 0 && endpoint > previous) emit(previous, endpoint);
        } catch (...) {
            std::lock_guard lock(mutex);
            failure = std::current_exception();
        }
    }

    void send(const void* data, size_t size) {
        auto p = static_cast<const BYTE*>(data);
        while (size) {
            DWORD written = 0;
            if (!WriteFile(input.get(), p, static_cast<DWORD>(std::min<size_t>(size, 1 << 20)), &written, nullptr) || !written)
                throw std::runtime_error("Video encoder stopped. See encoder.log.");
            p += written; size -= written;
        }
    }
    static fs::path executable() {
        std::wstring name(32768, L'\0');
        const auto n = GetModuleFileNameW(nullptr, name.data(), DWORD(name.size()));
        if (!n || n >= name.size()) winrt::throw_last_error();
        name.resize(n);
        auto path = fs::path(name).parent_path() / L"tools" / L"ffmpeg.exe";
        if (!fs::is_regular_file(path)) throw std::runtime_error("Missing tools/ffmpeg.exe");
        return path;
    }
    void finish(bool check) {
        if (!process) return;
        if (encoder.joinable()) {
            { std::lock_guard lock(mutex); closing = true; }
            ready.notify_all();
            {
                std::unique_lock lock(mutex);
                if (!ready.wait_for(lock, 8s, [&] { return drained; })) {
                    // A stalled child must never keep an entire recording
                    // session alive. Closing its pipe releases WriteFile.
                    TerminateProcess(process.get(), 1);
                }
            }
            encoder.join();
        }
        input.close();
        winrt::handle child = std::move(process);
        if (WaitForSingleObject(child.get(), 12000) != WAIT_OBJECT_0) {
            TerminateProcess(child.get(), 1);
            WaitForSingleObject(child.get(), 1500);
            if (check) throw std::runtime_error("Video encoder finalization timed out.");
            return;
        }
        if (check && failure) std::rethrow_exception(failure);
        DWORD status = 1;
        if (check && (!GetExitCodeProcess(child.get(), &status) || status))
            throw std::runtime_error("Could not encode the recording. See encoder.log.");
    }
public:
    SoftwareEncoder(int w, int h, int fps, bool hevc, bool variable = false)
        : width(w), height(h), rate(fps), timed(variable) {
        auto app = executable();
        auto stream = raw_stream::header(w, h, fps, timed);
        auto target = fs::absolute(folder / L"screen.mp4");
        std::wstring command = L"\"" + app.wstring() + L"\" -nostdin -hide_banner -loglevel error -n "
            L"-probesize 32 -f matroska -i pipe:0 -an ";
        if (timed) {
            // A sparse desktop must still start a recoverable fragment
            // each second. A keyframe count alone would take up to 12 s.
            command += L"-enc_time_base:v 1:" + std::to_wstring(rate) +
                L" -video_track_timescale 60000 -force_key_frames \"expr:gte(t,n_forced*1)\" ";
        } else command += L"-vf fps=fps=" + std::to_wstring(rate) + L":start_time=0:round=near:eof_action=pass ";
        command += L"-fps_mode:v passthrough -pix_fmt yuv420p "
            L"-colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv -c:v ";
        if (hevc) {
            command += L"libx265 -tag:v hvc1 -x265-params log-level=error:pools=none:frame-threads=2";
            // In an open GOP a forced intra picture can be a non-random
            // access picture. That would delay the next moof on a still.
            if (timed) command += L":open-gop=0:min-keyint=1 -forced-idr 1";
            command += L" ";
        } else command += L"libx264 ";
        command += L"-preset ultrafast -tune zerolatency -g " + std::to_wstring(fps) +
            L" -bf 0 -b:v " + std::to_wstring(videoBitrate(w, h, fps, hevc, compactWindow)) +
            L" -movflags +frag_keyframe+empty_moov+default_base_moof \"" + target.wstring() + L"\"";
        SECURITY_ATTRIBUTES security{sizeof(SECURITY_ATTRIBUTES), nullptr, TRUE};
        winrt::handle readEnd;
        if (!CreatePipe(readEnd.put(), input.put(), &security, 1024 * 1024)) winrt::throw_last_error();
        if (!SetHandleInformation(input.get(), HANDLE_FLAG_INHERIT, 0)) winrt::throw_last_error();
        winrt::handle log(CreateFileW((folder / L"encoder.log").c_str(), GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, &security, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr));
        if (log.get() == INVALID_HANDLE_VALUE) { log.detach(); winrt::throw_last_error(); }
        STARTUPINFOW start{sizeof(STARTUPINFOW)};
        start.dwFlags = STARTF_USESTDHANDLES;
        start.hStdInput = readEnd.get();
        start.hStdOutput = start.hStdError = log.get();
        PROCESS_INFORMATION info{};
        if (!CreateProcessW(app.c_str(), command.data(), nullptr, nullptr, TRUE, CREATE_NO_WINDOW,
                            nullptr, app.parent_path().c_str(), &start, &info)) winrt::throw_last_error();
        process.attach(info.hProcess);
        CloseHandle(info.hThread);
        try {
            readEnd.close();
            send(stream.data(), stream.size());
            encoder = std::thread([this] {
                pump();
                { std::lock_guard lock(mutex); drained = true; }
                ready.notify_all();
            });
            std::unique_lock lock(mutex);
            if (!ready.wait_for(lock, 6s, [&] { return primed || drained; })) {
                TerminateProcess(process.get(), 1);
                throw std::runtime_error("Video encoder startup timed out.");
            }
            if (failure) std::rethrow_exception(failure);
            if (WaitForSingleObject(process.get(), 0) == WAIT_OBJECT_0)
                throw std::runtime_error("Could not start the video encoder. See encoder.log.");
        } catch (...) { readEnd.close(); finish(false); throw; }
    }
    void write(const BYTE* pixels, size_t bytes, long long pts, std::shared_ptr<BYTE> surface) {
        // Pipe writes and encoding must not block the capture clock or input
        // sampling. Keep a bounded queue, retaining the first and latest frame
        // on overload. The encoder uses their timestamps to fill any gaps.
        {
            std::lock_guard lock(mutex);
            if (failure) std::rethrow_exception(failure);
            if (frames.size() < 2) {
                frames.emplace_back();
                frames.back().bytes.swap(spare);
            } else ++overwritten;
            auto& frame = frames.back();
            frame.pts = pts;
            frame.surface = std::move(surface);
            if (!frame.surface) frame.bytes.assign(pixels, pixels + bytes);
        }
        ready.notify_one();
    }
    long long dropped() const noexcept { return overwritten; } // capture thread only
    long long close(long long end) { endpoint = end; finish(true); return submitted; }
    ~SoftwareEncoder() { finish(false); }
};

class ScreenOutput {
    std::unique_ptr<Movie> movie;
    std::unique_ptr<SoftwareEncoder> software;
    MediaBuffers buffers;
    // Keep the last complete WGC image alive for a static source. Samples
    // handed to the sink can outlive WriteSample. Never overwrite a published
    // image, even when the next update has the same dimensions.
    com_ptr<IMFMediaBuffer> image;
    std::vector<BYTE> fallback;
    bool nv12 = false;
    bool adaptive = false;
    com_ptr<IMFMediaBuffer> pending;
    std::shared_ptr<BYTE> lastDesktop;
    size_t desktopBytes{};
    int selectedWidth, selectedHeight, encodedWidth, encodedHeight;
    SourceClock sourceClock;
    long long same = 0, gpuFrames = 0;

    void submit(IMFMediaBuffer* buffer, long long pts, long long duration) {
        com_ptr<IMFSample> sample;
        check_hresult(MFCreateSample(sample.put()));
        check_hresult(sample->AddBuffer(buffer));
        const auto start = SourceClock::muxTime(pts);
        const auto end = SourceClock::muxTime(pts + duration);
        movie->write(sample.get(), start, end - start);
    }
public:
    ScreenOutput(int w, int h, int fps, bool compatibility, bool followSource = false, int inputW = 0, int inputH = 0)
        : selectedWidth(inputW ? inputW : w), selectedHeight(inputH ? inputH : h), encodedWidth(w), encodedHeight(h) {
        if (!compatibility) {
            try {
                movie = openMovie(folder / L"screen.mp4", w, h, fps, MFVideoFormat_NV12, true, true);
                nv12 = true;
                adaptive = followSource;
                return;
            } catch (const winrt::hresult_error&) {
                std::error_code ec;
                fs::remove(folder / L"screen.mp4", ec);
                report("NV12 input unavailable. Trying RGB32.");
            }
            try {
                movie = openMovie(folder / L"screen.mp4", w, h, fps, MFVideoFormat_RGB32, true);
                return;
            } catch (const winrt::hresult_error&) {
                std::error_code ec;
                fs::remove(folder / L"screen.mp4", ec);
                report("Windows video encoder unavailable. Recording with software encoding.");
            }
        }
        adaptive = compatibility && followSource;
        desktopBytes = size_t(w) * h * 4;
        software = std::make_unique<SoftwareEncoder>(w, h, fps, useHevc, adaptive);
    }

    bool acceptsNV12() const noexcept { return nv12; }
    bool update(const FrameLayout& layout, const BYTE* pixels, size_t pitch, bool compact = false) {
        const bool original = layout.srcW == layout.width && layout.srcH == layout.height;
        const bool halved = layout.srcW == layout.width * 2 && layout.srcH == layout.height * 2;
        if (compact && (!nv12 || (!original && !halved) || pitch < size_t(layout.width)))
            throw std::runtime_error("Invalid GPU conversion dimensions");
        const auto area = static_cast<DWORD>(layout.width * layout.height);
        const auto bytes = nv12 ? area * 3 / 2 : area * 4;
        bool paired = !compact && halved && nv12;
        if (paired) fallback.resize(layout.width * 8);
        else if (!compact && (software || (nv12 && !original))) {
            fallback.resize(area * 4);
            layout.copy(fallback.data(), pixels, pitch);
            if (software) return true;
            pixels = fallback.data();
            pitch = layout.width * 4;
        }
        auto buffer = buffers.acquire(bytes);
        BYTE* dest = nullptr;
        check_hresult(buffer->Lock(&dest, nullptr, nullptr));
        if (compact) {
            ++gpuFrames;
            if (pitch == size_t(layout.width)) std::memcpy(dest, pixels, bytes);
            else for (int row = 0; row < layout.height * 3 / 2; ++row)
                std::memcpy(dest + size_t(row) * layout.width, pixels + size_t(row) * pitch, layout.width);
        }
        else if (nv12) planar::convert<true>(pixels, layout.width, layout.height, dest, pitch, paired ? fallback.data() : nullptr);
        else layout.copy(dest, pixels, pitch);
        bool identical = false;
        if (adaptive && pending) {
            BYTE* prior = nullptr;
            if (SUCCEEDED(pending->Lock(&prior, nullptr, nullptr))) {
                identical = std::memcmp(prior, dest, bytes) == 0;
                check_hresult(pending->Unlock());
            }
        }
        check_hresult(buffer->Unlock());
        if (identical) { ++same; return false; }
        check_hresult(buffer->SetCurrentLength(bytes));
        image = std::move(buffer);
        return true;
    }
    void write(std::shared_ptr<BYTE> surface, long long pts, long long duration, bool changed = true, long long source = -1) {
        if (software) {
            if (adaptive) {
                if (!surface) throw std::runtime_error("Missing desktop image");
                bool different = !lastDesktop || std::memcmp(surface.get(), lastDesktop.get(), desktopBytes) != 0;
                if (!different) ++same;
                if (!sourceClock.advance(different, pts, duration, pts)) return;
                // Retain the *last queued* DIB, never a second independent
                // copy. acquire() cannot recycle it until both owners release.
                lastDesktop = surface;
            }
            software->write(fallback.data(), fallback.size(), pts, std::move(surface));
            return;
        }
        const auto previous = sourceClock.last;
        if (adaptive) {
            if (!sourceClock.advance(changed, pts, duration, source)) return;
        } else {
            // Keep a fixed grid, including when a slow driver misses ticks.
            // The fragmented MP4 writer can shorten the track if a sample
            // ends before the next timestamp. Hold its buffer for one sample
            // to supply the exact duration without manufacturing images.
            sourceClock.last = pts;
        }
        if (pending) submit(pending.get(), previous, sourceClock.last - previous);
        pending = image;
    }
    bool followsSource() const noexcept { return adaptive; }
    long long identical() const noexcept { return same; }
    long long checkpoints() const noexcept { return sourceClock.checkpoints; }
    long long accepted(long long sampled) const noexcept { return (adaptive ? sourceClock.admitted : sampled) - dropped(); }
    long long dropped() const noexcept { return software ? software->dropped() : 0; }
    void close(long long samples, long long ticks, int fps, bool desktop, long long delivered, long long resized, long long superseded,
               const desktop_sample::Statistics& checks, const CaptureTiming& timing = {}, const CaptureResources& load = {}) {
        if (pending) {
            submit(pending.get(), sourceClock.last, ticks - sourceClock.last);
            pending = nullptr;
        }
        if (movie) movie->close(samples > 0);
        auto submitted = software && samples ? software->close(ticks) : accepted(samples);
        if (software && samples && submitted != accepted(samples)) throw std::runtime_error("Unaccounted screen samples");
        if (samples) std::ofstream(folder / L"capture-stats.json")
            << "{\"source\":\"" << (desktop ? "gdi" : "wgc")
            << "\",\"writer\":\"" << (software ? "ffmpeg" : "media-foundation")
            << "\",\"pixelFormat\":\"" << (software ? "i420" : nv12 ? "nv12" : "rgb32")
            << "\",\"timing\":\"" << (adaptive ? "source" : "fixed")
            << "\",\"targetFps\":" << fps << ",\"samples\":" << samples
            << ",\"inputWidth\":" << selectedWidth << ",\"inputHeight\":" << selectedHeight
            << ",\"outputWidth\":" << encodedWidth << ",\"outputHeight\":" << encodedHeight
            << ",\"identical\":" << same << ",\"checkpoints\":" << sourceClock.checkpoints
            << ",\"adjustedTimes\":" << sourceClock.adjusted << ",\"omitted\":" << (adaptive ? samples - sourceClock.admitted : 0)
            << ",\"updated\":" << (desktop ? samples : delivered) << ",\"resizes\":" << resized
            << ",\"superseded\":" << superseded
            << ",\"buffersAllocated\":" << buffers.allocated << ",\"buffersReused\":" << buffers.reused
            << ",\"desktopRetries\":" << checks.retries << ",\"desktopChangedOnRetry\":" << checks.changed
            << ",\"desktopSettling\":" << checks.settling << ",\"desktopChangedOnSettle\":" << checks.settledChanges
            << ",\"prefetched\":" << timing.prefetched << ",\"overlapped\":" << timing.overlapped
            << ",\"lateArrivals\":" << timing.lateArrivals << ",\"held\":" << timing.held
            << ",\"longestHold\":" << timing.longestHold << ",\"missed\":" << timing.missed
            << ",\"mapped\":" << timing.readback.count
            << ",\"gpuConverted\":" << gpuFrames
            << ",\"gpuTrialMs\":" << timing.color.gpu / 1e4 << ",\"cpuTrialMs\":" << timing.color.cpu / 1e4
            << ",\"gpuFallback\":" << (timing.color.fallback ? "true" : "false")
            << ",\"readbackMs\":" << timing.readback.meanMs() << ",\"readbackP95Ms\":" << timing.readback.p95Ms()
            << ",\"convertMs\":" << timing.conversion.meanMs() << ",\"convertP95Ms\":" << timing.conversion.p95Ms()
            << ",\"slowWrites\":" << timing.slowWrites << ",\"maxWriteMs\":" << timing.maxWrite / 1e4
            << ",\"writerDropped\":" << dropped() << ",\"resourceSamples\":" << load.count
            << ",\"cpuPeak\":" << load.cpuPeak / 10. << ",\"systemCpuPeak\":" << load.systemPeak / 10.
            << ",\"peakMiB\":" << load.memoryPeak
            << ",\"submitted\":" << submitted << ",\"seconds\":" << std::fixed << std::setprecision(7) << ticks / 1e7 << "}\n";
    }
};

// SRCCOPY is intentionally limited to the selected monitor or crop. This
// backend is never used when a single window is the intended source.
class DesktopCopy {
    HDC screen{}, memory{};
    desktop_sample::Continuity continuity;
    struct Surface {
        HBITMAP bitmap;
        std::shared_ptr<BYTE> pixels;
    };
    std::vector<Surface> buffers;
    std::vector<std::shared_ptr<BYTE>> reduced;
    Surface& acquire(int w, int h) {
        // The encoder can own one active frame and two queued frames. Retain
        // ownership of each DIB until the last pipe write completes.
        for (auto& item : buffers) if (item.pixels.use_count() == 1) return item;
        if (buffers.size() >= 4) throw std::runtime_error("No free capture surface.");
        BITMAPINFO info{};
        info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = w; info.bmiHeader.biHeight = -h;
        info.bmiHeader.biPlanes = 1; info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = BI_RGB;
        void* bytes = nullptr;
        auto bitmap = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bytes, nullptr, 0);
        if (!bitmap) throw std::runtime_error("Cannot allocate desktop capture surface.");
        buffers.push_back({bitmap, std::shared_ptr<BYTE>(static_cast<BYTE*>(bytes), [bitmap](BYTE*) { DeleteObject(bitmap); })});
        return buffers.back();
    }
public:
    DesktopCopy() {
        screen = GetDC(nullptr);
        if (screen) memory = CreateCompatibleDC(screen);
        if (!memory) {
            if (screen) ReleaseDC(nullptr, screen);
            throw std::runtime_error("Cannot initialize Windows desktop capture.");
        }
    }
    std::shared_ptr<BYTE> capture(int x, int y, const FrameLayout& layout, desktop_sample::Statistics& checks) {
        const int w = layout.srcW, h = layout.srcH;
        auto& surface = acquire(w, h);
        auto old = SelectObject(memory, surface.bitmap);
        if (!old || old == HGDI_ERROR) throw std::runtime_error("Cannot select capture surface.");
        int copies = 0;
        bool ok = continuity.read(surface.pixels.get(), w, h, checks, [&] {
            // Only synchronize if two consecutive copies both have a
            // suspicious edge against the previous picture. Most captures
            // need a single BitBlt and never wait for an extra refresh.
            if (++copies == 3) DwmFlush();
            return BitBlt(memory, 0, 0, w, h, screen, x, y, SRCCOPY) && GdiFlush();
        });
        SelectObject(memory, old);
        if (!ok) throw std::runtime_error("Desktop copy failed. Check the selected monitor.");
        if (layout.width != w || layout.height != h) {
            // The monitor dimensions stay fixed until this DesktopCopy is
            // released. Keep only one full DIB, and lend reduced pictures
            // to the encoder with the same lifetime rules as full captures.
            size_t i = 0;
            while (i < reduced.size() && reduced[i].use_count() != 1) ++i;
            if (i == reduced.size()) {
                if (i >= 4) throw std::runtime_error("No free reduced capture surface.");
                reduced.emplace_back(new BYTE[size_t(layout.width) * layout.height * 4], std::default_delete<BYTE[]>());
            }
            layout.copy(reduced[i].get(), surface.pixels.get(), size_t(w) * 4);
            return reduced[i];
        }
        return surface.pixels;
    }
    ~DesktopCopy() { DeleteDC(memory); ReleaseDC(nullptr, screen); }
};
