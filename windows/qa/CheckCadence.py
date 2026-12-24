"""Verify known gaps against real Media Foundation output and reject damaged timelines."""
from itertools import groupby
import json
from pathlib import Path
import subprocess
import sys
import unittest

from CheckDynamic import decode_id
from CheckLongCapture import check, check_chart_grid, check_presentations


ticks = 600
sent = [i for i in range(ticks) if i not in {72, 183, 184, 509}]
times = [round(i / 30, 6) for i in sent]
full = [round(i / 30, 6) for i in range(ticks)]
stats = dict(targetFps=30, submitted=len(sent), samples=len(sent))


def verify(folder, tools, adaptive=False):
    movie = folder / "screen.mp4"
    report = json.loads((folder / "capture-stats.json").read_text())
    check(report["writer"] == "media-foundation", "expected native Media Foundation writer")
    delayed = folder.name == "delayed"
    expected_ids = [i for i in range(ticks) if i % 3 != 1] if delayed else sent
    if adaptive:
        if folder.name == "gpu":
            check(report["gpuConverted"] == 300 and report["pixelFormat"] == "nv12",
                  "not all 300 Direct3D frames reached the native sink")
            print("Checking alternating D3D11 and CPU pictures with two padding bytes per row")
        check(report["timing"] == "source" and report["samples"] == 600 and report["targetFps"] == 60,
              "expected original timestamps")
    elif delayed:
        check(report["targetFps"] == 60 and report["submitted"] == 400 and report["timing"] == "fixed",
              "expected a fixed clock with 200 missed intervals")
    else:
        check(all(report[k] == v for k, v in stats.items()), "unexpected test input")
    probe = json.loads(subprocess.check_output([
        tools / "ffprobe.exe", "-v", "error", "-show_entries",
        "stream=duration,time_base:frame=best_effort_timestamp_time", "-of", "json", movie
    ]))
    duration = float(probe["streams"][0]["duration"])
    pts = [float(row["best_effort_timestamp_time"]) for row in probe["frames"]]
    pixels = subprocess.check_output([
        tools / "ffmpeg.exe", "-nostdin", "-v", "error", "-xerror", "-i", movie, "-an",
        "-vf", "scale=16:1:flags=neighbor,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-"
    ])
    ids = [decode_id(pixels[i:i + 16]) for i in range(0, len(pixels), 16)]
    if folder.name == "half-tick":
        check(ids == list(range(600)) and len(pts) == 600, "missing or repeated half-tick picture")
        maximum = max(abs(t - (i * 64 // 60) / 64) for i, t in enumerate(pts))
        print(f"64 Hz presentations, time base {probe['streams'][0]['time_base']}, "
              f"duration {duration:.6f} s, maximum PTS error {maximum * 1e6:.1f} us")
        check(abs(duration - 10) < .00005 and maximum < .00005, "cumulative half-tick rounding drift")
        return
    if adaptive:
        expected = [96 if 96 <= i < 267 else min(548, i // 2 * 2) for i in range(600)]
        changes = [key for key, _ in groupby(expected)]
        same = len(ids) - len(changes)
        print(f"Source timing: {len(ids)} decoded, {report['submitted']} submitted, {len(changes)} changes, "
              f"{report['checkpoints']} checkpoints, {duration:.6f} s. Last times {pts[-4:]}")
        check(len(ids) == report["submitted"] == len(pts) == 600 - report["omitted"], "frame delivery mismatch")
        check([key for key, _ in groupby(ids)] == changes, "missing or reordered WGC changes")
        check(report["identical"] == 600 - len(changes) and same == report["checkpoints"], "unexpected duplicated input")
        check(len(ids) < 250 and abs(duration - 10) < .002, "static tail or duplicate suppression")
        check(all(0 < b - a < .25 for a, b in zip(pts, pts[1:])), "invalid idle checkpoint spacing")
        for i in changes:
            expected_time = expected.index(i) / 60 - (expected.index(i) % 7) / 10000
            check(abs(pts[ids.index(i)] - expected_time) < .001, f"source clock changed on {i}")
        print("PASS VFR retains every distinct ID, individual timestamps, static tail and only planned checkpoints")
        return
    check_presentations(report, [round(i / report["targetFps"], 6) for i in expected_ids], pts, len(ids), duration)
    check([value for value, _ in groupby(ids)] == expected_ids, "a submitted sample was lost, invented or reordered")
    if delayed:
        check(abs(duration - 10) < .001, "output compressed by repeated clock gaps")
        print("PASS 400 changes, 200 missed ticks at 60 fps, exact 10-second output")
    print(f"PASS {len(expected_ids)} distinct input IDs, {len(ids) - len(expected_ids)} repeated frames, {duration:.3f} s")


def verify_camera(folder, tools, fps):
    movie = folder / f"camera{fps}.mp4"
    result = json.loads(subprocess.check_output([
        tools / "ffprobe.exe", "-v", "error", "-show_entries",
        "stream=duration,time_base:frame=best_effort_timestamp_time", "-of", "json", movie
    ]))
    track = result["streams"][0]
    pts = [float(f["best_effort_timestamp_time"]) for f in result["frames"]]
    pixels = subprocess.check_output([
        tools / "ffmpeg.exe", "-nostdin", "-v", "error", "-xerror", "-i", movie, "-an",
        "-vf", "scale=16:1:flags=neighbor,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-"
    ])
    ids = [decode_id(pixels[i:i + 16]) for i in range(0, len(pixels), 16)]
    expected = [i for i in range(10 * fps) if i not in (13, 14, 10 * fps - 5)]
    check(len(pts) == len(expected) and ids == expected, "camera sample loss, duplication or reordering")
    max_error = max(abs(stamp - i * 1.001 / fps) for i, stamp in zip(expected, pts))
    print(f"Camera {fps * 1000}/1001, {len(ids)} frames, time base {track['time_base']}, "
          f"duration {track['duration']} s, maximum PTS error {max_error * 1e6:.1f} us")
    check(abs(float(track["duration"]) - 10.01) < .00005 and max_error < .00005, "camera lost fractional timing")


class TimingTests(unittest.TestCase):
    def test_partial_desktop(self):
        blue, green = bytes([35, 65, 210]), bytes([35, 210, 65])
        check_chart_grid(blue * 120 + green * 120 + blue * 120, 3)
        for broken in (blue * 60 + green * 60, (green * 6 + blue * 6) * 10,
                       green * 119 + bytes([245, 35, 35]),
                       blue * 119 + bytes([42, 154, 129]), blue * 119):
            with self.assertRaises(ValueError):
                check_chart_grid(broken, 1)

    def test_preserved_and_filled(self):
        for pts in (times, full):
            check_presentations(stats, times, pts, len(pts), 20)

    def test_damaged(self):
        shifted = full.copy()
        shifted[185] += .004
        invalid = (times[:-1], full[:12] + full[13:], full + [20], shifted,
                   times[:30] + [times[29]] + times[31:])
        for pts in invalid:
            with self.assertRaises(ValueError):
                check_presentations(stats, times, pts, len(pts), 20)
        with self.assertRaises(ValueError):
            check_presentations(stats, times, full, len(full) - 1, 20)


if __name__ == "__main__":
    if len(sys.argv) == 3:
        for nominal in (30, 60):
            verify_camera(Path(sys.argv[1]), Path(sys.argv[2]), nominal)
        verify(Path(sys.argv[1]), Path(sys.argv[2]))
        verify(Path(sys.argv[1]) / "source", Path(sys.argv[2]), adaptive=True)
        verify(Path(sys.argv[1]) / "delayed", Path(sys.argv[2]))
        verify(Path(sys.argv[1]) / "half-tick", Path(sys.argv[2]), adaptive=True)
        verify(Path(sys.argv[1]) / "gpu", Path(sys.argv[2]), adaptive=True)
    else:
        unittest.main()
