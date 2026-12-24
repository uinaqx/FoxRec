using System;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void VerifyCameraLetterbox(string folder, CancellationToken token)
    {
        using var test = new SKBitmap(96, 160, SKColorType.Bgra8888, SKAlphaType.Opaque);
        test.Erase(SKColors.Black);
        Check(CameraLetterbox.Measure(test) == null, "empty dark camera");
        test.Erase(SKColors.SlateGray);
        Check(CameraLetterbox.Measure(test) == null, "uniform camera");
        for (int y = 50; y < 110; ++y)
            for (int x = 0; x < test.Width; ++x)
                test.SetPixel(x, y, (x / 5) % 2 == 0 ? SKColors.Bisque : SKColors.SteelBlue);
        var band = CameraLetterbox.Measure(test);
        Check(band is { X: 0, Width: 1 } && Math.Abs(band.Y - 51d / 160) < .001 &&
            Math.Abs(band.Height - 58d / 160) < .001, "textured portrait capture with grey bars");
        var side = new CameraCrop(.25, 0, .5, 1);
        var near = side with { X = .24, Width = .51 };
        var falsePositive = new CameraCrop(.1, .2, .7, .4);
        Check(CameraLetterbox.Stable([side, near, falsePositive, side, side, near], 9) == side &&
            CameraLetterbox.Stable([side, falsePositive, side], 9) == null &&
            CameraLetterbox.Stable([side, near], 2) == null, "stable camera samples despite corrupt frames");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        bool stopped = false;
        try { CameraLetterbox.Detect(Path.Combine(folder, "none"), cancelled.Token); }
        catch (OperationCanceledException) { stopped = true; }
        Check(stopped, "cancelled camera detection");

        string dir = Directory.CreateDirectory(Path.Combine(folder, "camera-crop")).FullName;
        string file = Path.Combine(dir, "camera.mp4");
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i",
            "color=white:size=96x192:rate=30:duration=1,pad=192:192:48:0:black",
            "-c:v", "libx264", "-crf", "0", "-pix_fmt", "yuv420p", file], token);
        File.Copy(file, Path.Combine(dir, "screen.mp4"));
        var source = File.ReadAllBytes(file);
        var doc = Project.Create(dir, recorded: true);
        // Keep the auto pass time bounded even on a slow hosted machine.
        var crop = doc.CameraContentCrop ?? CameraLetterbox.Detect(file, token, automatic: false)
            ?? throw new Exception("Missing camera bounds");
        Check(crop is { Enabled: true, Height: 1, Y: 0 } && Math.Abs(crop.X - 49d / 192) < .001 &&
            Math.Abs(crop.Width - 94d / 192) < .001, "stable camera pillarbox measurement");
        var clip = doc.Clips[0];
        doc.SetCameraAperture(clip, crop);
        clip.Scene.ScreenHidden = true;
        clip.Scene.CameraIntro = false;
        var square = CameraLayout.At(doc, clip, .6, 320, 320, 1);
        Check(clip.Scene.CameraDocked && clip.Scene.CameraShape == "square" &&
            Math.Abs(square.Box.Width - square.Box.Height) < .001, "new take default square mask");
        clip.Scene.CameraShape = "rounded"; // original, cropped sensor aspect
        var layout = CameraLayout.At(doc, clip, .6, 320, 320, 1);
        Check(Math.Abs(layout.Box.Width / layout.Box.Height - crop.Width) < 1e-5, "camera hit area matches content");
        clip.Scene.CameraFullscreen = true;
        doc.Save();
        var loaded = Project.Open(doc.ProjectFile);
        Check(loaded.CameraContentCrop == crop, "camera crop round trip");
        var original = loaded.Snapshot();
        loaded.SetCameraAperture(loaded.Clips[0], crop with { Enabled = false });
        using var bypass = Media.RenderStillBitmap(loaded, .4, 192, token);
        Check(bypass.GetPixel(8, 92).Red < 10 && bypass.GetPixel(96, 92).Red > 245, "source camera bars restored");
        loaded.Restore(original);
        using var framed = Media.RenderStillBitmap(loaded, .4, 192, token);
        Check(framed.GetPixel(8, 92).Red > 245 && framed.GetPixel(186, 92).Red > 245, "camera bars removed in preview");
        string output = Path.Combine(dir, "framed.mp4");
        Media.Export(loaded, output, 192, 30, false, token, _ => { });
        using var movie = new Decoder(output, 0, 192, 192, 30, token);
        for (int i = 0; i < 30; ++i)
            Check(movie.Next() && movie.Frame.GetPixel(10, 90).Red > 239 && movie.Frame.GetPixel(181, 90).Red > 239,
                $"camera bars returned at export frame {i}");
        Check(File.ReadAllBytes(file).SequenceEqual(source), "framing changed camera recording");
        var id = Guid.NewGuid();
        loaded.Sources.Add(new(id, "Camera", 192, 192, 1, 0, []));
        var second = clip with { SourceId = id };
        Check(loaded.CameraAperture(second) == null, "crop leaked across recordings");
        loaded.SetCameraAperture(second, side);
        Check(loaded.ForSource(second).CameraContentCrop == side && loaded.CameraAperture(clip) == crop, "independent recording crop");
    }
}
