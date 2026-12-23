using System;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void CheckSolidCards(string folder, CancellationToken ct)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "colour-cards")).FullName;
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i", "color=c=blue:s=320x180:r=30:d=3",
            "-c:v", "libx264", "-crf", "12", Path.Combine(root, "screen.mp4")], ct);
        var p = Project.Create(root);
        p.Clips = [new(0, 3, 1, new Scene { Padding = 0, Shadow = false, AutoZoom = false, Intro = false })];
        p.Markers.Add(1.7);
        p.Captions.Add(new(1.5, 1.9, "Keep with source"));
        using var batch = new Imports(p, ct);
        var audio = batch.CreateAudio(new("chime", .5, 1));
        p.Layers.Add(new Layer { Start = 1.4, End = 1.9, Kind = "audio", AssetId = audio.Id, AudioRole = "voice" });
        p.Layers.Add(new Layer { Start = 1.8, End = 2.2, Kind = "title", Text = "Follow source" });
        var black = LocalPlans.Build(p, "黑场", 1, null);
        Check(black.Operations.Single() is { Amount: 2, Accent: "#000000" }, "black defaults");
        var two = LocalPlans.Build(p, "black 0.5\nsolid 0.5 #FF0022", 1, null);
        two.Operations.Add(new("cut", .2, .4));
        two.Apply(p, batch);
        p.Validate();
        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
        Check(Near(p.Length, 3.8) && Near(p.Captions.Single().Start, 2.3) &&
            Near(p.Layers.Single(l => l.Kind == "audio").Start, 2.2) && Near(p.Layers.Single(l => l.Kind == "title").Start, 2.6) &&
            Near(p.MarkerTimes().Single(), 2.5), "inserted time did not preserve attached tracks");
        Check(p.Clips.Count(c => c.Frozen) == 2 && p.Sources.Count == 2, "missing editable cards");
        p.Save();
        batch.Commit();
        var loaded = Project.Open(p.ProjectFile);
        CheckBridgeTools(loaded);
        CheckReviewJobs(loaded.Snapshot(), ct);
        using var first = Media.RenderStillBitmap(loaded, 1, 180, ct);
        using var second = Media.RenderStillBitmap(loaded, 1.45, 180, ct);
        foreach (var (x, y) in new[] { (2, 2), (160, 90), (317, 177) })
        {
            Check(first.GetPixel(x, y) == SKColors.Black, "black frame not opaque");
            Check(second.GetPixel(x, y) == new SKColor(255, 0, 34), "incorrect card colour");
        }
        string file = Path.Combine(root, "out.mp4");
        Media.Export(loaded, file, 180, 30, false, ct, _ => { });
        using var reader = new Decoder(file, 0, 320, 180, 30, ct);
        for (int i = 0; i < 114; ++i)
        {
            Check(reader.Next(), "short colour card export");
            var pixel = reader.Frame.GetPixel(160, 90);
            if (i is >= 24 and < 39)
                Check(pixel.Red < 8 && pixel.Green < 8 && pixel.Blue < 8, $"black frame {i}");
            else if (i is >= 39 and < 54)
                Check(pixel.Red > 246 && pixel.Green < 9 && pixel.Blue is > 24 and < 44, $"red frame {i}");
            else if (i is 23 or 54) Check(pixel.Blue > 240, "card leaked across edit");
        }
        Check(!SolidCard.Valid(double.NaN, "#FFFFFF") && !SolidCard.Valid(-1, "#111111") &&
            !SolidCard.Valid(1, "white") && !SolidCard.Valid(1, "#000000AA"), "invalid card accepted");
    }
}
