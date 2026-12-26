#include "media.h"
#include "camera_modes.h"
#include "camera_output.h"
#include "media_buffers.h"
#include "status.h"
#include "audio_clock.h"
#include "process_audio.h"
#include <avrt.h>
#include <audiopolicy.h>
#include <cstring>
#include <cwctype>
#include <propsys.h>
#include <mferror.h>
#include <iomanip>

namespace {
struct Cameras {
    IMFActivate** list{};
    UINT32 count{};
    Cameras() {
        com_ptr<IMFAttributes> attr;
        check_hresult(MFCreateAttributes(attr.put(), 1));
        check_hresult(attr->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID));
        check_hresult(MFEnumDeviceSources(attr.get(), &list, &count));
    }
    ~Cameras() {
        for (UINT32 i = 0; i < count; ++i) list[i]->Release();
        CoTaskMemFree(list);
    }
    static std::wstring field(IMFActivate* device, const GUID& key) {
        WCHAR* value = nullptr;
        UINT32 n = 0;
        if (FAILED(device->GetAllocatedString(key, &value, &n))) return {};
        std::wstring text(value, n);
        CoTaskMemFree(value);
        return text;
    }
    static std::wstring id(IMFActivate* d) { return field(d, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK); }
    static std::wstring name(IMFActivate* d) { return field(d, MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME); }
    com_ptr<IMFActivate> select() {
        com_ptr<IMFActivate> result;
        for (UINT32 i = 0; i < count; i++) {
            if (!cameraId.empty()) {
                if (_wcsicmp(id(list[i]).c_str(), cameraId.c_str()) == 0) { result.copy_from(list[i]); break; }
                continue;
            }
            if (!result) result.copy_from(list[i]);
            auto label = name(list[i]);
            std::transform(label.begin(), label.end(), label.begin(), [](wchar_t c) { return wchar_t(std::towlower(c)); });
            if (label.find(L"infrared") == std::wstring::npos && label.find(L" ir") == std::wstring::npos &&
                !label.starts_with(L"ir ")) { result.copy_from(list[i]); break; }
        }
        if (!result) throw std::runtime_error("Selected camera unavailable");
        return result;
    }
};

void emit(const char* kind, const std::wstring& id, std::wstring name) {
    if (id.empty() || id.find_first_of(L"\r\n\t") != std::wstring::npos) return;
    for (auto& ch : name) if (ch == L'\t' || ch == L'\r' || ch == L'\n') ch = L' ';
    std::cout << kind << '\t' << winrt::to_string(id) << '\t' << winrt::to_string(name) << '\n';
}

void listAudio(bool system) {
    auto enumerator = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
    com_ptr<IMMDeviceCollection> devices;
    check_hresult(enumerator->EnumAudioEndpoints(system ? eRender : eCapture, DEVICE_STATE_ACTIVE, devices.put()));
    UINT count = 0;
    check_hresult(devices->GetCount(&count));
    constexpr PROPERTYKEY friendlyName{{0xa45c254e, 0xdf1c, 0x4efd, {0x80,0x20,0x67,0xd1,0x46,0xa8,0x50,0xe0}}, 14};
    for (UINT i = 0; i < count; i++) {
        com_ptr<IMMDevice> dev;
        com_ptr<IPropertyStore> props;
        LPWSTR id = nullptr;
        if (FAILED(devices->Item(i, dev.put())) || FAILED(dev->OpenPropertyStore(STGM_READ, props.put())) ||
            FAILED(dev->GetId(&id))) continue;
        PROPVARIANT name{};
        if (SUCCEEDED(props->GetValue(friendlyName, &name)) && name.vt == VT_LPWSTR && name.pwszVal)
            emit(system ? "system" : "mic", id, name.pwszVal);
        PropVariantClear(&name);
        CoTaskMemFree(id);
    }
}
}

void listDevices() {
    // Enumeration opens no media streams and never prompts for a live preview.
    for (bool system : {true, false}) try { listAudio(system); } catch (...) {}
    try {
        Cameras devices;
        for (UINT32 i = 0; i < devices.count; ++i)
            emit("camera", Cameras::id(devices.list[i]), Cameras::name(devices.list[i]));
    } catch (...) {}
}

// Leave the priority policy to Windows. On machines where MMCSS is
// unavailable audio still works at the normal thread priority.
struct AudioScheduling {
    DWORD task{};
    HANDLE handle = AvSetMmThreadCharacteristicsW(L"Audio", &task);
    ~AudioScheduling() { if (handle) AvRevertMmThreadCharacteristics(handle); }
};

// Ask only for playback activity, before starting the loopback client.
// Session names, process identities and audio contents are never queried.
// If the driver does not expose session state, prefer waiting for data.
static bool idleOutput(IMMDevice* device) noexcept {
    com_ptr<IAudioSessionManager2> manager;
    if (FAILED(device->Activate(__uuidof(IAudioSessionManager2), CLSCTX_ALL, nullptr, manager.put_void())) || !manager)
        return false;
    com_ptr<IAudioSessionEnumerator> sessions;
    if (FAILED(manager->GetSessionEnumerator(sessions.put())) || !sessions) return false;
    int count{};
    if (FAILED(sessions->GetCount(&count)) || count < 0) return false;
    for (int i = 0; i < count; i++) {
        com_ptr<IAudioSessionControl> session;
        AudioSessionState state{};
        if (FAILED(sessions->GetSession(i, session.put())) || !session ||
            FAILED(session->GetState(&state)) || state == AudioSessionStateActive) return false;
    }
    return true;
}

struct AudioHealth {
    uint64_t packets{}, supplied{}, silent{}, zero{}, padded{}, trimmed{}, resets{}, timestampErrors{};
    uint32_t capacity{};
    long long last{}, maxGap{}, firstWait{-1};
    uint64_t leadingPadding{};
    bool events{}, mmcss{}, warmupExpired{};
    void write(const std::string& label, uint64_t output) const noexcept {
        // Counters only. A silent device and a capture interruption are
        // different, especially for idle system loopback.
        try {
            std::ofstream file(folder / (label + "-stats.json"));
            file << "{\"rate\":48000,\"packets\":" << packets << ",\"inputFrames\":" << supplied
                 << ",\"scope\":\"" << (label == "mic" ? "microphone" : audioApplication ? "application" : "device") << "\""
                 << ",\"silentFrames\":" << silent << ",\"deviceZeroFrames\":" << zero
                 << ",\"insertedFrames\":" << padded << ",\"discardedFrames\":" << trimmed
                 << ",\"discontinuities\":" << resets << ",\"timestampErrors\":" << timestampErrors
                 << ",\"firstPacketMs\":" << (firstWait < 0 ? -1. : firstWait / 10000.)
                 << ",\"leadingPaddingFrames\":" << leadingPadding << ",\"warmupExpired\":" << (warmupExpired ? "true" : "false")
                 << ",\"maxPacketGapMs\":" << maxGap / 10000. << ",\"outputFrames\":" << output
                 << ",\"bufferFrames\":" << capacity << ",\"events\":" << (events ? "true" : "false")
                 << ",\"mmcss\":" << (mmcss ? "true" : "false") << "}\n";
        } catch (...) {}
    }
};

struct Wave {
    fs::path name;
    std::fstream file;
    uint64_t bytes{};
    Wave(fs::path path) : name(path), file(path, std::ios::in | std::ios::out | std::ios::binary | std::ios::trunc) {
        file.exceptions(std::ios::badbit | std::ios::failbit);
        // Reserve ds64 in a JUNK chunk. Short captures are ordinary RIFF WAVs.
        file.write("RIFF", 4); number(72, 4); file.write("WAVEJUNK", 8); number(28, 4);
        char reserved[28]{};
        file.write(reserved, 28);
        file.write("fmt ", 4); number(16, 4);
        number(1, 2); number(2, 2); number(48000, 4); number(192000, 4); number(4, 2); number(16, 2);
        file.write("data", 4); number(0, 4);
    }
    void number(uint64_t v, int n) { file.write(reinterpret_cast<char*>(&v), n); }
    void append(const char* data, uint64_t frames) {
        static const char silence[16384]{};
        while (frames) {
            auto n = std::min<uint64_t>(frames, 4096);
            file.write(data ? data : silence, n * 4);
            if (data) data += n * 4;
            bytes += n * 4;
            frames -= n;
        }
    }
    void header() {
        bool large = bytes + 72 >= 0xffffffffULL;
        file.seekp(0);
        file.write(large ? "RF64" : "RIFF", 4);
        number(large ? 0xffffffff : bytes + 72, 4);
        if (large) {
            file.seekp(12); file.write("ds64", 4); number(28, 4);
            number(bytes + 72, 8); number(bytes, 8); number(bytes / 4, 8); number(0, 4);
        }
        file.seekp(76); number(large ? 0xffffffff : bytes, 4);
        file.seekp(0, std::ios::end);
        file.flush();
    }
    void finish(std::int64_t samples) {
        auto length = static_cast<std::uint64_t>(std::max<std::int64_t>(0, samples));
        // The last packet may cross the stop boundary. Close first so a
        // Windows file handle cannot block trimming the excess sample tail.
        bool trim = length < bytes / 4;
        if (trim) bytes = length * 4;
        else if (length > bytes / 4) append(nullptr, length - bytes / 4);
        header();
        file.close();
        if (trim) fs::resize_file(name, 80 + bytes);
    }
    ~Wave() { try { if (file.is_open()) header(); } catch (...) {} }
};

void audioTrack(bool loopback) {
    bool signalled = false;
    auto ready = [&] { if (!signalled) { ++audioReady; signalled = true; } };
    std::string label = loopback ? "system" : "mic";
    try {
        winrt::init_apartment();
        AudioScheduling scheduling;
        AudioHealth health;
        health.mmcss = scheduling.handle != nullptr;
        std::unique_ptr<Wave> wave;
        bool scoped = loopback && audioApplication != 0;
        com_ptr<IMMDeviceEnumerator> devices;
        if (!scoped) devices = winrt::create_instance<IMMDeviceEnumerator>(__uuidof(MMDeviceEnumerator));
        std::wstring id = loopback ? renderId : micId;
        uint64_t last = 0;
        int failures = 0;
        while (!stopping) {
            try {
                com_ptr<IMMDevice> dev;
                if (!scoped && id.empty()) {
                    check_hresult(devices->GetDefaultAudioEndpoint(loopback ? eRender : eCapture, eConsole, dev.put()));
                    // On disconnect never silently switch to a different microphone.
                    LPWSTR current = nullptr;
                    check_hresult(dev->GetId(&current));
                    id = current;
                    CoTaskMemFree(current);
                } else if (!scoped) check_hresult(devices->GetDevice(id.c_str(), dev.put()));
                winrt::handle available{CreateEventW(nullptr, FALSE, FALSE, nullptr)};
                com_ptr<IAudioClient> client;
                WAVEFORMATEX format{WAVE_FORMAT_PCM, 2, 48000, 192000, 4, 16, 0};
                DWORD flags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM;
                if (!scoped) flags |= AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                if (loopback) flags |= AUDCLNT_STREAMFLAGS_LOOPBACK;
                auto open = [&](DWORD mode, REFERENCE_TIME buffer) {
                    client = nullptr;
                    if (scoped) client = application_audio::activate(audioApplication);
                    else {
                        auto hr = dev->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, client.put_void());
                        if (FAILED(hr)) return hr;
                    }
                    return client->Initialize(AUDCLNT_SHAREMODE_SHARED, flags | mode, buffer, 0, &format, nullptr);
                };
                // Keep 500 ms of endpoint headroom for CPU and disk stalls.
                // Notifications still deliver each packet as soon as it arrives.
                health.events = available && SUCCEEDED(open(AUDCLNT_STREAMFLAGS_EVENTCALLBACK, 5000000)) &&
                    SUCCEEDED(client->SetEventHandle(available.get()));
                if (!health.events && FAILED(open(0, 5000000))) check_hresult(open(0, 1000000));
                UINT32 capacity{};
                if (SUCCEEDED(client->GetBufferSize(&capacity))) health.capacity = capacity;
                com_ptr<IAudioCaptureClient> input;
                check_hresult(client->GetService(__uuidof(IAudioCaptureClient), input.put_void()));
                const bool idle = !signalled && loopback && (scoped || idleOutput(dev.get()));
                check_hresult(client->Start());
                const auto started = clock100();
                if (!wave) wave = std::make_unique<Wave>(folder / (label + ".wav"));
                if (scoped) applicationReady.store(true);
                if (failures) report(label + ": device reconnected.");
                AudioClock clock;
                PeakMeter meter;
                std::vector<std::int16_t> adjusted;
                std::vector<char> packet;
                // A successful Start does not mean the first audio packet has
                // arrived. Let the microphone warm up before the screen clock
                // starts. A quiet loopback device may send no packets at all.
                while (!stopping) {
                    UINT32 size = 0;
                    check_hresult(input->GetNextPacketSize(&size));
                    if (!size) {
                        if (!signalled && AudioWarmup::expired(clock100() - started, idle)) {
                            health.warmupExpired = true;
                            ready();
                        }
                        if (health.events) WaitForSingleObject(available.get(), 15);
                        else Sleep(5);
                        continue;
                    }
                    BYTE* data;
                    UINT32 count; DWORD status; UINT64 device, qpc;
                    auto result = input->GetBuffer(&data, &count, &status, &device, &qpc);
                    if (result == AUDCLNT_S_BUFFER_EMPTY) continue;
                    check_hresult(result);
                    if (count && health.firstWait < 0) health.firstWait = clock100() - started;
                    if (count && !signalled) ready();
                    const auto epoch = audioEpoch.load();
                    if (!epoch || paused.load() || !count) {
                        health.last = 0;
                        check_hresult(input->ReleaseBuffer(count));
                        continue;
                    }
                    failures = 0;
                    auto now = clock100();
                    auto start = static_cast<long long>(qpc);
                    if ((status & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) || start <= 0 || start > now + 10000000) {
                        ++health.timestampErrors;
                        start = now - count * 10000000LL / 48000;
                    }
                    const auto pause = pausedTotal100.load();
                    const auto target = (start - epoch - pause) * 48000 / 10000000;
                    const auto alignment = clock.align(target, static_cast<long long>(wave->bytes / 4), count, device,
                        pause, (status & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0);
                    // Copy before writing to disk. WASAPI must be able to
                    // recycle the packet even if storage or resampling stalls.
                    const bool silent = (status & AUDCLNT_BUFFERFLAGS_SILENT) || !data;
                    if (!silent && alignment.input) {
                        packet.resize(static_cast<size_t>(alignment.input) * 4);
                        std::memcpy(packet.data(), data + alignment.skip * 4, packet.size());
                    }
                    check_hresult(input->ReleaseBuffer(count));
                    ++health.packets;
                    if (health.last) health.maxGap = std::max(health.maxGap, now - health.last);
                    health.last = now;
                    health.resets += (status & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0;
                    health.supplied += alignment.input;
                    if (wave->bytes == 0) health.leadingPadding += alignment.silence;
                    health.padded += alignment.silence;
                    health.trimmed += alignment.skip;
                    if (silent) health.silent += alignment.input;
                    else for (size_t i = 0; i < alignment.input; ++i) {
                        std::uint32_t pair;
                        std::memcpy(&pair, packet.data() + i * 4, 4);
                        health.zero += pair == 0;
                    }
                    meter.submit(loopback, silent ? nullptr : packet.data(), alignment.input, now);
                    if (alignment.silence) wave->append(nullptr, alignment.silence);
                    if (alignment.output) wave->append(silent ? nullptr : stretchStereo(packet.data(),
                        alignment.input, alignment.output, adjusted), alignment.output);
                    if (wave->bytes - last >= 192000) { wave->header(); last = wave->bytes; }
                }
                client->Stop();
            } catch (const winrt::hresult_error& e) {
                if (stopping) break;
                if (!wave || ++failures > 12) throw;
                if (failures == 1) report(label + ": device interrupted, reconnecting. " + winrt::to_string(e.message()));
                Sleep(250);
            }
        }
        if (auto epoch = audioEpoch.load(); wave && epoch) {
            auto target = (endTime100.load() - epoch - pausedTotal100.load()) * 48000 / 10000000;
            auto tail = target - static_cast<long long>(wave->bytes / 4);
            if (tail > 0) health.padded += tail;
            else health.trimmed += -tail;
            wave->finish(target);
            health.write(label, wave->bytes / 4);
        }
    } catch (winrt::hresult_error const& e) { report(label + ": " + winrt::to_string(e.message())); }
    catch (std::exception const& e) { report(label + ": " + e.what()); }
    ready();
}

struct CameraCallback final : IMFSourceReaderCallback {
    std::atomic<ULONG> refs{1};
    std::mutex mtx;
    HANDLE readyEvent;
    HRESULT status{S_OK};
    DWORD flags{0};
    LONGLONG timestamp{0};
    com_ptr<IMFSample> sample;
    bool hasResult{false};

    CameraCallback() : readyEvent(CreateEventW(nullptr, FALSE, FALSE, nullptr)) {}
    ~CameraCallback() { if (readyEvent) CloseHandle(readyEvent); }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IMFSourceReaderCallback)) {
            *ppv = static_cast<IMFSourceReaderCallback*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++refs; }
    STDMETHODIMP_(ULONG) Release() override {
        ULONG n = --refs;
        if (n == 0) delete this;
        return n;
    }
    STDMETHODIMP OnReadSample(HRESULT hrStatus, DWORD, DWORD dwStreamFlags, LONGLONG llTimestamp, IMFSample* pSample) override {
        {
            std::lock_guard lock(mtx);
            status = hrStatus;
            flags = dwStreamFlags;
            timestamp = llTimestamp;
            sample.copy_from(pSample);
            hasResult = true;
        }
        if (readyEvent) SetEvent(readyEvent);
        return S_OK;
    }
    STDMETHODIMP OnFlush(DWORD) override { return S_OK; }
    STDMETHODIMP OnEvent(DWORD, IMFMediaEvent*) override { return S_OK; }
};

struct PreviewWriter {
    struct View { volatile LONG serial; int width, height, sourceSize; BYTE pixels[320 * 240 * 4]; };
    winrt::handle mapping;
    View* view{};
    long long last{};
    PreviewWriter() {
        if (previewMap.empty()) return;
        mapping.attach(OpenFileMappingW(FILE_MAP_WRITE, FALSE, previewMap.c_str()));
        if (mapping) view = static_cast<View*>(MapViewOfFile(mapping.get(), FILE_MAP_WRITE, 0, 0, sizeof(View)));
    }
    ~PreviewWriter() { if (view) UnmapViewOfFile(view); }
    void publish(const BYTE* bytes, DWORD length, int width, int height, long long now) {
        if (!view || now - last < 666666 || width < 2 || height < 2) return;
        double scale = std::min(320. / width, 240. / height);
        LONG w = std::clamp(LONG(std::round(width * scale)), 1L, 320L);
        LONG h = std::clamp(LONG(std::round(height * scale)), 1L, 240L);
        InterlockedIncrement(&view->serial);
        if (cameraThumbnail(bytes, length, width, height, view->pixels, w, h)) {
            view->width = w; view->height = h;
            view->sourceSize = (width << 16) | height;
            if (previewOnly) previewDelivered.store(true);
        }
        InterlockedIncrement(&view->serial);
        last = now;
    }
};

// A two-dimensional media buffer can have a larger pitch than its width.
// Normalize it while the camera owns the sample and pass only independent,
// tightly packed NV12 buffers to the writer and preview.
struct CameraPicture {
    MediaBuffers buffers;
    UINT32 width{}, height{}, stride{}, left{}, top{}, visibleW{}, visibleH{};
    bool yuy2{};
    std::vector<BYTE> packed, storage;
    void format(IMFMediaType* type) {
        UINT32 w, h; GUID subtype{};
        check_hresult(MFGetAttributeSize(type, MF_MT_FRAME_SIZE, &w, &h));
        check_hresult(type->GetGUID(MF_MT_SUBTYPE, &subtype));
        if (w < 2 || h < 2 || (w & 1) || (h & 1) || w > 8192 || h > 8192 ||
            (subtype != MFVideoFormat_NV12 && subtype != MFVideoFormat_YUY2))
            throw std::runtime_error("Unsupported camera format");
        width = w; height = h; yuy2 = subtype == MFVideoFormat_YUY2;
        left = top = 0; visibleW = w; visibleH = h;
        // The first decoded frame can announce padded storage. Only a
        // change in the visible picture should end a recording.
        for (const auto& key : {MF_MT_MINIMUM_DISPLAY_APERTURE, MF_MT_GEOMETRIC_APERTURE}) {
            MFVideoArea area{};
            UINT32 size{};
            if (FAILED(type->GetBlob(key, reinterpret_cast<UINT8*>(&area), sizeof(area), &size)) || size != sizeof(area)) continue;
            int x = area.OffsetX.value, y = area.OffsetY.value, a = area.Area.cx, b = area.Area.cy;
            if (x < 0 || y < 0 || a < 2 || b < 2 || a > int(w) || b > int(h) ||
                x > int(w) - a || y > int(h) - b || ((x | y | a | b) & 1) || area.OffsetX.fract || area.OffsetY.fract) continue;
            left = x; top = y; visibleW = a; visibleH = b;
            if (a < int(w) || b < int(h)) break;
        }
        if (demoPreview) report("Decoded surface " + std::to_string(w) + "x" + std::to_string(h) +
            " visible " + std::to_string(visibleW) + "x" + std::to_string(visibleH));
        if (FAILED(type->GetUINT32(MF_MT_DEFAULT_STRIDE, &stride)) || stride > 65536)
            stride = w * (yuy2 ? 2 : 1);
    }
    HRESULT read(IMFMediaBuffer* buf, BYTE* output, DWORD size) {
        const DWORD pitch = width * (yuy2 ? 2 : 1);
        auto plane = com_ptr<IMF2DBuffer>{};
        if (SUCCEEDED(buf->QueryInterface(__uuidof(IMF2DBuffer), plane.put_void()))) {
            DWORD count = 0;
            if (SUCCEEDED(plane->GetContiguousLength(&count)) && count == (yuy2 ? width * height * 2 : size)) {
                if (yuy2) packed.resize(count);
                HRESULT hr = plane->ContiguousCopyTo(yuy2 ? packed.data() : output, count);
                if (SUCCEEDED(hr)) {
                    if (!yuy2 || cameraNV12(packed.data(), count, width, height, pitch, true, output, size)) return S_OK;
                    return MF_E_INVALIDMEDIATYPE;
                }
            }
        }
        BYTE* bytes = nullptr; DWORD count = 0;
        HRESULT hr = buf->Lock(&bytes, nullptr, &count);
        if (FAILED(hr)) return hr;
        const DWORD rows = yuy2 ? height : height + height / 2;
        DWORD actual = pitch;
        if (stride >= pitch && size_t(stride) * rows == count) actual = stride;
        else if (count % rows == 0 && count / rows >= pitch) actual = count / rows;
        bool ok = cameraNV12(bytes, count, width, height, actual, yuy2, output, size);
        buf->Unlock();
        return ok ? S_OK : MF_E_INVALIDMEDIATYPE;
    }
    com_ptr<IMFMediaBuffer> copy(IMFSample* sample, PreviewWriter& preview, long long now) {
        const DWORD size = visibleW * visibleH * 3 / 2;
        bool crop = width != visibleW || height != visibleH;
        if (crop) storage.resize(size_t(width) * height * 3 / 2);
        com_ptr<IMFMediaBuffer> src, dst;
        check_hresult(sample->ConvertToContiguousBuffer(src.put()));
        dst = buffers.acquire(size);
        BYTE* data = nullptr;
        check_hresult(dst->Lock(&data, nullptr, nullptr));
        HRESULT hr = crop ? read(src.get(), storage.data(), static_cast<DWORD>(storage.size())) : read(src.get(), data, size);
        if (SUCCEEDED(hr) && crop && !cropCameraNV12(storage.data(), storage.size(), width, height, left, top,
                                                   visibleW, visibleH, data, size)) hr = MF_E_INVALIDMEDIATYPE;
        if (SUCCEEDED(hr)) preview.publish(data, size, visibleW, visibleH, now);
        dst->Unlock();
        check_hresult(hr);
        check_hresult(dst->SetCurrentLength(size));
        return dst;
    }
};

void cameraTrack(long long epoch) {
    com_ptr<IMFMediaSource> source;
    com_ptr<IMFSourceReader> reader;
    try {
        winrt::init_apartment();
        if (!demoPreview) {
            auto first = Cameras().select();
            check_hresult(first->ActivateObject(__uuidof(IMFMediaSource),source.put_void()));
        }

        com_ptr<CameraCallback> cb;
        cb.attach(new CameraCallback());
        if (!cb->readyEvent) throw std::runtime_error("Camera event unavailable");

        com_ptr<IMFAttributes> readerAttr; check_hresult(MFCreateAttributes(readerAttr.put(), 2));
        readerAttr->SetUINT32(MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, TRUE);
        readerAttr->SetUnknown(MF_SOURCE_READER_ASYNC_CALLBACK, cb.get());
        if (demoPreview) {
            // This mode never touches a device, even if the bundled video is missing.
            std::wstring path(32768, L'\0');
            DWORD len = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
            if (!len || len >= path.size()) throw std::runtime_error("Application path unavailable");
            path.resize(len);
            auto app = fs::path(path).parent_path();
            auto demo = app / L"Demo" / L"screen.mp4";
            if (!fs::is_regular_file(demo)) demo = app.parent_path() / L"Demo" / L"screen.mp4";
            if (!fs::is_regular_file(demo)) throw std::runtime_error("Missing camera example");
            report("Opening bundled video");
            // The AVC decoder already emits NV12. Do not require a hardware
            // video processor on a virtual or remote Windows desktop.
            readerAttr->DeleteItem(MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING);
            check_hresult(MFCreateSourceReaderFromURL(demo.c_str(), readerAttr.get(), reader.put()));
            report("Selecting video stream");
            check_hresult(reader->SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, FALSE));
            check_hresult(reader->SetStreamSelection(MF_SOURCE_READER_FIRST_VIDEO_STREAM, TRUE));
        } else if (FAILED(MFCreateSourceReaderFromMediaSource(source.get(), readerAttr.get(), reader.put()))) {
            reader = nullptr;
            readerAttr->DeleteItem(MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING);
            check_hresult(MFCreateSourceReaderFromMediaSource(source.get(), readerAttr.get(), reader.put()));
        }

        com_ptr<IMFMediaType> type;
        check_hresult(MFCreateMediaType(type.put()));
        type->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Video);type->SetGUID(MF_MT_SUBTYPE,MFVideoFormat_NV12);
        const DWORD s=MF_SOURCE_READER_FIRST_VIDEO_STREAM;
        // Prefer a native NV12 mode at the requested size and cadence. If
        // none exists allow the source reader's converter to negotiate NV12.
        int rate = cameraFps;
        double bestScore = -1;
        com_ptr<IMFMediaType> best;
        for (DWORD index = 0; index < 512; ++index) {
            com_ptr<IMFMediaType> candidate;
            if (FAILED(reader->GetNativeMediaType(s, index, candidate.put()))) break;
            UINT32 x, y, n, d; GUID subtype;
            if (FAILED(MFGetAttributeSize(candidate.get(), MF_MT_FRAME_SIZE, &x, &y)) ||
                FAILED(MFGetAttributeRatio(candidate.get(), MF_MT_FRAME_RATE, &n, &d)) ||
                FAILED(candidate->GetGUID(MF_MT_SUBTYPE, &subtype))) continue;
            double score = cameraModeScore(x, y, n, d, subtype == MFVideoFormat_NV12, cameraHeight, cameraFps);
            if (score > bestScore) {
                bestScore = score;
                best = candidate;
                rate = int(double(n) / d + .5);
            }
        }
        if (best) {
            UINT32 x, y, n, d;
            MFGetAttributeSize(best.get(), MF_MT_FRAME_SIZE, &x, &y);
            MFGetAttributeRatio(best.get(), MF_MT_FRAME_RATE, &n, &d);
            MFSetAttributeSize(type.get(), MF_MT_FRAME_SIZE, x, y);
            MFSetAttributeRatio(type.get(), MF_MT_FRAME_RATE, n, d);
        }
        if (demoPreview) report("Negotiating preview format");
        HRESULT negotiated = reader->SetCurrentMediaType(s, nullptr, type.get());
        if (FAILED(negotiated)) {
            type->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_YUY2);
            negotiated = reader->SetCurrentMediaType(s, nullptr, type.get());
        }
        if (FAILED(negotiated)) {
            type->DeleteItem(MF_MT_FRAME_SIZE); type->DeleteItem(MF_MT_FRAME_RATE);
            type->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
            negotiated = reader->SetCurrentMediaType(s, nullptr, type.get());
            if (FAILED(negotiated)) {
                type->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_YUY2);
                check_hresult(reader->SetCurrentMediaType(s, nullptr, type.get()));
            }
        }
        com_ptr<IMFMediaType> actual; check_hresult(reader->GetCurrentMediaType(s,actual.put()));
        CameraPicture picture;
        picture.format(actual.get());
        UINT32 w = picture.visibleW, h = picture.visibleH;

        UINT32 actualN, actualD;
        if (SUCCEEDED(MFGetAttributeRatio(actual.get(), MF_MT_FRAME_RATE, &actualN, &actualD)) && actualD)
            rate = std::clamp(int(double(actualN) / actualD + .5), 1, 120);
        auto tempPath = folder / (cameraOnly ? L"screen.mp4" : L"camera-recording.mp4");
        auto movie = previewOnly ? nullptr : openMovie(tempPath, w, h, rate, MFVideoFormat_NV12, cameraOnly);
        CameraOutput output;
        PreviewWriter preview;
        if (demoPreview) report("Preview size " + std::to_string(w) + "x" + std::to_string(h));
        if (previewOnly && !preview.view) throw std::runtime_error("Cannot connect camera preview");
        long long start = -1, firstReceived = 0, pauseAtStart = 0, lastPts = -1;
        auto deadline = clock100() + 120000000;

        while(!stopping) {
            {
                std::lock_guard lock(cb->mtx);
                cb->hasResult = false;
                cb->sample = nullptr;
            }
            auto reqHr = reader->ReadSample(s, 0, nullptr, nullptr, nullptr, nullptr);
            if (FAILED(reqHr)) { if (!stopping) report("Camera read failed. Captured frames saved."); break; }

            bool got = false;
            while (!stopping) {
                if (WaitForSingleObject(cb->readyEvent, 20) == WAIT_OBJECT_0) { got = true; break; }
                if (clock100() > deadline) { report("Camera stopped sending frames."); break; }
            }
            if (!got || stopping) break;

            HRESULT hr = S_OK; DWORD flags = 0; LONGLONG time = 0; com_ptr<IMFSample> sample;
            {
                std::lock_guard lock(cb->mtx);
                hr = cb->status; flags = cb->flags; time = cb->timestamp;
                sample = std::move(cb->sample);
            }
            if(FAILED(hr)){if(!stopping)report("Camera disconnected. Captured frames saved.");break;}
            if(flags&(MF_SOURCE_READERF_ENDOFSTREAM|MF_SOURCE_READERF_ERROR)){if(!stopping)report("Camera stream ended.");break;}
            if (flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) {
                com_ptr<IMFMediaType> changed;
                check_hresult(reader->GetCurrentMediaType(s, changed.put()));
                picture.format(changed.get());
                if (picture.visibleW != w || picture.visibleH != h) {
                    report("Camera format changed. Saved previous frames."); break;
                }
            }
            if (!sample) {
                if (clock100() > deadline) { report("Empty camera stream."); break; }
                continue;
            }
            auto received = clock100();
            deadline = received + 80000000;
            if (paused.load()) continue;
            auto pauseTotal = pausedTotal100.load();

            if (demoPreview) {
                if (start < 0) { start = time; firstReceived = received; }
                const auto due = firstReceived + std::clamp<long long>(time - start, 0, 900000000);
                while (!stopping && clock100() < due) Sleep(5);
                received = clock100();
            }
            if (previewOnly && received - preview.last < 666666) continue;
            auto dstBuf = picture.copy(sample.get(), preview, received);
            if (previewOnly) continue;
            sample = nullptr;
            if (lastPts < 0) {
                // Match the screen path: start audio at the first complete
                // image, not after the encoder and control loop acknowledge it.
                if (cameraOnly) {
                    received = clock100();
                    audioEpoch.store(received);
                }
                start = time; firstReceived = received;
                pauseAtStart = pauseTotal;
                if (!cameraOnly) std::ofstream(folder / L"camera.offset") << std::setprecision(10) << (received - epoch - pauseTotal) / 1e7;
            }
            const long long wall = received - firstReceived - (pauseTotal - pauseAtStart);
            long long pts = time - start - (pauseTotal - pauseAtStart);
            if (pts <= lastPts || std::abs(pts - wall) > 2500000) pts = wall;
            pts = std::max(lastPts + 1, pts);
            output.append(*movie, std::move(dstBuf), pts);
            if (cameraOnly) {
                liveStatus.frame();
                if (lastPts < 0 || pts / 10000000 != lastPts / 10000000) {
                    std::error_code error;
                    if (auto space = fs::space(folder, error); !error) {
                        liveStatus.storage(space.available);
                        if (space.available < 64ULL * 1024 * 1024 && lastPts >= 0) {
                            report("Low disk space. Recording stopped and saved.");
                            break;
                        }
                    }
                }
            }
            if (lastPts < 0 && cameraOnly) {
                signalReady(received, w, h);
                cameraEpoch.store(received);
            }
            lastPts = pts;
        }

        // Strict deadlock-free teardown: finalize MP4 first (independent buffers), drop any last sample, then release reader & shutdown source.
        if (movie) {
            auto end = endTime100.load();
            output.close(*movie, end > firstReceived ? end - firstReceived - (pausedTotal100.load() - pauseAtStart) : 0);
            movie->close(lastPts >= 0);
        }
        { std::lock_guard lock(cb->mtx); cb->sample = nullptr; }
        reader = nullptr;
        if (source) { source->Shutdown(); source = nullptr; }
        if (previewOnly) return;
        std::error_code ec;
        if (lastPts < 0) fs::remove(tempPath, ec);
        else if (!cameraOnly) {
            fs::rename(tempPath, folder / L"camera.mp4", ec);
            if (ec) report("Cannot finalize camera.mp4. Camera footage retained as camera-recording.mp4.");
        }
    } catch(winrt::hresult_error const& e){
        reader = nullptr; if (source) { source->Shutdown(); source = nullptr; }
        report("camera: " + winrt::to_string(e.message()) + " HRESULT " + std::to_string(e.code().value));
    } catch(std::exception const& e){
        reader = nullptr; if (source) { source->Shutdown(); source = nullptr; }
        report(std::string("camera: ")+e.what());
    }
}
