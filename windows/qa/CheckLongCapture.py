"""Measure a LongCapture.cpp test, including every encoded color chart frame."""

import argparse
import csv
from fractions import Fraction
import json
from pathlib import Path
import subprocess


def check(condition, message):
    if not condition:
        raise ValueError(message)


def verify(folder, seconds, tools=None):
    probe = str(tools / "ffprobe.exe") if tools else "ffprobe"
    decode = str(tools / "ffmpeg.exe") if tools else "ffmpeg"
    movie = str(folder / "screen.mp4")
    stats = json.loads((folder / "capture-stats.json").read_text())
    with (folder / "soak.csv").open(newline="") as f:
        clock = list(csv.DictReader(f))[-1]
    elapsed, paused = map(float, (clock["activeSeconds"], clock["pausedSeconds"]))
    interval = min(60, max(3, seconds // 3))
    expected_pauses = (seconds - 2) // interval
    check(int(clock["pauses"]) == expected_pauses and paused >= expected_pauses - 0.03, "pause clock")
    check(abs(float(clock["wallSeconds"]) - elapsed - paused) < 0.1, "pause accounting")
    check(abs(elapsed - seconds) < 0.25, "unexpected test duration")
    with (folder / "pointer.csv").open(newline="") as f:
        times = [float(row["time"]) for row in csv.DictReader(f)]
    check(len(times) == stats["samples"], "pointer / capture count mismatch")
    check(all(a <= b for a, b in zip(times, times[1:])), "cursor timestamps went backward")
    check(times[0] < 0.1 and abs(times[-1] - seconds) < 0.25, "pointer drift")
    metadata = json.loads(subprocess.check_output([
        probe, "-v", "error", "-show_entries", "stream=width,height,codec_name,duration,avg_frame_rate", "-of", "json", movie
    ]))["streams"]
    check(len(metadata) == 1, "expected only screen, no audio")
    stream = metadata[0]
    check((stream["width"], stream["height"], stats["targetFps"], stream["codec_name"]) ==
          (640, 360, 30, "h264"), "stream format")
    # Media Foundation retains source timestamps. A dropped screen sample
    # must not shift all later transitions by treating the file as CFR.
    variable = stats.get("writer") == "media-foundation"
    if variable:
        pts_output = subprocess.check_output([
            probe, "-v", "error", "-select_streams", "v:0", "-show_entries",
            "frame=best_effort_timestamp_time", "-of", "csv=p=0", movie
        ], text=True)
        pts = [float(line.split(",")[0]) for line in pts_output.splitlines() if line and line[0].isdigit()]
        gaps = [b - a for a, b in zip(pts, pts[1:])]
        check(pts and gaps and min(gaps) > 0 and max(gaps) < .5, "non-monotonic or stalled video")
        check(abs(float(Fraction(stream["avg_frame_rate"])) - 30) < .3, "unexpected average frame rate")
        print(f"Media Foundation max presentation gap {max(gaps):.4f} s")
    else:
        check(stream["avg_frame_rate"] == "30/1", "software encoder rate")
    duration = float(stream["duration"])
    check(abs(duration - seconds) < 0.25, "video drift or pause leakage")
    # Each decoded frame has a solid-color center. No red frames should be
    # present, even at the edges of pauses. Avoid resampling the time axis.
    pixels = subprocess.check_output([
        decode, "-nostdin", "-v", "error", "-xerror", "-i", movie, "-an",
        "-vf", "crop=64:64,scale=1:1,format=rgb24", "-fps_mode", "passthrough", "-f", "rawvideo", "-"
    ])
    count = len(pixels) // 3
    check(len(pixels) == count * 3, "partial frame")
    if variable:
        check(count == len(pts) == stats["submitted"] and pts[0] < .1 and abs(pts[-1] - duration) < .25,
              "incomplete decode or missing timestamps")
    else:
        check(abs(count / 30 - duration) < 0.034, "incomplete decode")
    switches, green = [], False
    for frame in range(count):
        r, g, b = pixels[frame * 3: frame * 3 + 3]
        check(r < 110 and abs(g - b) > 65, f"unexpected or paused color at frame {frame}: {r, g, b}")
        if (g > b) != green:
            switches.append(pts[frame] if variable else frame / 30)
            green = not green
    expected = list(range(5, seconds, 5))
    # Finishing just beyond a 5 s boundary can record the first changed frame.
    if switches and abs(switches[-1] - seconds) < .25:
        switches.pop()
    check(len(switches) == len(expected), f"color transitions {len(switches)}, expected {len(expected)}")
    lags = sorted(abs(a - b) for a, b in zip(switches, expected))
    check(not lags or lags[-1] < 0.5, "excessive transition delay")
    print(f"PASS {count} H.264 frames decoded, {duration:.3f} s video, {len(switches)} transitions, no paused red frames")
    print(f"{clock['pauses']} pauses ({paused:.3f} s), max color transition delay {max(lags, default=0):.3f} s")
    print(f"{stats['samples']} samples, {stats['submitted']} submitted, {stats['submitted']/duration:.2f}/s, "
          f"last cursor sample {times[-1]:.3f} s")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--seconds", type=int, default=1800)
    parser.add_argument("--tools", type=Path, help="Windows directory containing ffmpeg.exe and ffprobe.exe")
    options = parser.parse_args()
    verify(options.folder, options.seconds, options.tools)
