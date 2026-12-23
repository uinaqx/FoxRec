using System;
using System.IO;
using System.Linq;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void CheckPointerMotion(string folder)
    {
        var root = Directory.CreateDirectory(Path.Combine(folder, "cursor-motion")).FullName;
        using (var w = File.CreateText(Path.Combine(root, "pointer.csv")))
        {
            w.WriteLine("time,x,y,buttons,visible,shape");
            for (int i = 0; i <= 180; ++i)
            {
                double x = i < 120 ? .1 + .6 * i / 120 : .7 - .48 * (i - 120) / 60;
                w.WriteLine(FormattableString.Invariant($"{i / 30d:R},{x:R},0.6,{(i == 120 ? 1 : 0)},1,{(i == 120 ? "grab" : "arrow")}"));
            }
            w.WriteLine("7,0.8,0.8,0,1,no");
            w.WriteLine("7.1,0,0,0,0,arrow");
        }
        var p = new PointerTrack(root);
        var style = new Scene();
        foreach (string mode in new[] { "smooth", "medium", "rapid", "none" })
        {
            style.CursorMotion = mode;
            var click = p.Display(4, style);
            Check(click.Sample.Shape == "grab" && Math.Abs(click.Sample.X - .7) < 1e-9 &&
                Math.Abs(click.Sample.Y - .6) < 1e-9, "cursor tip missed click " + mode);
            double angle = p.Display(3.2, style).Degrees, reversed = p.Display(5.5, style).Degrees;
            Check(mode == "none" ? angle == 0 && reversed == 0 : angle < -1 && reversed > 1, "pointer tilt " + mode);
            Check(Math.Abs(p.Display(6.75, style).Sample.X - .22) < .0001 && !p.Display(7.1, style).Sample.Visible,
                "idle teleport or visibility");
            var left = p.Display(3.9999, style); var right = p.Display(4.0001, style);
            Check(Math.Abs(left.Sample.X - right.Sample.X) < .001, "block boundary discontinuity");
            Check(p.Display(3.2, style).Degrees == angle, "non-deterministic cursor");
        }
        Check(PointerTrack.PressScale(0) == 1 && Math.Abs(PointerTrack.PressScale(.08) - .82) < 1e-8 &&
            PointerTrack.PressScale(.26) == 1 && PointerTrack.ClickDuration("burst") == .22, "cursor timing");
        using var bmp = new SKBitmap(96, 96, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        foreach (string shape in new[] { "Arrow", "Dot", "winArrow", "open", "grab", "hand", "cross", "text",
            "move", "ew", "ns", "nesw", "nwse", "busy", "wait", "no", "help" })
        {
            canvas.Clear(SKColors.Transparent);
            Composer.DrawCursor(canvas, 48, 48, 32, shape, 4, .5);
            Check(bmp.GetPixelSpan().IndexOfAnyExcept((byte)0) >= 0, "empty cursor " + shape);
        }
    }
}
