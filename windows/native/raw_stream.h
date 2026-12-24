#pragma once
#include <cstddef>
#include <cstdint>
#include <stdexcept>
#include <string_view>
#include <vector>

// Uncompressed, top-down I420 frames for FFmpeg's Matroska demuxer. A raw
// video pipe alone cannot carry presentation timestamps when capture drops
// frames. One cluster per frame lets us write live, without seeking on stdin.
namespace raw_stream {
using Buffer = std::vector<uint8_t>;

inline void number(Buffer& out, uint64_t value, unsigned count) {
    while (count) out.push_back(static_cast<uint8_t>(value >> (--count * 8)));
}
inline void prefix(Buffer& out, uint32_t id, uint64_t length) {
    number(out, id, id <= 0xff ? 1 : id <= 0xffff ? 2 : id <= 0xffffff ? 3 : 4);
    unsigned bytes = 1;
    while (bytes < 8 && length >= (1ULL << (7 * bytes)) - 1) ++bytes;
    number(out, length | (1ULL << (7 * bytes)), bytes);
}
inline void value(Buffer& out, uint32_t id, uint64_t n) {
    unsigned bytes = 1;
    while (bytes < 8 && (n >> (8 * bytes))) ++bytes;
    prefix(out, id, bytes); number(out, n, bytes);
}
inline void append(Buffer& out, uint32_t id, const Buffer& data) {
    prefix(out, id, data.size());
    out.insert(out.end(), data.begin(), data.end());
}
inline void text(Buffer& out, uint32_t id, std::string_view data) {
    prefix(out, id, data.size());
    out.insert(out.end(), data.begin(), data.end());
}

inline Buffer header(int width, int height, int fps, bool timed = false, bool nv12 = false) {
    if (width < 2 || width > 16384 || height < 2 || height > 16384 || (width & 1) || (height & 1) || fps <= 0)
        throw std::runtime_error("Invalid video format");
    Buffer out, ebml, info, tracks, track, video, dib;
    value(ebml, 0x4286, 1); value(ebml, 0x42f7, 1);
    value(ebml, 0x42f2, 4); value(ebml, 0x42f3, 8);
    text(ebml, 0x4282, "matroska"); value(ebml, 0x4287, 4); value(ebml, 0x4285, 2);
    append(out, 0x1a45dfa3, ebml);
    number(out, 0x18538067, 4);
    number(out, 0x01ffffffffffffffULL, 8); // unbounded, streaming Segment
    value(info, 0x2ad7b1, timed ? 1000 : 1000000); // microseconds for edited VFR
    text(info, 0x4d80, "FoxRec"); text(info, 0x5741, "FoxRec");
    append(out, 0x1549a966, info);
    value(track, 0xd7, 1); value(track, 0x73c5, 1); value(track, 0x83, 1);
    value(track, 0x23e383, 1000000000ULL / fps);
    text(track, 0x86, "V_MS/VFW/FOURCC");
    // BITMAPINFOHEADER is little endian regardless of the producer's platform.
    auto field = [&](uint32_t x) {
        for (int i = 0; i < 4; ++i) dib.push_back(static_cast<uint8_t>(x >> (i * 8)));
    };
    field(40); field(width); field(height); field(0x000c0001);
    field(nv12 ? 0x3231564e : 0x30323449); field(static_cast<uint32_t>(width * height * 3 / 2));
    field(0); field(0); field(0); field(0);
    append(track, 0x63a2, dib);
    value(video, 0xb0, width); value(video, 0xba, height);
    append(track, 0xe0, video);
    append(tracks, 0xae, track);
    append(out, 0x1654ae6b, tracks);
    return out;
}

// BlockDuration keeps the final picture visible all the way to OUT, even
// when the whole edit is one still. Round absolute boundaries, not deltas.
// Return only the prefix. The caller writes the leased image bytes next.
inline Buffer timedFrame(int first, int copies, int fps, size_t bytes) {
    if (first < 0 || copies < 1 || fps <= 0 || !bytes) throw std::invalid_argument("Invalid duration");
    auto at = [fps](int64_t frame) { return (frame * 1000000 + fps / 2) / fps; };
    const auto begin = at(first), end = at(int64_t(first) + copies);
    Buffer out, cluster, block;
    value(cluster, 0xe7, begin);
    value(block, 0x9b, end - begin);
    prefix(block, 0xa1, 4 + bytes); number(block, 0x81000000, 4);
    prefix(cluster, 0xa0, block.size() + bytes);
    cluster.insert(cluster.end(), block.begin(), block.end());
    prefix(out, 0x1f43b675, cluster.size() + bytes);
    out.insert(out.end(), cluster.begin(), cluster.end());
    return out;
}

inline Buffer frame(uint64_t time100ns, size_t byteCount) {
    Buffer out, cluster;
    value(cluster, 0xe7, (time100ns + 5000) / 10000);
    prefix(cluster, 0xa3, byteCount + 4);
    number(cluster, 0x81000080, 4); // track 1, timestamp offset 0, keyframe
    prefix(out, 0x1f43b675, cluster.size() + byteCount);
    out.insert(out.end(), cluster.begin(), cluster.end());
    return out;
}
} // namespace raw_stream
