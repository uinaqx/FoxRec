using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    // This source is also built with 0.4.0, where arrow keys requested an
    // ordinary still and the directional renderer did not yet exist.
    static partial void SelectStepRenderer(ref Func<Project, double, int, CancellationToken, int, SKBitmap> renderer);
    // Use the bundled example on the same machine when comparing two builds.
    // No settings or edits are saved to the supplied project.
    internal static int Benchmark(string project, string destination)
    {
        string folder = Path.GetFullPath(destination);
        if (File.Exists(folder) || Directory.Exists(folder)) return 2;
        Directory.CreateDirectory(folder);
        void Log(string line) => File.AppendAllText(Path.Combine(folder, "benchmark.txt"), line + Environment.NewLine);
        try
        {
            var sample = Project.Open(project);
            var ct = CancellationToken.None;
            var p = sample.Snapshot();
            p.Assets.Clear(); p.Layers.Clear(); p.Captions.Clear(); p.Effects.Clear();
            p.Ratio = "16:9";
            p.Clips = [new(0, Math.Min(5, p.Duration), 1, new Scene { AutoZoom = false, MockupStyle = "window", Radius = .025 })];
            if (p.Length < 3) throw new ArgumentException("Use the bundled Demo with at least three seconds of source footage.");
            var clip = p.Clips[0];
            void Measure(string label, int iterations, Action<int> operation)
            {
                operation(0);
                var durations = new double[iterations];
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < iterations; i++)
                {
                    var start = Stopwatch.GetTimestamp();
                    operation(i);
                    durations[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                bytes = (GC.GetAllocatedBytesForCurrentThread() - bytes) / iterations;
                Array.Sort(durations);
                Log($"{label} n={iterations} median={durations[iterations/2]:F3} ms p95={durations[(int)(iterations*.95)]:F3} ms managed={bytes} B/op");
            }
            using (var initial = Media.RenderStillBitmap(p, 1, 720, ct)) Check(initial.Height == 720, "720p render");
            var cache = Analysis.CacheFor(p);
            cache.EnsureFrames(p, ct);
            SKBitmap? scratch = null;
            try
            {
                Measure("Cached 720p", 60, i =>
                {
                    clip.Scene.FocusX = .25 + i / 120d;
                    clip.Scene.Zoom = 1.3;
                    Check(Media.TryRenderFastTo(p, 1, 720, ref scratch), "cache miss");
                });
                Measure("Scrub 720p", 60, i => Check(Media.TryRenderScrubTo(p, i / 24d, 720, ref scratch), "scrub miss"));
            }
            finally { scratch?.Dispose(); }
            Func<Project, double, int, CancellationToken, int, SKBitmap> getFrame =
                (doc, at, height, token, _) => Media.RenderStillBitmap(doc, at, height, token);
            SelectStepRenderer(ref getFrame);
            var walk = p.Snapshot();
            walk.Clips = [new(0, 3, 1, new Scene { AutoZoom = false, Shadow = false, Cursor = "Hidden", Padding = 0, Radius = 0 })];
            Media.ClearCache();
            var steps = Stopwatch.StartNew();
            using (var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
            {
                foreach (int direction in new[] { 1, -1 })
                for (int i = 0; i < 12; ++i)
                {
                    int n = (direction > 0 ? 18 : 77) + direction * i;
                    using var still = getFrame(walk, n / 30d, 720, ct, direction);
                    hash.AppendData(still.GetPixelSpan());
                }
                Log($"Step 24 {steps.Elapsed.TotalMilliseconds:F1} ms checksum={Convert.ToHexString(hash.GetHashAndReset())}");
            }
            Media.ClearCache();
            using var source = Media.RenderStillBitmap(p, 1, 1080, ct);
            // Keep only one in three requested frames while a transparent
            // animation is playing. This is the delayed-preview recovery path.
            if (sample.Layers.FirstOrDefault(l => l.Kind == "html" && l.Start == 0 && l.End >= 1) is { } motion)
            {
                var test = sample.Snapshot();
                test.Clips = [new(0, 2, 1, new Scene { ScreenHidden = true, Intro = false })];
                test.Layers = [motion]; test.Captions.Clear(); test.Effects.Clear();
                using var output = new SKBitmap(640, 360, SKColorType.Bgra8888, SKAlphaType.Opaque);
                using var overlay = new Composer(test);
                var watch = Stopwatch.StartNew();
                for (int i = 0; i < 20; ++i) overlay.Draw(output, source, null, test.Clips[0], 3 * i / 60d, 0, renderFps: 60);
                Log($"Overlay recovery {watch.Elapsed.TotalMilliseconds:F1} ms 20 pictures");
            }
            using var canvas = new SKBitmap(1920, 1080, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var renderer = new Composer(p);
            Measure("Composite 1080p", 60, i => renderer.Draw(canvas, source, null, clip, i / 30d, 0, renderFps: 30));
            clip.Scene.Material = "auroraFluid";
            Measure("Aurora 1080p", 60, i => renderer.Draw(canvas, source, null, clip, i / 30d, 0, renderFps: 30));
            // A bounded compositing case isolates timeline overhead from 4K
            // memory bandwidth. Both programs receive exactly the same edit.
            var dense = p.Snapshot();
            var recording = new Scene { AutoZoom = false, Shadow = false, Cursor = "Hidden", Material = null, Padding = .08 };
            dense.Clips = Enumerable.Range(0, 3000).Select(_ => new Clip(0, 3, 1, recording)).ToList();
            dense.Effects = Enumerable.Range(0, 750).Select(i => new EffectSpan
            {
                Kind = EffectKind.Motion, Start = i * .1, End = i * .1 + .095,
                Scene = new Scene { Zoom = 1.3, FocusX = .4, FocusY = .5 }
            }).ToList();
            dense.Captions = Enumerable.Range(0, 3000).Select(i => new Caption(i * 3, (i + 1) * 3, "在长项目中复核字幕和缩放效果\nReview captions and zoom in a long project")).ToList();
            dense.CaptionStyle = new CaptionAppearance();
            using (var footage = new SKBitmap(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque))
            using (var result = new SKBitmap(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque))
            using (var many = new Composer(dense))
            {
                footage.Erase(SKColors.White);
                Measure("Dense 3000 cuts", 200, i => many.Draw(result, footage, null, dense.Clips[^1], (i % 85) / 30d, 2999, renderFps: 30));
            }
            clip.Scene.Material = null;
            clip.Scene.Zoom = 1;
            clip.Scene.FocusX = .5;
            void ExportTest(string label, Project test)
            {
                string file = Path.Combine(folder, label + ".mp4");
                var sw = Stopwatch.StartNew();
                Media.Export(test, file, 1080, 30, false, ct, _ => { });
                sw.Stop();
                var info = Tools.Probe(file);
                Check(Math.Abs(test.Length - info.Seconds) < .08 && info is { W: 1920, H: 1080 }, "export timing or layout");
                Log($"{label} {sw.Elapsed.TotalMilliseconds:F1} ms {test.Length * 30 / sw.Elapsed.TotalSeconds:F2} fps");
            }
            ExportTest("screen", p);
            var frozen = p.Snapshot();
            frozen.Clips = [clip with { FreezeFrame = 1 }];
            ExportTest("hold", frozen);
            if (sample.Length <= 15) ExportTest("example", sample);
            // Presentation recording with a sparse screen and an independent
            // moving pointer. Both versions decode and composite all 180 ticks.
            string slides = Directory.CreateDirectory(Path.Combine(folder, "lesson")).FullName;
            Tools.Run(["-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1440x810:rate=2:duration=3",
                "-c:v", "libx264", "-crf", "14", "-threads", "2", Path.Combine(slides, "screen.mp4")], ct);
            File.WriteAllLines(Path.Combine(slides, "pointer.csv"), ["time,x,y,buttons,visible,shape",
                "0,0.1,0.2,0,1,arrow", "1,0.7,0.3,1,1,arrow", "1.1,0.7,0.3,0,1,hand", "3,0.3,0.8,0,1,arrow"]);
            var lesson = Project.Create(slides);
            lesson.Clips = [new(0, 3, 1, new Scene { AutoZoom = false, MockupStyle = "window", Intro = false })];
            lesson.Ratio = "16:9";
            using (var compositor = new Composer(lesson))
            {
                int frames = 0;
                var watch = Stopwatch.StartNew();
                Media.Frames(lesson, lesson.Clips[0], 0, 180, 1920, 1080, 60, compositor, ct, (_, _) => frames++, 0);
                Check(frames == 180, "incomplete lesson");
                Log($"Lesson preview {watch.Elapsed.TotalMilliseconds:F1} ms 180 pictures");
            }
            ExportTest("lesson", lesson);
            // Use a synthetic camera below both versions' size limits so
            // this comparison isolates decoder continuity, not resolution.
            var dir = Directory.CreateDirectory(Path.Combine(folder, "cuts")).FullName;
            string path = Path.Combine(dir, "camera.mp4");
            Tools.Run(["-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=2",
                "-c:v", "libx264", "-crf", "14", "-threads", "2", path], ct);
            File.Copy(path, Path.Combine(dir, "screen.mp4"));
            var interview = Project.Create(dir);
            interview.Clips = Enumerable.Range(0, 20).Select(i => new Clip(i / 10d, (i + 1) / 10d, 1,
                new Scene { ScreenHidden = true, CameraFullscreen = true, CameraIntro = false, Intro = false })).ToList();
            ExportTest("camera-cuts", interview);
            // Twelve three-frame clips with two deleted frames between
            // each pair, affecting both the screen and the camera decoder.
            interview.Clips = Enumerable.Range(0, 12).Select(i => new Clip(i * 5d / 30, (i * 5 + 3d) / 30, 1,
                new Scene { AutoZoom = false, CameraIntro = false, Intro = false, CameraSize = .3 })).ToList();
            ExportTest("jump-cuts", interview);
            Log("PASS");
            return 0;
        }
        catch (Exception ex) { Log(ex.ToString()); return 1; }
        finally { Media.ClearCache(); }
    }
}
