#pragma once
#include <windows.h>
#include <winrt/base.h>
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <string_view>

// Session-private, write-only statistics. No PCM samples, device identifiers,
// filenames or UI handles cross this mapping. Slot 0 identifies the layout.
class CaptureStatus {
    winrt::handle mapping;
    volatile LONG* slots = nullptr;
public:
    void connect(const wchar_t* name) {
        if (!name || !std::wstring_view(name).starts_with(L"Local\\FoxRec-status-")) return;
        mapping.attach(OpenFileMappingW(FILE_MAP_WRITE, FALSE, name));
        if (!mapping) return;
        slots = static_cast<volatile LONG*>(MapViewOfFile(mapping.get(), FILE_MAP_WRITE, 0, 0, 32));
        if (slots) InterlockedExchange(slots, 0x46525831);
    }
    bool active() const noexcept { return slots != nullptr; }
    void frame() const noexcept { if (slots) InterlockedIncrement(slots + 1); }
    void meter(bool system, int peak) const noexcept {
        if (!slots) return;
        InterlockedExchange(slots + (system ? 2 : 3), peak);
        InterlockedIncrement(slots + (system ? 4 : 5));
    }
    void storage(unsigned long long remaining) const noexcept {
        if (!slots) return;
        InterlockedExchange(slots + 6, static_cast<LONG>(std::min(remaining >> 20, 0x7fffffffULL)));
        InterlockedIncrement(slots + 7);
    }
    ~CaptureStatus() {
        if (slots) UnmapViewOfFile(const_cast<LONG*>(slots));
    }
};
inline CaptureStatus liveStatus;

// One instance per WASAPI thread. Publish the maximum magnitude across
// both channels at 12.5 Hz. Input has already been copied out of WASAPI.
struct PeakMeter {
    int maximum = 0;
    long long last = 0;
    void submit(bool system, const char* stereo, unsigned frames, long long now) noexcept {
        if (!liveStatus.active()) return;
        if (stereo) {
            for (unsigned i = 0; i < frames * 2; ++i) {
                std::int16_t value;
                std::memcpy(&value, stereo + i * 2, 2);
                const int magnitude = value >= 0 ? value : -static_cast<int>(value);
                maximum = std::max(maximum, magnitude);
            }
        }
        if (now - last >= 800000) {
            liveStatus.meter(system, maximum);
            maximum = 0;
            last = now;
        }
    }
};
