using System;
using System.IO;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static string VerifyStationaryScreen(string parent, CancellationToken ct)
    {
        var folder = Directory.CreateDirectory(Path.Combine(parent, "static-screen")).FullName;
        var input = Path.Combine(folder, "screen.mp4");
        // The only changing source pixel sits well away from the first and
        // last rows. A corner or thumbnail test could miss both transitions.
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i",
            "nullsrc=s=128x72:r=60:d=1,geq=lum='32+mod(2*X+Y,110)+90*eq(N,25)*eq(X,85)*eq(Y,40)':cb=128:cr=128",
            "-c:v", "libx264", "-g", "60", "-crf", "0", input], ct);
        File.WriteAllLines(Path.Combine(folder, "pointer.csv"), ["time,x,y,buttons,visible,shape",
            "0,0.10,0.32,0,1,arrow", "0.25,0.7,0.45,1,1,hand", "0.3,0.76,0.55,0,1,arrow", "1,0.3,0.7,0,1,arrow"]);
        var p = Project.Create(folder);
        var s = new Scene { AutoZoom = false, MockupStyle = "browserDark", Shadow = true, Padding = .106, Radius = .04,
            CameraHidden = false, CameraSize = .24, CameraIntro = false, BorderWidth = 2 };
        var clip = new Clip(0, 1, 1, s);
        p.Clips = [clip];
        p.Captions = [new(.18, .32, "First"), new(.39, .52, "Flash"), new(.55, .89, "After")];
        p.Layers = [
            new() { Kind = "title", Text = "Live", X = .34, Y = .24, Start = .09, End = .96, Animated = true,
                Entrance = "slideLeft", Exit = "slideRight", EnterDuration = .3, ExitDuration = .24 },
            new() { Kind = "spotlight", Shape = "rect", Size = .36, Height = .18, X = .42, Y = .48, SourceAttached = true,
                Animated = false, Start = .5, End = .6, SpotlightDimming = .86 }
        ];
        using var decoder = new Decoder(input, 0, 128, 72, 60, ct);
        using var cached = new Composer(p);
        using var reference = new Composer(p) { CacheChrome = false };
        using var camera = new SKBitmap(144, 96, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var fast = new SKBitmap(525, 551, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var measured = new SKBitmap(fast.Info);
        long last = 0;
        for (int i = 0; i < 60; i++)
        {
            Check(decoder.Next(i != 59), $"missing test screen {i}");
            bool newPixels = i is 0 or 25 or 26;
            Check((decoder.PictureVersion != last) == newPixels, $"unreliable picture version at {i}");
            last = decoder.PictureVersion;
            if (i == 8) s.Grade = ColorGrade.Warm;
            if (i == 14) { s.Background = "#422665"; s.FrameTitle = "Changed"; }
            if (i == 20) s.Grade = null;
            if (i == 36) { s.CropTop = .062; s.ContentScale = .85; }
            if (i == 44) s.Material = "auroraFluid";
            if (i == 51) { s.Material = null; s.Padding = .15; }
            camera.Erase(new SKColor((byte)(i * 3), 85, (byte)(255 - i * 4)));
            bool preview = i >= 55;
            double time = i / 60d;
            int before = cached.BaseReuses;
            fast.Erase(SKColors.Teal); measured.Erase(SKColors.Red);
            cached.Draw(fast, decoder.Frame, camera, clip, time, 0, preview, 60, ct, decoder);
            reference.Draw(measured, decoder.Frame, camera, clip, time, 0, preview, 60, ct);
            Check(fast.GetPixelSpan().SequenceEqual(measured.GetPixelSpan()), $"stored screen mismatch at {i}");
            if (newPixels || i is 8 or 14 or 20 or >= 30 and <= 36 or >= 44 and <= 51 or 55)
                Check(cached.BaseReuses == before, $"screen cache crossed an effect boundary at {i}");
        }
        Check(cached.BaseReuses >= 20 && cached.BaseCopies >= 5, "static screen cache never warmed");
        return $"60 byte-exact frames with {cached.BaseReuses} base reuses, one-pixel change, source mask, live camera, cursor, captions, grades and moving background";
    }
}
