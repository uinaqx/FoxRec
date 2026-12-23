#pragma once
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <vector>

// A client can start successfully well before its first capture packet.
// A genuinely idle playback endpoint may never produce a loopback packet.
// Deadlines use the recorder's monotonic clock in 100 ns units.
struct AudioWarmup {
    static constexpr std::int64_t overall = 40000000;
    static constexpr std::int64_t firstPacket = 30000000;
    static constexpr std::int64_t idlePlayback = 1200000;

    static constexpr bool expired(std::int64_t elapsed, bool knownIdle) noexcept {
        return elapsed >= (knownIdle ? idlePlayback : firstPacket);
    }
};

// All positions here are measured in stereo frames at the negotiated 48 kHz.
// Device packets are normally contiguous even when their QPC timestamps have
// a few milliseconds of jitter. Correct real clock skew gradually, without
// adding silence and then deleting valid audio on the very next packet.
struct AudioPacket {
    std::int64_t silence{};
    std::uint32_t skip{}, input{}, output{};
};

class AudioClock {
    bool started = false;
    std::uint64_t nextDevice = 0;
    std::int64_t lastPause = 0;
    double filtered = 0, fractional = 0;
    std::uint32_t farFrames = 0;
public:
    AudioPacket align(std::int64_t target, std::int64_t written, std::uint32_t count,
                      std::uint64_t device, std::int64_t pause, bool discontinuity) {
        std::int64_t error = target - written;
        bool gap = device > nextDevice && device - nextDevice >= 96;
        nextDevice = device + count;
        bool resumed = pause != lastPause;
        lastPause = pause;
        farFrames = std::abs(error) > 4800 ? farFrames + count : 0;
        if (!started || resumed || ((gap || discontinuity) && std::abs(error) > 960) || farFrames >= 24000) {
            // New device, first frame after a pause or a true interruption.
            // Drop any preroll that predates the recording's active interval.
            auto skip = static_cast<std::uint32_t>(std::clamp<std::int64_t>(-error, 0, count));
            started = skip < count;
            filtered = fractional = 0;
            farFrames = 0;
            return {std::max<std::int64_t>(0, error), skip, count - skip, count - skip};
        }
        // Low-pass the error over about a second. A 10 ms dead band absorbs
        // scheduling jitter. Limit fine correction to 0.2% of the stream.
        filtered += (std::clamp<double>(static_cast<double>(error), -4800, 4800) - filtered) *
                    std::min(1., count / 48000.);
        double drift = filtered - std::clamp(filtered, -480., 480.);
        fractional += std::clamp(drift / 96000., -.002, .002) * count;
        int adjust = count >= 2 ? static_cast<int>(std::round(fractional)) : 0;
        fractional -= adjust;
        return {0, 0, count, static_cast<std::uint32_t>(static_cast<std::int64_t>(count) + adjust)};
    }
};

// Only used for the occasional drift-corrected packet. Preserve both channel
// endpoints and interpolate whole stereo frames without assuming alignment.
inline const char* stretchStereo(const char* in, std::uint32_t frames, std::uint32_t output,
                                 std::vector<std::int16_t>& scratch) {
    if (!in || frames == output || frames < 2 || output < 2) return in;
    scratch.resize(static_cast<size_t>(output) * 2);
    for (std::uint32_t i = 0; i < output; ++i) {
        double x = i * static_cast<double>(frames - 1) / (output - 1);
        auto left = std::min(static_cast<std::uint32_t>(x), frames - 2);
        std::int16_t values[4];
        std::memcpy(values, in + static_cast<size_t>(left) * 4, sizeof(values));
        for (int channel = 0; channel < 2; ++channel)
            scratch[i * 2 + channel] = static_cast<std::int16_t>(std::round(
                values[channel] + (values[channel + 2] - values[channel]) * (x - left)));
    }
    return reinterpret_cast<const char*>(scratch.data());
}
