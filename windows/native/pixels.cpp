#include "planar.h"

// In-process, synchronous conversion only. All memory belongs to the caller.
// ABI revision 1 uses signed 32-bit dimensions/byte counts on x64 and ARM64.
extern "C" __declspec(dllexport) int FoxRecPixelsVersion() noexcept { return 1; }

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
