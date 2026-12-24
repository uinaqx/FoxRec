#pragma once
#include <d3d11.h>
#include <d3dcompiler.h>
#include <winrt/base.h>
#include <algorithm>
#include <chrono>
#include <memory>
#include <vector>
#include "planar.h"
#include "frame.h"

// Compute the same BT.709 limited-range bytes as planar::convert<true>.
// This is an optimization for hardware D3D11 devices. WARP is used by the
// isolated tests only. No runtime-supplied shader, file or include path.
namespace gpu420 {
using winrt::com_ptr;
using winrt::check_hresult;
inline constexpr char kernel[] = R"hlsl(
Texture2D<float4> frame : register(t0);
RWByteAddressBuffer planes : register(u0);

int3 color(uint x, uint y) {
    return int3(round(frame.Load(int3(x, y, 0)).rgb * 255.0));
}
uint luma(int3 p) {
    return 16 + ((47*p.r + 157*p.g + 16*p.b + 128) >> 8);
}
uint uv(int3 p) {
    int3 rgb = (p + 2) >> 2;
    uint u = (112*rgb.b - 86*rgb.g - 26*rgb.r + 32896) >> 8;
    uint v = (112*rgb.r - 102*rgb.g - 10*rgb.b + 32896) >> 8;
    return u | (v << 8);
}
uint row(int3 a, int3 b, int3 c, int3 d) {
    return luma(a) | (luma(b) << 8) | (luma(c) << 16) | (luma(d) << 24);
}
[numthreads(8, 8, 1)]
void main(uint3 thread : SV_DispatchThreadID) {
    uint w, h;
    frame.GetDimensions(w,h);
    uint x = thread.x * 4, y = thread.y * 2;
    if (x >= w || y >= h) return;
    // Every surface is even-sized. Pad the last pair for UAV alignment,
    // and drop just those two padding bytes during the CPU copy.
    uint stride = (w + 3u) & ~3u;
    uint right = min(x + 2u, w - 2u);
    int3 a = color(x,y), b = color(x+1,y), c = color(right,y), d = color(right+1,y);
    int3 e = color(x,y+1), f = color(x+1,y+1), g = color(right,y+1), j = color(right+1,y+1);
    planes.Store(y * stride + x, row(a,b,c,d));
    planes.Store((y+1) * stride + x, row(e,f,g,j));
    planes.Store((h + thread.y) * stride + x, uv(a+b+e+f) | (uv(c+d+g+j) << 16));
}
)hlsl";

inline bool hardware(ID3D11Device* device) noexcept {
    if (!device || device->GetFeatureLevel() < D3D_FEATURE_LEVEL_11_0) return false;
    com_ptr<IDXGIDevice> dxgi;
    com_ptr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC1 info{};
    if (FAILED(device->QueryInterface(__uuidof(IDXGIDevice), dxgi.put_void())) ||
        FAILED(dxgi->GetAdapter(adapter.put()))) return false;
    const auto typed = adapter.try_as<IDXGIAdapter1>();
    return typed && SUCCEEDED(typed->GetDesc1(&info)) &&
        !(info.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) && !(info.Flags & DXGI_ADAPTER_FLAG_REMOTE);
}

inline com_ptr<ID3D11ComputeShader> compile(ID3D11Device* device) {
    struct Module {
        HMODULE value = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        ~Module() { if (value) FreeLibrary(value); }
    } module;
    if (!module.value) throw winrt::hresult_error(E_NOINTERFACE);
    auto compiler = reinterpret_cast<decltype(&D3DCompile)>(GetProcAddress(module.value, "D3DCompile"));
    if (!compiler) throw winrt::hresult_error(E_NOINTERFACE);
    com_ptr<ID3DBlob> blob, diagnostics;
    auto hr = compiler(kernel, sizeof(kernel) - 1, nullptr, nullptr, nullptr, "main", "cs_5_0",
                       D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, blob.put(), diagnostics.put());
    if (FAILED(hr) && diagnostics)
        throw winrt::hresult_error(hr, winrt::to_hstring(static_cast<const char*>(diagnostics->GetBufferPointer())));
    check_hresult(hr);
    com_ptr<ID3D11ComputeShader> shader;
    check_hresult(device->CreateComputeShader(blob->GetBufferPointer(), blob->GetBufferSize(), nullptr, shader.put()));
    return shader;
}

struct Converter {
    UINT width, height, stride;
    com_ptr<ID3D11ComputeShader> shader;
    com_ptr<ID3D11Texture2D> image;
    com_ptr<ID3D11ShaderResourceView> color;
    com_ptr<ID3D11Buffer> planes, staging;
    com_ptr<ID3D11UnorderedAccessView> view;

    Converter(ID3D11Device* device, const com_ptr<ID3D11ComputeShader>& program, UINT w, UINT h)
        : width(w), height(h), stride((w + 3u) & ~3u), shader(program) {
        if (w < 2 || h < 2 || w > 16384 || h > 16384 || ((w | h) & 1) || !shader)
            throw winrt::hresult_invalid_argument();
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = w; desc.Height = h; desc.MipLevels = 1; desc.ArraySize = 1;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM; desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_DEFAULT;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        check_hresult(device->CreateTexture2D(&desc, nullptr, image.put()));
        check_hresult(device->CreateShaderResourceView(image.get(), nullptr, color.put()));
        D3D11_BUFFER_DESC target{};
        target.ByteWidth = stride * h * 3 / 2;
        target.BindFlags = D3D11_BIND_UNORDERED_ACCESS;
        target.MiscFlags = D3D11_RESOURCE_MISC_BUFFER_ALLOW_RAW_VIEWS;
        check_hresult(device->CreateBuffer(&target, nullptr, planes.put()));
        D3D11_UNORDERED_ACCESS_VIEW_DESC raw{};
        raw.Format = DXGI_FORMAT_R32_TYPELESS;
        raw.ViewDimension = D3D11_UAV_DIMENSION_BUFFER;
        raw.Buffer.NumElements = target.ByteWidth / 4;
        raw.Buffer.Flags = D3D11_BUFFER_UAV_FLAG_RAW;
        check_hresult(device->CreateUnorderedAccessView(planes.get(), &raw, view.put()));
        target.BindFlags = target.MiscFlags = 0;
        target.Usage = D3D11_USAGE_STAGING;
        target.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        check_hresult(device->CreateBuffer(&target, nullptr, staging.put()));
    }

    void convert(ID3D11DeviceContext* context) const noexcept {
        ID3D11ShaderResourceView* input = color.get();
        ID3D11UnorderedAccessView* output = view.get();
        context->CSSetShader(shader.get(), nullptr, 0);
        context->CSSetShaderResources(0, 1, &input);
        context->CSSetUnorderedAccessViews(0, 1, &output, nullptr);
        context->Dispatch((width + 31) / 32, (height + 15) / 16, 1);
        input = nullptr; output = nullptr;
        context->CSSetShaderResources(0, 1, &input);
        context->CSSetUnorderedAccessViews(0, 1, &output, nullptr);
        context->CSSetShader(nullptr, nullptr, 0);
        context->CopyResource(staging.get(), planes.get());
    }

    // Test on the actual selected adapter before trusting its conversion.
    // Alternating alpha confirms that the X channel is ignored.
    bool verify(ID3D11DeviceContext* context, uint32_t seed = 123) const {
        std::vector<uint8_t> pixels(width * height * 4), expected(width * height * 3 / 2);
        for (auto& channel : pixels) {
            seed = seed * 1664525u + 1013904223u;
            channel = static_cast<uint8_t>(seed >> 24);
        }
        planar::convert<true>(pixels.data(), width, height, expected.data());
        context->UpdateSubresource(image.get(), 0, nullptr, pixels.data(), width * 4, 0);
        convert(context);
        D3D11_MAPPED_SUBRESOURCE map{};
        check_hresult(context->Map(staging.get(), 0, D3D11_MAP_READ, 0, &map));
        bool same = true;
        for (UINT y = 0; y < height * 3 / 2 && same; ++y)
            same = !std::memcmp(expected.data() + y * width, static_cast<const BYTE*>(map.pData) + y * stride, width);
        context->Unmap(staging.get(), 0);
        return same;
    }

    ColorBudget benchmark(ID3D11DeviceContext* context, ID3D11Texture2D* cpuStaging) const {
        // No desktop content is read. Warm both paths at the final resolution
        // before publishing the recording epoch. The private image starts as a
        // BGRA test pattern, reused as scratch space after it is uploaded.
        std::vector<uint8_t> scratch(size_t(width) * height * 4, 0x53);
        context->UpdateSubresource(image.get(), 0, nullptr, scratch.data(), width * 4, 0);
        auto measure = [&](bool useGpu) {
            const auto start = std::chrono::steady_clock::now();
            ID3D11Resource* resource = cpuStaging;
            if (useGpu) { convert(context); resource = staging.get(); }
            else context->CopyResource(cpuStaging, image.get());
            D3D11_MAPPED_SUBRESOURCE map{};
            check_hresult(context->Map(resource, 0, D3D11_MAP_READ, 0, &map));
            if (useGpu) std::memcpy(scratch.data(), map.pData, size_t(stride) * height * 3 / 2);
            else planar::convert<true>(static_cast<const BYTE*>(map.pData), width, height, scratch.data(), map.RowPitch);
            context->Unmap(resource, 0);
            using Ticks = std::chrono::duration<int64_t, std::ratio<1,10000000>>;
            return std::chrono::duration_cast<Ticks>(std::chrono::steady_clock::now() - start).count();
        };
        // Best of two excludes one-time resource and shader initialization.
        auto cpu = measure(false), gpu = measure(true);
        gpu = std::min(gpu, measure(true));
        cpu = std::min(cpu, measure(false));
        return {cpu, gpu};
    }

    static std::unique_ptr<Converter> create(ID3D11Device* device, ID3D11DeviceContext* context, UINT w, UINT h) {
        auto program = compile(device);
        if (!Converter(device, program, 66, 18).verify(context)) return {};
        return std::make_unique<Converter>(device, program, w, h);
    }
};
} // namespace gpu420
