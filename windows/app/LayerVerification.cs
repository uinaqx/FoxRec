using System;
using System.Linq;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    internal static void CheckLayerMotion(Project example)
    {
        var p = example.Snapshot();
        var style = new Scene { Shadow = false, AutoZoom = false, Cursor = "Hidden", Material = null, Padding = .08,
            Background = "#112233", CropLeft = .08, CropTop = .05, CropBottom = .07, Tilt = 11.5, TiltY = -8,
            MotionMode = "screen3D", Zoom = 1.35, FocusX = .51, FocusY = .45, Radius = 0 };
        p.Clips = [new Clip(0, 4, 1, style)];
        p.Layers = [];
        using var screen = new SKBitmap(640, 360, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var output = new SKBitmap(640, 360, SKColorType.Bgra8888, SKAlphaType.Opaque);
        screen.Erase(SKColors.White);
        using var composer = new Composer(p);
        var mask = new Layer { Kind = "spotlight", Shape = "rect", Size = .15, Height = .18, X = .42, Y = .48,
            SourceAttached = true, Start = 0, End = 4, SpotlightDimming = .9 };
        p.Layers.Add(mask);
        mask.ToggleKey(1);
        mask.SetPose(mask.Pose(3) with { X = .62, Y = .58, Size = .22, Height = .15 });
        Check(mask.Keys?.Length == 2 && mask.Pose(0).X == .42 && Math.Abs(mask.Pose(2).X - .52) < 1e-8 &&
            mask.Pose(4).X == .62, "key interpolation endpoints");
        for (double t = 1; t <= 3; t += .25)
        {
            composer.Draw(output, screen, null, p.Clips[0], t);
            var pose = mask.Pose(t);
            var projection = composer.ScreenMatrix(t, 640, 360);
            var center = projection.MapPoint((float)pose.X, (float)pose.Y);
            var dark = projection.MapPoint((float)pose.X, (float)pose.Y - .16f);
            Check(output.GetPixel((int)center.X, (int)center.Y).Red > 245 &&
                output.GetPixel((int)dark.X, (int)dark.Y).Red < 44, $"mask geometry at {t}");
            Check(screen.GetPixel(120, 140) == SKColors.White, "source mask changed a shared frame");
        }
        var shifted = mask with { Start = 8, End = 10, Offset = 1, Speed = 1.5 };
        Check(Math.Abs(shifted.Pose(8 + 1d / 1.5).X - .52) < .00001, "keyframes moved after a speed change");
        shifted.ToggleKey(8.5);
        Check(shifted.Keys?.Length == 3 && mask.Keys?.Length == 2, "copy-on-edit keys");
        shifted.ClearKeys(8.5);
        Check(shifted.Keys == null && Math.Abs(shifted.X - .495) < 1e-6, "clear keys lost pose");

        var card = new Layer { Kind = "title", Text = "off", Start = 0, End = 2,
            HidesScreen = true, HidesCamera = true, Animated = true, Entrance = "slideLeft", Exit = "slideRight",
            AnimationCurve = "smooth", EnterDuration = .6, ExitDuration = .5, Opacity = 0 };
        p.Layers.Clear();
        style.ScreenHidden = true;
        composer.Draw(output, screen, null, p.Clips[0], 1);
        var background = output.GetPixelSpan().ToArray();
        style.ScreenHidden = false;
        p.Layers = [card, card with { Id = Guid.NewGuid(), Start = 2, End = 4 }];
        Check(Composer.MeasureLayer(card, null, 0, 640, 360).Box.Right < 0 &&
            Composer.MeasureLayer(card, null, 1.99, 640, 360).Box.Left > 640, "offscreen entry and exit");
        foreach (double t in new[] { 1d, 1.95, 1.999999, 2, 2.01, 2.86 })
        {
            composer.Draw(output, screen, null, p.Clips[0], t);
            Check(output.GetPixelSpan().SequenceEqual(background), $"screen leaked at overlay handoff {t}");
        }
        p.Layers.Clear();
        composer.Draw(output, screen, null, p.Clips[0], 2);
        Check(output.GetPixel(320, 180) == SKColors.White, "screen did not return");
    }
}
