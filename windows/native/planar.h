#pragma once
#include <cstdint>
#include <cstring>
#include "frame.h"
#if defined(_M_X64) || defined(__x86_64__)
#include <emmintrin.h>
#elif defined(_M_ARM64) && !defined(__clang__)
#include <arm64_neon.h>
#elif defined(__aarch64__)
#include <arm_neon.h>
#endif

// BT.709 limited range, top-down BGRA -> I420. SSE2 on x64 and NEON on
// ARM64. Sending the encoder 1.5 bytes per pixel instead of
// four keeps the software capture path usable over Windows anonymous pipes.
namespace planar {
#if defined(_M_X64) || defined(__x86_64__)
struct Channels { __m128i b, g, r; };
template<bool half>
inline Channels read(const uint8_t* source, size_t pitch) {
    __m128i first, next;
    if constexpr (half) {
        first = FrameLayout::halfFour(source, source + pitch);
        next = FrameLayout::halfFour(source + 32, source + pitch + 32);
    } else {
        first = _mm_loadu_si128(reinterpret_cast<const __m128i*>(source));
        next = _mm_loadu_si128(reinterpret_cast<const __m128i*>(source + 16));
    }
    const auto mask = _mm_set1_epi32(255);
    return {
        _mm_packs_epi32(_mm_and_si128(first, mask), _mm_and_si128(next, mask)),
        _mm_packs_epi32(_mm_and_si128(_mm_srli_epi32(first, 8), mask), _mm_and_si128(_mm_srli_epi32(next, 8), mask)),
        _mm_packs_epi32(_mm_and_si128(_mm_srli_epi32(first, 16), mask), _mm_and_si128(_mm_srli_epi32(next, 16), mask))
    };
}
inline __m128i scaled(__m128i channel, short factor) {
    return _mm_mullo_epi16(channel, _mm_set1_epi16(factor));
}
inline void luma(Channels c, uint8_t* target) {
    auto y = _mm_add_epi16(_mm_add_epi16(scaled(c.b, 16), scaled(c.g, 157)),
                            _mm_add_epi16(scaled(c.r, 47), _mm_set1_epi16(128)));
    y = _mm_add_epi16(_mm_srli_epi16(y, 8), _mm_set1_epi16(16));
    _mm_storel_epi64(reinterpret_cast<__m128i*>(target), _mm_packus_epi16(y, y));
}
inline __m128i mean(__m128i a, __m128i b) {
    auto sum = _mm_madd_epi16(_mm_add_epi16(a, b), _mm_set1_epi16(1));
    sum = _mm_srli_epi32(_mm_add_epi32(sum, _mm_set1_epi32(2)), 2);
    return _mm_packs_epi32(sum, sum);
}
inline __m128i chromaBytes(__m128i c) {
    auto rounded = _mm_add_epi16(_mm_srai_epi16(_mm_add_epi16(c, _mm_set1_epi16(128)), 8), _mm_set1_epi16(128));
    return _mm_packus_epi16(rounded, rounded);
}
inline void chroma(__m128i c, uint8_t* target) {
    auto value = _mm_cvtsi128_si32(chromaBytes(c));
    std::memcpy(target, &value, 4);
}
inline void chromaPair(__m128i cb, __m128i cr, uint8_t* target) {
    _mm_storel_epi64(reinterpret_cast<__m128i*>(target), _mm_unpacklo_epi8(chromaBytes(cb), chromaBytes(cr)));
}

#elif defined(_M_ARM64) || defined(__aarch64__)
// Process 16 columns per row. Pairwise widening lets both rows contribute
// to eight chroma samples without splitting, duplicating or zipping results.
template<bool half>
inline uint8x16x4_t read16(const uint8_t* source, size_t pitch) {
    if constexpr (!half) return vld4q_u8(source);
    auto lo = FrameLayout::halfEight(source, source + pitch);
    auto hi = FrameLayout::halfEight(source + 64, source + pitch + 64);
    uint8x16x4_t result;
    for (int c = 0; c < 4; ++c) result.val[c] = vcombine_u8(lo.val[c], hi.val[c]);
    return result;
}
inline uint8x16_t luma16(uint8x16x4_t p) {
    const auto b = vdupq_n_u8(16), g = vdupq_n_u8(157), r = vdupq_n_u8(47);
    auto lo = vmull_u8(vget_low_u8(p.val[0]), vget_low_u8(b));
    auto hi = vmull_u8(vget_high_u8(p.val[0]), vget_high_u8(b));
    lo = vmlal_u8(lo, vget_low_u8(p.val[1]), vget_low_u8(g));
    hi = vmlal_u8(hi, vget_high_u8(p.val[1]), vget_high_u8(g));
    lo = vmlal_u8(lo, vget_low_u8(p.val[2]), vget_low_u8(r));
    hi = vmlal_u8(hi, vget_high_u8(p.val[2]), vget_high_u8(r));
    return vaddq_u8(vcombine_u8(vrshrn_n_u16(lo, 8), vrshrn_n_u16(hi, 8)), b);
}
inline int16x8_t mean16(uint8x16_t a, uint8x16_t b) {
    return vreinterpretq_s16_u16(vrshrq_n_u16(vpadalq_u8(vpaddlq_u8(a), b), 2));
}
inline uint8x8_t chroma8(int16x8_t sample) {
    return vadd_u8(vreinterpret_u8_s8(vrshrn_n_s16(sample, 8)), vdup_n_u8(128));
}
inline uint8x8_t luma(uint8x8x4_t p) {
    auto y = vmull_u8(p.val[0], vdup_n_u8(16));
    y = vmlal_u8(y, p.val[1], vdup_n_u8(157));
    y = vmlal_u8(y, p.val[2], vdup_n_u8(47));
    return vadd_u8(vrshrn_n_u16(y, 8), vdup_n_u8(16));
}
inline int16x4_t mean(uint8x8_t a, uint8x8_t b) {
    return vreinterpret_s16_u16(vrshr_n_u16(vadd_u16(vpaddl_u8(a), vpaddl_u8(b)), 2));
}
inline uint8x8_t chromaBytes(int16x4_t value) {
    auto c = vadd_s16(vrshr_n_s16(value, 8), vdup_n_s16(128));
    return vqmovun_s16(vcombine_s16(c, c));
}
inline void chroma(int16x4_t value, uint8_t* destination) {
    uint8_t result[8];
    vst1_u8(result, chromaBytes(value));
    std::memcpy(destination, result, 4);
}
inline void chromaPair(int16x4_t cb, int16x4_t cr, uint8_t* target) {
    vst1_u8(target, vzip1_u8(chromaBytes(cb), chromaBytes(cr)));
}
#endif

// D3D textures may include row padding. In half mode each output row
// consumes two source rows. Keep the reduced channels in registers and
// convert directly, without a full-size or scanline BGRA intermediate.
template<bool nv12 = false, bool half = false>
inline void convert(const uint8_t* input, int w, int h, uint8_t* output, size_t pitch = 0) noexcept {
    constexpr int step = half ? 8 : 4;
    if (!pitch) pitch = size_t(w) * step;
    const size_t rowPitch = pitch * (half ? 2 : 1);
    auto* uv = output + size_t(w) * h;
    auto* u = uv;
    auto* v = u + size_t(w) * h / 4;
    for (int y = 0; y < h; y += 2) {
        const auto* a = input + size_t(y) * rowPitch;
        const auto* b = a + rowPitch;
        auto* dst = output + size_t(y) * w;
        int x = 0;
        auto store = [&](auto cb, auto cr) {
            if constexpr (nv12) {
                chromaPair(cb, cr, uv + x);
            } else {
                chroma(cb, u + x / 2); chroma(cr, v + x / 2);
            }
        };
#if defined(_M_X64) || defined(__x86_64__)
        for (; x + 8 <= w; x += 8) {
            const auto first = read<half>(a + x * step, pitch), second = read<half>(b + x * step, pitch);
            luma(first, dst + x); luma(second, dst + w + x);
            const auto blue = mean(first.b, second.b), green = mean(first.g, second.g), red = mean(first.r, second.r);
            store(_mm_sub_epi16(scaled(blue, 112), _mm_add_epi16(scaled(green, 86), scaled(red, 26))),
                  _mm_sub_epi16(scaled(red, 112), _mm_add_epi16(scaled(green, 102), scaled(blue, 10))));
        }
#elif defined(_M_ARM64) || defined(__aarch64__)
        for (; x + 16 <= w; x += 16) {
            const auto first = read16<half>(a + x * step, pitch), second = read16<half>(b + x * step, pitch);
            vst1q_u8(dst + x, luma16(first)); vst1q_u8(dst + w + x, luma16(second));
            const auto blue = mean16(first.val[0], second.val[0]);
            const auto green = mean16(first.val[1], second.val[1]);
            const auto red = mean16(first.val[2], second.val[2]);
            const auto cb = chroma8(vmlsq_n_s16(vmlsq_n_s16(vmulq_n_s16(blue, 112), green, 86), red, 26));
            const auto cr = chroma8(vmlsq_n_s16(vmlsq_n_s16(vmulq_n_s16(red, 112), green, 102), blue, 10));
            if constexpr (nv12) {
                uint8x8x2_t pair{};
                pair.val[0] = cb; pair.val[1] = cr;
                vst2_u8(uv + x, pair);
            } else { vst1_u8(u + x / 2, cb); vst1_u8(v + x / 2, cr); }
        }
        for (; x + 8 <= w; x += 8) {
            const auto first = half ? FrameLayout::halfEight(a + x * step, a + x * step + pitch) : vld4_u8(a + x * step);
            const auto second = half ? FrameLayout::halfEight(b + x * step, b + x * step + pitch) : vld4_u8(b + x * step);
            vst1_u8(dst + x, luma(first)); vst1_u8(dst + w + x, luma(second));
            auto blue = mean(first.val[0], second.val[0]);
            auto green = mean(first.val[1], second.val[1]);
            auto red = mean(first.val[2], second.val[2]);
            store(vmls_n_s16(vmls_n_s16(vmul_n_s16(blue, 112), green, 86), red, 26),
                  vmls_n_s16(vmls_n_s16(vmul_n_s16(red, 112), green, 102), blue, 10));
        }
#endif
        // Odd multiples of two are valid for arbitrary window/region sizes.
        for (; x < w; x += 2) {
            int blue = 0, green = 0, red = 0;
            for (int row = 0; row < 2; ++row) for (int col = 0; col < 2; ++col) {
                const auto* pixel = (row ? b : a) + (x + col) * step;
                auto channel = [&](int c) -> int {
                    if constexpr (half)
                        return (pixel[c] + pixel[c+4] + pixel[c+pitch] + pixel[c+pitch+4] + 2) >> 2;
                    return pixel[c];
                };
                const int bb = channel(0), gg = channel(1), rr = channel(2);
                blue += bb; green += gg; red += rr;
                dst[row * w + x + col] = uint8_t(16 + ((16 * bb + 157 * gg + 47 * rr + 128) >> 8));
            }
            blue = (blue + 2) / 4; green = (green + 2) / 4; red = (red + 2) / 4;
            auto cb = uint8_t(128 + ((112 * blue - 86 * green - 26 * red + 128) >> 8));
            auto cr = uint8_t(128 + ((112 * red - 102 * green - 10 * blue + 128) >> 8));
            if constexpr (nv12) { uv[x] = cb; uv[x + 1] = cr; }
            else { u[x / 2] = cb; v[x / 2] = cr; }
        }
        if constexpr (nv12) uv += w;
        else { u += w / 2; v += w / 2; }
    }
}
} // namespace planar
