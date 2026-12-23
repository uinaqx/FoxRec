#pragma once
#include <algorithm>
#include <cstdint>

// Keep the common clock paused until a compatibility capture has seen an
// uninterrupted resume request for two frame periods. The GDI desktop path
// has no per-surface timestamp. Never sample it during the settling interval.
class ResumeWindow {
    std::int64_t readyAt = 0;
public:
    bool hold(bool activePause, bool requested, std::int64_t now, int desktopFps) {
        if (!activePause || requested || desktopFps <= 0) {
            readyAt = 0;
            return requested;
        }
        if (!readyAt) readyAt = now + std::clamp<std::int64_t>(20000000 / desktopFps, 500000, 1000000);
        if (now < readyAt) return true;
        readyAt = 0;
        return false;
    }
};
