#pragma once
#include <windows.h>
#include <psapi.h>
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
    bool extended = false;
public:
    void connect(const wchar_t* name) {
        if (!name || !std::wstring_view(name).starts_with(L"Local\\FoxRec-status-")) return;
        mapping.attach(OpenFileMappingW(FILE_MAP_WRITE, FALSE, name));
        if (!mapping) return;
        extended = std::wstring_view(name).starts_with(L"Local\\FoxRec-status-v2-");
        slots = static_cast<volatile LONG*>(MapViewOfFile(mapping.get(), FILE_MAP_WRITE, 0, 0, extended ? 64 : 32));
        if (slots) InterlockedExchange(slots, 0x46525831);
    }
    bool active() const noexcept { return slots != nullptr; }
    void frame() const noexcept { if (slots) InterlockedIncrement(slots + 1); }
    void screen(bool desktop, int64_t updates, int64_t missed, int64_t dropped, int64_t accepted, bool source) const noexcept {
        if (!slots || !extended) return;
        InterlockedExchange(slots + 9, static_cast<LONG>(updates));
        InterlockedExchange(slots + 10, static_cast<LONG>(missed));
        InterlockedExchange(slots + 11, static_cast<LONG>(dropped));
        InterlockedExchange(slots + 14, static_cast<LONG>(accepted));
        InterlockedExchange(slots + 15, source ? 1 : 0);
        InterlockedExchange(slots + 8, desktop ? 2 : 1);
    }
    void resources(LONG cpu, LONG memoryMiB) const noexcept {
        if (!slots || !extended) return;
        InterlockedExchange(slots + 12, cpu);
        InterlockedExchange(slots + 13, memoryMiB);
    }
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

// Per-recorder working set and CPU use relative to the full computer.
// Sample once per storage heartbeat. No process enumeration, keystrokes,
// window titles, frame contents or device names are needed.
class CaptureResources {
    uint64_t process{}, total{}, idle{};
    static uint64_t value(FILETIME t) noexcept {
        return (uint64_t(t.dwHighDateTime) << 32) | t.dwLowDateTime;
    }
public:
    long cpuPeak = 0, systemPeak = 0, memoryPeak = 0, count = 0;
    void sample() noexcept {
        PROCESS_MEMORY_COUNTERS memory{sizeof(memory)};
        LONG working = 0, cpu = 0;
        if (K32GetProcessMemoryInfo(GetCurrentProcess(), &memory, sizeof(memory))) {
            working = static_cast<LONG>(memory.WorkingSetSize >> 20);
            memoryPeak = std::max(memoryPeak, static_cast<LONG>(memory.PeakWorkingSetSize >> 20));
        }
        FILETIME start{}, end{}, k{}, u{}, idleNow{}, kernel{}, user{};
        if (GetProcessTimes(GetCurrentProcess(), &start, &end, &k, &u) &&
                GetSystemTimes(&idleNow, &kernel, &user)) {
            const auto p = value(k) + value(u), t = value(kernel) + value(user), i = value(idleNow);
            if (total && p >= process && t > total && i >= idle && i - idle <= t - total) {
                auto pct = [elapsed = t - total](uint64_t ticks) {
                    return static_cast<LONG>(std::min(1000., (ticks * 1000.) / elapsed + .5));
                };
                cpu = pct(p - process);
                cpuPeak = std::max(cpuPeak, cpu);
                systemPeak = std::max(systemPeak, pct(t - total - (i - idle)));
                ++count;
            }
            process = p; total = t; idle = i;
        }
        liveStatus.resources(cpu, working);
    }
};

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
