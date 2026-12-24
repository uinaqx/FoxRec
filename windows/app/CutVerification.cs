using System;
using System.IO;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void CheckCutAppearance(string folder, string video)
    {
        static bool Near(double a, double b) => Math.Abs(a - b) < .0001;
        var path = Directory.CreateDirectory(Path.Combine(folder, "appearance")).FullName;
        File.Copy(video, Path.Combine(path, "screen.mp4"));
        File.Copy(video, Path.Combine(path, "camera.mp4"));
        var p = Project.Create(path);
        p.Width = 1920; p.Height = 1080;
        p.SmoothCuts = true;
        var outgoing = new Scene
        {
            MockupStyle = "window", BorderColor = "#000000", BorderWidth = 2, Padding = 0,
            AutoZoom = false, Shadow = false, Cursor = "Hidden", CameraDocked = true, CameraIntro = false,
            CameraX = 0, CameraY = .5, CameraSize = .18, CameraShape = "portrait", CameraRoundness = .4
        };
        var incoming = outgoing with { BorderColor = "#FFFFFF", BorderWidth = 6, Padding = .2, CropLeft = .25,
            CameraX = 1, CameraSize = .42, CameraShape = "wide", CameraRoundness = .6 };
        var other = outgoing with { CropLeft = .68359375, FrameTitle = "Target" };
        p.Clips = [new(0, .5, 1, outgoing), new(.5, .74, 2, incoming), new(.74, 1.5, 1, other)];
        var snap = p.Snapshot();
        p.SmoothCuts = false;
        p.Restore(snap);
        Check(p.SmoothCuts, "smooth cut setting missing after undo");
        using var renderer = new Composer(p);
        var middle = renderer.CutStyle(1, .06, incoming, true, out var priorCamera, out double phase);
        Check(Near(phase, .5) && priorCamera != null && Near(middle.CameraX, .5) && Near(middle.CameraSize, .3) &&
            Near(middle.CameraRoundness, .5) && Near(middle.Padding, .03125) && middle.CropLeft == .25 &&
            middle.BorderColor == "#282828", "rate-adjusted card or camera handoff");
        var projected = CameraLayout.Display(p, p.Clips[1], .62, middle, 1920, 1080, 1.5, 0, 1, priorCamera, phase);
        Check(Near(projected.Box.MidX, 960) && Near(projected.Box.Height, 324) &&
            Near(projected.Box.Width, 324 * 1.11) && Near(projected.Radius, 81), "continuous camera silhouette");
        var center = Composer.BlendCard(outgoing, incoming, .12);
        Check(center.BorderColor == "#808080" && center.BorderWidth == 4 && center.Padding == .1 &&
            center.CropLeft == .25 && outgoing.BorderColor == "#000000" && incoming.Padding == .2, "card edit mutated or sampled outgoing crop");
        Check(Near(renderer.CardAspect(1, .5), 16d / 9) && Near(renderer.CardAspect(2, .62), 14d / 9) &&
            Near(renderer.CardAspect(2, .74), (14d / 9 + 9d / 16) / 2) && renderer.CardAspect(2, .87) == 0,
            "short shot interrupted a card handoff");
        var contained = Composer.FitCard(SKRect.Create(40, 120, 160, 90), 9d / 16);
        Check(Near(contained.Width, 50.625) && Near(contained.MidX, 120) && Near(contained.Height, 90),
            "portrait contents stretched during landscape-incoming-portrait handoff");
        using var source = new SKBitmap(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var displayed = new SKBitmap(640, 360, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var exported = new SKBitmap(displayed.Info);
        source.Erase(SKColors.Blue);
        using var second = new Composer(p);
        var c = p.Clips[2];
        for (int i = 0; i <= 24; ++i)
        {
            double s = c.Start + i / 60d;
            renderer.Draw(displayed, source, null, c, s, 2, renderFps: 60);
            second.Draw(exported, source, null, c, s, 2, renderFps: 30);
            Check(displayed.GetPixelSpan().SequenceEqual(exported.GetPixelSpan()) && displayed.GetPixel(320, 180).Blue > 245,
                $"rate-dependent frame or missing incoming pixels at {i}");
        }
        renderer.Draw(displayed, source, null, c, c.Start, 2);
        Check(displayed.GetPixelSpan().SequenceEqual(exported.GetPixelSpan()), "paused inspector did not show the authored card");
        var plain = p.Snapshot();
        plain.Clips[1] = plain.Clips[1] with { PlainInsert = true };
        using var direct = new Composer(plain);
        Check(direct.CardAspect(1, .52) == 0 && direct.CardAspect(2, .65) == 0 &&
            direct.CutStyle(2, .06, other, true, out var absent, out _) == other && absent == null,
            "full-bleed insert incorrectly eased");
        var different = p.Snapshot();
        different.Clips[2].Scene.MockupStyle = "phone";
        using var phone = new Composer(different);
        Check(phone.CardAspect(2, .65) == 0, "incompatible frames changed aspect");
    }
}
