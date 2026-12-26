using System;
using System.IO;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static string VerifyContinuousCorners()
    {
        // Check Skia's actual winding, independent of the cubic fit. Evaluate
        // DogSC's analytic distance at the measured outline for every blend.
        var box = SKRect.Create(1024, 640);
        double maximum = 0;
        int tested = 0;
        for (int i = -3; i <= 100; i++)
        {
            float radius = i < 0 ? (i + 4) * 68 : 320 * (.85f + .0015f * i);
            using var path = ContinuousCorners.Create(box, radius);
            double blend = Math.Clamp((radius / 320d - .85) / .15, 0, 1);
            double e = (1 - blend) * Math.Min(1.5 * radius, 320) + blend * radius;
            for (int j = 0; j < 90; ++j)
            {
                var (s, c) = Math.SinCos((j + .5) * Math.PI / 180);
                double lo = 0, hi = 1.5;
                for (int k = 0; k < 19; ++k)
                {
                    double mid = (lo + hi) / 2;
                    if (path.Contains((float)(box.Right - e + e * c * mid), (float)(box.Bottom - e + e * s * mid)))
                        lo = mid;
                    else hi = mid;
                }
                double r = (lo + hi) / 2, x = c * r, y = s * r;
                double continuous = (Math.Pow(x, 3.2) + Math.Pow(y, 3.2) - 1) /
                    (3.2 * Math.Sqrt(Math.Pow(x, 4.4) + Math.Pow(y, 4.4)));
                maximum = Math.Max(maximum, e * Math.Abs((1 - blend) * continuous + blend * (r - 1)));
                ++tested;
            }
        }
        Check(maximum < .18, $"continuous corner distance {maximum:F5}");
        using var circle = ContinuousCorners.Create(SKRect.Create(256, 256), 128);
        using var css = ContinuousCorners.Create(box, 128, true);
        using var top = new SKPath();
        ContinuousCorners.Append(top, box, 128, flatTop: true);
        Check(circle.Contains(128, .5f) && !circle.Contains(20, 20) &&
            css.Contains(40, 40) && !css.Contains(30, 30) &&
            top.Contains(1, 1) && top.Contains(1023, 1) && !top.Contains(1, 639) && !top.Contains(1023, 639),
            "circle, HTML aperture or square top edge");
        return $"continuous corners, {tested} analytic contour checks at 1024x640, worst distance {maximum:F4} px, circle, CSS and flat top";
    }

    static void VerifyPixelPipe()
    {
        // A width that exercises both the SIMD kernel and the scalar tail.
        const int width = 18, height = 6, area = width * height;
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Red);
            using var blue = new SKPaint { Color = SKColors.Blue };
            canvas.DrawRect(8, 0, 10, height, blue);
        }
        var planar = PixelPipe.Create(width, height, false) ?? throw new IOException("No I420 conversion");
        var packed = PixelPipe.Create(width, height, true) ?? throw new IOException("No NV12 conversion");
        var a = planar.Convert(bitmap);
        var b = packed.Convert(bitmap);
        Check(a.Length == area * 3 / 2 && b.Length == a.Length && a[..area].SequenceEqual(b[..area]), "luma planes");
        for (int i = 0; i < area; i++)
            Check(a[i] == (i % width < 8 ? 63 : 32), "incorrect BT.709 Y");
        for (int i = 0; i < area / 4; i++)
        {
            bool red = i % (width / 2) < 4;
            Check(a[area + i] == b[area + 2 * i] && a[area + i] == (red ? 102 : 240) &&
                a[area + area / 4 + i] == b[area + 2 * i + 1] && b[area + 2 * i + 1] == (red ? 240 : 118),
                "incorrect BT.709 UV");
        }
        var output = new byte[a.Length];
        Check(PixelPipe.FoxRecTimedPrefix(width, height, 60, 0, 0, 1, output, 3) == 0 &&
            PixelPipe.FoxRecTimedPrefix(width, height, 60, 0, 0, 0, output, output.Length) == 0 &&
            PixelPipe.FoxRecTimedPrefix(width, height, 60, 2, -1, 0, output, output.Length) == 0,
            "invalid VFR packet, capacity or pixel format accepted");
        var p = bitmap.GetPixels();
        Check(PixelPipe.Create(11, 8, true) == null && PixelPipe.Create(4, 0, false) == null &&
            PixelPipe.FoxRecBgra420(p, bitmap.ByteCount - 1, bitmap.RowBytes, width, height, output, output.Length, 0) == 0 &&
            PixelPipe.FoxRecBgra420(p, bitmap.ByteCount, bitmap.RowBytes, width, height, output, output.Length - 1, 1) == 0 &&
            PixelPipe.FoxRecBgra420(p, bitmap.ByteCount, bitmap.RowBytes - 1, width, height, output, output.Length, 1) == 0 &&
            PixelPipe.FoxRecBgra420(p, bitmap.ByteCount, int.MaxValue, width, height, output, output.Length, 0) == 0 &&
            output.AsSpan().IndexOfAnyExcept((byte)0) == -1, "invalid dimensions, stride or capacity accepted");
        GC.KeepAlive(bitmap);
    }

    static void VerifyFrameCache(Project project)
    {
        var p = project.Snapshot();
        using var screen = new SKBitmap(160, 90, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var transparent = new SKBitmap(160, 90);
        using var fast = new SKBitmap(456, 256, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var direct = new SKBitmap(fast.Info);
        string name = "test-wallpaper.png", path = Path.Combine(project.Folder, name);
        void Wallpaper(SKColor color)
        {
            using var tile = new SKBitmap(16, 12);
            tile.Erase(color);
            using var stream = File.Create(path);
            tile.Encode(stream, SKEncodedImageFormat.Png, 100);
        }
        var basis = new Scene { AutoZoom = false, MockupStyle = "browserDark", FrameTitle = "FoxRec" };
        Scene[] layouts = [
            basis, basis with { FrameTitle = "编辑" }, basis with { ShadowStrength = .16 }, basis with { Radius = .13 },
            basis with { ContentScale = .84, ContentY = .72 }, basis with { MockupStyle = "phone", Grade = ColorGrade.Crisp },
            basis with { MockupStyle = "tablet", BorderWidth = 2 }, basis with { Background = "#310721" },
            basis with { MockupStyle = "", Padding = .16 }, basis with { MockupStyle = "windows" },
            basis with { BackgroundImage = name }, basis with { BackgroundImage = name, BackgroundBlur = .17 },
            basis with { Material = "auroraFluid" }, basis with { Material = "cyberDriftGrid" },
            basis with { Intro = true, OpeningPreset = "light3D" }, basis with { TiltY = 12, Zoom = 1.3 },
            basis with { FrameDetail = new(1.1, 65, 30), BrowserAddress = "example.com" },
            basis with { FrameDetail = new(.75, 160, 0), BorderOpacity = .15, BorderWidth = 8 },
            basis with { FrameDetail = new(1.5, 0, 152), BorderOpacity = .6, BorderWidth = 5 },
            basis with { FrameDetail = new(1, 64, 40, "portrait"), MockupStyle = "phone" },
            basis with { FrameDetail = new(1, 128, 50), MockupStyle = "phone" },
            basis with { FrameDetail = new(1, 48, 24), MockupStyle = "tablet" },
            basis with { ScreenHidden = true }, basis with { BackgroundImage = name }
        ];
        try
        {
            Wallpaper(SKColors.Purple);
            var phone = FrameAppearance.Defaults("phone");
            Check(phone.Resolve("phone", 960, 500, 1080, 1, 1) is { Inner: 72.5f, Outer: 90.5f, Bezel: 18, Landscape: true } &&
                phone.Resolve("phone", 500, 960, 1080, 1, 1).Landscape == false, "device metrics or orientation");
            for (int i = 0; i < layouts.Length; ++i)
            {
                if (i == layouts.Length - 1)
                {
                    Wallpaper(SKColors.Aqua);
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
                }
                var clip = new Clip(0, 4, 1, layouts[i]);
                p.Clips = [clip];
                using var cached = new Composer(p);
                using var reference = new Composer(p) { CacheChrome = false };
                for (int n = 0; n < 3; n++)
                {
                    screen.Erase(n == 1 ? SKColors.Orange : SKColors.Blue);
                    double time = .1 + n * .33;
                    fast.Erase(SKColors.Green); direct.Erase(SKColors.Red);
                    cached.Draw(fast, screen, null, clip, time, 0, n == 1);
                    reference.Draw(direct, screen, null, clip, time, 0, n == 1);
                    Check(fast.GetPixelSpan().SequenceEqual(direct.GetPixelSpan()), $"stale frame cache: layout {i} at {time}");
                    transparent.Erase(SKColors.Yellow.WithAlpha(100));
                    cached.Draw(fast, transparent, null, clip, time, 0, n == 1);
                    reference.Draw(direct, transparent, null, clip, time, 0, n == 1);
                    Check(fast.GetPixelSpan().SequenceEqual(direct.GetPixelSpan()), $"incorrect alpha over background {i} at {time}");
                }
                if (layouts[i].Material is "auroraFluid" or "cyberDriftGrid")
                    Check(cached.ShadowBuilds == 1 && reference.ShadowBuilds == 0, "animated backdrop rebuilt a stable shadow");
            }
            var plane = new Clip(0, 4, 1, basis with { BorderWidth = 3, Radius = .17 });
            p.Clips = [plane];
            using var projected = new Composer(p);
            using var unbaked = new Composer(p) { CacheChrome = false };
            for (int i = 0; i < 24; ++i)
            {
                plane.Scene.FrozenScreen = ScreenPose.Target(new Scene
                {
                    Tilt = -25 + i * 2, TiltY = 15 - i, Roll = i % 4 == 0 ? 97 : -14 + i,
                    Perspective = .7 + (i % 4) / 3d, Zoom = .8 + i % 7 / 10d
                }, i % 3 / 2d, i % 5 / 4d);
                for (int repeat = 0; repeat < 3; ++repeat)
                {
                    screen.Erase(repeat == 1 ? SKColors.Gold : SKColors.Teal);
                    fast.Erase(SKColors.Red); direct.Erase(SKColors.Green);
                    projected.Draw(fast, screen, null, plane, .5, 0);
                    unbaked.Draw(direct, screen, null, plane, .5, 0);
                    Check(fast.GetPixelSpan().SequenceEqual(direct.GetPixelSpan()), $"projected backdrop mismatch at pose {i}, sample {repeat}");
                }
            }
        }
        finally { File.Delete(path); }
    }
}
