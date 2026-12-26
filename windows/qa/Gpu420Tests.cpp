#define NOMINMAX
#include <windows.h>
#include "../native/planar_gpu.h"
#include <cstdio>
#include <stdexcept>

// Exercise the same shader on the Windows software rasterizer. This checks
// the arithmetic independently of physical GPU availability on CI machines.
int main() {
    try {
        winrt::init_apartment();
        winrt::com_ptr<ID3D11Device> device;
        winrt::com_ptr<ID3D11DeviceContext> context;
        winrt::check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, context.put()));
        if (gpu420::hardware(device.get())) throw std::runtime_error("Classified WARP as physical hardware");
        auto shader = gpu420::compile(device.get());
        auto reduced = gpu420::compile(device.get(), true);
        unsigned tested = 0;
        auto test = [&](UINT w, UINT h, bool halfSize = false) {
            gpu420::Converter converter(device.get(), halfSize ? reduced : shader, w, h, halfSize);
            const UINT scale = halfSize ? 2 : 1;
            FrameLayout layout;
            layout.reset(w * scale, h * scale, w, h);
            if (!converter.accepts(layout)) throw std::runtime_error("Matching input rejected");
            layout.reset(w * scale + 2, h * scale, w, h);
            if (converter.accepts(layout)) throw std::runtime_error("Resize without CPU fallback");
            for (UINT seed : {42u, 9469u}) {
                if (!converter.verify(context.get(), seed)) {
                    std::fprintf(stderr, "GPU discrepancy at %ux%u scale=%u seed=%u\n", w, h, scale, seed);
                    throw std::runtime_error("BT.709 or interleave mismatch");
                }
                ++tested;
            }
        };
        for (bool halfSize : {false, true}) {
            for (unsigned width = 2; width <= 130; width += 2) test(width, 2 + width % 48, halfSize);
            test(1920, 1080, halfSize);
            test(1080, 1920, halfSize);
            test(1918, 1078, halfSize);
        }
        test(3840, 2160);
        auto checked = gpu420::Converter::create(device.get(), context.get(), 134, 66);
        if (!checked || !checked->verify(context.get())) throw std::runtime_error("Production adapter self-test");
        D3D11_TEXTURE2D_DESC desc{};
        checked->image->GetDesc(&desc);
        desc.BindFlags = 0;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        desc.Usage = D3D11_USAGE_STAGING;
        winrt::com_ptr<ID3D11Texture2D> cpu;
        winrt::check_hresult(device->CreateTexture2D(&desc, nullptr, cpu.put()));
        auto budget = checked->benchmark(context.get(), cpu.get());
        if (!budget.cpu || !budget.gpu || !checked->verify(context.get(), 66))
            throw std::runtime_error("Benchmark or first frame after warm-up");
        auto half = gpu420::Converter::create(device.get(), context.get(), 134, 66, true);
        if (!half) throw std::runtime_error("Half-size self-test");
        try {
            half->benchmark(context.get(), cpu.get());
            throw std::runtime_error("Mismatched staging surface accepted");
        } catch (const winrt::hresult_invalid_argument&) {}
        desc.Width *= 2; desc.Height *= 2;
        cpu = nullptr;
        winrt::check_hresult(device->CreateTexture2D(&desc, nullptr, cpu.put()));
        auto reducedBudget = half->benchmark(context.get(), cpu.get());
        if (!reducedBudget.cpu || !reducedBudget.gpu || !half->verify(context.get(), 32))
            throw std::runtime_error("Half-size benchmark or first frame after warm-up");
        try {
            gpu420::Converter invalid(device.get(), shader, 193, 480);
            throw std::runtime_error("Odd width accepted");
        } catch (const winrt::hresult_invalid_argument&) {}
        std::printf("PASS D3D11 WARP, %u byte-exact NV12 surfaces against CPU, original and half-size, padded tails, portrait, full HD, UHD and hardware filter\n", tested);
        return 0;
    } catch (const winrt::hresult_error& e) {
        std::fprintf(stderr, "GPU test HRESULT %08x: %s\n", (unsigned)e.code().value, winrt::to_string(e.message()).c_str());
    } catch (const std::exception& e) { std::fprintf(stderr, "%s\n", e.what()); }
    return 1;
}
