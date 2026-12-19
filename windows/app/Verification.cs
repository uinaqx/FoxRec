using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace DogSC;

internal static partial class Verification
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static void VerifyZoom()
    {
        var dir = Directory.CreateTempSubdirectory("DogSC-zoom");
        try
        {
            File.WriteAllLines(Path.Combine(dir.FullName, "pointer.csv"), ["time,x,y,buttons,visible,shape", "0,0.3,0.4,0,1,arrow", "2,0.3,0.4,1,1,arrow", "2.1,0.3,0.4,0,1,arrow", "2.7,0.35,0.41,1,1,hand", "2.8,0.35,0.41,0,1,hand", "3.5,0.36,0.41,0,1,hand"]);
            var p = new PointerTrack(dir.FullName);
            Check(p.At(1).Zoom == 0 && p.At(3).Zoom == 1 && p.At(4).Zoom == 1 && p.At(5.5).Zoom == 0, "click group hold and release");
            Check(Math.Abs(p.At(3).FocusX - .325) < .001, "stable camera focus");
        }
        finally { dir.Delete(true); }
    }
    static void VerifyNonlinearTransitions(Project open)
    {
        // 1. Verify exact DogSC cubic-bezier (0.65, 0, 0.35, 1) nonlinearity
        double e0 = Composer.CubicBezierEase(0);
        double e25 = Composer.CubicBezierEase(0.25);
        double e50 = Composer.CubicBezierEase(0.5);
        double e75 = Composer.CubicBezierEase(0.75);
        double e1 = Composer.CubicBezierEase(1);
        Check(e0 == 0 && e1 == 1, "cubic bezier endpoints");
        Check(Math.Abs(e50 - 0.5) < 0.01, $"cubic bezier midpoint {e50:F3}");
        Check(e25 > 0.02 && e25 < 0.20, $"cubic bezier ease-in not nonlinear: {e25:F3}");
        Check(e75 > 0.80 && e75 < 0.98, $"cubic bezier ease-out not nonlinear: {e75:F3}");

        var savedClips = open.Clips.ToList();
        var savedEffects = open.Effects.ToList();
        try
        {
            double dur = Math.Min(open.Duration, 3.0);
            double mid = dur / 2;

            // 2. Two primary clips with manually chosen different zoom focus points -> must smoothly glide nonlinearly!
            open.Effects.Clear();
            open.Clips =
            [
                new(0, mid, 1, new Scene { Zoom = 1.8, FocusX = 0.2, FocusY = 0.3, EnterDuration = 0.7 }),
                new(mid, dur, 1, new Scene { Zoom = 1.8, FocusX = 0.8, FocusY = 0.7, EnterDuration = 0.7 })
            ];
            using (var c = new Composer(open))
            {
                var beforeCut = c.InspectCamera(mid - 0.02);
                var atCut = c.InspectCamera(mid + 0.001);
                var q25 = c.InspectCamera(mid + 0.175);
                var q50 = c.InspectCamera(mid + 0.35);
                var settled = c.InspectCamera(Math.Min(dur - 0.02, mid + 0.85));

                Check(Math.Abs(atCut.Left - beforeCut.Left) < 0.02, $"clip boundary snapped abruptly: {beforeCut.Left:F3} -> {atCut.Left:F3}");
                Check(settled.Left - beforeCut.Left > 0.35, $"clip targets too close: {beforeCut.Left:F3} -> {settled.Left:F3}");
                double linear25 = beforeCut.Left + (settled.Left - beforeCut.Left) * 0.25;
                Check(q25.Left > beforeCut.Left + 0.005 && q25.Left < linear25 - 0.02, $"clip pan not nonlinear ease-in: q25={q25.Left:F3}, linear25={linear25:F3}");
                double expected50 = (beforeCut.Left + settled.Left) / 2;
                Check(Math.Abs(q50.Left - expected50) < 0.02, $"clip pan midpoint mismatch: q50={q50.Left:F3}, expected={expected50:F3}");
            }

            // 3. Two adjacent Motion effect spans -> hand off directly without pulling back to 1x!
            open.Clips = [new(0, dur, 1, new Scene())];
            open.Effects =
            [
                new EffectSpan { Kind = EffectKind.Motion, Start = 0.2, End = mid, Scene = new Scene { Zoom = 1.8, FocusX = 0.2, FocusY = 0.2, EnterDuration = 0.4, ExitDuration = 0.4 } },
                new EffectSpan { Kind = EffectKind.Motion, Start = mid, End = dur - 0.1, Scene = new Scene { Zoom = 1.8, FocusX = 0.8, FocusY = 0.8, EnterDuration = 0.7, ExitDuration = 0.4 } }
            ];
            using (var c = new Composer(open))
            {
                var preHandoff = c.InspectCamera(mid - 0.05);
                var midHandoff = c.InspectCamera(mid + 0.35);
                var postHandoff = c.InspectCamera(Math.Min(dur - 0.15, mid + 0.85));
                Check(preHandoff.Span < 0.62, $"adjacent motion span pulled back out to 1x: span={preHandoff.Span:F3}");
                Check(midHandoff.Span < 0.62, $"adjacent motion hand-off lost zoom: span={midHandoff.Span:F3}");
                Check(midHandoff.Left > preHandoff.Left + 0.15 && midHandoff.Left < postHandoff.Left - 0.15, $"adjacent motion hand-off did not glide: {preHandoff.Left:F3} -> {midHandoff.Left:F3} -> {postHandoff.Left:F3}");
            }
        }
        finally
        {
            open.Clips = savedClips;
            open.Effects = savedEffects;
        }
    }

    static void VerifyManualFocusMode(string inputDir)
    {
        var dir = Directory.CreateTempSubdirectory("FoxRec-manual");
        try
        {
            string srcMedia = Path.Combine(inputDir, "screen.mp4");
            File.Copy(srcMedia, Path.Combine(dir.FullName, "screen.mp4"), true);

            // Synthetic cursor track: click at t=0.5s (should NOT zoom in manual mode), then smooth pan from (0.2,0.25) to (0.85,0.75) without clicks during [1.0, 2.5]
            var csv = new System.Collections.Generic.List<string> { "time,x,y,buttons,visible,shape" };
            for (int k = 0; k <= 90; k++)
            {
                double t = k / 30.0;
                double x = 0.2, y = 0.25;
                int btn = 0;
                if (t is >= 0.45 and <= 0.55) { x = 0.3; y = 0.4; btn = 1; }
                else if (t >= 1.0)
                {
                    double u = Math.Clamp((t - 1.0) / 1.4, 0, 1);
                    x = 0.2 + 0.65 * u;
                    y = 0.25 + 0.50 * u;
                }
                csv.Add(FormattableString.Invariant($"{t:0.###},{x:0.####},{y:0.####},{btn},1,arrow"));
            }
            File.WriteAllLines(Path.Combine(dir.FullName, "pointer.csv"), csv);

            // 1. With manual focus span [1.0, 2.5]
            File.WriteAllLines(Path.Combine(dir.FullName, "manual-focus.txt"), ["# manual", "1.0,2.5"]);
            var p = Project.Create(dir.FullName);
            Check(!p.Clips[0].Scene.AutoZoom && !p.Clips[0].Scene.FollowCursor, "manual mode must disable base auto-zoom");
            Check(p.Effects.Count == 1 && p.Effects[0].Kind == EffectKind.Motion && p.Effects[0].Scene.FollowCursor, "manual focus span imported with FollowCursor");

            using (var c = new Composer(p))
            {
                var clickOutside = c.InspectCamera(0.55);
                var followStart = c.InspectCamera(1.55);
                var followMoved = c.InspectCamera(2.05);
                var afterRelease = c.InspectCamera(Math.Min(p.Duration - 0.05, 2.70));

                Check(clickOutside.Span > 0.99, $"manual mode zoomed on click outside span: span={clickOutside.Span:F3}");
                Check(followStart.Span < 0.72, $"manual focus span did not zoom in: span={followStart.Span:F3}");
                Check(followMoved.Span < 0.72, $"manual focus span lost zoom while tracking: span={followMoved.Span:F3}");
                Check(followMoved.Left > followStart.Left + 0.12 && followMoved.Top > followStart.Top + 0.08,
                    $"manual focus did not track cursor smoothly: ({followStart.Left:F3},{followStart.Top:F3}) -> ({followMoved.Left:F3},{followMoved.Top:F3})");
                Check(afterRelease.Span > 0.99, $"manual focus did not release after span: span={afterRelease.Span:F3}");
            }

            // 2. With 0 spans in manual mode
            File.WriteAllLines(Path.Combine(dir.FullName, "manual-focus.txt"), ["# manual"]);
            var pEmpty = Project.Create(dir.FullName);
            Check(!pEmpty.Clips[0].Scene.AutoZoom && pEmpty.Effects.Count == 0, "0-span manual mode keeps AutoZoom off");
        }
        finally { dir.Delete(true); }
    }

    static void VerifyEditorMotionSpanRange(Project open)
    {
        Check(!Editor.HasClipMotion(new Scene()), "default scene has no clip motion");
        Check(Editor.HasClipMotion(new Scene { Zoom = 1.4 }), "zoom scene has clip motion");
        Check(Editor.HasClipMotion(new Scene { Tilt = 12 }), "tilt scene has clip motion");
        Check(Editor.HasClipMotion(new Scene { MotionMode = "screen3D" }), "3d scene has clip motion");
        Check(Editor.HasClipMotion(new Scene { FollowCursor = true }), "follow scene has clip motion");
        Check(Editor.HasClipMotion(new Scene { FocusBlur = true }), "blur scene has clip motion");

        var savedClips = open.Clips.ToList();
        var savedEffects = open.Effects.ToList();
        try
        {
            var shortClip = new Clip(2.0, 5.0, 1, new Scene());
            open.Clips = [shortClip];
            open.Effects.Clear();
            var r1 = Editor.ComputeMotionSpanRange(open, shortClip, 3.2);
            Check(Math.Abs(r1.Start - 2.0) < 1e-6 && Math.Abs(r1.End - 5.0) < 1e-6, $"short split clip span expected 2..5, got {r1.Start}..{r1.End}");

            var longClip = new Clip(0.0, 20.0, 1, new Scene());
            open.Clips = [longClip];
            open.Effects = [new EffectSpan { Kind = EffectKind.Motion, Start = 6.5, End = 9.0, Scene = new Scene { Zoom = 1.5 } }];
            var r2 = Editor.ComputeMotionSpanRange(open, longClip, 5.0);
            Check(Math.Abs(r2.Start - 5.0) < 1e-6 && Math.Abs(r2.End - 6.5) < 1e-6, $"gap-aware span expected 5..6.5, got {r2.Start}..{r2.End}");

            open.Effects.Clear();
            var r3 = Editor.ComputeMotionSpanRange(open, longClip, 10.0);
            Check(Math.Abs(r3.Start - 10.0) < 1e-6 && Math.Abs(r3.End - 12.5) < 1e-6, $"default 2.5s span expected 10..12.5, got {r3.Start}..{r3.End}");
        }
        finally
        {
            open.Clips = savedClips;
            open.Effects = savedEffects;
        }
    }

    static void VerifyPlaybackAndStability(Project open)
    {
        // 1. Verify Project.Snapshot() deep-copy isolation
        var snap = open.Snapshot();
        double origZoom = open.Clips[0].Scene.Zoom;
        int origClipCount = open.Clips.Count;
        int origEffectCount = open.Effects.Count;
        open.Clips[0].Scene.Zoom = origZoom + 1.5;
        open.Clips.Add(open.Clips[0] with { Scene = open.Clips[0].Scene with { } });
        open.Effects.Add(new EffectSpan { Kind = EffectKind.Motion, Start = 0, End = 0.1, Scene = new Scene { Zoom = 2.5 } });
        try
        {
            Check(Math.Abs(snap.Clips[0].Scene.Zoom - origZoom) < 1e-6, "Snapshot Scene must be isolated");
            Check(snap.Clips.Count == origClipCount, "Snapshot Clips must be isolated");
            Check(snap.Effects.Count == origEffectCount, "Snapshot Effects must be isolated");
        }
        finally
        {
            open.Clips[0].Scene.Zoom = origZoom;
            open.Clips.RemoveAt(open.Clips.Count - 1);
            open.Effects.RemoveAt(open.Effects.Count - 1);
        }

        // 2. Regression test for Playback.cs:99 WriteableBitmap.WritePixels(Int32Rect, byte[], stride, 0)
        var (w, h) = snap.Size(360);
        int stride = w * 4;
        int byteCount = stride * h;
        var uiBuf = new byte[byteCount];
        var wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        var bounds = new Int32Rect(0, 0, w, h);
        int drawn = 0;
        using (var composer = new Composer(snap))
        {
            Media.Frames(snap, snap.Clips[0], snap.Clips[0].Start, 8, w, h, 30, composer, CancellationToken.None, (frame, _) =>
            {
                Check(frame.Width == w && frame.Height == h && frame.ByteCount >= byteCount, "playback frame dimensions");
                Marshal.Copy(frame.GetPixels(), uiBuf, 0, byteCount);
                wb.WritePixels(bounds, uiBuf, stride, 0);
                drawn++;
            }, 0);
        }
        Check(drawn == 8, $"expected 8 playback frames, got {drawn}");

        // 3. Verify ProjectMediaCache handles Dispose() safely
        var tempCache = new ProjectMediaCache(snap.Folder, snap.Duration);
        tempCache.Dispose();
        Check(!tempCache.HasFrames && tempCache.CopyNearestFrame(0) == null, "disposed cache returns empty");
        var stripAfterDispose = tempCache.RenderClipStripBitmap(snap.Clips[0], false, 200);
        Check(stripAfterDispose.PixelWidth == 200, "disposed cache strip render safe");
    }

    public static int Run(string[] args)
    {
        if (args.Length < 3 || args.Length > 4) return 2;
        var input = Path.GetFullPath(args[1]);
        var folder = Path.GetFullPath(args[2]);
        if (!Directory.Exists(input) || Directory.Exists(folder)) return 2;
        Directory.CreateDirectory(folder);
        string report = Path.Combine(folder, "verification.txt");
        try
        {
            foreach (var name in new[] { "screen.mp4", "system.wav", "mic.wav", "camera.mp4", "camera.offset", "pointer.csv", "markers.txt" })
            {
                var path = Path.Combine(input, name); if (File.Exists(path)) File.Copy(path, Path.Combine(folder, name));
            }
            var d = Project.Create(folder);
            d.AudioLead = args.Length == 4 ? double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : 0;
            d.Ratio = "16:9"; double span = Math.Min(d.Duration, 7);
            d.Clips = [new(0, span, 1, new Scene())]; d.Split(4); d.Split(5);
            Check(d.Clips.Count == 3, "split"); d.Clips.RemoveAt(1);
            var last = d.Clips[1]; d.Clips[1] = last with { Speed = 1.5, Scene = last.Scene with { Zoom = 1.18, Tilt = -7, Frame = true, Intro = true } };
            Check(Math.Abs(d.Map(4.5).Source - 5.75) < .00001, "retime source");
            var motion = new EffectSpan { Kind = EffectKind.Motion, Start = 5.3, End = 6.4, Scene = last.Scene with { Tilt = 12, Zoom = 1.3 } };
            d.Effects.Add(motion);
            var canvas = new EffectSpan { Kind = EffectKind.Canvas, Start = 5.5, End = 6.1, Scene = new Scene { Background = "#493A75", Frame = true } };
            d.Effects.Add(canvas);
            var layered = d.SceneAt(d.Clips[1], d.Map(4.5).Source);
            Check(layered.Tilt == 12 && layered.Background == "#493A75", "overlapping effect tracks");
            d.Clips.Reverse();
            Check(d.SceneAt(d.Clips[0], d.Map(.5).Source).Tilt == 12, "effect follows reordered source");
            d.Clips.Reverse();
            d.Save(); var open = Project.Open(d.ProjectFile);
            Check(open.Clips.DistinctBy(c => c.Lineage).Count() == open.Clips.Count, "persist unique clip identities");
            Check(open.Clips.SequenceEqual(d.Clips) && open.Effects.SequenceEqual(d.Effects), "round trip");
            var mp4 = Path.Combine(folder, "FoxRec-demo.mp4"); Media.Export(open, mp4, 1080, 30, false, CancellationToken.None, _ => { });
            var meta = Tools.Probe(mp4); Check(Math.Abs(meta.Seconds - open.Length) < .09, "export duration " + meta.Seconds);
            File.WriteAllBytes(Path.Combine(folder, "preview.png"), Media.Still(open, 2.5, 360, CancellationToken.None));
            File.WriteAllBytes(Path.Combine(folder, "wave.png"), Analysis.Strip(open, open.Clips[0], true, CancellationToken.None));
            var audio = Path.Combine(folder, "FoxRec-demo.m4a"); Media.Export(open, audio, 0, 30, true, CancellationToken.None, _ => { });
            string keep = Path.Combine(folder, "cancel.mp4"); File.WriteAllText(keep, "previous");
            using var cancel = new CancellationTokenSource();
            try { Media.Export(open, keep, 360, 30, false, cancel.Token, n => { if (n > .03) cancel.Cancel(); }); throw new Exception("cancel ignored"); } catch (OperationCanceledException) { } catch (IOException) when (cancel.IsCancellationRequested) { }
            Check(File.ReadAllText(keep) == "previous", "overwrite on cancel"); File.Delete(keep);
            Check(meta.W == 1920 && meta.H == 1080, "1080p");
            var testClip = open.Clips[0] with { End = .4, Scene = new Scene { Frame = true, FocusBlur = true, Tilt = 12, CameraIntro = true } };
            open.Clips = [testClip];
            foreach (var height in new[] { 1440, 2160 })
            {
                var high = Path.Combine(folder, $"verify-{height}p60.mp4");
                Media.Export(open, high, height, 60, false, CancellationToken.None, _ => { });
                var info = Tools.Probe(high); Check(info.H == height && Math.Abs(info.Seconds - .4) < .06, "high resolution");
            }
            VerifyZoom();
            VerifyManualFocusMode(input);
            VerifyEditorMotionSpanRange(open);
            VerifyNonlinearTransitions(open);
            VerifyPlaybackAndStability(open);
            // Verify preview/export frame parity at same source time and dimensions
            var parityClip = open.Clips[0] with { End = .4, Scene = new Scene { MockupStyle = "window", Frame = true, Zoom = 1.35, EnterDuration = .15, ExitDuration = .15, FocusX = .45, FocusY = .5, ShadowStrength = .6, BorderWidth = 2 } };
            open.Clips = [parityClip];
            var parityMp4 = Path.Combine(folder, "parity.mp4");
            Media.Export(open, parityMp4, 360, 30, false, CancellationToken.None, _ => { });
            var stillPng = Media.Still(open, 0.2, 360, CancellationToken.None);
            using var stillBmp = SkiaSharp.SKBitmap.Decode(stillPng);
            using var decExport = new Decoder(parityMp4, 0.2, stillBmp.Width, stillBmp.Height, 30, CancellationToken.None);
            Check(decExport.Next(), "decode exported parity frame");
            long diffSum = 0; int sampleCount = 0;
            for (int y = 0; y < stillBmp.Height; y += 4)
                for (int x = 0; x < stillBmp.Width; x += 4)
                {
                    var a = stillBmp.GetPixel(x, y); var b = decExport.Frame.GetPixel(x, y);
                    diffSum += Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue);
                    sampleCount += 3;
                }
            double mae = diffSum / (double)Math.Max(1, sampleCount);
            Check(mae < 12.0, $"preview/export frame mismatch MAE={mae:F2}");
            // Benchmark in-memory cache performance (must be instant so editing never lags or flashes white)
            var swFast = System.Diagnostics.Stopwatch.StartNew();
            var fastBytes = Media.TryFastStill(open, 0.2, 360);
            swFast.Stop();
            Check(fastBytes != null && fastBytes.Length > 100 && swFast.ElapsedMilliseconds < 250, $"cached live preview slow: {swFast.ElapsedMilliseconds}ms");
            var cache = Analysis.CacheFor(open);
            cache.EnsureFrames(open, CancellationToken.None);
            var swStrip = System.Diagnostics.Stopwatch.StartNew();
            var stripBytes = cache.RenderClipStrip(open.Clips[0], false, 360);
            swStrip.Stop();
            Check(stripBytes.Length > 100 && swStrip.ElapsedMilliseconds < 150, $"cached strip slow: {swStrip.ElapsedMilliseconds}ms");
            var swScrub = System.Diagnostics.Stopwatch.StartNew();
            var scrubBytes = Media.TryScrubStill(open, 0.2, 360);
            swScrub.Stop();
            Check(scrubBytes != null && scrubBytes.Length > 100 && swScrub.ElapsedMilliseconds < 150, $"scrub preview slow: {swScrub.ElapsedMilliseconds}ms");

            // Benchmark zero-PNG direct-pixel 720p cache performance (10 consecutive live-drag frames)
            SkiaSharp.SKBitmap? liveScratch = null;
            double avgFastMs = 0;
            try
            {
                using (var b0 = Media.RenderStillBitmap(open, 0.2, 720, CancellationToken.None)) { Check(b0.Width > 0, "render still 720p"); }
                var swLive = System.Diagnostics.Stopwatch.StartNew();
                for (int r = 0; r < 10; r++)
                {
                    bool ok = Media.TryRenderFastTo(open, 0.2, 720, ref liveScratch, fastQuality: true);
                    Check(ok && liveScratch != null, "TryRenderFastTo hit");
                }
                swLive.Stop();
                avgFastMs = swLive.Elapsed.TotalMilliseconds / 10.0;
                Check(avgFastMs < 25.0, $"zero-PNG 720p live preview too slow: {avgFastMs:F2}ms/frame");
            }
            finally { liveScratch?.Dispose(); }
            File.WriteAllText(report, $"PASS 1440p60, 4K60, automatic zoom envelopes, manual focus cursor-follow, nonlinear clip & motion hand-off, playback WritePixels & snapshot isolation, disposed-cache safety, preview/export parity (MAE={mae:F2}), 720p direct live ({avgFastMs:F2}ms), fast preview ({swFast.ElapsedMilliseconds}ms), scrub preview ({swScrub.ElapsedMilliseconds}ms), cached strip ({swStrip.ElapsedMilliseconds}ms), split, deletion, retime, project reopen, MP4, M4A, still, waveform, cancellation.\n{meta.W}x{meta.H}, {meta.Seconds:F3} s\n");
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(report, ex.ToString()); return 1; }
    }
}