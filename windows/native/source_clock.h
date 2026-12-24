#pragma once
#include <algorithm>
#include <cstdint>

// Keep the cursor and audio clocks running during still sections. A hold
// extends a video sample, without pretending that a new picture was read.
// Bound the interval between recovery samples so a motionless window still
// advances a fragmented recording. Times are active QPC ticks (100 ns).
struct SourceClock {
    static constexpr int64_t checkpoint = 2000000; // 200 ms
    int64_t last = -1, admitted = 0, checkpoints = 0, adjusted = 0;
    bool advance(bool changed, int64_t tick, int64_t duration, int64_t source) noexcept {
        if (last < 0) {
            last = 0;
        } else if (!changed) {
            if (tick - last < checkpoint) return false;
            ++checkpoints;
            last = tick;
        } else {
            // Pre-roll, a reset clock, a recreated pool or a late callback
            // must never create a backwards timestamp or a future picture.
            if (source < tick - 500000 || source > tick + duration - 10000 || source < last + 10000) {
                ++adjusted;
                source = tick;
            }
            last = std::max(last + 10000, source);
        }
        ++admitted;
        return true;
    }
};
