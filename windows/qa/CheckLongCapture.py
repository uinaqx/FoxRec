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


def check_trace(folder, stats):
    fields = ("ticks", "samples", "updated", "submitted", "identical", "checkpoints", "missed", "writerDropped")
    before = dict.fromkeys(fields, 0)
    rows = 0
    with (folder / "capture-cadence.csv").open(newline="") as f:
        data = csv.DictReader(f)
        check(tuple(data.fieldnames or ()) == fields, "unexpected diagnostic column")
        for entry in data:
            check(len(entry) == len(fields) and all(v.isnumeric() for v in entry.values()), "invalid trace row")
            row = {k: int(v) for k, v in entry.items()}
            delta = {k: row[k] - before[k] for k in fields}
            check(min(delta.values()) >= 0 and delta["samples"] > 0, "decreasing or empty cadence interval")
            check(delta["ticks"] == delta["samples"] + delta["missed"], "trace clock drift")
            check(delta["identical"] <= delta["updated"] <= delta["samples"], "trace update count")
            if stats["timing"] == "source":
                check(delta["updated"] - delta["identical"] + delta["checkpoints"] == delta["submitted"],
                      "trace omitted or repeated an input")
            else:
                check(delta["submitted"] + delta["writerDropped"] == delta["samples"], "trace fixed sample count")
            before = row
            rows += 1
    check(rows and all(before[key] == stats[key] for key in fields[1:]), "trace and final counters disagree")
    print(f"Capture trace: {rows} active intervals, {before['ticks']} ticks, all counters reconciled")


def check_presentations(stats, times, pts, count, duration):
    """Account for both VFR delivery and Media Foundation's CFR gap filling."""
    rate, submitted = stats["targetFps"], stats["submitted"]
    print(f"Media Foundation: {len(times)} samples, {submitted} submitted, {count} decoded, "
          f"{len(pts)} timestamps, {duration:.6f} s")
    check(submitted == stats["samples"] == len(times) > 1, "unaccounted input samples")
    check(count == len(pts) and count >= submitted, "incomplete decode or missing timestamps")
    check(abs(pts[0]) < .001 and abs(pts[-1] + 1 / rate - duration) < .001, "incomplete endpoints")
    # The recorder assigns a sample to the active tick, or the next one
    # after its predecessor. Times in pointer.csv are rounded to 1 us.
    # Bound both ends of ambiguous ticks without inventing an extra slot.
    first = last = -1
    for index, t in enumerate(times):
        first = max(first + 1, int((t - .000001) * rate))
        last = max(last + 1, int((t + .000001) * rate))
        if count == submitted:
            check(first / rate - .001 <= pts[index] <= last / rate + .001,
                  f"presentation disagrees with input sample {index}")
    check(first <= round(duration * rate) - 1 <= last, "duration disagrees with input clock")
    if count > submitted:
        # Extra pictures are only valid when *every* tick is present,
        # including the last sampled slot. Reject partial or shifted fills.
        check(first <= count - 1 <= last, "incomplete CFR grid")
        for i, timestamp in enumerate(pts):
            check(abs(timestamp - i / rate) <= .001, f"off-grid timestamp at frame {i}")
        print(f"Verified complete {rate} fps timeline with {count - submitted} filled ticks")


def check_source_clock(stats, times, pts, count, duration, rapid):
    rate = stats["targetFps"]
    check(stats["writer"] == "media-foundation" and stats["timing"] == "source" and
          stats["pixelFormat"] == "nv12", "unexpected source timing path")
    check(count == len(pts) == stats["submitted"] == stats["updated"] - stats["identical"] + stats["checkpoints"],
          "source pictures lost or duplicated by the encoder")
    check(count + stats["omitted"] == stats["samples"] == len(times) and
          stats["held"] + stats["updated"] == len(times) and stats["writerDropped"] == 0,
          "source timing counters disagree")
    check(abs(pts[0]) < .001 and 0 < duration - pts[-1] < .35 and
          abs(duration - stats["seconds"]) < .00005, "incomplete source clock endpoints")
    check(abs((stats["samples"] + stats["missed"]) / rate - stats["seconds"]) < .000001,
          "source sample clock drift")
    check(stats["omitted"] > 0, "did not omit redundant samples")
    if not rapid:
        # [2,4) in each 30 s block has no chart or indicator redraws.
        blocks = int((duration + .25) // 30)
        check(stats["checkpoints"] >= max(1, blocks * 5), "missing idle recovery samples")
        for block in range(blocks):
            first = block * 30 + 2
            holds = [t for t in pts if first + .1 <= t <= first + 1.95]
            check(5 <= len(holds) <= 11, f"unexpected still cadence at {first}s: {len(holds)} samples")
    print(f"Source clock: {len(times)} samples, {count} decoded, {stats['omitted']} omitted, "
          f"{stats['checkpoints']} checkpoints, {stats['missed']} missed ticks")


def check_chart_grid(pixels, count, rate=30):
    """Look across each frame, not just at its averaged center pixel."""
    width, height = 12, 10
    stride = width * height * 3
    check(len(pixels) == count * stride, "incomplete chart grid")
    split, invalid = [], []
    for index in range(count):
        start = index * stride
        grid = pixels[start:start + stride]
        cells = ''.join("R" if r >= 110 else "G" if g > b + 65 else "B" if b > g + 65 else "?"
                        for r, g, b in zip(grid[0::3], grid[1::3], grid[2::3]))
        if "R" in cells or "?" in cells:
            invalid.append(index)
        if "G" in cells and "B" in cells:
            split.append(index)
        if ("R" in cells or "?" in cells or "G" in cells and "B" in cells) and len(split) + len(invalid) <= 12:
            print(f"Frame {index} at {index/rate:.4f} s: " + "/".join(cells[n:n+width] for n in range(0, len(cells), width)))
    print(f"Chart grid: {count} frames, {width*height} cells/frame, {len(split)} split, {len(invalid)} unexpected")
    check(not split and not invalid, "mixed or unexpected colors in the presented chart")


def verify(folder, seconds, tools=None, rapid=False, rate=30):
    probe = str(tools / "ffprobe.exe") if tools else "ffprobe"
    decode = str(tools / "ffmpeg.exe") if tools else "ffmpeg"
    movie = str(folder / "screen.mp4")
    stats = json.loads((folder / "capture-stats.json").read_text())
    if "buffersAllocated" in stats:
        check_trace(folder, stats)
    with (folder / "soak.csv").open(newline="") as f:
        clock = list(csv.DictReader(f))[-1]
    elapsed, paused = map(float, (clock["activeSeconds"], clock["pausedSeconds"]))
    interval = min(60, max(3, seconds // 3))
    expected_pauses = 0 if rapid else (seconds - 2) // interval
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
          (640, 360, rate, "h264"),
          f"expected 640x360 H.264 at target {rate}, got {stream['width']}x{stream['height']} "
          f"{stream['codec_name']} at target {stats['targetFps']}")
    adaptive = rate == 60 and stats["source"] == "wgc"
    # Use the actual timestamps even when Media Foundation fills gaps.
    variable = stats.get("writer") == "media-foundation"
    if variable:
        pts_output = subprocess.check_output([
            probe, "-v", "error", "-select_streams", "v:0", "-show_entries",
            "frame=best_effort_timestamp_time", "-of", "csv=p=0", movie
        ], text=True)
        pts = [float(line.split(",")[0]) for line in pts_output.splitlines() if line and line[0].isdigit()]
        gaps = [b - a for a, b in zip(pts, pts[1:])]
        check(pts and gaps and min(gaps) > 0 and max(gaps) < .5, "non-monotonic or stalled video")
        if not adaptive:
            check(abs(float(Fraction(stream["avg_frame_rate"])) - rate) < .3, "unexpected average frame rate")
        print(f"Media Foundation max presentation gap {max(gaps):.4f} s")
    else:
        check(stream["avg_frame_rate"] == f"{rate}/1", "software encoder rate")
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
    if adaptive:
        check(variable, "unexpected fallback to fixed rate")
        check_source_clock(stats, times, pts, count, duration, rapid)
    elif variable:
        check_presentations(stats, times, pts, count, duration)
    else:
        check(abs(count / rate - duration) <= 1 / rate + .001, "incomplete decode")
    if stats.get("source") == "gdi":
        if "desktopRetries" in stats or "desktopChangedOnRetry" in stats:
            retries, changed = stats["desktopRetries"], stats["desktopChangedOnRetry"]
            check(0 <= changed <= retries <= (count + 2) // 3, "desktop retry counts")
            print(f"Desktop: {retries} repeat copies, {changed} with changed samples")
        grid = subprocess.check_output([
            decode, "-nostdin", "-v", "error", "-xerror", "-i", movie, "-an",
            "-vf", "crop=576:240:32:60,scale=12:10:flags=area,format=rgb24",
            "-fps_mode", "passthrough", "-f", "rawvideo", "-"
        ])
        check_chart_grid(grid, count, rate)
    switches, green = [], False
    for frame in range(count):
        r, g, b = pixels[frame * 3: frame * 3 + 3]
        check(r < 110 and abs(g - b) > 65, f"unexpected or paused color at frame {frame}: {r, g, b}")
        if (g > b) != green:
            switches.append(pts[frame] if variable else frame / rate)
            green = not green
    expected = [i / 8 for i in range(1, seconds * 8)] if rapid else list(range(5, seconds, 5))
    # Finishing just beyond a 5 s boundary can record the first changed frame.
    if switches and abs(switches[-1] - seconds) < (.05 if rapid else .25):
        switches.pop()
    check(len(switches) == len(expected), f"color transitions {len(switches)}, expected {len(expected)}")
    lags = sorted(abs(a - b) for a, b in zip(switches, expected))
    for target, actual in zip(expected, switches):
        check(abs(target - actual) < (.125 if rapid else .5), f"excessive transition delay: expected {target}s, observed {actual:.4f}s")
    print(f"PASS {count} H.264 frames decoded, {duration:.3f} s video, {len(switches)} transitions, no paused red frames")
    print(f"{clock['pauses']} pauses ({paused:.3f} s), max color transition delay {max(lags, default=0):.3f} s")
    print(f"{stats['samples']} samples, {stats['submitted']} submitted, {stats['submitted']/duration:.2f}/s, "
          f"last cursor sample {times[-1]:.3f} s")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--seconds", type=int, default=1800)
    parser.add_argument("--tools", type=Path, help="Windows directory containing ffmpeg.exe and ffprobe.exe")
    parser.add_argument("--rapid", action="store_true", help="check the hosted eight-changes-per-second fixture")
    parser.add_argument("--fps60", action="store_true", help="expect 60 Hz, with source-timed WGC")
    options = parser.parse_args()
    verify(options.folder, options.seconds, options.tools, options.rapid, 60 if options.fps60 else 30)
