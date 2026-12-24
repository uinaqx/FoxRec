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


def verify(folder, tools):
    movie = folder / "screen.mp4"
    report = json.loads((folder / "capture-stats.json").read_text())
    check(report["writer"] == "media-foundation", "expected native Media Foundation writer")
    check(all(report[k] == v for k, v in stats.items()), "unexpected test input")
    probe = json.loads(subprocess.check_output([
        tools / "ffprobe.exe", "-v", "error", "-show_entries",
        "stream=duration:frame=best_effort_timestamp_time", "-of", "json", movie
    ]))
    duration = float(probe["streams"][0]["duration"])
    pts = [float(row["best_effort_timestamp_time"]) for row in probe["frames"]]
    pixels = subprocess.check_output([
        tools / "ffmpeg.exe", "-nostdin", "-v", "error", "-xerror", "-i", movie, "-an",
        "-vf", "scale=16:1:flags=neighbor,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-"
    ])
    ids = [decode_id(pixels[i:i + 16]) for i in range(0, len(pixels), 16)]
    check_presentations(report, times, pts, len(ids), duration)
    check([value for value, _ in groupby(ids)] == sent, "a submitted sample was lost, invented or reordered")
    print(f"PASS {len(sent)} distinct input IDs, {len(ids) - len(sent)} repeated frames, {duration:.3f} s")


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
        verify(Path(sys.argv[1]), Path(sys.argv[2]))
    else:
        unittest.main()
