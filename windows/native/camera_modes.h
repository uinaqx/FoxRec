#pragma once
#include <algorithm>
#include <cmath>

// Request the highest compatible detail under the selected ceiling. A
// driver with no matching format still gets a chance to negotiate its default.
inline double cameraModeScore(unsigned width, unsigned height, unsigned n, unsigned d,
                              bool nv12, int preferred, int fps) noexcept {
    if (width < 2 || height < 2 || (width & 1) || (height & 1) || !d || !n || fps < 1) return -1;
    const auto shortEdge = std::min(width, height), longEdge = std::max(width, height);
    const unsigned limit = preferred == 480 || preferred == 720 || preferred == 2160 ? preferred : 1080;
    const double rate = static_cast<double>(n) / d;
    if (shortEdge > limit || longEdge > (limit == 480 ? 854u : limit * 16 / 9) ||
        rate < 12 || rate > fps + .5) return -1;
    const double area = static_cast<double>(width) * height;
    return area * std::min(1., rate / fps) + (nv12 ? 1 : 0);
}
