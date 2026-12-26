using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DogSC;

internal static partial class Verification
{
    static string CheckDocks()
    {
        // Layout at native, scaled and portrait dimensions, including the
        // designer's full 0.35x ... 1.25x range and both zoom endpoints.
        Check(JsonSerializer.Deserialize<Scene>("{}") is { CameraDocked: false, CameraScaleDuringZoom: 1 },
            "legacy camera geometry changed");
        var p = new Project();
        var style = new Scene { CameraDocked = true, CameraIntro = false, CameraSize = .29, CameraBorder = 3,
            CameraRoundness = .5, CameraX = .25, CameraY = .8, CameraShape = "wide", CameraScaleDuringZoom = .7 };
        var c = new Clip(0, 2, 1, style);
        p.Clips.Add(c);
        static bool Near(double a, double b) => Math.Abs(a - b) < .001;
        var known = CameraLayout.At(p, c, 1, 1920, 1080, 1.75);
        Check(Near(known.Box.Left, 382.95) && Near(known.Box.Top, 588.96) && Near(known.Box.Width, 469.8) &&
            Near(known.Box.Height, 313.2) && Near(known.Radius, 78.3), "reference 1080p camera");
        int tested = 0;
        foreach (var size in new[] { (1920, 1080), (540, 960), (1024, 1024), (735, 414) })
        foreach (var (shape, ratio) in new[] { ("wide", 1.5), ("square", 1), ("portrait", .72), ("circle", 1), ("rounded", 1.75) })
        foreach (double scale in new[] { .35, .7, 1, 1.25 })
        foreach (double k in new[] { 0, .25, .5, .75, 1, 2 })
        foreach (double x in new[] { 0d, .35, 1 })
        {
            style.CameraX = x; style.CameraY = 1 - x;
            style.CameraShape = shape; style.CameraScaleDuringZoom = scale;
            int w = size.Item1, h = size.Item2, unit = Math.Min(w, h);
            var pose = CameraLayout.At(p, c, .4, w, h, 1.75, 1 + .565 * k);
            double height = .29 * unit * (1 + (scale - 1) * Math.Min(k, 1));
            double edge = unit * (.035 + 3d / 1080);
            Check(Near(pose.Box.Width, height * ratio) && Near(pose.Box.Height, height) &&
                Near(pose.Box.Left, edge + (w - height * ratio - 2 * edge) * x) &&
                Near(pose.Box.Top, edge + (h - height - 2 * edge) * (1 - x)) &&
                Near(CameraLayout.Position(style, pose.Box.MidX / w, w, pose.Box.Width, unit), x) &&
                Near(CameraLayout.Position(style, pose.Box.MidY / h, h, pose.Box.Height, unit), 1 - x), "docked camera zoom and inverse");
            ++tested;
        }
        style.CameraSize = .8; style.CameraShape = "wide"; style.CameraScaleDuringZoom = 2;
        var fit = CameraLayout.At(p, c, .5, 800, 1280, 2, 3);
        Check(Near(fit.Box.Width, 960) && Near(fit.Box.Height, 640), "oversize camera guard");
        var restored = LayoutPreset.From("test", style, style).Camera(new());
        Check(restored.CameraDocked && restored.CameraScaleDuringZoom == 2, "layout preset lost zoom link");
        return $"{tested} DogSC camera geometry, border-safe docking, zoom mapping and drag inverses, legacy defaults and oversize guard";
    }

    static void CheckDogTracks(string folder, string video, string example, CancellationToken ct)
    {
        string source = Directory.CreateDirectory(Path.Combine(folder, "assets.dogscproject")).FullName;
        File.Copy(video, Path.Combine(source, "take.mp4"));
        File.Copy(Path.Combine(example, "system.wav"), Path.Combine(source, "line.wav"));
        using (var image = new SkiaSharp.SKBitmap(160, 90))
        {
            image.Erase(SkiaSharp.SKColors.SeaGreen);
            using var png = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(source, "mint.png"), png.ToArray());
        }
        string path = Path.Combine(source, "project.json");
        const string data = """
        {"version":28,"title":"Project sources","media":{"screen":{"relativePath":"take.mp4"}},
          "additionalSources":[{"id":"11111111-1111-1111-1111-111111111111","name":"Two",
            "media":{"screen":{"relativePath":"take.mp4"}},"crop":{"x":0.2,"y":0.08,"width":0.7,"height":0.9},
            "screenAppearance":{"screenFrame":"browserLight","screenFrameBrowserAddress":"local","borderWidth":7},
            "cameraAppearance":{"shape":"横向","scaleDuringZoom":1.12}}],
          "camera":{"shape":"圆形","scaleDuringZoom":0.48},
          "audio":{"systemVolume":0.62,"microphoneVolume":0.74,"isMicrophoneMuted":true},
          "canvas":{"crop":{"x":0.1,"width":0.83,"height":1},"screenFrame":"windowDark","borderWidth":5},
          "timeline":{"sourceSequence":{"kind":"edited","segments":[
            {"id":"aaaa0000-0000-0000-0000-000000000001","sourceStart":0,"sourceDuration":0.5},
            {"id":"aaaa0000-0000-0000-0000-000000000002","sourceID":"11111111-1111-1111-1111-111111111111","sourceStart":0.2,"sourceDuration":0.6,"playbackRate":2},
            {"sourceID":"11111111-1111-1111-1111-111111111111","sourceStart":0.1,"sourceDuration":0.35,
             "crop":{"x":0.3,"y":0.2,"width":0.5,"height":0.6},"sceneStyle":{"canvas":{"borderWidth":0,"screenFrame":"none"}}},
            {"id":"aaaa0000-0000-0000-0000-000000000003","sourceStart":0,"sourceDuration":0.4,
             "media":{"path":"take.mp4","usesFrameStyle":true,"screenAppearance":{"screenFrame":"none","cornerRadius":24},
              "overlayOrigin":{"video":{"_0":{"sourcePath":"unused-old-name.mp4","position":{"x":0.77,"y":0.26},
                "width":0.42,"contentScale":1.9,"contentPosition":{"x":0.67,"y":0.38},"maskShape":"circle","opacity":0.72}}}}}]},
          "primarySegmentAudioOverrides":[
            "aaaa0000-0000-0000-0000-000000000001",{"systemVolume":0.21,"isSystemMuted":true,"isMicrophoneMuted":false},
            "aaaa0000-0000-0000-0000-000000000002",{"systemVolume":0.4,"isMicrophoneMuted":false,
              "videoAudio":{"linked":{"_0":[
                {"sourcePath":"line.wav","timing":{"startTime":0.1,"duration":0.8},"sourceStart":0.02,"playbackRate":0.75,
                 "volume":0.5,"fadeIn":0.2,"fadeOut":0.3,"kind":"effect"},
                {"sourcePath":"take.mp4","timing":{"startTime":0.4,"duration":0.2},"videoOrigin":{"microphone":true},"volume":0.5}]}}},
            "aaaa0000-0000-0000-0000-000000000003",{"videoAudio":{"detached":{"_0":"aaaaaaaa-0000-0000-0000-000000000004"}}}],
          "mediaAssets":[{"path":"line.wav","kind":"audio","name":"Project library"},{"path":"/private/no.wav","kind":"audio"}],
          "stickerClips":[{"sourcePath":"mint.png","width":0.34,"position":{"x":0.15,"y":0.65},"rotationDegrees":11,
            "timing":{"startTime":0.12,"duration":0.3},"mainTrackStyle":{"usesFrameStyle":true,
              "sceneStyle":{"canvas":{"padding":135,"screenFrame":"browserDark","screenFrameBrowserAddress":"inset"}}}}],
          "videoClips":[{"recordingSourceID":"11111111-1111-1111-1111-111111111111","volume":0.3,"sourceStart":0.1,
             "mainTrackStyle":{"sceneStyle":{"canvas":{"padding":54,"screenFrame":"windowLight","screenFrameTitle":"Talk"}}},
             "timing":{"startTime":0.02,"duration":0.32},"videoAudio":{"linked":{"_0":[
             {"sourcePath":"line.wav","timing":{"startTime":0.1,"duration":0.25},"volume":0.7,"kind":"effect"}]}}}],
          "audioClips":[{"sourcePath":"line.wav","timing":{"startTime":1.15,"duration":0.4},"volume":0.25,"kind":"effect",
             "videoOrigin":{"group":"aaaaaaaa-0000-0000-0000-000000000004","videoTimeAtAudioZero":0.05,
             "videoSecondsPerAudioSecond":1,"videoRateAtDetach":1}}]}}
        """;
        File.WriteAllText(path, data);
        var p = DogPackage.Import(path, Path.Combine(folder, "converted-sources"), ct);
        var clip = p.Clips[1];
        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
        Check(p.Clips[0].Scene is { SystemVolume: .21, MicVolume: .74, SystemMuted: true, MicMuted: false,
            CameraDocked: true, CameraShape: "circle", CameraScaleDuringZoom: .48, CropLeft: .1 }, "occurrence-specific mix");
        Check(clip.Scene is { CropLeft: .2, CropTop: .08, BorderWidth: 7, MockupStyle: "browser", BrowserAddress: "local",
            CameraShape: "wide", CameraScaleDuringZoom: 1.12, SystemMuted: true, MicMuted: true }, "source level decoration or camera");
        Check(p.Clips[2].Scene is { BorderWidth: 0, CropLeft: .3, CropTop: .2, MockupStyle: "", MicMuted: true } &&
            p.Clips[3].Scene is { BorderWidth: 5, CropLeft: 0, MockupStyle: "windowDark", SystemMuted: true, MicMuted: true },
            "explicit clip crop or factory insert");
        var linked = p.VisualCompanions(clip, p.Begin(1));
        var independent = p.Snapshot();
        var separate = independent.Layers.Single(l => l.AudioOrigin != null);
        var binding = separate.AudioOrigin!.Group;
        separate.Start -= .4; separate.End -= .4;
        Check(independent.Clips[3].SoundBinding?.Group == binding && independent.ReattachSound(binding) == 3 &&
            independent.Layers.Any(l => l.MainGroup == independent.Clips[3].Group && Near(l.Start, 1.2) &&
                Near(l.End, 1.55) && Near(l.Volume, .25)), "DogSC detached audio must relink to video-local coordinates");
        Check(independent.DetachSound(1) is { AudioOrigin: not null } &&
            independent.Layers.Count(l => l.AudioOrigin != null) == 2, "linked take cannot add extra native WAVs");
        var desktop = linked.Single(l => l.AudioRole == "effect");
        var voice = linked.Single(l => l.AudioRole == "voice");
        Check(Near(desktop.Start, 0) && Near(desktop.End, .3) && Near(desktop.FadeIn, .05) && Near(desktop.FadeOut, .1) &&
            Near(desktop.Volume, .2) && Near(desktop.Speed, 1.5) && Near(desktop.Offset, .095) && Near(voice.Start, .1) &&
            Near(voice.Volume, .37) && !voice.Muted && !desktop.Muted, "video-local audio clock");
        var layer = p.Layers.Single(l => l.Kind == "video");
        Check(layer.MainStyle is { StyleOnly: false, Scene.FrameTitle: "Talk", Scene.Padding: .05, Scene.MicMuted: true } &&
            layer.MainStyle.SourceId == clip.SourceId, "restored scene for an imported recording overlay");
        var transfer = Project.Open(p.ProjectFile);
        var card = transfer.DemoteVisual(3, .5);
        Check(card is { X: .77, Y: .26, Size: .42, Zoom: 1.9, PanX: .67, PanY: .38, Shape: "circle", Opacity: .72 } &&
              transfer.AssetById(card.AssetId)?.RecordingId == p.Clips[3].SourceId, "recover video inset placement and mask");
        var mint = transfer.Layers.Single(l => l.Kind == "image");
        Check(mint.MainStyle is { StyleOnly: true, Scene.BrowserAddress: "inset" }, "missing stored image style");
        using (var batch = new Imports(transfer, ct))
        {
            var inserted = transfer.PromoteVisual(mint.Id, transfer.Length, batch);
            Check(transfer.Clips[inserted] is { PlainInsert: false, Scene.Padding: .125, Scene.MockupStyle: "browserDark",
                Scene.BrowserAddress: "inset" } && transfer.Clips[inserted].SourceId != Guid.Empty, "restore image as framed main media");
            var again = transfer.DemoteVisual(inserted, .12);
            Check(again is { X: .15, Y: .65, Size: .34, Rotation: 11, MainStyle.StyleOnly: false },
                "round trip of the imported sticker lost its overlay presentation");
            transfer.Validate();
        }
        Check(layer.Muted && p.AssetById(layer.AssetId)?.RecordingId == clip.SourceId &&
            p.Layers.Any(l => l.Kind == "audio" && Near(l.Start, .02) && Near(l.Volume, .21)) &&
            p.Assets.Any(a => a.Name == "Project library") && File.ReadAllText(path) == data &&
            File.ReadAllText(Path.Combine(p.Folder, "import-notes.txt")).Contains("no.wav"), "overlay audio or media bin");
        int index = p.PasteClip(p.Length, clip, []);
        p.PasteCompanions(index, linked);
        Check(p.VisualCompanions(p.Clips[index], p.Begin(index)).Length == 2, "pasted voice and system layers");
        var copy = p.Snapshot();
        p.Clips[index] = p.Clips[index] with { Speed = 1 };
        p.ReconcileTiming(copy);
        var sound = p.VisualCompanions(p.Clips[index], p.Begin(index)).Single(l => l.AudioRole == "effect");
        Check(Near(sound.FadeIn, .1) && Near(sound.FadeOut, .2) && Near(sound.Speed, .75), "retimed companion fades");
        var moved = p.DemoteVisual(index, 0);
        Check(p.AssetById(moved.AssetId)?.RecordingId == clip.SourceId && p.Layers.Count(l => l.Kind == "audio") == 6,
            "demoted recording must keep both audio files without replacing video");
        p.Save();
        var opened = Project.Open(p.ProjectFile);
        Check(opened.Clips.Count == 4 && opened.Layers.Count == p.Layers.Count, "multi-source project reopen");
    }
}
