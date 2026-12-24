#pragma once
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <vector>
#if defined(_M_X64) || defined(__x86_64__)
#include <emmintrin.h>
#elif defined(_M_ARM64) && !defined(__clang__)
#include <arm64_neon.h>
#elif defined(__aarch64__)
#include <arm_neon.h>
#endif

// Both timestamps use the compositor's QPC time base (100 ns ticks).
// Two surfaces can arrive in one output interval and none in the next.
// Preserve their order within a 33 ms budget (two periods at 60 Hz).
// With stale timestamps or a backlog, catch up to the newest surface.
inline bool keepCaptureFrame(int fps, int64_t now, int64_t timestamp) noexcept {
    return (fps == 60 || fps == 30) && timestamp > 0 && timestamp <= now && now - timestamp <= 333333;
}

// Only pay for another full-resolution surface on large, high-rate
// captures. The extra BGRA texture stays within 36 MiB before row padding.
inline constexpr bool overlapReadback(int fps, int width, int height) noexcept {
    const int64_t pixels = int64_t(width) * height;
    return fps == 60 && width >= 2 && height >= 2 &&
        pixels >= 2560 * 1440 && pixels <= 4096 * 2304;
}

// ContentSize can already be the new window size while WGC still exposes
// a clipped texture from the previous pool. Never submit an invalid D3D box.
inline constexpr bool fitsCaptureTexture(uint32_t width, uint32_t height, int x, int y, int w, int h) noexcept {
    return x >= 0 && y >= 0 && w > 0 && h > 0 &&
        int64_t(x) + w <= width && int64_t(y) + h <= height;
}

// A fixed-rate encoder and the compositor have independent phases. When
// active motion crosses a sampling boundary, let that presentation arrive
// before holding the previous image. Don't delay idle sources or add time
// on every frame. All quantities are in 100 ns units.
inline int64_t arrivalBudget(int fps, int64_t due, int64_t now, int64_t lastUpdate) noexcept {
    if ((fps != 60 && fps != 30) || lastUpdate < 0 || now < lastUpdate || now - lastUpdate > 500000) return 0;
    return std::clamp<int64_t>(60000 - (now - due), 0, 60000);
}

// Bounded histograms in tenths of a millisecond. No allocations or wall-clock
// timestamps in the capture loop. The last bucket also counts longer stalls.
struct StageTiming {
    int64_t buckets[501]{};
    int64_t count = 0, total = 0, maximum = 0;
    void add(int64_t ticks) noexcept {
        ticks = std::max<int64_t>(0, ticks);
        ++buckets[std::min<int64_t>(500, ticks / 1000)];
        total += ticks;
        maximum = std::max(maximum, ticks);
        ++count;
    }
    double meanMs() const noexcept { return count ? double(total) / count / 1e4 : 0; }
    double p95Ms() const noexcept {
        int64_t rank = (count * 95 + 99) / 100;
        for (int i = 0; i < 500; ++i) {
            rank -= buckets[i];
            if (rank <= 0) return std::min(maximum / 1e4, (i + 1) * .1);
        }
        return 50;
    }
};

// A feature-level or vendor check cannot tell us how long a particular
// adapter will block on readback. Measure real-size work in QPC ticks, keep
// headroom for encoding, and catch devices that slow down during a take.
struct ColorBudget {
    int64_t cpu = 0, gpu = 0;
    int strikes = 0;
    bool fallback = false;
    bool worthUsing(int fps) const noexcept {
        return cpu > 0 && gpu > 0 && gpu * fps <= 5000000 && gpu * 100 < cpu * 95;
    }
    bool overloaded(int64_t cost, int fps) noexcept {
        if (cost * fps > 7500000) ++strikes;
        else if (strikes > 0) --strikes;
        if (strikes >= 3) fallback = true;
        return fallback;
    }
};

struct CaptureTiming {
    StageTiming readback, conversion;
    ColorBudget color;
    int64_t lastUpdate = -1, lateArrivals = 0, held = 0, longestHold = 0, prefetched = 0, overlapped = 0;
    int64_t missed = 0, currentHold = 0, slowWrites = 0, maxWrite = 0;
    void sampled(bool fresh, bool waited, int64_t at, int64_t gaps) noexcept {
        missed += gaps;
        if (fresh) {
            lastUpdate = at;
            currentHold = 0;
            if (waited) ++lateArrivals;
        } else {
            ++held;
            longestHold = std::max(longestHold, ++currentHold);
        }
    }
    void writeTime(int64_t duration, int fps) noexcept {
        maxWrite = std::max(maxWrite, duration);
        if (duration * fps > 10000000) ++slowWrites;
    }
};

// A WGC window can change size mid-recording. Keep the writer's dimensions
// stable and use exactly the same letterbox for the pixels and pointer track.
struct FrameLayout {
    int srcW{}, srcH{}, width{}, height{}, left{}, top{}, drawW{}, drawH{};
    struct Tap { int a, b, fraction; };
    std::vector<Tap> xs, ys;

    static std::vector<Tap> taps(int src, int dst) {
        std::vector<Tap> result;
        result.reserve(dst);
        for (int i = 0; i < dst; ++i) {
            double s = std::clamp((i + .5) * src / dst - .5, 0., double(src - 1));
            int a = static_cast<int>(s);
            result.push_back({a, std::min(a + 1, src - 1), int((s - a) * 256 + .5)});
        }
        return result;
    }

    void reset(int inputWidth, int inputHeight, int outputWidth, int outputHeight) {
        srcW = inputWidth; srcH = inputHeight;
        width = outputWidth; height = outputHeight;
        const double fit = std::min(double(width) / srcW, double(height) / srcH);
        drawW = std::clamp(int(std::round(srcW * fit)), 1, width);
        drawH = std::clamp(int(std::round(srcH * fit)), 1, height);
        left = (width - drawW) / 2; top = (height - drawH) / 2;
        xs = taps(srcW, drawW); ys = taps(srcH, drawH);
    }

    double x(double px) const { return (left + px * drawW / srcW) / width; }
    double y(double py) const { return (top + py * drawH / srcH) / height; }

    // Preserve the whole selection. Round half-resolution output to
    // even dimensions for 4:2:0, without narrowing the source crop.
    static constexpr int reducedDimension(int n) noexcept { return std::max(2, n / 4 * 2); }

    // At an exact 2:1 ratio each bilinear tap sits between four source
    // texels. Average their sum once, including at half-integer ties.
    // Planar conversion can consume the same lanes directly.
#if defined(_M_X64) || defined(__x86_64__)
    static inline __m128i halfFour(const uint8_t* a, const uint8_t* b) noexcept {
        const auto zero = _mm_setzero_si128(), bias = _mm_set1_epi16(2);
        auto two = [&](int byte) {
            auto u = _mm_loadu_si128(reinterpret_cast<const __m128i*>(a + byte));
            auto v = _mm_loadu_si128(reinterpret_cast<const __m128i*>(b + byte));
            auto lo = _mm_add_epi16(_mm_unpacklo_epi8(u, zero), _mm_unpacklo_epi8(v, zero));
            auto hi = _mm_add_epi16(_mm_unpackhi_epi8(u, zero), _mm_unpackhi_epi8(v, zero));
            auto sum = _mm_add_epi16(_mm_unpacklo_epi64(lo, hi), _mm_unpackhi_epi64(lo, hi));
            return _mm_srli_epi16(_mm_add_epi16(sum, bias), 2);
        };
        return _mm_packus_epi16(two(0), two(16));
    }
#elif defined(_M_ARM64) || defined(__aarch64__)
    static inline uint8x8x4_t halfEight(const uint8_t* a, const uint8_t* b) noexcept {
        auto u = vld4q_u8(a), v = vld4q_u8(b);
        uint8x8x4_t pixels;
        for (int c = 0; c < 3; ++c) {
            auto sum = vpadalq_u8(vpaddlq_u8(u.val[c]), v.val[c]);
            pixels.val[c] = vrshrn_n_u16(sum, 2);
        }
        pixels.val[3] = vdup_n_u8(255);
        return pixels;
    }
#endif

    static void halfRow(uint8_t* out, const uint8_t* topRow, const uint8_t* bottomRow, int count) noexcept {
        int x = 0;
#if defined(_M_X64) || defined(__x86_64__)
        const auto opaque = _mm_set1_epi32(-16777216);
        for (; x + 4 <= count; x += 4) {
            auto pixels = halfFour(topRow + x * 8, bottomRow + x * 8);
            _mm_storeu_si128(reinterpret_cast<__m128i*>(out + x * 4), _mm_or_si128(pixels, opaque));
        }
#elif defined(_M_ARM64) || defined(__aarch64__)
        for (; x + 8 <= count; x += 8)
            vst4_u8(out + x * 4, halfEight(topRow + x * 8, bottomRow + x * 8));
#endif
        for (; x < count; ++x) {
            for (int c = 0; c < 3; ++c) {
                int k = x * 8 + c;
                out[x * 4 + c] = uint8_t((topRow[k] + topRow[k + 4] + bottomRow[k] + bottomRow[k + 4] + 2) >> 2);
            }
            out[x * 4 + 3] = 255;
        }
    }

    void copy(uint8_t* dst, const uint8_t* src, size_t pitch) const noexcept {
        if (srcW == width && srcH == height && pitch == size_t(width) * 4) {
            std::memcpy(dst, src, pitch * height);
            return;
        }
        if (srcW == 2 * width && srcH == 2 * height) {
            for (int row = 0; row < height; ++row) {
                const auto* a = src + 2 * row * pitch;
                halfRow(dst + size_t(row) * width * 4, a, a + pitch, width);
            }
            return;
        }
        if (drawW != width || drawH != height)
            std::memset(dst, 0, size_t(width) * height * 4);
        for (int row = 0; row < drawH; ++row) {
            auto* out = dst + (size_t(row + top) * width + left) * 4;
            if (drawW == srcW && drawH == srcH) {
                std::memcpy(out, src + row * pitch, size_t(drawW) * 4);
                continue;
            }
            const auto [ay, by, fy] = ys[row];
            const auto* a = src + ay * pitch;
            const auto* b = src + by * pitch;
            for (const auto [ax, bx, fx] : xs) {
                for (int k = 0; k < 3; ++k) {
                    int p = a[ax * 4 + k] * (256 - fx) + a[bx * 4 + k] * fx;
                    int q = b[ax * 4 + k] * (256 - fx) + b[bx * 4 + k] * fx;
                    out[k] = uint8_t((p * (256 - fy) + q * fy + 32768) >> 16);
                }
                out[3] = 255;
                out += 4;
            }
        }
    }
};

inline int videoBitrate(int w, int h, int fps, bool hevc, bool compact) {
    auto bits = static_cast<long long>(w) * h * fps;
    return static_cast<int>(std::clamp(bits / (hevc ? (compact ? 12 : 8) : 5), 1200000LL, 70000000LL));
}

// Normalize padded USB camera samples to tightly packed NV12. With YUY2
// the chroma plane is vertically subsampled by averaging adjoining rows.
inline bool cameraNV12(const uint8_t* input, size_t bytes, int w, int h, size_t pitch,
                       bool yuy2, uint8_t* output, size_t capacity) {
    if (!input || !output || w < 2 || h < 2 || w > 16384 || h > 16384 || (w & 1) || (h & 1) ||
        pitch < size_t(w) * (yuy2 ? 2 : 1) || capacity < size_t(w) * h * 3 / 2) return false;
    const int rows = yuy2 ? h : (h + h / 2);
    if (pitch > bytes / rows) return false;
    if (!yuy2) {
        if (pitch == size_t(w)) std::memcpy(output, input, size_t(w) * rows);
        else for (int y = 0; y < rows; ++y) std::memcpy(output + size_t(y) * w, input + size_t(y) * pitch, w);
        return true;
    }
    for (int y = 0; y < h; y += 2) {
        auto* a = input + size_t(y) * pitch;
        auto* b = a + pitch;
        auto* luma = output + size_t(y) * w;
        auto* uv = output + size_t(h + y / 2) * w;
        for (int x = 0; x < w; ++x) {
            luma[x] = a[2 * x]; luma[x + w] = b[2 * x];
            uv[x] = uint8_t((int(a[2 * x + 1]) + int(b[2 * x + 1]) + 1) / 2);
        }
    }
    return true;
}

// A decoder can expose a macroblock-aligned storage surface but a smaller
// display aperture. The UV plane starts after all storage rows, including
// padding, not directly after the last visible luma row.
inline bool cropCameraNV12(const uint8_t* input, size_t bytes, int w, int h, int left, int top,
                           int visibleW, int visibleH, uint8_t* output, size_t capacity) {
    if (!input || !output || w < 2 || h < 2 || w > 8192 || h > 8192 ||
        visibleW < 2 || visibleH < 2 || visibleW > w || visibleH > h ||
        left < 0 || top < 0 || left > w - visibleW || top > h - visibleH ||
        ((w | h | visibleW | visibleH | left | top) & 1) ||
        bytes < size_t(w) * h * 3 / 2 || capacity < size_t(visibleW) * visibleH * 3 / 2) return false;
    for (int y = 0; y < visibleH; ++y)
        std::memcpy(output + size_t(y) * visibleW, input + size_t(y + top) * w + left, visibleW);
    for (int y = 0; y < visibleH / 2; ++y)
        std::memcpy(output + size_t(visibleH + y) * visibleW, input + size_t(h + y + top / 2) * w + left, visibleW);
    return true;
}

// A small NV12 to BGRA copy for the floating camera view. The encoder always
// receives the unmodified NV12 input and never waits for the preview window.
inline bool cameraThumbnail(const uint8_t* input, size_t bytes, int width, int height,
                            uint8_t* output, int w, int h) {
    if (width < 2 || height < 2 || (width & 1) || (height & 1) || w < 1 || h < 1 ||
        bytes < size_t(width) * height * 3 / 2) return false;
    const auto* chroma = input + size_t(width) * height;
    for (int y = 0; y < h; ++y) {
        int sy = y * height / h;
        for (int x = 0; x < w; ++x) {
            int sx = x * width / w;
            int luma = 298 * (int(input[size_t(sy) * width + sx]) - 16);
            auto* uv = chroma + size_t(sy / 2) * width + (sx & ~1);
            int u = uv[0] - 128, v = uv[1] - 128;
            auto channel = [luma](int change) { return uint8_t(std::clamp((luma + change + 128) >> 8, 0, 255)); };
            *output++ = channel(516 * u);
            *output++ = channel(-100 * u - 208 * v);
            *output++ = channel(409 * v);
            *output++ = 255;
        }
    }
    return true;
}
