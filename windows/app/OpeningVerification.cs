using System;
using System.IO;
using System.Linq;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void CheckOpening(Project sample)
    {
        var s = new OpeningSequence { Enabled = true, Duration = .4, Stagger = 1.2,
            Order = ["stickers", "camera", "camera", "unknown"] }.Normalize();
        Check(s.Order.SequenceEqual(["stickers", "camera", "screen"]) && Math.Abs(s.Stagger - .11) < 1e-6,
            "opening order and stagger limit");
        var interval = s.Window(2, 3);
        Check(Math.Abs(interval.Start - .22) < 1e-6 && interval.End == .4, "late opening interval");
        var input = new OpeningSequence { Enabled = true, Duration = 2, Stagger = .15 };
        Check(!OpeningTimeline.AdjustsGap(0, 2, 100) && OpeningTimeline.AdjustsGap(2, 83.9, 100) &&
            !OpeningTimeline.AdjustsGap(2, 84, 100), "opening duration grip and stagger body");
        var dragged = OpeningTimeline.Adjust(input, 2, true, .2);
        var atEnd = OpeningTimeline.Adjust(dragged, 2, false, 12);
        Check(dragged.Duration == 2 && dragged.Stagger == .25 && atEnd.Duration == 8 &&
            OpeningTimeline.Adjust(atEnd, 0, false, -.25).Duration == 7.75 &&
            OpeningTimeline.Adjust(input, 0, false, double.NaN) == input, "opening incremental drag, clamp and immediate reverse");
        Check(OpeningTimeline.Nudge(input, 0, -1, true).Duration == 1.5 &&
            OpeningTimeline.Nudge(input, 0, 1, false).Duration == 2.1 &&
            OpeningTimeline.Nudge(input, 2, 1, true).Stagger == .35 &&
            OpeningTimeline.Nudge(input, 2, 1, false).Stagger == .2, "opening keyboard steps");
        Check((input with { Duration = double.NaN, Stagger = double.PositiveInfinity }).Normalize() is
            { Duration: 2.2, Stagger: .16 }, "opening non-finite values");
        foreach (string style in new[] { "light3D", "converge", "sideSlide" })
        foreach (string curve in new[] { "swift", "gentle", "smooth" })
        {
            var sequence = s with { Preset = style, Curve = curve };
            foreach (var member in s.Order)
            {
                double at = s.Window(Array.IndexOf(s.Order, member), 3).Start;
                var begin = sequence.At(member, s.Order, at);
                var moving = sequence.At(member, s.Order, at + .06);
                var end = sequence.At(member, s.Order, .39999);
                Check(begin.Opacity == 0 && moving.Opacity > 0 && moving.Scale > 0 && end.Opacity > .999 &&
                    Math.Abs(end.Scale - 1) < .001 && Math.Abs(end.X) < .001 && sequence.At(member,s.Order,.4) == OpeningPose.Rest,
                    "opening envelope " + member);
                Check((moving.Perspective > 0) == (member == "screen" && style == "light3D"), "opening perspective");
            }
        }
        var p = sample.Snapshot();
        p.Layers = [new Layer { Start = .05, End = 1, Kind = "image" }];
        Check(s.Participants(p).SequenceEqual(["screen"]), "later sticker moved opening time");
        var early = new Layer { Start = 0, End = 2, Kind = "image", Animated = true, Entrance = "slideLeft" };
        p.Layers.Add(early);
        Check(s.Participants(p).SequenceEqual(["stickers", "screen"]), "first sticker missing");
        var ordered = s with { Order = ["screen", "camera", "stickers"], Duration = 1.5, Stagger = .4 };
        var sticker = ordered.At("stickers", ordered.Participants(p), .2);
        Check(sticker.Opacity == 0 && Composer.MeasureLayer(early, null, .2, 640, 360, sticker).Reveal == 0,
            "sticker ignored stagger");

        var appearance = new Scene { Shadow = false, AutoZoom = false, Cursor = "Hidden", Background = "#123456", Padding = .1 };
        p.Layers.Clear(); p.Captions.Clear(); p.Effects.Clear();
        p.Clips = [new Clip(0, 2, 1, appearance)]; p.Opening = ordered;
        var copy = p.Snapshot();
        copy.Split(.28);
        using var screen = new SKBitmap(640,360,SKColorType.Bgra8888,SKAlphaType.Opaque);
        using var left = new SKBitmap(640,360,SKColorType.Bgra8888,SKAlphaType.Opaque);
        using var right = new SKBitmap(640,360,SKColorType.Bgra8888,SKAlphaType.Opaque);
        screen.Erase(SKColors.White);
        var hidden = p.Snapshot();
        hidden.Clips[0].Scene.ScreenHidden = true;
        hidden.Opening = null;
        using var reference = new SKBitmap(640,360,SKColorType.Bgra8888,SKAlphaType.Opaque);
        using (var backdrop = new Composer(hidden))
            backdrop.Draw(reference, screen, null, hidden.Clips[0], 0);
        using var first = new Composer(p);
        using var second = new Composer(copy);
        foreach (var time in new[] { 0, .02, .14, .28, .34, .5, 1.2, 1.5, 1.8 })
        {
            first.Draw(left, screen, null, p.Clips[0], time);
            var (n, source) = copy.Map(time);
            second.Draw(right, screen, null, copy.Clips[n], source, n);
            Check(left.GetPixelSpan().SequenceEqual(right.GetPixelSpan()), "opening restarted across cut " + time);
            if (time == 0) Check(left.GetPixelSpan().SequenceEqual(reference.GetPixelSpan()), "screen visible before entrance");
            if (time == 1.8) Check(left.GetPixel(320,180) == SKColors.White, "opening never reached rest");
        }
        Check(p.OpeningStyle().Order[0] == "screen" && !ReferenceEquals(copy.Opening!.Order, p.Opening.Order), "opening snapshot alias");
    }
}
