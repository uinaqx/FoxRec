// g++ -std=c++20 -O2 windows/qa/FrameLayoutTests.cpp -o frame-test
#include "../native/frame.h"
#include "../native/source_clock.h"
#include "../native/camera_modes.h"
#include <cassert>
#include <iostream>

int main() {
    SourceClock cadence;
    assert(cadence.advance(true, 0, 166666, -300000) && cadence.last == 0);
    assert(!cadence.advance(false, 166666, 166667, -1));
    assert(cadence.advance(true, 333333, 166667, 300123) && cadence.last == 300123);
    assert(cadence.advance(true, 500000, 166666, 280000) && cadence.last == 500000);
    assert(cadence.advance(true, 666666, 166667, 5000000) && cadence.last == 666666);
    assert(!cadence.advance(false, 2666665, 166666, -1));
    assert(cadence.advance(false, 2666666, 166666, -1));
    assert(cadence.checkpoints == 1 && cadence.admitted == 5 && cadence.adjusted == 2);
    for (int fps : {30, 60}) {
        // Emulate one hour of 64 Hz WGC timestamps on each muxer grid.
        for (int timescale : {30000, 60000, 90000}) {
            int64_t units = 0, rawUnits = 0;
            for (int i = 0; i < 3600 * fps; ++i) {
                auto start = (i * 64LL / fps) * 156250, end = ((i + 1) * 64LL / fps) * 156250;
                auto a = SourceClock::muxTime(start), b = SourceClock::muxTime(end);
                assert(std::abs(a - start) <= 167 && b > a);
                units += ((b - a) * timescale + 5000000) / 10000000;
                rawUnits += ((end - start) * timescale + 5000000) / 10000000;
                assert(std::abs(units * 10000000 / timescale - end) <= 168);
            }
            assert(units == 3600 * timescale);
            if (timescale == 60000 && fps == 60) assert(rawUnits - units == 100800);
        }
        SourceClock variable;
        for (int i = 0; i < 200000; ++i) {
            auto t = i * 10000000LL / fps, end = (i + 1) * 10000000LL / fps;
            auto before = variable.last;
            bool fresh = i % 15 < 8;
            if (variable.advance(fresh, t, end - t, t + i % 800000 - 400000)) {
                assert(variable.last > before && variable.last < end);
            } else assert(!fresh && before == variable.last && t - before < SourceClock::checkpoint);
        }
    }
    assert(keepCaptureFrame(60, 1000000, 833333));
    assert(keepCaptureFrame(60, 1000000, 750001));
    assert(keepCaptureFrame(60, 1000000, 666667));
    assert(!keepCaptureFrame(60, 1000000, 666666));
    assert(!keepCaptureFrame(60, 1000000, 1000001));
    assert(!keepCaptureFrame(60, 1000000, 0));
    assert(keepCaptureFrame(30, 1000000, 833333));
    assert(!keepCaptureFrame(30, 1000000, 666666));
    assert(!keepCaptureFrame(0, 1000000, 833333));
    assert(arrivalBudget(60, 166666, 166666, 0) == 60000);
    assert(arrivalBudget(60, 166666, 206666, 0) == 20000);
    assert(!arrivalBudget(60, 166666, 226666, 0));
    assert(!arrivalBudget(60, 1500000, 1500000, 500000));
    assert(arrivalBudget(30, 333333, 333333, 0) == 60000);
    assert(!arrivalBudget(30, 333333, 400000, 0));
    assert(!arrivalBudget(15, 333333, 333333, 0));
    assert((!ColorBudget{40000,246000}.worthUsing(60)));
    assert((!ColorBudget{40000,39200}.worthUsing(60)));
    assert((ColorBudget{32000,21600}.worthUsing(60)));
    assert((!ColorBudget{140000,99000}.worthUsing(60)));
    assert((ColorBudget{140000,99000}.worthUsing(30)));
    ColorBudget load;
    assert(!load.overloaded(246000, 60) && !load.overloaded(10000, 60) && !load.strikes);
    assert(!load.overloaded(246000, 60) && !load.overloaded(246000, 60) && load.overloaded(246000, 60));
    assert(load.overloaded(0, 60));
    CaptureTiming timing;
    assert(timing.readback.p95Ms() == 0 && timing.readback.meanMs() == 0);
    for (int i = 0; i < 19; ++i) timing.readback.add(24999);
    timing.readback.add(900000);
    assert(timing.readback.count == 20 && timing.readback.p95Ms() == 2.5 && timing.readback.meanMs() > 6);
    timing.readback.add(900000);
    assert(timing.readback.p95Ms() >= 50 && timing.readback.maximum == 900000);
    assert(!arrivalBudget(60, 0, 0, timing.lastUpdate));
    timing.sampled(true, false, 0, 0);
    timing.sampled(false, true, 180000, 0);
    timing.sampled(false, true, 360000, 0);
    timing.sampled(true, true, 660000, 1);
    timing.sampled(false, false, 830000, 0);
    timing.writeTime(120000, 60); timing.writeTime(170000, 60);
    assert(timing.held == 3 && timing.longestHold == 2 && timing.lastUpdate == 660000 &&
        timing.lateArrivals == 1 && timing.missed == 1 && timing.slowWrites == 1 && timing.maxWrite == 170000);
    FrameLayout frame;
    frame.reset(2, 2, 2, 2);
    const uint8_t samples[]{0,0,0,255, 255,0,0,255, 16,16,16,16,
                            0,255,0,255, 255,255,0,255, 16,16,16,16};
    uint8_t output[2 * 2 * 4]{};
    frame.copy(output, samples, 12);
    assert(!std::memcmp(output, samples, 8) && !std::memcmp(output + 8, samples + 12, 8));
    uint8_t tight[17]{};
    frame.copy(tight, output, 8);
    assert(!std::memcmp(output, tight, 16) && tight[16] == 0);
    frame.reset(2, 2, 8, 4);
    uint8_t scaled[8 * 4 * 4]{};
    frame.copy(scaled, samples, 12);
    assert(scaled[4 * 3] == 64 && scaled[4 * 4] == 191);
    assert(scaled[4 * 2 + 3] == 255 && scaled[4 * 1 + 3] == 0);
    assert(frame.x(0) == .25 && frame.x(2) == .75 && frame.y(1) == .5);
    for (int i = 2; i < 200; ++i) {
        frame.reset(i, 211 - i, 128, 72);
        assert(frame.x(0) >= 0 && frame.y(0) >= 0);
        assert(frame.x(i) <= 1 && frame.y(211 - i) <= 1);
        assert(std::abs(frame.x(i / 2.) - .5) <= .5 / 128);
        assert(std::abs(frame.y((211 - i) / 2.) - .5) <= .5 / 72 + 1e-10);
        std::vector<uint8_t> src(i * (211 - i) * 4, 123);
        std::vector<uint8_t> dst(128 * 72 * 4 + 1, 47);
        frame.copy(dst.data(), src.data(), i * 4);
        assert(dst.back() == 47 && dst[((frame.top + frame.drawH / 2) * 128 + frame.left + frame.drawW / 2) * 4] == 123);
    }
    assert(videoBitrate(1920, 1080, 30, false, false) == 12441600);
    assert(videoBitrate(1920, 1080, 30, true, true) < videoBitrate(1920, 1080, 30, true, false));
    const uint8_t nv12[] = {16, 235, 81, 145, 128, 128};
    const uint8_t padded[] = {16, 235, 7, 7, 81, 145, 7, 7, 128, 128, 7, 7};
    const uint8_t yuy[] = {16, 108, 235, 98, 7, 7, 81, 148, 145, 158, 7, 7};
    uint8_t packed[7]{0,0,0,0,0,0,99};
    assert(cameraNV12(padded, 12, 2, 2, 4, false, packed, 6));
    assert(!std::memcmp(packed, nv12, 6) && packed[6] == 99);
    assert(cameraNV12(yuy, 12, 2, 2, 6, true, packed, 6));
    assert(!std::memcmp(packed, nv12, 6) && packed[6] == 99);
    assert(!cameraNV12(yuy, 11, 2, 2, 6, true, packed, 6));
    assert(!cameraNV12(yuy, 12, 2, 2, 6, true, packed, 5));
    assert(!cameraNV12(padded, 12, 2, 2, SIZE_MAX, false, packed, 6));
    const uint8_t aperture[24] = {0,0,0,0, 0,0,0,0, 0,0,16,235, 0,0,81,145, 7,7,7,7, 7,7,128,128};
    assert(cropCameraNV12(aperture, sizeof(aperture), 4,4, 2,2, 2,2, packed,6));
    assert(!std::memcmp(packed, nv12, 6) && packed[6] == 99);
    assert(!cropCameraNV12(aperture, 23, 4,4, 2,2, 2,2, packed,6));
    assert(!cropCameraNV12(aperture, 24, 4,4, 1,2, 2,2, packed,6));
    assert(!cropCameraNV12(aperture, 24, 4,4, 2,2, 2,4, packed,6));
    assert(!cropCameraNV12(aperture, 24, 4,4, 2,2, 2,2, packed,5));
    uint8_t preview[16]{};
    assert(cameraThumbnail(nv12, 6, 2, 2, preview, 2, 2));
    assert(preview[0] == 0 && preview[4] == 255 && preview[8] == preview[9] && preview[15] == 255);
    assert(!cameraThumbnail(nv12, 5, 2, 2, preview, 2, 2));
    assert(cameraModeScore(1920, 1080, 30, 1, true, 720, 30) < 0);
    assert(cameraModeScore(1280, 720, 30000, 1001, true, 720, 30) > 0);
    assert(cameraModeScore(720, 1280, 30, 1, true, 720, 30) > 0);
    assert(cameraModeScore(640, 480, 30, 1, true, 480, 30) > 0);
    assert(cameraModeScore(3840, 2160, 30, 1, true, 0, 30) < 0);
    assert(cameraModeScore(3840, 2160, 30, 1, true, 2160, 30) > 0);
    assert(cameraModeScore(1280, 720, 60, 1, true, 0, 30) < 0);
    assert(cameraModeScore(1280, 720, 30, 0, true, 0, 30) < 0);
    assert(cameraModeScore(1281, 720, 30, 1, true, 0, 30) < 0);
    assert(cameraModeScore(1280, 720, 30, 1, true, 0, 30) > cameraModeScore(1280, 720, 30, 1, false, 0, 30));
    std::cout << "PASS camera conversion, padded row pitch, letterbox placement, pointer mapping, bitrate\n";
}
