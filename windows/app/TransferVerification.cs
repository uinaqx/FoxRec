using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace DogSC;

internal static partial class Verification
{
    static void CheckTransfers(Project baseProject, string folder, string video, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(Path.Combine(folder, "视觉轨互移")).FullName;
        File.Copy(baseProject.Media, Path.Combine(dir, "screen.mp4"));
        var p = Project.Create(dir);
        p.Clips = [new Clip(0, 4, 1, new Scene { AutoZoom = false })];
        p.Captions = [new(2.1, 2.4, "After")];
        using var batch = new Imports(p, ct);
        var movie = batch.ImportAsset(video);
        var layer = new Layer
        {
            Kind = "video", AssetId = movie.Id, Start = .4, End = .9, Speed = 2, Offset = .2,
            X = .68, Y = .62, Size = .25, Shape = "circle", FadeIn = .05, Volume = .7, Grade = ColorGrade.Crisp,
            Keys = [new(.32, .6, .6, .32, .2, 1, 4)]
        };
        p.Layers.Add(layer); p.ToggleLayerAudio(layer);
        var audio = p.Layers.Single(l => l.Kind == "audio");
        audio.Start += .1; audio.End += .1;
        int index = p.PromoteVisual(layer.Id, .8, batch);
        var primary = p.Clips[index];
        Check(index == 1 && primary.Scene.Grade == ColorGrade.Crisp && primary.Speed == 2 && primary.Start == .2 && Math.Abs(primary.End - 1.2) < .0001 &&
            p.Length == 4.5 && Math.Abs(p.Captions.Single().Start - 2.6) < .00001 &&
            Math.Abs(p.Layers.Single().Start - .9) < .00001 && !File.Exists(p.Track(primary, "system.wav")),
            "move trimmed visual to main and preserve detached audio");
        p.Clips[index].Scene.Padding = .135;
        p.Clips[index].Scene.Grade = ColorGrade.Warm;
        p.Validate(); p.Save(); batch.Commit();
        p = Project.Open(p.ProjectFile);
        var restored = p.DemoteVisual(index, .4);
        Check(p.Length == 4 && p.Layers.Count == 2 && restored.Speed == 2 && restored.Offset == .2 &&
            restored.Shape == "circle" && restored.Grade == ColorGrade.Warm && restored.Keys!.Single().Rotation == 4 && restored.X == .68 && restored.DetachedAudio == audio.Id &&
            Math.Abs(p.Layers.First(l => l.Id == audio.Id).Start - .5) < .00001 && p.Captions.Single().Start == 2.1,
            "restore overlay envelope and audio offset after reopening");
        p.ToggleLayerAudio(restored);
        using var second = new Imports(p, ct);
        int again = p.PromoteVisual(restored.Id, .4, second);
        Check(p.Clips[again].SourceId == primary.SourceId && p.Clips[again].Scene.Padding == .135 && p.Sources.Count == 1 &&
            p.Layers.Single() is { Kind: "audio", FadeIn: .05, Volume: .7 }, "reuse normalized source, appearance and editable sound");
        var paste = p.Snapshot();
        var parts = p.VisualCompanions(p.Clips[again], p.Begin(again));
        int slot = paste.PasteClip(2, p.Clips[again], p.Effects);
        paste.ReconcileTiming(p);
        paste.PasteCompanions(slot, parts);
        Check(paste.Layers.Count == 2 && paste.Layers[^1].MainGroup == paste.Clips[slot].Group &&
            paste.Layers[^1].Id != parts[0].Id && paste.Layers[^1].Start == 2, "copied companion belongs to new occurrence");
        var round = p.DemoteVisual(again, .6);
        Check(!round.Muted && round.FadeIn == .05 && round.Volume == .7 && p.Layers.Count == 1, "attachment restored exactly once");
        p.Validate(); p.Save();
        var merged = baseProject.Snapshot();
        using (var import = new Imports(merged, ct))
        {
            import.AppendProject(p.ProjectFile);
            var remapped = merged.Layers.Single(l => l.MainStyle != null);
            Check(remapped.AssetId != movie.Id && remapped.MainStyle!.SourceId != primary.SourceId &&
                merged.Sources.Any(s => s.Id == remapped.MainStyle.SourceId), "overlay origin remapped across projects");
            int moved = merged.PromoteVisual(remapped.Id, 0, import);
            Check(merged.Clips[moved].Scene.Padding == .135, "merged overlay loses frame style");
            merged.Validate();
        }
        p.Layers.Clear(); p.Captions.Clear();
        var motion = new ProjectAsset(Guid.NewGuid(), "HTML", "editable.html", "html", movie.Duration, movie.Width, movie.Height, true)
            { Rendered = movie.File, Fields = new() { ["title"] = "Original" } };
        File.WriteAllText(p.Asset(motion.File)!, "<html></html>");
        p.Assets.Add(motion);
        var graphic = new Layer { Kind = "html", AssetId = motion.Id, Start = .1, End = .7, X = .35, Size = .4, FadeOut = .2 };
        p.Layers.Add(graphic);
        int place = p.PromoteVisual(graphic.Id, 1, second);
        Check(p.Layers.Single() is { Kind: "html", Size: 1, Start: 1 } && p.Clips[place].Frozen, "editable motion on main");
        p.Assets[^1] = motion with { Fields = new() { ["title"] = "Revised" } };
        using (var frame = Media.RenderStillBitmap(p, 1.3, 240, ct)) Check(frame.Height == 240, "motion main preview");
        var returned = p.DemoteVisual(place, .1);
        Check(returned.Kind == "html" && returned.Size == .4 && returned.X == .35 && p.Layers.Count == 1 &&
            p.AssetById(returned.AssetId)?.Fields?["title"] == "Revised", "editable motion restoration");
        second.Commit();
        p.Layers.Clear(); p.Clips = [new Clip(0, 4, 1, new Scene { AutoZoom = false, SystemVolume = .41, MicVolume = .75 })];
        try { p.DemoteVisual(0,0); throw new Exception("empty main accepted"); } catch (InvalidOperationException) { }
        Check(p.Clips.Count == 1 && p.Length == 4, "failed transfer modified main");
        p.Split(.8); p.CompleteEdit();
        p.Clips[1].Scene.MicMuted = p.Clips[1].Scene.SystemMuted = true;
        p.SetAnchor(Guid.Empty, .4, .04, true);
        foreach (var (file, hz) in new[] { ("mic.wav", 740), ("system.wav", 340) })
            Tools.Run(["-v","error","-nostdin","-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000:duration=2",
                "-ac","2",Path.Combine(dir, file)], ct);
        string before = Path.Combine(dir, "primary.wav"), after = Path.Combine(dir, "overlay.wav");
        AudioMix.Render(p, before, dir, .8, ct);
        var take = p.DemoteVisual(0, 0);
        Check(p.LinkedSound(take) && p.LayerFile(take) == p.Media && AudioMix.NeedsMix(p), "take audio sources not linked");
        AudioMix.Render(p, after, dir, .8, ct);
        Check(File.ReadAllBytes(before).AsSpan().SequenceEqual(File.ReadAllBytes(after)), "recording sound or sync changed after moving");
        var cache = AudioMix.PreviewKey(p);
        take.Muted = true;
        Check(cache != AudioMix.PreviewKey(p), "recording silence failed to update");
        take.Muted = false;
        int takeIndex = p.PromoteVisual(take.Id, 0, second);
        Check(p.Clips[takeIndex].SourceId == Guid.Empty && p.Clips[takeIndex].Scene.MicVolume == .75 &&
            p.Layers.Count == 0 && Math.Abs(p.Length - 4) < .000001, "restore recording");
    }
}
