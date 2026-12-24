using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void CheckPresets(Project source)
    {
        var sample = source.Snapshot();
        var root = sample.Folder;
        var file = ScenePreset.Named("演示主题 1", root);
        var token = CancellationToken.None;
        string sticker = "sample-shot.png";
        using (var image = new SKBitmap(16, 16))
        {
            image.Erase(SKColors.OrangeRed);
            using var bytes = image.Encode(SKEncodedImageFormat.Png, 80);
            File.WriteAllBytes(Path.Combine(root, sticker), bytes.ToArray());
        }
        var scene = new Scene { BackgroundImage = "screen.mp4", Sticker = sticker, CameraHidden = true, CameraLead = .5,
            Cursor = "White", MicVolume = .2, SystemVolume = .7, Padding = .25, CropLeft = .12, Intro = true };
        sample.Ratio = "4:3";
        ScenePreset.Save(sample, scene, file, token, false);
        try { ScenePreset.Named("../outside", root); throw new Exception("invalid preset name"); } catch (InvalidDataException) { }
        try { ScenePreset.Save(sample, scene, file, token, false); throw new Exception("preset overwritten"); } catch (IOException) { }
        try { ScenePreset.Save(sample, new Scene(), file, new CancellationToken(true)); throw new Exception("cancelled preset saved"); }
        catch (OperationCanceledException) { }
        var project = source.Snapshot();
        project.Ratio = "16:9";
        project.Clips = [new(0,1,1,new Scene()), new(1,2,1,new Scene { CameraLead = -.14, SystemMuted = true, MicVolume = 1.5 })];
        project.Effects = [new() { Start = .2, End = .9, Kind = EffectKind.Motion, Scene = new Scene { Zoom = 3 } }];
        var before = project.Snapshot();
        using (var batch = new Imports(project, token))
        {
            ScenePreset.Apply(project, file, new HashSet<int> { 1 }, true, batch, token);
            project.Validate();
            Check(project.Ratio == before.Ratio && project.Clips[0] == before.Clips[0] && project.Effects.Single() == before.Effects.Single(),
                "partial scene changed the project ratio or an unrelated clip");
            var applied = project.Clips[1].Scene;
            Check(applied is { Padding: .25, CropLeft: .12, CameraLead: -.14, MicVolume: 1.5, CameraHidden: true, SystemMuted: true, Intro: true } &&
                project.VideoBackground(applied.BackgroundImage) != null && File.Exists(project.Asset(applied.Sticker)), "portable preset appearance and media");
            // Deliberately discard this edit. No extracted files may remain.
        }
        Check(Directory.GetFiles(root, "preset-*").Length == 0, "discarded preset left media");
        project = before.Snapshot();
        using (var batch = new Imports(project, token))
        {
            ScenePreset.Apply(project, file, new HashSet<int> { 0, 1 }, true, batch, token);
            Check(project.Ratio == "4:3" && project.Clips[0].Scene != before.Clips[0].Scene &&
                project.Clips[0].Scene.BackgroundImage == project.Clips[1].Scene.BackgroundImage &&
                !ReferenceEquals(project.Clips[0].Scene, project.Clips[1].Scene), "whole project preset scope");
        }
        string damaged = Path.Combine(root, "incomplete.foxrecscene");
        using (var archive = ZipFile.Open(damaged, ZipArchiveMode.Create))
        {
            archive.CreateEntryFromFile(Path.Combine(root, sticker), "background.png");
            using var json = archive.CreateEntry("scene.json").Open();
            JsonSerializer.Serialize(json, scene with { BackgroundImage = "background.png", Sticker = "../sample-shot.png" });
        }
        try
        {
            using var batch = new Imports(project, token);
            ScenePreset.Apply(project, damaged, new HashSet<int> { 0 }, false, batch, token);
            throw new Exception("invalid preset reference");
        }
        catch (InvalidDataException) { }
        Check(Directory.GetFiles(root, "preset-*").Length == 0 && File.Exists(Path.Combine(root, sticker)), "failed preset changed source files");
    }
}
