// Measure what Windows delivers before the recorder's sampler, compositor
// and encoder. Only the synthetic chart's one-row ID strip is read back.
// The result contains numbers and timestamps, never captured pixels.
#include "../native/media.h"
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

static int observe(fs::path output, HWND window, DWORD producer, int interval) {
    wchar_t cls[64]{};
    DWORD owner{};
    if (!GetWindowThreadProcessId(window, &owner) || owner != producer ||
        !GetClassNameW(window, cls, 64) || wcscmp(cls, L"FoxRecDynamicChart") ||
        !fs::is_directory(output)) return 2;
    // The chart creates presented.csv immediately after CreateProcess.
    // Its presence is independent of the observer's initialization order.
    for (const auto& entry : fs::directory_iterator(output))
        if (entry.path().filename() != L"presented.csv" || !entry.is_regular_file()) return 2;
    winrt::handle parent(OpenProcess(SYNCHRONIZE, FALSE, producer));
    if (!parent) return 2;
    auto api = winrt::get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
    GraphicsCaptureItem item{nullptr};
    check_hresult(api->CreateForWindow(window, winrt::guid_of<GraphicsCaptureItem>(), winrt::put_abi(item)));
    if (item.Size().Width != 1920 || item.Size().Height != 1080) return 2;
    com_ptr<ID3D11Device> gpu;
    com_ptr<ID3D11DeviceContext> context;
    for (auto driver : {D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP}) {
        if (SUCCEEDED(D3D11CreateDevice(nullptr, driver, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                nullptr, 0, D3D11_SDK_VERSION, gpu.put(), nullptr, context.put()))) break;
        gpu = nullptr; context = nullptr;
    }
    if (!gpu) return 2;
    winrt::com_ptr<::IInspectable> inspect;
    check_hresult(CreateDirect3D11DeviceFromDXGIDevice(gpu.as<IDXGIDevice>().get(), inspect.put()));
    auto device = inspect.as<IDirect3DDevice>();
    auto pool = Direct3D11CaptureFramePool::CreateFreeThreaded(device, DirectXPixelFormat::B8G8R8A8UIntNormalized, 4, item.Size());
    auto session = pool.CreateCaptureSession(item);
    session.IsCursorCaptureEnabled(false);
    if (interval >= 0) session.MinUpdateInterval(std::chrono::milliseconds(interval));
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = 1920; desc.Height = 1; desc.MipLevels = 1; desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM; desc.SampleDesc.Count = 1;
    desc.Usage = D3D11_USAGE_STAGING; desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    com_ptr<ID3D11Texture2D> row;
    check_hresult(gpu->CreateTexture2D(&desc, nullptr, row.put()));
    auto ready = std::make_shared<winrt::handle>(CreateEventW(nullptr, FALSE, FALSE, nullptr));
    if (!*ready) return 2;
    auto onFrame = pool.FrameArrived(winrt::auto_revoke, [ready](auto&&, auto&&) noexcept { SetEvent(ready->get()); });
    auto deadline = clock100() + 50LL * 10000000;
    long long epoch = 0;
    std::ofstream ids(output / "observed.csv");
    ids << "id,time,arrival\n";
    session.StartCapture();
    while (!fs::exists(output / ".stop") && WaitForSingleObject(parent.get(), 0) == WAIT_TIMEOUT) {
        if (clock100() > deadline) return 3;
        auto next = pool.TryGetNextFrame();
        if (!next) { WaitForSingleObject(ready->get(), 30); continue; }
        long long arrival = clock100();
        com_ptr<ID3D11Texture2D> src;
        check_hresult(next.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>()
            ->GetInterface(__uuidof(ID3D11Texture2D), src.put_void()));
        D3D11_BOX box{0, 540, 0, 1920, 541, 1};
        context->CopySubresourceRegion(row.get(), 0, 0, 0, 0, src.get(), 0, &box);
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check_hresult(context->Map(row.get(), 0, D3D11_MAP_READ, 0, &mapped));
        unsigned gray = 0;
        bool valid = true;
        for (int bit = 0; bit < 16; ++bit) {
            auto value = static_cast<const BYTE*>(mapped.pData)[(bit * 120 + 60) * 4];
            if ((value > 64 && value < 192) || (bit == 0 && value >= 192) || (bit == 15 && value <= 64)) valid = false;
            if (value >= 192 && bit > 0 && bit < 15) gray |= 1u << (bit - 1);
        }
        context->Unmap(row.get(), 0);
        if (!valid) return 4;
        unsigned decoded = 0;
        for (; gray; gray >>= 1) decoded ^= gray;
        if (!epoch) {
            epoch = clock100();
            std::ofstream(output / "epoch.txt") << epoch;
            std::ofstream(output / ".ready").close();
        }
        ids << decoded << ',' << next.SystemRelativeTime().count() - epoch << ',' << arrival - epoch << '\n';
        next.Close();
    }
    onFrame.revoke();
    context->ClearState(); context->Flush();
    session.Close(); pool.Close();
    return !ids || !epoch ? 3 : 0;
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 11 || std::wstring_view(argv[2]) != L"window") return 2;
    try {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        winrt::init_apartment();
        wchar_t ms[8]{};
        if (!GetEnvironmentVariableW(L"FOXREC_TEST_INTERVAL_MS", ms, 8)) return 2;
        int step = std::stoi(ms);
        if (step < -1 || step > 16) return 2;
        return observe(argv[1], reinterpret_cast<HWND>(std::stoull(argv[3])), std::stoul(argv[10]), step);
    } catch (...) { return 1; }
}
