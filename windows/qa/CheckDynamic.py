"""Decode frame identifiers from a moving full-HD chart. No audio input."""
import csv
from collections import Counter
from itertools import groupby
import json
import math
from fractions import Fraction
from pathlib import Path
import subprocess
import sys
from CheckLongCapture import check_trace


def check(value, message):
    if not value:
        raise ValueError(message)


def decode_id(row):
    check(len(row) == 16 and row[0] < 65 and row[-1] > 190, "missing sync cells")
    check(all(value < 65 or value > 190 for value in row), "mixed frame identifier")
    gray = sum((value > 128) << bit for bit, value in enumerate(row[1:-1]))
    result = 0
    while gray:
        result ^= gray
        gray >>= 1
    return result


def check_chart_detail(tools, path, fps, ids):
    """Check independently rendered moving chart rows outside the ID strip."""
    # At x=244..855 the chart contains no GDI font pixels. Four full rows of
    # bars and fine edges give a consistent comparison across Windows hosts.
    samples = subprocess.check_output([
        tools / "ffmpeg.exe", "-nostdin", "-v", "error", "-xerror", "-i", path, "-an",
        "-vf", r"select=not(mod(n\,30)),crop=612:144:244:96,extractplanes=y",
        "-fps_mode", "passthrough", "-f", "rawvideo", "-"
    ])
    check(len(samples) == len(ids[::30]) * 612 * 144, "incomplete chart detail samples")

    def luma(r, g, b):
        return 16 + ((47 * r + 157 * g + 16 * b + 128) >> 8)

    background = luma(21, 32, 52)
    rows = [luma(29, 45, 67), luma(32, 61, 83)]
    bars = [luma(237, 158, 102), luma(91, 207, 186)]
    means = []
    offset = 0
    for frame in ids[::30]:
        errors = 0
        for y in range(96, 240):
            line, row = divmod(y + (frame * 270 // fps), 36)
            end = 200 + line * 127 % 390 if 11 <= row < 20 else 0
            base = rows[line % 2] if row < 32 else background
            color = bars[bool(line % 4)]
            for low, high, reference in ((0, end, color), (end, 612, base)):
                if high > low:
                    counts = Counter(samples[offset + low:offset + high])
                    errors += sum(abs(pixel - reference) * n for pixel, n in counts.items())
            offset += 612
        means.append(errors / (612 * 144))
    avg = sum(means) / len(means)
    print(f"Chart detail: {len(means)} pictures, BT.709 luma MAE {avg:.3f}, worst {max(means):.3f}/255")
    check(avg < 5 and max(means) < 12, "moving chart detail degraded")


def export_review(folder, tools, fps, aligned):
    """Compare raw chart IDs to complete constant and variable-rate exports."""
    duration = len(aligned) / fps
    project = folder / "project.foxrec"
    scene = {"AutoZoom": False, "Cursor": "Hidden", "Padding": 0, "Radius": 0, "Shadow": False}
    take = {"Version": 1, "Width": 1920, "Height": 1080, "Duration": duration, "Ratio": "Source",
            "Clips": [{"Start": 0, "End": duration, "Speed": 1, "Scene": scene}]}
    with project.open("x", encoding="utf-8") as f:
        json.dump(take, f)
    expected = list(dict.fromkeys(aligned))
    report = []
    for mode in ("constant", "variable"):
        path = folder / f"{mode}.mp4"
        args = [tools.parent / "FoxRec.exe", "--export", project, path, "1080", str(fps), "h264", "standard"]
        if mode == "variable":
            args.append("--vfr")
        subprocess.run(args, timeout=150, check=True)
        probe = subprocess.check_output([
            tools / "ffprobe.exe", "-v", "error", "-select_streams", "v:0", "-show_entries",
            "stream=width,height,duration_ts,time_base,nb_frames", "-of", "json", path
        ])
        video = json.loads(probe)["streams"][0]
        check((video["width"], video["height"]) == (1920, 1080), "editor resized the chart")
        check(int(video["duration_ts"]) * Fraction(video["time_base"]) * fps == len(aligned),
              "editor changed the end time")
        data = subprocess.check_output([
            tools / "ffmpeg.exe", "-v", "error", "-nostdin", "-xerror", "-i", path, "-an",
            "-vf", "crop=1920:60:0:510,scale=16:1:flags=neighbor,format=gray",
            "-fps_mode", "passthrough", "-f", "rawvideo", "-"
        ])
        ids = [decode_id(data[i:i+16]) for i in range(0, len(data), 16)]
        check(len(ids) == int(video["nb_frames"]), "incomplete export decode")
        results = folder / f"{mode}-frames.json"
        subprocess.run([tools.parent / "FoxRec.exe", "--inspect-frames", path, results], timeout=150, check=True)
        actual = json.loads(results.read_text(encoding="utf-8"))
        check(actual["version"] == 1 and actual["frames"] == len(ids) and
              sum(b["count"] for b in actual["distribution"]) == len(ids) - 1 and
              0 <= actual["adjacentRepeats"] <= sum(a == b for a, b in zip(ids, ids[1:])) and
              0 < actual["firstToLastSeconds"] < duration and actual["intervalMs"]["maximum"] > 0,
              "frame inspection disagrees with decoded chart")
        print(f"PASS {mode} frame inspection, {len(ids)} pictures, {actual['adjacentRepeats']} identical adjacent frames")
        if mode == "constant":
            check(ids == aligned, "fixed-rate output diverged from the preview grid")
        else:
            # When the compositor has stopped updating for 200 ms, the
            # recorder can write a recovery sample. Lossy H.264 decoding
            # can make such a sample differ outside the chart identifier.
            check([key for key, _ in groupby(ids)] == expected, "VFR dropped or invented content")
            check(len(ids) <= len(aligned), "VFR extended the movie")
        summary = (f"PASS moving WGC to {mode} MP4 through FoxRec CLI, {len(ids)} frames, "
                   f"all {len(expected)} unique IDs in order, {duration:.6f} s, {len(aligned)} output ticks")
        print(summary)
        report.append(summary)
    (folder / "delivery.txt").write_text("\n".join(report) + "\n", encoding="utf-8")


def verify(folder, fps, seconds, tools, adaptive=False, editor=False, half=False):
    path = folder / "screen.mp4"
    stats = json.loads((folder / "capture-stats.json").read_text())
    print(stats)
    if "buffersAllocated" in stats:
        check_trace(folder, stats)
    check(stats["source"] == "wgc" and stats["targetFps"] == fps, "wrong capture settings")
    if half:
        check((stats["inputWidth"], stats["inputHeight"], stats["outputWidth"], stats["outputHeight"]) ==
              (3840, 2160, 1920, 1080), "did not downsample the full 4K capture area")
    check(not list(folder.glob("*.wav")) and not list(folder.glob("camera*")), "unexpected input track")
    with (folder / "presented.csv").open(newline="") as stream:
        presented = {int(r["id"]) for r in csv.DictReader(stream)} | {0}
    with (folder / "pointer.csv").open(newline="") as stream:
        pointer = [float(r["time"]) for r in csv.DictReader(stream)]
    check(len(pointer) == stats["samples"] and abs(pointer[-1] - seconds) < .5, "sample drift")
    # pointer.csv carries the actual sample time before encoding, rounded to
    # 1 microsecond. Assign each sample to the same grid as the C++ writer.
    due = 0
    late = []
    for t in pointer:
        slot = max(due, int((t + .000001) * fps))
        late.append(max(0, t - slot / fps))
        due = slot + 1
    late.sort()
    print(f"Sample timing p50 {late[len(late) // 2] * 1000:.3f} ms, "
          f"p95 {late[int(.95 * len(late))] * 1000:.3f} ms, "
          f"missed slots {due - len(pointer)}")
    probe = json.loads(subprocess.check_output([
        tools / "ffprobe.exe", "-v", "error", "-show_entries",
        "stream=width,height,duration,duration_ts,time_base,codec_name:frame=best_effort_timestamp_time", "-of", "json", path
    ]))
    check(len(probe["streams"]) == 1, "unexpected stream")
    video = probe["streams"][0]
    check((video["width"], video["height"], video["codec_name"]) == (1920, 1080, "h264"), "wrong video format")
    span = float(video["duration"])
    print(f"Track time base {video['time_base']}, clock difference {(span - stats.get('seconds', span)) * 1000:+.3f} ms")
    times = [float(frame["best_effort_timestamp_time"]) for frame in probe["frames"]]
    print(f"Video timeline {times[:3]} to {times[-3:]} (end {span:.6f} s)")
    check(abs(span - seconds) < .35 and times and times[0] < .1 and abs(span - times[-1]) < .35, "video clock drift")
    check(all(0 < b - a < .5 for a, b in zip(times, times[1:])), "stalled or reversed timestamps")
    chart = subprocess.check_output([
        tools / "ffmpeg.exe", "-nostdin", "-v", "error", "-xerror", "-i", path,
        "-an", "-vf", "crop=1920:60:0:510,scale=16:1:flags=neighbor,format=gray",
        "-fps_mode", "passthrough", "-f", "rawvideo", "-"
    ])
    check(len(chart) == 16 * len(times), "incomplete frame decode")
    ids, bad = [], []
    for i in range(0, len(chart), 16):
        row = chart[i:i + 16]
        try:
            ids.append(decode_id(row))
        except ValueError as exc:
            bad.append((i // 16, str(exc), list(row)))
    print(f"Identifier rows {len(ids)} valid, {len(bad)} invalid. Start {ids[:4]}, end {ids[-4:]}")
    if bad:
        print("First bad identifiers", bad[:4])
        print("Last bad identifier", bad[-1])
        raise ValueError("Invalid chart presentation")
    check(set(ids) <= presented, "decoded an identifier that was never drawn")
    check(all(b >= a for a, b in zip(ids, ids[1:])), "non-monotonic scene content")
    unique = len(set(ids))
    repeated = len(ids) - unique
    consecutive = max(len(list(group)) for _, group in groupby(ids)) - 1
    missed = len(presented - set(ids))
    availability = stats["updated"] + stats["superseded"]
    print(f"Delivery: {availability} WGC surfaces, {stats['samples']-stats['updated']} samples without an update, "
          f"{len(ids)-stats['submitted']} clock fills, {repeated} repeated scene IDs, {consecutive} consecutive, "
          f"{missed} presented IDs absent, retained {100*unique/len(presented):.3f}%")
    check(0 < stats["submitted"] <= stats["samples"] and 0 < stats["updated"] <= stats["samples"],
          "invalid recording statistics")
    if "held" in stats:
        check(stats["held"] == stats["samples"] - stats["updated"] and
              0 <= stats["lateArrivals"] <= stats["updated"] and 0 <= stats["longestHold"] <= stats["held"],
              "incorrect WGC update counters")
    if "mapped" in stats:
        if "overlapped" in stats:
            check(0 <= stats["overlapped"] <= stats["prefetched"] <= stats["updated"] + stats["resizes"] + 1,
                  "unexpected transfer overlap counts")
            print(f"Transfer overlap {stats['overlapped']} pictures out of {stats['prefetched']} prefetched")
        if "gpuConverted" in stats:
            check(0 <= stats["gpuConverted"] <= stats["updated"], "invalid GPU conversion counter")
        if "gpuTrialMs" in stats:
            gpu, cpu = stats["gpuTrialMs"], stats["cpuTrialMs"]
            print(f"Trial readback at source size: GPU {gpu:.3f} ms, CPU {cpu:.3f} ms. "
                  f"Converted on GPU {stats['gpuConverted']}, switched back {stats['gpuFallback']}")
            if stats["gpuConverted"]:
                check(0 < gpu <= 500 / fps and gpu < cpu, "slow GPU conversion chosen")
        check(stats["mapped"] == stats["updated"] and stats["readbackMs"] >= 0 and stats["convertMs"] >= 0 and
              0 <= stats["readbackP95Ms"] <= 50.1 and 0 <= stats["convertP95Ms"] <= 50.1,
              "invalid GPU readback or colour conversion counters")
        print(f"Map/copy CPU {stats['readbackMs']:.3f} ms (p95 {stats['readbackP95Ms']:.2f}), "
              f"pixel conversion {stats['convertMs']:.3f} ms (p95 {stats['convertP95Ms']:.2f})")
    if "writerDropped" in stats:
        check(stats["writerDropped"] + stats.get("omitted", 0) == stats["samples"] - stats["submitted"] and
              stats["missed"] + stats["samples"] == round(stats["seconds"] * fps), "inconsistent delivery counters")
        check(abs(stats["seconds"] - span) < .00005, "video duration disagrees with the sampling clock")
        check(stats["resourceSamples"] > 0 and 0 <= stats["cpuPeak"] <= 100 and
              0 <= stats["systemCpuPeak"] <= 100 and stats["peakMiB"] > 0, "bad load statistics")
    fresh = [0.0] + [t for i, t in enumerate(times) if i > 0 and ids[i] > ids[i - 1]] + [span]
    gaps = [b - a for a, b in zip(fresh, fresh[1:])]
    lag = sorted(abs(t - frame / fps) for t, frame in zip(times, ids))
    print(f"Encoded {len(ids)} frames in {span:.3f} s, {len(ids) / span:.2f} fps. "
          f"Distinct scene IDs {unique} ({unique / span:.2f}/s). "
          f"Presented {len(presented)} IDs ({len(presented) / seconds:.2f}/s).")
    print(f"Longest gap without new content {max(gaps):.4f} s. "
          f"Chart to video absolute time difference p95 {lag[int(.95 * len(lag))]:.4f} s, max {lag[-1]:.4f} s.")
    if adaptive:
        check(stats["timing"] == "source" and stats["pixelFormat"] == "nv12", "source timing unavailable")
        check(stats["buffersAllocated"] + stats["buffersReused"] == stats["updated"] and
              stats["buffersReused"] > stats["buffersAllocated"], "capture storage not recycled")
        print(f"Media buffers: {stats['buffersAllocated']} allocated, {stats['buffersReused']} recycled")
        check(len(ids) == stats["submitted"] == stats["updated"] - stats["identical"] + stats["checkpoints"],
              "new or missing source-timed frames after encoding")
        check(repeated <= stats["checkpoints"], "unexpected duplicate scene IDs in source-timed capture")
        # Follow the same output sampler as the editor. A clean VFR file can
        # still lose unique frames when timestamps straddle a CFR boundary.
        def sample(label, filters, length):
            raw = subprocess.check_output([
                tools / "ffmpeg.exe", "-nostdin", "-v", "error", "-xerror", "-i", path, "-an",
                "-vf", "crop=1920:60:0:510,scale=16:2:flags=neighbor,format=gray," + filters,
                "-frames:v", str(length), "-fps_mode", "passthrough", "-f", "rawvideo", "-"
            ])
            result = [decode_id(raw[i:i+16]) for i in range(0, len(raw), 32)]
            check(result and set(result) <= set(ids) and all(x <= y for x, y in zip(result, result[1:])),
                  "editor sampler reordered or invented content")
            print(f"Review {label}: {len(result)} frames, {len(set(result))} distinct, "
                  f"{unique-len(set(result))} additional losses, {len(result)-len(set(result))} holds")
            return result

        regular = f"tpad=stop_mode=clone:stop=1,fps={fps}:start_time=0:round=up:eof_action=pass"
        sample("standard", regular, round(span * fps))
        step = 6000000 // fps
        at = f"(floor((PTS+300)/{step})*{step})"
        stabilized = f"settb=1/6000000,setpts='if(isnan(PREV_OUTPTS),{at},min({at}+{step*5},max(PREV_OUTPTS+{step},{at})))',"
        slots = math.ceil(int(video["duration_ts"]) * Fraction(video["time_base"]) * fps)
        aligned = sample("aligned", stabilized + regular, slots)
        check(len(aligned) == slots == round(stats["seconds"] * fps), "missing or extra frame at the end")
        print(f"Tail: {(span-times[-1])*1000:.3f} ms; final presented ID {ids[-1]}, last sampled {aligned[-1]}")
        check(set(aligned) == set(ids), "lost an acquired scene during fixed-rate sampling")
        if editor:
            export_review(folder, tools, fps, aligned)
    check(max(gaps) < .5 and lag[-1] < .5, "frozen chart or excessive lag")
    if stats.get("pixelFormat") == "nv12":
        check_chart_detail(tools, path, fps, ids)
    print("PASS", "3840x2160 to 1920x1080" if half else "1920x1080", "WGC window, complete decode, frame IDs, pointer and video time")


def observe(folder, fps, seconds):
    with (folder / "presented.csv").open(newline="") as stream:
        presented = {int(r["id"]) for r in csv.DictReader(stream)} | {0}
    with (folder / "observed.csv").open(newline="") as stream:
        rows = list(csv.DictReader(stream))
    ids = [int(row["id"]) for row in rows]
    delta = sorted((int(row["arrival"]) - int(row["time"])) / 10000 for row in rows)
    check(len(ids) > fps * seconds / 2 and set(ids) <= presented, "missing or invented frame identifiers")
    check(all(a <= b for a, b in zip(ids, ids[1:])), "out-of-order presentation")
    unique = len(set(ids))
    print(f"Observer {folder.name}: {len(presented)} presented IDs, {len(rows)} WGC frames, "
          f"{unique} distinct IDs ({unique/seconds:.2f}/s), {len(presented)-unique} absent, "
          f"compositor-to-read p95 {delta[int(.95*len(delta))]:.3f} ms")


if __name__ == "__main__":
    if sys.argv[4] == "--observe":
        observe(Path(sys.argv[1]), int(sys.argv[2]), int(sys.argv[3]))
    else:
        verify(Path(sys.argv[1]), int(sys.argv[2]), int(sys.argv[3]), Path(sys.argv[4]),
               "--source" in sys.argv[5:], "--editor" in sys.argv[5:], "--4k-half" in sys.argv[5:])
