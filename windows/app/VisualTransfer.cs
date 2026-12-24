// Visual track transfer follows DogSC RecorderCore. Windows uses normalized
// local recording sources for the main track, retaining overlays for round trips.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using static DogSC.L;

namespace DogSC;

public sealed record MainTrackLink(Guid SourceId, Guid Group, Scene Scene, string AssetFile, bool PrimaryCamera = false)
{
    // DogSC can save the previous main-track look on an overlay before
    // Windows has normalized that image, animation or movie as a source.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StyleOnly { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlainInsert { get; init; }
}

public sealed partial record Layer
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MainTrackLink? MainStyle { get; init; }
    // Companion HTML or audio placed over its main-track occurrence.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? MainGroup { get; init; }
    internal Layer CopyForSnapshot() => this with
    {
        MainStyle = MainStyle is { } look ? look with { Scene = look.Scene with { } } : null
    };
    internal bool CanMoveToMain => MainGroup == null && Kind is "image" or "video" or "html" && Speed is >= .25 and <= 100;
}

public sealed partial class Project
{
    internal bool LinkedSound(Layer l) => l.Kind == "video" && l.MainStyle is { } link &&
        AssetById(l.AssetId)?.RecordingId is Guid id && id == link.SourceId &&
        (!link.Scene.SystemMuted && File.Exists(Path.Combine(SourceFolder(id), "system.wav")) ||
         !link.Scene.MicMuted && File.Exists(Path.Combine(SourceFolder(id), "mic.wav")));

    internal Layer[] VisualCompanions(Clip clip, double at)
    {
        var result = new List<Layer>();
        foreach (var layer in Layers)
        {
            if (layer.MainGroup != clip.Group && clip.OverlayOrigin?.DetachedAudio != layer.Id) continue;
            double a = Math.Max(at, layer.Start), b = Math.Min(at + clip.Length, layer.End);
            if (b <= a) continue;
            result.Add(layer with
            {
                Start = a - at, End = b - at, Offset = layer.Sample(a),
                FadeIn = Math.Max(0, layer.FadeIn - (a - layer.Start)),
                FadeOut = Math.Max(0, layer.FadeOut - (layer.End - b))
            });
        }
        return [..result];
    }

    internal void PasteCompanions(int index, Layer[] companions)
    {
        var clip = Clips[index];
        double at = Begin(index);
        var ids = companions.ToDictionary(l => l.Id, _ => Guid.NewGuid());
        Guid? Remap(Guid? id) => id is Guid key && ids.TryGetValue(key, out var mapped) ? mapped : null;
        if (clip.OverlayOrigin is { } origin)
            Clips[index] = clip with { OverlayOrigin = origin with { Id = Guid.NewGuid(), DetachedAudio = Remap(origin.DetachedAudio) } };
        foreach (var layer in companions)
            Layers.Add(layer with
            {
                Id = ids[layer.Id], Start = at + layer.Start, End = Math.Min(Length, at + layer.End),
                MainGroup = layer.MainGroup.HasValue ? clip.Group : null, DetachedAudio = Remap(layer.DetachedAudio)
            });
    }

    // Detached sound follows the picture's shift, while retaining a deliberate
    // lead/lag. Surrounding material continues to ripple with the main track.
    Layer? TakeDetached(Layer? original)
    {
        if (original?.DetachedAudio is not Guid key) return null;
        var sound = Layers.Find(l => l.Kind == "audio" && l.Id == key);
        if (sound != null) Layers.Remove(sound);
        return sound;
    }

    void PlaceDetached(Layer? sound, double shift)
    {
        if (sound == null) return;
        double duration = Math.Min(Length, sound.End - sound.Start);
        double start = Math.Clamp(sound.Start + shift, 0, Math.Max(0, Length - duration));
        Layers.Add(sound with { Start = start, End = start + duration });
    }

    // Work on a private project snapshot. The caller owns any normalization
    // files until validation and the single undoable edit both succeed.
    internal int PromoteVisual(Guid layerId, double destination, Imports batch)
    {
        var item = Layers.First(l => l.Id == layerId);
        var asset = AssetById(item.AssetId);
        if (!item.CanMoveToMain || asset == null || asset.Kind != item.Kind || !File.Exists(LayerFile(item)))
            throw new InvalidDataException(Text("请先连接或渲染这个素材。", "Relink or render the selected visual first."));
        var link = item.MainStyle;
        double duration = item.End - item.Start;
        bool still = item.Kind != "video" || item.Frozen;
        Guid source;
        if (asset.RecordingId is Guid recording) source = recording;
        else if (link is { StyleOnly: false } && link.AssetFile == asset.File && Sources.Any(s => s.Id == link.SourceId))
            source = link.SourceId;
        else if (item.Kind == "video")
        {
            // Its editable audio already lives in the project asset.
            batch.AppendVideo(LayerFile(item)!, includeAudio: false);
            source = Clips[^1].SourceId; Clips.RemoveAt(Clips.Count - 1);
        }
        else source = batch.AddStill(item.Kind == "image" ? LayerFile(item) : null);

        bool restore = link != null && (link.StyleOnly ? asset.RecordingId == null && link.AssetFile == asset.File : link.SourceId == source);
        Guid group = restore ? link!.Group : Guid.NewGuid();
        var scene = restore ? link!.Scene with { } : new Scene { AutoZoom = false, Padding = 0, Shadow = false, Radius = 0 };
        if (item.Kind is "video" or "image") scene.Grade = item.Grade;
        if (asset.RecordingId != null && restore)
        {
            scene.MicMuted |= item.Muted; scene.SystemMuted |= item.Muted;
            scene.MicVolume = Math.Clamp(scene.MicVolume * item.Volume, 0, 2);
            scene.SystemVolume = Math.Clamp(scene.SystemVolume * item.Volume, 0, 2);
        }
        double start = item.Kind == "video" && item.Frozen ? 0 : item.Offset;
        var insert = new Clip(start, start + duration * item.Speed, item.Speed, scene)
        {
            SourceId = source, Group = group, PrimaryCamera = restore && link!.PrimaryCamera, PlainInsert = restore && link!.PlainInsert,
            FreezeFrame = still ? item.Kind == "video" ? item.Offset : 0 : null,
            OverlayOrigin = item with { MainStyle = null }
        };
        if (insert.End > Limit(insert) + .001)
            throw new InvalidDataException(Text("请先将片段修剪到素材时长以内。", "Trim this clip to the source duration first."));
        Layers.Remove(item);
        var detached = TakeDetached(item);
        var old = Snapshot();
        int index = InsertAt(destination, insert);
        ReconcileTiming(old);
        double at = Begin(index);
        PlaceDetached(detached, at - item.Start);
        if (item.Kind == "html")
        {
            // Retain the editable page, rendered alpha, sound and camera slot.
            Layers.Add(item with
            {
                MainGroup = group, MainStyle = null, Start = at, End = at + duration, Size = 1, Height = 1, Shape = "rect",
                X = .5, Y = .5, Radius = 0, Rotation = 0, BorderWidth = 0, Opacity = 1, Keys = null, Animated = false
            });
        }
        else if (item.Kind == "video" && asset.HasAudio && detached == null && !item.Frozen)
            Layers.Add(item with { Id = Guid.NewGuid(), Kind = "audio", Start = at, End = at + duration,
                MainStyle = null, MainGroup = group, DetachedAudio = null });
        CompleteEdit();
        return index;
    }

    internal Layer DemoteVisual(int index, double destination)
    {
        var clip = Clips[index];
        double remaining = Length - clip.Length;
        if (Clips.Count <= 1 || remaining + .000001 < clip.Length)
            throw new InvalidOperationException(Text("剩余主轨不足以容纳这段素材，请先缩短片段或追加视频。",
                "The remaining main track is too short. Trim the clip or add footage first."));
        var saved = clip.OverlayOrigin;
        double at = Begin(index), start = Math.Clamp(destination, 0, Math.Max(0, remaining - clip.Length));
        var asset = saved == null ? null : AssetById(saved.AssetId);
        if (asset == null)
        {
            var take = Source(clip);
            asset = Assets.FirstOrDefault(a => a.RecordingId == clip.SourceId && a.Kind == "video");
            if (asset == null)
            {
                asset = new ProjectAsset(Guid.NewGuid(), take?.Name ?? DisplayTitle, "screen.mp4", "video",
                    take?.Duration ?? Duration, take?.Width ?? Width, take?.Height ?? Height, false) { RecordingId = clip.SourceId };
                Assets.Add(asset);
            }
        }
        var basis = saved ?? new Layer { Kind = "video", AssetId = asset.Id, X = .76, Y = .73, Size = .38 };
        bool linked = asset.RecordingId != null;
        var detached = TakeDetached(saved);
        // A promoted asset can reuse its own embedded sound. A recording
        // with edited DogSC audio may instead own several unrelated files.
        // None of those files can stand in for the video or its framing.
        var companion = saved == null ? null : Layers.FirstOrDefault(l => l.MainGroup == clip.Group &&
            l.AssetId == saved.AssetId && l.Start < at + clip.Length && l.End > at);
        var tracks = VisualCompanions(clip, at).Where(l => l.Kind == "audio" &&
            l.MainGroup == clip.Group && l.Id != companion?.Id).ToArray();
        var overlay = basis with
        {
            Id = Guid.NewGuid(), AssetId = companion?.AssetId ?? asset.Id,
            MainStyle = new(clip.SourceId, clip.Group, clip.Scene with { }, asset.File, clip.PrimaryCamera)
                { PlainInsert = clip.PlainInsert }, MainGroup = null,
            Start = start, End = start + clip.Length, Speed = clip.Speed, Frozen = basis.Kind == "video" && clip.Frozen,
            Offset = basis.Kind == "video" ? clip.Sample(clip.Start) : clip.Start, DetachedAudio = detached?.Id,
            Grade = basis.Kind is "video" or "image" ? clip.Scene.Grade : basis.Grade,
            Volume = linked ? 1 : companion?.Volume ?? basis.Volume,
            Muted = detached != null || (!linked && (companion?.Muted ?? (basis.Kind == "video" && asset.HasAudio || basis.Muted))),
            FadeIn = companion?.FadeIn ?? basis.FadeIn, FadeOut = companion?.FadeOut ?? basis.FadeOut,
            AudioRole = companion?.AudioRole ?? basis.AudioRole, SlotOverride = companion?.SlotOverride ?? basis.SlotOverride
        };
        var old = Snapshot();
        Clips.RemoveAt(index);
        ReconcileTiming(old);
        Layers.Add(overlay);
        foreach (var track in tracks)
            Layers.Add(track with { Id = Guid.NewGuid(), MainGroup = null, Start = start + track.Start,
                End = start + track.End, DetachedAudio = null });
        PlaceDetached(detached, start - at);
        CompleteEdit();
        return overlay;
    }
}

internal sealed partial class Editor
{
    void InsertVisual(ProjectAsset asset, double destination)
    {
        var layer = new Layer
        {
            AssetId = asset.Id, Kind = asset.Kind, Start = 0,
            End = asset.Kind == "image" ? 3 : asset.Duration, Size = 1, X = .5, Y = .5, Radius = 0,
            AudioRole = asset.Kind == "html" ? "effect" : "music",
            Volume = asset.Kind == "html" ? MotionScore.DefaultVolume : 1,
            BehindCamera = asset.CameraSlot?.AboveGraphics == true
        };
        Promote(layer, destination, add: true);
    }

    async void Promote(Layer layer, double? at = null, bool add = false)
    {
        if (doc == null || operation != null || !layer.CanMoveToMain) return;
        PausePlayer();
        var current = doc;
        var next = current.Snapshot();
        if (add) next.Layers.Add(layer);
        using var stop = operation = new CancellationTokenSource();
        using var batch = new Imports(next, stop.Token);
        try
        {
            int index = await Task.Run(() =>
            {
                int i = next.PromoteVisual(layer.Id, at ?? layer.Start, batch);
                next.Validate(); return i;
            }, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (doc != current) return;
            operation = null;
            double previous = current.Length;
            ClearSecondarySelection();
            Change(() => current.Restore(next), index, retime: false);
            if (at > previous) KeepTimeScale(previous);
            if (ReferenceEquals(current.Clips, next.Clips)) batch.Commit();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Error(e); }
        finally { if (operation == stop) operation = null; }
    }

    void Demote(int index, double? at = null)
    {
        if (doc == null || operation != null || index < 0 || index >= doc.Clips.Count) return;
        if (doc.Clips[index].IsGap || !doc.CanRemove(index) || doc.Length + .000001 < doc.Clips[index].Length * 2)
        {
            ShowToast(Text("剩余主轨不够长，请先缩短片段或追加视频。", "Trim this clip or add footage to the main track first."));
            return;
        }
        Layer? moved = null;
        ClearSecondarySelection();
        Change(() => moved = doc.DemoteVisual(index, at ?? doc.Begin(index)), retime: false);
        if (moved != null) SelectLayer(moved, true);
    }
}
