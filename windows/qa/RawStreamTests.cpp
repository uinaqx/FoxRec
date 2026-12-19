#include "../native/raw_stream.h"
#include "../native/planar.h"
#include <cassert>
#include <fstream>
#include <iostream>

int main(int argc, char** argv) {
    if (argc != 2) return 2;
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
