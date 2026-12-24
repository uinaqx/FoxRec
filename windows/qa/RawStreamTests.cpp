#include "../native/raw_stream.h"
#include "../native/planar.h"
#include "../native/desktop_sample.h"
#include <cassert>
#include <fstream>
#include <iostream>

static void checkDesktopCopies() {
    using namespace desktop_sample;
    constexpr int w = 96, h = 64;
    std::array<uint8_t, w * h * 4> image;
    auto fill = [&](auto region) {
        for (int y = 0; y < h; ++y) for (int x = 0; x < w; ++x) {
            size_t i = (size_t(y) * w + x) * 4;
            bool changed = region(x, y);
            image[i] = static_cast<uint8_t>((x * 3 + y) % 109 + (changed ? 135 : 0));
            image[i + 1] = static_cast<uint8_t>((x * y) % 73);
            image[i + 2] = static_cast<uint8_t>(y * 2);
            image[i + 3] = 0;
        }
    };
    auto source = [&](bool changed) { fill([=](int, int) { return changed; }); return true; };
    // Both directions, either scan orientation, every partition of the
    // sampling grid. A complete incoming scene needs just one copy.
    for (bool horizontal : {true, false}) for (bool reverse : {true, false}) {
        for (int n = 1; n < 16; ++n) {
            Continuity sequence;
            Statistics stats;
            assert(sequence.read(image.data(), w, h, stats, [&] { return source(false); }));
            int calls = 0;
            bool ok = sequence.read(image.data(), w, h, stats, [&] {
                if (++calls == 2) return source(true);
                fill([&](int x, int y) { return reverse != (horizontal ? y < h * n / 16 : x < w * n / 16); });
                return true;
            });
            assert(ok && calls == 2 && stats.retries == 1 && stats.changed == 1);
            auto actual = image;
            source(true);
            assert(image == actual);
        }
    }
    // Two samples made during the same repaint, including a stationary
    // partial presentation and a boundary advancing between the copies.
    for (bool horizontal : {false, true}) for (bool moving : {true, false}) {
        Continuity progress;
        Statistics observed;
        assert(progress.read(image.data(), w, h, observed, [&] { return source(false); }));
        int count = 0;
        assert(progress.read(image.data(), w, h, observed, [&] {
            if (++count == 3) return source(true);
            int percent = moving && count == 2 ? 48 : 23;
            fill([&](int x, int y) { return horizontal ? 100 * y < h * percent : 100 * x < w * percent; });
            return true;
        }));
        auto result = image;
        source(true);
        assert(result == image && count == 3 && observed.retries == 1 && observed.changed == 1 &&
            observed.settling == 1 && observed.settledChanges == 1);
    }
    Continuity sequence;
    Statistics stats;
    assert(sequence.read(image.data(), w, h, stats, [&] { return source(false); }));
    assert(sequence.read(image.data(), w, h, stats, [&] { return source(true); }));
    assert(sequence.read(image.data(), w, h, stats, [&] {
        for (size_t i = 3; i < image.size(); i += 4) image[i] = 255;
        return true;
    }));
    assert(sequence.read(image.data(), w, h, stats, [&] {
        fill([](int x, int y) { return x > 12 || y > 8; });
        return true;
    }));
    assert(stats.retries == 0);
    auto split = [&] { fill([](int, int y) { return y >= h / 2; }); return true; };
    assert(sequence.read(image.data(), w, h, stats, split));
    assert(stats.retries == 1 && stats.changed == 0 && stats.settling == 1 &&
        stats.settledChanges == 0); // Genuine two-panel content is unchanged.
    for (int n = 0; n < 8; n++) assert(sequence.read(image.data(), w, h, stats, split));
    assert(stats.retries == 1);
    int attempts = 0;
    const bool succeeded = sequence.read(image.data(), w, h, stats, [&] { return ++attempts == 1 && source(true); });
    assert(!succeeded && attempts == 2);
    Continuity interrupted;
    Statistics missing;
    assert(interrupted.read(image.data(), w, h, missing, [&] { return source(false); }));
    attempts = 0;
    assert(!interrupted.read(image.data(), w, h, missing, [&] { return ++attempts < 3 && split(); }));
    assert(attempts == 3 && missing.settling == 1);
    std::array<uint8_t, 16> tiny{};
    assert(sequence.read(tiny.data(), 2, 2, stats, [] { return true; }));
    assert(!sequence.read(tiny.data(), 2, 2, stats, [] { return false; }));
    std::cout << "PASS desktop copy boundaries in both directions, complete frames, stable split, small crop and retry failure\n";
    std::cout << "PASS stationary and advancing repaint boundaries across two incomplete copies, third-copy failure\n";
}

int main(int argc, char** argv) {
    if (argc != 2) return 2;
    checkDesktopCopies();
    // Compare the SIMD and scalar paths for every channel, including
    // non-8-aligned widths and chroma samples at the right edge.
    for (int w = 2; w <= 132; w += 2) {
        raw_stream::Buffer image(w * 2 * 4), planarPixels(w * 3 + 1, 17);
        for (int i = 0; i < int(image.size()); ++i) image[i] = uint8_t(i * 13 + (i * i) / 7 + w);
        planar::convert(image.data(), w, 2, planarPixels.data());
        assert(planarPixels.back() == 17);
        for (int x = 0; x < w; x += 2) {
            uint8_t block[16]{}, small[6]{};
            for (int i = 0; i < 2; i++) std::memcpy(block + i * 8, image.data() + (w*i+x)*4, 8);
            planar::convert(block, 2, 2, small);
            for (int i = 0; i < 4; ++i) assert(planarPixels[(i/2)*w + x + i%2] == small[i]);
            assert(planarPixels[2*w + x/2] == small[4] && planarPixels[2*w + w/2 + x/2] == small[5]);
        }
    }
    // Compare the two capture encoders with identical visible content,
    // padding sentinels, unaligned widths and multiple chroma rows.
    for (int w = 2; w <= 256; w += 2) {
        constexpr int h = 6;
        const size_t pitch = 4 * w + 24, area = w * h;
        raw_stream::Buffer padded(pitch * h, 241), packed(area * 4);
        for (size_t i = 0; i < packed.size(); ++i) packed[i] = uint8_t(i * 19 + i / 11);
        for (int i = 0; i < h; ++i)
            std::memcpy(padded.data() + i * pitch, packed.data() + i * w * 4, w * 4);
        raw_stream::Buffer i420(area * 3 / 2), nv12(area * 3 / 2 + 1, 173);
        planar::convert(packed.data(), w, h, i420.data());
        planar::convert<true>(padded.data(), w, h, nv12.data(), pitch);
        assert(nv12.back() == 173 && !std::memcmp(i420.data(), nv12.data(), area));
        for (size_t i = 0; i < area / 4; ++i) {
            assert(nv12[area + i * 2] == i420[area + i]);
            assert(nv12[area + i * 2 + 1] == i420[area + area / 4 + i]);
        }
    }
    std::cout << "PASS mapped BGRA to NV12 with padded rows and scalar tails, equal to I420\n";
    std::ofstream file(argv[1], std::ios::binary);
    file.exceptions(std::ios::badbit | std::ios::failbit);
    auto emit = [&](const raw_stream::Buffer& b) { file.write(reinterpret_cast<const char*>(b.data()), b.size()); };
    constexpr int width = 320, height = 180;
    emit(raw_stream::header(width, height, 30));
    raw_stream::Buffer pixels(width * height * 4);
    for (int frame = 0; frame < 60; ++frame) {
        if (frame >= 15 && frame < 30) continue;
        for (int y = 0; y < height; ++y) {
            for (int x = 0; x < width; ++x) {
                int i = (y * width + x) * 4;
                pixels[i] = y < height / 2 ? 0 : 255;
                pixels[i + 1] = static_cast<uint8_t>(frame * 3);
                pixels[i + 2] = y < height / 2 ? 255 : 0;
                pixels[i + 3] = 255;
            }
        }
        raw_stream::Buffer yuv(width * height * 3 / 2);
        planar::convert(pixels.data(), width, height, yuv.data());
        emit(raw_stream::frame(frame * 10000000LL / 30, yuv.size()));
        emit(yuv);
    }
    file.close();
    std::cout << "Wrote 45 timestamped I420 frames. Expect red top, blue bottom and 2 seconds.\n";
}
