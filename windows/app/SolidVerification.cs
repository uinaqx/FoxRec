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
        CheckEmptyLead(folder, p.Asset(audio.File)!, ct);
    }

    static void CheckEmptyLead(string folder, string existingFixture, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(Path.Combine(folder, "positioned-media")).FullName;
        var chart = Path.Combine(folder, "camera-primary", "screen.mp4");
        File.Copy(chart, Path.Combine(dir, "screen.mp4"));
        File.Copy(chart, Path.Combine(dir, "camera.mp4"));
        File.Copy(existingFixture, Path.Combine(dir, "system.wav"));
        var project = Project.Create(dir);
        var clip = new Clip(0, 1, 1, new Scene { CameraHidden = true, Intro = false, AutoZoom = false, Padding = 0, Shadow = false });
        project.Clips = [clip];
        project.SmoothCuts = true;
        var zoom = Editor.NewDirectZoom(project, clip, .4)!;
        zoom.Scene.Zoom = 2; zoom.Scene.FocusX = .25;
        project.Effects.Add(zoom);
        var move = new PrimaryPlacement(project, 0, 0, 0);
        move.Move(.5);
        project.PlacePrimary(move.Build().Clips, project.Snapshot());
        project.Save();
        var reopened = Project.Open(project.ProjectFile);
        Check(reopened.Clips is [{ IsGap: true, Frozen: true }, { IsGap: false }] && reopened.Length == 1.5,
            "material gap persistence");
        string movie = Path.Combine(dir, "moved.mp4");
        Media.Export(reopened, movie, 180, 60, false, ct, _ => { });
        using var decoded = new Decoder(movie, 0, 320, 180, 60, ct);
        for (int n = 0; n < 90; ++n)
        {
            Check(decoded.Next(), "short positioned export at frame " + n);
            var left = decoded.Frame.GetPixel(84, 90);
            var right = decoded.Frame.GetPixel(238, 90);
            if (n < 30)
                Check(left.Red + left.Blue + right.Red + right.Blue < 20, "camera or screen visible inside gap at " + n);
            else Check(left.Red > 145 && left.Blue < 70, "missing left half after gap at " + n);
            if (n is 30 or 89) Check(right.Blue > 115 && right.Red < 80, "missing right half at " + n);
            if (n is >= 54 and <= 62) Check(right.Red > 145 && right.Blue < 70, "wheel zoom missing in MP4 at " + n);
        }
        string pcm = Path.Combine(dir, "timing.pcm");
        Tools.Run(["-v", "error", "-nostdin", "-i", movie, "-map", "0:a:0", "-ac", "1", "-ar", "48000", "-f", "s16le", pcm], ct);
        var data = File.ReadAllBytes(pcm);
        int Peak(int from, int to)
        {
            int peak = 0;
            for (int n = from; n < to; ++n) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(data, n * 2)));
            return peak;
        }
        Check(data.Length >= 48000 * 2 * 1.48 && Peak(0, 22000) < 8 && Peak(24000, 47000) > 200,
            "source sound did not move by half a second");
    }

    static void CheckEdgeFrames(string folder, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(Path.Combine(folder, "edge-frames")).FullName;
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i", "color=c=lime:s=320x180:r=60:d=1",
            "-vf", "drawbox=c=red:t=fill:enable='eq(n,0)',drawbox=c=blue:t=fill:enable='eq(n,59)'",
            "-c:v", "libx264", "-crf", "12", Path.Combine(dir, "screen.mp4")], ct);
        const double step = 1d / 60;
        var p = Project.Create(dir);
        p.Clips = [new(0, 1, 1, new Scene { AutoZoom = false, Padding = 0, Shadow = false, Intro = false })];
        p.Split(step, step); p.Split(1 - step, step); p.Save();
        p = Project.Open(p.ProjectFile);
        Check(p.Clips.Count == 3 && Math.Abs(p.Clips[^1].Start - (1 - step)) < .000001, "lost edge cut on reopen");
        foreach (var count in new[] { 60, 2 })
        {
            if (count == 2) p.Clips.RemoveAt(1);
            var output = Path.Combine(dir, $"edges-{count}.mp4");
            Media.Export(p, output, 180, 60, false, ct, _ => { });
            Check(Math.Abs(Tools.Probe(output).Seconds - count * step) < .002, "wrong edge duration");
            using var video = new Decoder(output, 0, 320, 180, 60, ct);
            for (int i = 0; i < count; ++i)
            {
                Check(video.Next(), "truncated edge export");
                var c = video.Frame.GetPixel(160, 90);
                Check(i == 0 ? c.Red > 190 && c.Green < 40 : i == count - 1 ? c.Blue > 190 && c.Green < 40 :
                    c.Green > 190 && c.Red < 40 && c.Blue < 40, $"edge picture {i} of {count} was {c}");
            }
        }
    }
}
