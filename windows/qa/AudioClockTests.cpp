#include "../native/audio_clock.h"
#include "../native/resume.h"
#include <cassert>
#include <iostream>

static void run(int direction) {
    AudioClock timer;
    long long written = 0;
    int corrected = 0;
    // Thirty minutes of 10 ms WASAPI packets with scheduling jitter, a
    // +/- 100 ppm device clock and occasional late packet notifications.
    for (int i = 0; i < 180000; ++i) {
        long long sample = i * 480LL;
        long long jitter = i ? ((i * 71) % 1601) - 800 : 0;
        if (i && i % 659 == 0) jitter += 7000;
        auto packet = timer.align(sample + direction * sample / 10000 + jitter, written, 480, sample, 0, false);
        assert(packet.silence == 0 && packet.skip == 0);
        assert(packet.input == 480 && packet.output >= 479 && packet.output <= 481);
        corrected += packet.output != 480;
        written += packet.output;
        assert(std::abs(written - (sample + 480 + direction * sample / 10000)) < 780);
    }
    if (direction == 0) assert(corrected == 0);
    else assert(corrected > 7000);
}

int main() {
    // A delayed microphone or active loopback can take two full seconds
    // to produce the first packet even though IAudioClient::Start succeeded.
    assert(!AudioWarmup::expired(20000000, false));
    assert(AudioWarmup::expired(30000000, false));
    assert(!AudioWarmup::expired(1199999, true));
    assert(AudioWarmup::expired(1200000, true));
    assert(AudioWarmup::overall > AudioWarmup::firstPacket);
    std::cout << "PASS delayed microphone, active playback and idle loopback start bounds\n";
    ResumeWindow gate;
    assert(!gate.hold(false, false, 100, 30));
    assert(gate.hold(false, true, 200, 30));
    assert(gate.hold(true, false, 300, 30));
    assert(gate.hold(true, false, 600300, 30));
    assert(gate.hold(true, true, 650300, 30));
    assert(gate.hold(true, false, 850300, 30));
    assert(gate.hold(true, false, 1450300, 30));
    assert(!gate.hold(true, false, 1550300, 30));
    assert(!gate.hold(true, false, 1550400, 0));
    assert(gate.hold(true, false, 1550500, 60));
    assert(!gate.hold(true, false, 2050500, 60));
    std::cout << "PASS compatibility settling, rapid re-pause and timestamped source resume\n";
    run(0);
    run(1);
    run(-1);
    AudioClock clock;
    auto pre = clock.align(-700, 0, 480, 0, 0, false);
    assert(pre.skip == 480 && pre.output == 0);
    auto start = clock.align(-220, 0, 480, 480, 0, false);
    assert(start.skip == 220 && start.input == 260 && start.output == 260);
    auto resume = clock.align(360, 260, 480, 49060, 10000000, false);
    assert(resume.silence == 100 && resume.skip == 0);
    auto lost = clock.align(48840, 840, 480, 97540, 10000000, true);
    assert(lost.silence == 48000 && lost.output == 480);
    auto overlap = clock.align(49260, 49320, 480, 145960, 20000000, false);
    assert(overlap.skip == 60 && overlap.output == 420);

    std::vector<std::int16_t> scratch;
    std::int16_t values[]{-30000, 30000, -10000, 10000, 10000, -10000, 30000, -30000};
    auto input = reinterpret_cast<const char*>(values);
    assert(stretchStereo(nullptr, 4, 5, scratch) == nullptr);
    assert(stretchStereo(input, 4, 4, scratch) == input);
    stretchStereo(input, 4, 5, scratch);
    assert(scratch.size() == 10 && scratch.front() == -30000 && scratch.back() == -30000);
    for (int i = 0; i < 5; ++i) assert(scratch[i*2] == i*15000-30000 && scratch[i*2] == -scratch[i*2+1]);
    stretchStereo(input, 4, 3, scratch);
    assert(scratch.size() == 6 && scratch[2] == 0 && scratch[3] == 0);
    std::cout << "PASS 30-minute clock skew in both directions, jitter, warm-up, pause, loss and stereo interpolation\n";
}
