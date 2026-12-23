using System;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void VerifyColor(string root, CancellationToken ct)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "color")).FullName;
        File.Copy(Path.Combine(root, "camera-primary", "screen.mp4"), Path.Combine(folder, "screen.mp4"));
        var p = Project.Create(folder);
        p.Clips[0] = p.Clips[0] with { Scene = new Scene { AutoZoom = false, Padding = 0, Radius = 0, Shadow = false } };
        var clip = p.Clips[0];
        var tile = new ProjectAsset(Guid.NewGuid(), "Test", "tile.png", "image", 0, 48, 48, false);
        p.Assets.Add(tile);
        using (var layer = new SKBitmap(48, 48))
        using (var file = File.Create(p.Asset(tile.File)!))
        {
            layer.Erase(new SKColor(8, 190, 40));
            layer.Encode(file, SKEncodedImageFormat.Png, 100);
        }
        p.Layers.Add(new Layer { AssetId = tile.Id, Kind = "image", Size = .2, Start = 0, End = 1 });
        static bool Gray(SKColor c) => Math.Abs(c.Red - c.Green) <= 2 && Math.Abs(c.Blue - c.Green) <= 2;
        static bool Green(SKColor c) => c.Green > c.Red + 90 && c.Green > c.Blue + 90;
        using var original = Media.RenderStillBitmap(p, .3, 180, ct);
        Check(Green(original.GetPixel(160, 90)) && !Gray(original.GetPixel(45, 90)), "color test pattern");
        clip.Scene.Grade = ColorGrade.Mono;
        using var graded = Media.RenderStillBitmap(p, .3, 180, ct);
        Check(Green(graded.GetPixel(160, 90)) && Gray(graded.GetPixel(45, 90)), "grade leaked out of source");
        clip.Scene.Grade = ColorGrade.Mono with { Enabled = false };
        using var bypass = Media.RenderStillBitmap(p, .3, 180, ct);
        Check(original.GetPixelSpan().SequenceEqual(bypass.GetPixelSpan()), "bypass did not recover original pixels");
        p.Layers[0].Grade = ColorGrade.Mono;
        p.Effects = [new() { Start = .5, End = 1, Kind = EffectKind.Canvas, Scene = clip.Scene with { Grade = ColorGrade.Mono } }];
        p.Save(); p = Project.Open(p.ProjectFile);
        using var a = Media.RenderStillBitmap(p, .3, 180, ct);
        using var b = Media.RenderStillBitmap(p, .7, 180, ct);
        Check(!Gray(a.GetPixel(45, 90)) && Gray(a.GetPixel(160, 90)) && Gray(b.GetPixel(45, 90)),
            "independent overlay and timed canvas color after reopen");
        var output = Path.Combine(folder, "graded.mp4");
        Media.Export(p, output, 180, 30, false, ct, _ => { });
        using var movie = new Decoder(output, 0, 320, 180, 30, ct);
        for (int i = 0; i < 30; i++)
        {
            Check(movie.Next(), "missing color frame");
            var frame = movie.Frame;
            var expected = i < 15 ? a : b;
            foreach (int x in new[] { 45, 160, 260 })
            {
                var c = frame.GetPixel(x, 90); var reference = expected.GetPixel(x, 90);
                Check(Math.Abs(c.Red - reference.Red) <= 8 && Math.Abs(c.Green - reference.Green) <= 8 &&
                    Math.Abs(c.Blue - reference.Blue) <= 8, $"color frame {i} pixel {x} differs from preview");
            }
        }
        // Transparent input must not acquire a black/white matte when a
        // brightness or tint is applied to a cutout.
        using var sample = new SKBitmap(8, 8, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var result = new SKBitmap(sample.Info);
        using var surface = new SKCanvas(result);
        foreach (var grade in new[] { ColorGrade.Warm, ColorGrade.Cool, ColorGrade.Crisp, ColorGrade.Soft, ColorGrade.Mono, new(.2, 1.2, 1.3, -.4, .4) })
        {
            using var filter = ColorGrade.Filter(grade);
            using var paint = new SKPaint { ColorFilter = filter };
            foreach (byte alpha in new byte[] { 0, 80, 255 })
            {
                surface.Clear(SKColors.Transparent);
                sample.Erase(new SKColor(80, 80, 80, alpha));
                surface.DrawBitmap(sample, 0, 0, paint);
                var pixel = result.GetPixel(2, 2);
                Check(pixel.Alpha == alpha, "grade changed opacity");
                if (alpha > 0 && grade == ColorGrade.Warm) Check(pixel.Red > pixel.Blue, "warmth reversed");
                if (alpha > 0 && grade == ColorGrade.Cool) Check(pixel.Red < pixel.Blue, "cool reversed");
            }
        }
    }
}
