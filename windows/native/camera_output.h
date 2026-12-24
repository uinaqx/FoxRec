#pragma once
#include "media.h"
#include "source_clock.h"

// A nominal camera mode of 30/60 can be 30000/1001 or 60000/1001
// in the device clock. A late callback can also create a longer sample.
// Hold one owned buffer until we know the next PTS. Never retain a device
// sample, block the source reader on a wall-clock wait or create filler.
class CameraOutput {
    com_ptr<IMFMediaBuffer> pending;
    int64_t start = -1;

    static int64_t endpoint(int64_t time, int fps) noexcept {
        if (fps == 60 || fps == 30) return SourceClock::muxTime(time);
        int64_t rest = time % 10000;
        return time - rest + (((rest * fps + 5000) / 10000) * 10000 + fps / 2) / fps;
    }
    void finish(Movie& movie, int64_t end) {
        com_ptr<IMFSample> sample;
        check_hresult(MFCreateSample(sample.put()));
        check_hresult(sample->AddBuffer(pending.get()));
        movie.write(sample.get(), start, end - start);
        pending = nullptr;
    }
public:
    void append(Movie& movie, com_ptr<IMFMediaBuffer> pixels, int64_t pts) {
        int64_t now = endpoint(pts, movie.rate);
        if (pending) {
            if (now <= start) now = endpoint(start + (10000 + movie.rate - 1) / movie.rate, movie.rate);
            finish(movie, now);
        }
        pending = std::move(pixels);
        start = now;
    }
    void close(Movie& movie, int64_t elapsed) {
        if (!pending) return;
        const int64_t step = 10000000 / movie.rate;
        // A disconnected device must not freeze a stale picture over the
        // rest of the screen recording. Only trim within the final sample.
        int64_t end = endpoint(elapsed, movie.rate);
        if (end <= start || end - start > step * 2) end = endpoint(start + step, movie.rate);
        finish(movie, end);
    }
};
