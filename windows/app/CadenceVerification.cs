using System;
using System.IO;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static partial void SelectStepRenderer(ref Func<Project, double, int, CancellationToken, int, SKBitmap> renderer)
        => renderer = Media.RenderStepBitmap;

    static void VerifyFrameAudit(string folder, CancellationToken ct)
    {
        var input = Path.Combine(folder, "presentation-clock", "screen.mp4");
        var jitter = FrameAudit.Inspect(input, ct);
        Check(jitter.Frames == 180 && jitter.Repeats == 0 && jitter.MaximumMs is > 26.76 and < 26.77 &&
            jitter.P95Ms == 22.5 && jitter.Changes == jitter.Rate && jitter.Longest.Length == 6 &&
            jitter.Distribution is [{ Count: 89 }, { Count: 89 }, { Count: 1 }] &&
            Math.Abs(jitter.Longest[0].Start - 178d / 60) < 1e-6 &&
            !jitter.Diagnostics.Contains("presentation-clock") && !jitter.Diagnostics.Contains("screen.mp4"),
            "frame audit changed the source clock or disclosed a file name");
        var hold = Path.Combine(folder, "静止帧 60.mp4");
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i",
            "nullsrc=s=64x48:r=60:d=1,geq=lum='32+180*between(N,25,25)':cb=128:cr=128",
            "-c:v", "libx264", "-crf", "0", "-video_track_timescale", "60000", hold], ct);
        var cfr = FrameAudit.Inspect(hold, ct);
        string jsonFile = Path.Combine(folder, "帧检查.json");
        string[] command = ["--inspect-frames", hold, jsonFile];
        Check(FrameAudit.Run(command) == 0, "frame inspector CLI");
        var body = File.ReadAllText(jsonFile);
        using (var report = System.Text.Json.JsonDocument.Parse(body))
            Check(report.RootElement.GetProperty("adjacentRepeats").GetInt64() == 57 &&
                report.RootElement.GetProperty("distribution")[0].GetProperty("count").GetInt64() == 59 &&
                report.RootElement.GetProperty("holds").GetArrayLength() == 3 && !body.Contains(".mp4") &&
                FrameAudit.Run(command) == 1 && File.ReadAllText(jsonFile) == body, "frame report fields and overwrite protection");
        Check(cfr.Frames == 60 && cfr.Repeats == 57 && Math.Abs(cfr.Rate - 60) < 1e-9 && cfr.Longest.Length == 3 &&
            cfr.Longest[0].Frames == 34 && cfr.Longest[1].Frames == 25 && cfr.Longest[2].Frames == 1 &&
            Math.Abs(cfr.LastEnd - 1) < 1e-6, $"CFR static runs or one-frame flash lost: {cfr.Diagnostics}");
        const string header = "#hash: SHA256\n#tb 0: 1/1000\n#codec_id 0: rawvideo\n";
        string Row(int pts, int duration, char hash) => $"0, 0, {pts}, {duration}, 64, {new string(hash, 64)}\n";
        string one = header + Row(-50, 2100, 'a');
        var equal = new System.Text.StringBuilder(header.Replace("1/1000", "1/30000"));
        for (int i = 0; i < 900; ++i) equal.Append(Row(i * 1000, 1000, i % 2 == 0 ? 'a' : 'b'));
        var ordered = FrameAudit.Parse(new StringReader(equal.ToString()), ct);
        for (int i = 0; i < 6; i++)
            Check(ordered.Longest[i].Ticks == 1000 && Math.Abs(ordered.Longest[i].Start - i / 30d) < 1e-9,
                "equal intervals out of order");
        var single = FrameAudit.Parse(new StringReader(one), ct);
        Check(single.Frames == 1 && single.Rate == 0 && single.Repeats == 0 && single.Longest[0].Length == 2.1 && single.Distribution.Length == 0,
            "single-picture clip");
        var variable = FrameAudit.Parse(new StringReader(one + Row(2050, 40, 'b')), ct);
        Check(variable.Frames == 2 && variable.Repeats == 0 && variable.MaximumMs == 2100 &&
            FrameAudit.Quantile(variable.P95Ms) == "≥1000" && variable.Longest[0].Frames == 1,
            "VFR hold counted as duplicate images");
        foreach (var invalid in new[] { header, one + Row(-51, 15, 'a'), one + Row(-50, 20, 'a'),
            header + Row(0, 1, 'x'), one.Replace("1/1000", "1/0") })
        {
            try { FrameAudit.Parse(new StringReader(invalid), ct); throw new IOException("Invalid frame report accepted"); }
            catch (InvalidDataException) { }
        }
        using var cancel = new CancellationTokenSource();
        try
        {
            FrameAudit.Inspect(input, cancel.Token, (_, _) => cancel.Cancel());
            throw new IOException("Cancelled audit completed");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Check(FrameAudit.Clock(3599.9999) == "01:00:00.000", "frame audit clock rollover");
    }

    static void VerifyJitteredRecording(string parent, CancellationToken ct)
    {
        string folder = Directory.CreateDirectory(Path.Combine(parent, "presentation-clock")).FullName;
        string input = Path.Combine(folder, "screen.mp4");
        // Alternate dark and light. The odd frames are 5.83 ms late.
        // The final image is 10.1 ms late, leaving only 6.567 ms before OUT.
        // A ceil-only sampler loses light frames, nearest loses the tail.
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i",
            "nullsrc=s=128x72:r=60:d=3,geq=lum='32+180*mod(N,2)':cb=128:cr=128",
            "-vf", "settb=1/60000,setpts='1000*N+if(eq(N,179),606,350*mod(N,2))'", "-fps_mode", "passthrough",
            "-enc_time_base", "1:60000", "-c:v", "libx264", "-g", "60", "-crf", "0",
            "-video_track_timescale", "60000", input], ct);
        Check(Decoder.CaptureGrid(input, 0) == "", "ordinary VFR media unexpectedly resampled");
        File.WriteAllText(Path.Combine(folder, "capture-stats.json"),
            """{"timing":"source","source":"wgc","targetFps":60,"samples":180,"updated":180,"submitted":180,"seconds":3}""");
        var p = Project.Create(folder);
        p.Clips = [new(0, 3, 1, new() { AutoZoom = false, Padding = 0, Radius = 0, Shadow = false })];
        void Expect(int i, int value) => Check(i % 2 == 0 ? value < 65 : value > 190, $"unexpected picture {i}: {value}");
        using (var renderer = new Composer(p))
            Media.Frames(p, p.Clips[0], 0, 180, 128, 72, 60, renderer, ct,
                (bitmap, i) => Expect(i, bitmap.GetPixel(32, 32).Red));
        foreach (int i in new[] { 121, 60, 61, 17, 4, 179 })
        {
            using var shot = Media.RenderStillBitmap(p, i / 60d, 0, ct);
            Expect(i, shot.GetPixel(32, 32).Red);
        }
        // Hold the edit at exactly 180 ticks. The last frame must survive
        // CFR and merged-frame delivery even when the source lies beyond
        // the last sample centre. No phantom 181st frame is allowed.
        foreach (bool merged in new[] { false, true })
        {
            string delivered = Path.Combine(folder, merged ? "tail-merged.mp4" : "tail-fixed.mp4");
            Media.ExportWithProfile(p, delivered, 0, 60, false, new(false, 1, Variable: merged), ct, _ => { },
                new ExportInterval(0, 3));
            Check(Math.Abs(Tools.Probe(delivered, ct).Seconds - 3) < .00001, "rounded the late tail outside OUT");
            using var last = new Decoder(delivered, 179 / 60d, 128, 72, 60, ct, single: true);
            Check(last.Next() && last.Frame.GetPixel(32, 32).Red > 190, "dropped the 6.567 ms final picture");
        }
        foreach (var (first, step, phase) in new[] { (57, 1, 0d), (64, -1, 0d), (179, -1, 0d), (0, 1, .003), (125, -1, .006) })
        {
            byte[][] reference = new byte[8][];
            Media.ClearCache();
            for (int i = 0; i < 8; ++i)
            {
                using var cold = Media.RenderStillBitmap(p, (first + step * i) / 60d + phase, 0, ct);
                reference[i] = cold.GetPixelSpan().ToArray();
            }
            Media.ClearCache();
            using var head = Media.RenderStepBitmap(p, first / 60d + phase, 0, ct, step);
            Check(reference[0].AsSpan().SequenceEqual(head.GetPixelSpan()), "step head pixels");
            SKBitmap? cached = null;
            try
            {
                for (int i = 0; i < 8; ++i)
                {
                    Check(Media.TryRenderFastTo(p, (first + step * i) / 60d + phase, 0, ref cached, false) &&
                        reference[i].AsSpan().SequenceEqual(cached!.GetPixelSpan()), $"step window {first} {step} {phase} at {i}");
                }
            }
            finally { cached?.Dispose(); }
        }
        Media.ClearCache();
        p.Clips = [new(50 / 60d, 54 / 60d, 2, new() { AutoZoom = false }), new(54 / 60d, 1, 1, new() { AutoZoom = false })];
        using (var beforeCut = Media.RenderStepBitmap(p, 0, 0, ct, 1))
        {
            SKBitmap? test = null;
            try
            {
                Check(Media.TryRenderFastTo(p, 3 / 120d, 0, ref test, false), "step window on double speed clip");
                Check(!Media.TryRenderFastTo(p, 4 / 120d, 0, ref test, false), "step read past end of clip");
            }
            finally { test?.Dispose(); }
        }
        p.Clips = [new(0, 3, 1, new() { AutoZoom = false, Padding = 0, Radius = 0, Shadow = false })];
        using (var sequence = new Media.FrameSequence())
        {
            Decoder? first = null;
            foreach (int i in new[] { 12, 14, 19, 24, 32, 34, 47, 58, 62, 71 })
            {
                var stream = sequence.Get(input, i / 60d, 128, 72, 60, 1, ct);
                first ??= stream;
                Check(first == stream && stream.Next(), "failed to reuse decoder through exact 60 Hz edits");
                Expect(i, stream.Frame.GetPixel(32, 32).Red);
            }
            Check(sequence.Get(input, 74.5 / 60d, 128, 72, 60, 1, ct) != first, "fractional jump retained wrong phase");
        }
        var inset = p.Snapshot();
        var id = Guid.NewGuid();
        inset.Assets = [new(id, "motion", "screen.mp4", "video", 3, 128, 72, false) { RecordingId = Guid.Empty }];
        inset.Clips[0].Scene.ScreenHidden = true;
        inset.Layers = [new() { Kind = "video", AssetId = id, Size = 1, X = .5, Y = .5,
            Start = 0, End = 3, Animated = false, Muted = true }];
        using (var skipped = new Composer(inset))
        {
            int seen = 0;
            Media.Frames(inset, inset.Clips[0], 0, 180, 128, 72, 60, skipped, ct,
                (bitmap, n) => { ++seen; Expect(n, bitmap.GetPixel(64, 36).Red); }, 0, skipRender: n => n % 3 != 0);
            Check(seen == 60 && skipped.LayerDecoderStarts == 1, "overlay restarted on missed preview ticks");
            using var surface = new SKBitmap(128, 72, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var blank = new SKBitmap(2, 2);
            skipped.Draw(surface, blank, null, inset.Clips[0], 12 / 60d, 0, renderFps: 60, ct: ct);
            Expect(12, surface.GetPixel(64, 36).Red);
            skipped.Draw(surface, blank, null, inset.Clips[0], 15.5 / 60d, 0, renderFps: 60, ct: ct);
            Expect(15, surface.GetPixel(64, 36).Red);
            Check(skipped.LayerDecoderStarts == 3, "reverse or fractional overlay used stale pixels");
        }
        string original = Path.Combine(folder, "original.mp4");
        Media.SaveOriginal(p, Guid.Empty, original, false, false, ct, _ => { });
        Check(CopySignature(input, ct) == CopySignature(original, ct), "VFR MP4 packet or timing changed");
        string output = Path.Combine(folder, "ranged.mp4");
        var selected = new ExportInterval(11 / 60d, 160 / 60d + .005684);
        Check(selected.FrameCount(p, 60) == 150 && new ExportInterval(0, 2).FrameCount(p, 60) == 120,
            "lost a 5.684 ms final presentation or extended an exact cut");
        Check(new ExportInterval(0, 1.016667).FrameCount(p, 60) == 61 &&
            ExportInterval.CoveringFrames(180.016667, 60) == 10801 &&
            ExportInterval.CoveringFrames(3600.016667, 60) == 216001 &&
            ExportInterval.CoveringFrames(1.016684, 60) == 62, "six-decimal duration added a phantom tail");
        string exact = Directory.CreateDirectory(Path.Combine(folder, "exact")).FullName;
        File.Copy(Path.Combine(folder, "capture-stats.json"), Path.Combine(exact, "capture-stats.json"));
        string shortTake = Path.Combine(exact, "screen.mp4");
        Tools.Run(["-v", "error", "-nostdin", "-i", input, "-frames:v", "61", "-an",
            "-c:v", "libx264", "-r", "60", "-video_track_timescale", "60000", shortTake], ct);
        double precise = Tools.Probe(shortTake, ct).Seconds;
        Check(Math.Abs(precise - 61 / 60d) < .0000001 && ExportInterval.CoveringFrames(precise, 60) == 61,
            $"MP4 track endpoint rounded to {precise:R}");
        Media.ExportWithProfile(p, output, 0, 60, false, ExportProfile.Default, ct, _ => { }, selected);
        using var movie = new Decoder(output, 0, 128, 72, 60, ct);
        for (int i = 11; i < 161; ++i)
        {
            Check(movie.Next(), "truncated jittered export");
            Expect(i, movie.Frame.GetPixel(32, 32).Red);
        }
    }
}
