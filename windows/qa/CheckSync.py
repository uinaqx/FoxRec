"""Measure fixture flash/tone onsets without audio playback. Uses stdlib and ffmpeg."""
import argparse
import array
import cmath
import math
from pathlib import Path
import subprocess
import wave


def signals(folder):
    with wave.open(str(folder / "system.wav"), "rb") as track:
        channels, rate = track.getnchannels(), track.getframerate()
        if track.getsampwidth() != 2:
            raise ValueError("Expected signed 16-bit PCM")
        hop = rate // 200
        kernel = [cmath.exp(-2j * math.pi * 880 * i / rate) for i in range(hop)]
        levels = []
        while data := track.readframes(hop):
            samples = array.array("h", data)[::channels]
            levels.append(abs(sum(s * k for s, k in zip(samples, kernel))) / hop)
    gate = max(12, max(levels, default=0) * .35)
    tones = [i / 200 for i, level in enumerate(levels) if level > gate and (not i or levels[i-1] <= gate)]
    raw = subprocess.check_output(["ffmpeg", "-nostdin", "-loglevel", "error", "-i", str(folder/"screen.mp4"),
                                   "-vf", "fps=30,scale=1:1,format=gray", "-f", "rawvideo", "-"])
    flashes = [i/30 for i, v in enumerate(raw) if v > 170 and (not i or raw[i-1] <= 170)]
    print("Flash times", flashes, "Tone onsets", tones, "Peak", round(max(levels), 1))
    if tones:
        print("Audio minus video (ms)", [round(1000*(min(tones, key=lambda a: abs(a-t))-t), 1) for t in flashes])
    return tones, rate, len(levels) * hop


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("recording", type=Path)
    parser.add_argument("--clean-demo-audio", type=Path)
    args = parser.parse_args()
    tones, rate, n = signals(args.recording)
    if args.clean_demo_audio:
        # Reconstruct only test pulses. No workstation audio is distributed.
        data = array.array("h", [0]) * (n * 2)
        for t in tones:
            p = round(t * rate)
            for i in range(min(round(.2 * rate), n-p)):
                sample = round(3300 * math.sin(2*math.pi*880*i/rate))
                data[2*(p+i)] = data[2*(p+i)+1] = sample
        with wave.open(str(args.clean_demo_audio), "wb") as dest:
            dest.setparams((2, 2, rate, 0, "NONE", "PCM"))
            dest.writeframes(data.tobytes())