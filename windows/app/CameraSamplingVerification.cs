using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static string CheckCameraSampling(string folder, CancellationToken ct)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "camera-detail")).FullName;
        string camera = Path.Combine(root, "camera.mp4");
        // One-pixel lines above a time ramp. A half-width decoder turns the
        // lines into grey, and repeating a frame changes the bottom sample.
        Tools.Run(["-v","error","-nostdin","-f","lavfi","-i",
            "nullsrc=size=320x180:rate=30:duration=2,geq=lum='if(lt(Y,120),if(mod(X,2),235,16),32+N*3)':cb=128:cr=128",
            "-c:v","libx264","-crf","0",camera], ct);
        File.Copy(camera, Path.Combine(root, "screen.mp4"));
        var p = Project.Create(root);
        var scene = new Scene { CameraIntro = false, ScreenHidden = true, CameraSize = .2, CameraShape = "wide" };
        p.Clips = [new(0, 2, 1, scene)];
        Check(CameraDemand.For(p, p.Clips[0], 320, 180).Fit(320, 180) == (160, 90), "small camera budget");
        using var inset = Media.RenderStillBitmap(p, .5, 180, ct);
        scene.CameraFullscreen = true;
        SKBitmap? scratch = null;
        try
        {
            Check(!Media.TryRenderFastTo(p, .5, 180, ref scratch), "inset cache incorrectly accepted for fullscreen");
        }
        finally { scratch?.Dispose(); }
        static int Contrast(SKBitmap frame) => Math.Abs(frame.GetPixel(159, 70).Red - frame.GetPixel(160, 70).Red);
        using var full = Media.RenderStillBitmap(p, .5, 180, ct);
        Check(Contrast(full) > 220, "camera still lost single-pixel detail");
        Check(CameraDemand.For(p, p.Clips[0], 180, 320).Fit(1920, 1080).H >= 320, "portrait height");
        p.CameraContentCrop = new(0, .25, 1, .5);
        Check(CameraDemand.For(p, p.Clips[0], 180, 320).Fit(1920, 1080).H >= 640, "cropped camera height");
        p.CameraContentCrop = null;

        p.Clips = Enumerable.Range(0, 60).Select(i => new Clip(i / 30d, (i + 1) / 30d, 1, scene with { })).ToList();
        using var compose = new Composer(p);
        using var stream = new Media.FrameSequence();
        int frames = 0, lowest = 255;
        var watch = Stopwatch.StartNew();
        foreach (var r in Media.Ranges(p, 0, 60, 30))
        {
            Media.Frames(p, p.Clips[r.ClipIndex], r.Source, r.Count, 320, 180, 30, compose, ct, (frame, _) =>
            {
                lowest = Math.Min(lowest, Contrast(frame));
                int red = frame.GetPixel(80, 150).Red;
                Check(Math.Abs(red - (16 + frames * 3) * 255d / 219) < 4, $"camera tick {frames} was {red}");
                ++frames;
            }, r.ClipIndex, stream);
        }
        watch.Stop();
        Check(frames == 60 && lowest > 220 && stream.Camera.Opened == 1, "camera continuity across edits");
        var frozen = stream.Camera.Read(camera, .4, 320, 180, 0, ct);
        int value = frozen.GetPixel(80, 150).Red;
        Check(value < 85 && stream.Camera.Opened == 2 &&
              ReferenceEquals(frozen, stream.Camera.Read(camera, .4, 320, 180, 0, ct)), "hold did not seek and reuse");
        var resumed = stream.Camera.Read(camera, 13 / 30d, 320, 180, 1 / 30d, ct);
        Check(stream.Camera.Opened == 3 && resumed.GetPixel(80, 150).Red > value, "continued with a frozen reader");
        stream.Camera.Read(camera, .5, 320, 180, 2 / 30d, ct);
        stream.Camera.Read(camera, .5 + 2 / 30d, 160, 90, 2 / 30d, ct);
        Check(stream.Camera.Opened == 5, "speed and size changes need a fresh reader");
        for (int i = 0; i < 120; ++i)
        {
            var slow = stream.Camera.Read(camera, .5 + i / 1200d, 320, 180, 1 / 1200d, ct);
            Check(Math.Abs(slow.GetPixel(80, 150).Red - (16 + (15 + i / 40) * 3) * 255d / 219) < 4, "slow camera timing");
        }
        Check(stream.Camera.Opened == 6, "slow ramp reopened the decoder");
        using (var skip = new Media.FrameSequence())
        using (var reference = new Decoder(camera, 0, 320, 180, 30, ct))
        {
            Decoder? initial = null;
            for (int i = 0; i < 60; ++i)
            {
                Check(reference.Next(), "missing numbered gap fixture");
                if (i % 5 >= 3) continue;
                var screen = skip.Get(camera, i / 30d, 320, 180, 30, 1, ct);
                initial ??= screen;
                var keptCamera = skip.Camera.Read(camera, i / 30d, 320, 180, 1 / 30d, ct);
                Check(initial == screen && screen.Next() && skip.Camera.Opened == 1 &&
                    reference.Frame.GetPixelSpan().SequenceEqual(screen.Frame.GetPixelSpan()) &&
                    reference.Frame.GetPixelSpan().SequenceEqual(keptCamera.GetPixelSpan()), "trimmed picture at " + i);
            }
            Check(!initial!.CrossGap(1.5 / 30, 30) && !initial.CrossGap(-1 / 30d, 30) &&
                !initial.CrossGap(99 / 30d, 30), "unsupported gap accepted");
            Check(!initial.CrossGap(6 / 30d, 30) && !initial.Next(), "cut crossed EOF and exposed an old picture");
            Check(skip.Get(camera, .1, 320, 180, 30, 1, ct) != initial, "reverse jump shared decoder");
        }
        var file = Path.Combine(root, "camera-export.mp4");
        Media.Export(p, file, 180, 30, false, ct, _ => { });
        using var movie = new Decoder(file, 0, 320, 180, 30, ct);
        for (int i = 0; i < 60; ++i)
            Check(movie.Next() && Contrast(movie.Frame) > 180 &&
                Math.Abs(movie.Frame.GetPixel(80, 150).Red - (16 + i * 3) * 255d / 219) < 8, $"camera output frame {i}");
        return $"60 adjacent camera clips with one decoder in {watch.ElapsedMilliseconds} ms, minimum 1px contrast {lowest}/255, hold, seek, speed, crop, resolution, 36 exact screen and camera pictures across 11 gaps and export";
    }
}
