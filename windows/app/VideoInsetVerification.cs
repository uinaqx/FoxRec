using System;
using System.IO;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void VerifyVideoInset(string folder, string sourceFolder, CancellationToken ct)
    {
        string package = Directory.CreateDirectory(Path.Combine(folder, "camera.dogscproject")).FullName;
        File.Copy(Path.Combine(sourceFolder, "screen.mp4"), Path.Combine(package, "primary.mp4"));
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i", "color=c=0x16be14:size=320x180:rate=30:duration=1",
            "-c:v", "libx264", "-crf", "16", Path.Combine(package, "insert.mp4")], ct);
        string doc = Path.Combine(package, "project.json");
        File.WriteAllText(doc, """
            {"version":28,"title":"Camera test","capture":{"source":"仅摄像头"},
             "media":{"screen":{"relativePath":"primary.mp4"}},
             "canvas":{"aspectRatio":"16:9","padding":0,"cornerRadius":0,"shadowStrength":0},
             "camera":{"isFullscreen":true,"isMirrored":false,"shape":"横向","size":0.4,"position":{"x":0.75,"y":0.65}},
             "timeline":{"videoClips":[
                {"timing":{"startTime":0.1,"duration":0.4},"sourcePath":"insert.mp4","cameraMode":"automatic",
                 "maskShape":"矩形","width":1,"aspect":0.5625,"maskCornerRadius":0.35},
                {"timing":{"startTime":0.5,"duration":0.4},"sourcePath":"insert.mp4","cameraMode":"pictureInPicture",
                 "maskShape":"圆角矩形","width":1,"maskCornerRadius":0.2},
                {"timing":{"startTime":0.9,"duration":0.1},"sourcePath":"insert.mp4","cameraMode":"original",
                 "maskShape":"圆形","width":0.4}
             ]}}
            """);
        var p = DogPackage.Import(doc, Path.Combine(folder, "camera-import"), ct);
        p = Project.Open(p.ProjectFile);
        Check(p.Clips[0] is { PrimaryCamera: true, Scene.PrimaryInset: false } && !File.Exists(Path.Combine(p.Folder, "camera.mp4")) &&
            p.Layers is [{ BehindCamera: true, Radius: 0 }, { BehindCamera: true, Radius: .4 }, { BehindCamera: false, Shape: "circle" }],
            "DogSC primary take, video order and mask names");
        var spans = new VideoInsetTrack(p);
        Check(spans.At(.09) < 0 && spans.At(.1) == 0 && spans.At(.29) is > 0 and < 1 &&
            spans.At(.499) == 1 && spans.At(.5) == 1 && spans.At(.899) is > 0 and < .01 && spans.At(.9) < 0,
            "adjacent camera hand-off");
        using var first = Media.RenderStillBitmap(p, .1, 180, ct);
        using var mid = Media.RenderStillBitmap(p, .5, 180, ct);
        // DogSC horizontal camera height = .4 * 180, width = 1.5 * 72.
        // A 6.8 px safe margin places it at (155.6, 68.16), with its
        // centre at (209.6, 104.16). The former 272 px probe is outside.
        var rect = CameraLayout.Display(p, p.Clips[0], .5, p.Clips[0].Scene, 320, 180, 16d / 9, 1).Box;
        Check(Math.Abs(rect.Left - 155.6) < .001 && Math.Abs(rect.Top - 68.16) < .001 &&
            Math.Abs(rect.Width - 108) < .001 && Math.Abs(rect.Height - 72) < .001, "DogSC inset dimensions");
        bool Inset(SKBitmap frame) => frame.GetPixel(32, 80).Green > 150 &&
            frame.GetPixel(182, 104).Red > 150 && frame.GetPixel(237, 104).Blue > 125 &&
            frame.GetPixel(272, 117).Green > 150;
        Check(first.GetPixel(32, 80).Red > 150 && Inset(mid),
            $"inset shape before/after cut {first.GetPixel(32,80)} / {mid.GetPixel(32,80)} / {mid.GetPixel(182,104)} / {mid.GetPixel(237,104)}");
        var legacy = p.Snapshot();
        legacy.Clips[0].Scene.CameraDocked = false;
        using var centered = Media.RenderStillBitmap(legacy, .5, 180, ct);
        Check(centered.GetPixel(32, 80).Green > 150 && centered.GetPixel(208, 117).Red > 150 &&
            centered.GetPixel(272, 117).Blue > 125, "legacy centre-positioned camera");
        var output = Path.Combine(folder, "camera-inset.mp4");
        Media.Export(p, output, 180, 30, false, ct, _ => { });
        using var decoded = new Decoder(output, 0, 320, 180, 30, ct);
        for (int i = 0; i < 30; i++)
        {
            Check(decoded.Next(), "missing camera frame " + i);
            if (i is 14 or 15 or 16) Check(Inset(decoded.Frame), "camera inset flashed at cut " + i);
        }
        p.Clips[0].Scene.CameraHidden = true;
        using var hidden = Media.RenderStillBitmap(p, .5, 180, ct);
        Check(hidden.GetPixel(208, 117).Green > 150, "hidden camera still visible");
        p.Clips[0].Scene.CameraHidden = false;
        p.Layers[1].BehindCamera = false;
        using var front = Media.RenderStillBitmap(p, .5, 180, ct);
        Check(front.GetPixel(208, 117).Green > 150, "foreground video order");
    }
}
