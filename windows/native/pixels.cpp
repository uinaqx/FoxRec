#include "planar.h"
#include "raw_stream.h"
#include <cstring>

// In-process, synchronous conversion only. All memory belongs to the caller.
// ABI revision 1 uses signed 32-bit dimensions/byte counts on x64 and ARM64.
extern "C" __declspec(dllexport) int FoxRecPixelsVersion() noexcept { return 1; }

// Optional extension. No image data is marshalled here, only an EBML header
// or one timestamp and duration. Keep revision 1 for fixed-rate clients.
extern "C" __declspec(dllexport) int FoxRecTimedPrefix(int width, int height, int fps, int interleave,
    int first, int copies, uint8_t* out, int capacity) noexcept {
    if (!out || width < 2 || height < 2 || width > 16384 || height > 16384 || (width | height) & 1 ||
        (fps != 30 && fps != 60) || (interleave != 0 && interleave != 1) || capacity <= 0 ||
        !((first == -1 && !copies) || (first >= 0 && copies > 0))) return 0;
    try {
        auto data = first < 0 ? raw_stream::header(width, height, fps, true, interleave != 0) :
            raw_stream::timedFrame(first, copies, fps, size_t(width) * height * 3 / 2);
        if (data.size() > static_cast<size_t>(capacity)) return 0;
        std::memcpy(out, data.data(), data.size());
        return static_cast<int>(data.size());
    } catch (...) { return 0; }
}

extern "C" __declspec(dllexport) int FoxRecBgra420(
    const uint8_t* pixels, int bytes, int stride, int width, int height,
    uint8_t* output, int capacity, int interleave) noexcept {
    if (!pixels || !output || width < 2 || height < 2 || width > 16384 || height > 16384 ||
        (width | height) & 1 || stride < width * 4 || int64_t(stride) * (height - 1) + width * 4 > bytes ||
        capacity < width * height * 3 / 2 || (interleave != 0 && interleave != 1)) return 0;
    if (interleave) planar::convert<true>(pixels, width, height, output, stride);
    else planar::convert(pixels, width, height, output, stride);
    return width * height * 3 / 2;
}
