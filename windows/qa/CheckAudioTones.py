"""Check a synthetic dual-endpoint recording. Requires numpy.

Supply a 440 Hz signal to a virtual microphone and an independent 880 Hz
signal to the selected Windows output. Do not play the two on the same sink.
Record with LongCapture.exe --audio on a test machine, then run this script.
"""

import argparse
import csv
import json
from pathlib import Path
import wave

import numpy as np


def validate(condition, reason):
    if not condition:
        raise ValueError(reason)


def measures(file, expected, duration):
    # Stream one second at a time. The full input can be several gigabytes.
    with wave.open(str(file), "rb") as f:
        fmt = (f.getnchannels(), f.getsampwidth(), f.getframerate())
        validate(fmt == (2, 2, 48000), f"unexpected output format {fmt}")
        length = f.getnframes() / 48000
        validate(abs(length - duration) < 0.10, f"{file.name}: clock mismatch {length}s vs {duration}s")
        report = file.with_name(file.stem + "-stats.json")
        if report.exists():
            data = json.loads(report.read_text())
            validate(data["rate"] == f.getframerate() and data["outputFrames"] == f.getnframes(), "capture counter mismatch")
            validate(data["packets"] > 0 and data["inputFrames"] > 0 and
                     data["deviceZeroFrames"] + data["silentFrames"] <= data["inputFrames"], "invalid device statistics")
            print(f"{file.stem} source zero frames {data['deviceZeroFrames']}, silent flag {data['silentFrames']}, "
                  f"inserted {data['insertedFrames']}, interruptions {data['discontinuities']}, max packet interval "
                  f"{data['maxPacketGapMs']} ms, endpoint buffer {data['bufferFrames']} frames")
            if "firstPacketMs" in data:
                print(f"{file.stem} first packet {data['firstPacketMs']} ms after client start, "
                      f"initial padding {data['leadingPaddingFrames']} frames, warmup expired {data['warmupExpired']}")
        k = np.arange(48000 // 2 + 1)
        own = (k >= expected - 5) & (k <= expected + 5)
        other = abs(k - (1320 - expected)) <= 5
        taper = np.hanning(48000)[:, None]
        margins = []
        hits = []
        silence = total = 0
        leading = longest = pending = 0
        # A long recording can pass the average silence limit while losing
        # the entire first syllable. Count consecutive all-zero stereo frames,
        # retaining runs over one-second windows and the final partial window.
        while chunk := f.readframes(48000):
            samples = np.frombuffer(chunk, dtype="<i2").reshape((-1, 2))
            both_zero = np.frombuffer(chunk, dtype="<u4") == 0
            edges = np.flatnonzero(np.diff(both_zero, prepend=False, append=False))
            starts, stops = edges[0::2], edges[1::2]
            if starts.size:
                lengths = stops - starts
                if starts[0] == 0:
                    lengths[0] += pending
                    if leading == total // 2:
                        leading = int(lengths[0])
                longest = max(longest, int(lengths.max()))
                pending = int(lengths[-1]) if stops[-1] == samples.shape[0] else 0
            else:
                pending = 0
            silence += np.count_nonzero(samples == 0)
            total += samples.size
            if samples.shape[0] < 48000:
                break
            spectrum = np.abs(np.fft.rfft(samples * taper, axis=0))
            peak = np.argmax(spectrum, axis=0)
            hits.append(bool(np.all(np.abs(peak - expected) <= 3)))
            strength = np.amax(spectrum[own], axis=0)
            leakage = np.amax(spectrum[other], axis=0)
            margins.append(np.min(20 * np.log10(np.maximum(strength, 1) / np.maximum(leakage, 1))))
        validate(len(hits) > 0, "empty file")
        print(f"{file.name} {length:.6f} s at 48000 Hz, stereo. "
              f"Peak {expected} +/- 3 Hz on both channels in {sum(hits)}/{len(hits)} windows. "
              f"Median isolation {np.median(margins):.1f} dB. Zero samples {100*silence/total:.3f}%.")
        print(f"{file.stem} leading silence {leading/48:.3f} ms, longest silence {longest/48:.3f} ms")
        validate(total == 2 * f.getnframes(), "incomplete PCM payload")
        validate(leading < 2400, "first 50 ms of the test signal missing")
        validate(longest < 4800, "100 ms or more missing from the continuous test signal")
        validate(sum(hits) >= .98 * len(hits), "tone frequency changed")
        validate(np.median(margins) > 30, "channels or sources mixed")
        validate(silence < .015 * total, "too many zero samples")
        return f.getnframes()


def verify(folder):
    with (folder / "soak.csv").open(newline="") as f:
        clock = list(csv.DictReader(f))[-1]
    duration = float(clock["activeSeconds"])
    mic = measures(folder / "mic.wav", 440, duration)
    loopback = measures(folder / "system.wav", 880, duration)
    validate(abs(mic - loopback) / 48000 < 0.0334, "audio tracks ended more than one frame apart")
    print(f"PASS {abs(mic-loopback)} frames difference between system and microphone tracks")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    verify(parser.parse_args().folder)
