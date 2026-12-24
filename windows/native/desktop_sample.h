#pragma once

#include <array>
#include <cstddef>
#include <cstdint>

// A desktop BitBlt need not be atomic with another application's drawing.
// Check a sparse grid for a broad, abrupt transition from unchanged rows
// (or columns) to newly painted ones. Never blend, patch or drop a frame:
// if this looks like a partial repaint, read the same rectangle again.
// A second copy can still cross the moving boundary. Allow one more
// complete copy after the compositor has had time to finish.
namespace desktop_sample {
struct Statistics {
    long long retries = 0, changed = 0, settling = 0, settledChanges = 0;
};

class Continuity {
    static constexpr int side = 16;
    struct Pixel {
        uint8_t b, g, r;
        bool operator==(const Pixel&) const = default;
    };
    using Grid = std::array<Pixel, side * side>;
    Grid previous{};
    bool valid = false;
    int cooldown = 0;

    static Grid inspect(const uint8_t* data, int width, int height) noexcept {
        Grid cells;
        for (int y = 0; y < side; ++y) {
            const int row = (2 * y + 1) * height / (2 * side);
            const auto* line = data + size_t(row) * width * 4;
            for (int x = 0; x < side; ++x) {
                const int col = (2 * x + 1) * width / (2 * side);
                const auto* sample = line + col * 4;
                cells[y * side + x] = {sample[0], sample[1], sample[2]};
            }
        }
        return cells;
    }

    static bool boundary(const Grid& prior, const Grid& current) noexcept {
        struct Line { int same{}, changed{}; };
        Line rows[side]{}, columns[side]{};
        auto delta = [](int a, int b) { return a > b ? a - b : b - a; };
        for (int i = 0; i < side * side; ++i) {
            const auto a = prior[i], b = current[i];
            auto& row = rows[i / side];
            auto& column = columns[i % side];
            const int db = delta(a.b, b.b), dg = delta(a.g, b.g), dr = delta(a.r, b.r);
            if (db <= 3 && dg <= 3 && dr <= 3) {
                ++row.same; ++column.same;
            } else if (db >= 40 || dg >= 40 || dr >= 40) {
                ++row.changed; ++column.changed;
            }
        }
        auto discontinuity = [](const Line& a, const Line& b) {
            return (a.same >= 12 && b.changed >= 12) || (b.same >= 12 && a.changed >= 12);
        };
        // A single ambiguous row (text, pointer or another small overlay)
        // should not hide the boundary between large adjacent regions.
        for (int i = 1; i < side; ++i) {
            if (discontinuity(rows[i - 1], rows[i]) || discontinuity(columns[i - 1], columns[i])) return true;
            if (i >= 2 && (discontinuity(rows[i - 2], rows[i]) || discontinuity(columns[i - 2], columns[i]))) return true;
        }
        return false;
    }

public:
    // The caller owns a BGRA DIB. There is only one instance per active
    // desktop surface, destroyed at pause. Ignore the unused fourth byte.
    template<class Copy>
    bool read(const uint8_t* data, int w, int h, Statistics& stats, Copy copy) noexcept {
        if (!copy()) return false;
        if (w < side || h < side) return true;
        auto now = inspect(data, w, h);
        if (cooldown > 0) --cooldown;
        else if (valid && previous != now && boundary(previous, now)) {
            ++stats.retries;
            if (!copy()) return false;
            auto fresh = inspect(data, w, h);
            if (boundary(previous, fresh)) {
                ++stats.settling;
                if (!copy()) return false;
                auto settled = inspect(data, w, h);
                if (settled != fresh) ++stats.settledChanges;
                fresh = settled;
            }
            if (now != fresh) ++stats.changed;
            now = fresh;
            // Bound extra copies when a scrolling application repeatedly
            // changes everything below a fixed toolbar.
            cooldown = 2;
        }
        previous = now;
        valid = true;
        return true;
    }
};
}
