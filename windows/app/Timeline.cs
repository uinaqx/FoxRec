using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;

namespace DogSC;

public sealed record RecordingSource(Guid Id, string Name, int Width, int Height, double Duration, double AudioLead, List<double> Markers)
{
    public string? ImportKey { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraCrop? CameraContentCrop { get; init; }
}
public sealed record ProjectAsset(Guid Id, string Name, string File, string Kind, double Duration, int Width, int Height, bool HasAudio)
{
    // A recording can be reused as a silent picture-in-picture without
    // duplicating a multi-gigabyte screen.mp4 in the project folder.
    public Guid? RecordingId { get; init; }
    public bool InBin { get; init; } = true;
    public string? Rendered { get; init; }
    public MotionSlot? CameraSlot { get; init; }
    public Dictionary<string, string>? Fields { get; init; }
    public Dictionary<string, MotionEdit>? ElementEdits { get; init; }
}
public sealed record Caption(double Start, double End, string Text)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public bool Edited { get; init; }
}
public sealed record CaptionAppearance
{
    public bool Visible { get; set; } = true;
    public double Scale { get; set; } = 1;
    public double Y { get; set; } = .9;
    public double Backdrop { get; set; } = .45;
    public string Color { get; set; } = "#FFFFFF";
    public bool ShowTranslation { get; set; } = true;
    public bool Bold { get; set; }
    public string Font { get; set; } = "bundled";
    public string? FontFamily { get; set; }
    public string Entrance { get; set; } = "none";
    public bool BottomAligned { get; set; }
    public bool FitLine { get; set; }
    public double Outline { get; set; } = .055;
    public double TranslationScale { get; set; } = .83;
    public string Background { get; set; } = "#000000";

    // Legacy Windows documents store the centre of a wrapped caption in Y.
    // New projects follow DogSC's bottom anchor and fit each language separately.
    internal static CaptionAppearance Standard() => new()
    {
        Scale = .03 / .046, Y = .95, Backdrop = 1, Bold = true, Font = "system",
        FitLine = true, BottomAligned = true, Outline = 0, TranslationScale = .72
    };
    public string TranslationColor { get; set; } = "#FFFFFF";
}
public sealed partial record Layer
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid AssetId { get; init; }
    public string Kind { get; init; } = "title";
    public string Text { get; set; } = "";
    public string Color { get; set; } = "#FFFFFF";
    public string Font { get; set; } = "bundled";
    public string? FontFamily { get; set; }
    public bool Bold { get; set; }
    public double Outline { get; set; }
    public string TextAlign { get; set; } = "center";
    public double Start { get; set; }
    public double End { get; set; }
    public double Offset { get; set; }
    public double Speed { get; set; } = 1;
    public double X { get; set; } = .5;
    public double Y { get; set; } = .5;
    public double Size { get; set; } = .35;
    public double Height { get; set; } = .25;
    public double Radius { get; set; } = .1;
    public double Opacity { get; set; } = 1;
    public double Volume { get; set; } = 1;
    public string AudioRole { get; set; } = "music";
    public double FadeIn { get; set; }
    public double FadeOut { get; set; }
    public double Zoom { get; set; } = 1;
    public bool ZoomIn { get; set; }
    public double PanX { get; set; } = .5;
    public double PanY { get; set; } = .5;
    public string Shape { get; set; } = "original";
    public bool BehindCamera { get; set; }
    public bool Frozen { get; set; }
    public bool Muted { get; set; }
    public bool Animated { get; set; }
    public Guid? DetachedAudio { get; set; }
    public MotionSlot? SlotOverride { get; set; }
    public bool IgnoreSlot { get; set; }
    public double Sample(double time) => Offset + (Frozen ? 0 : Math.Max(0, time - Start) * Speed);
}

public sealed partial class Project
{
    public List<RecordingSource> Sources { get; set; } = [];
    public List<ProjectAsset> Assets { get; set; } = [];
    public List<Caption> Captions { get; set; } = [];
    public List<Layer> Layers { get; set; } = [];
    public CaptionAppearance CaptionStyle { get; set; } = CaptionAppearance.Standard();
    public bool DuckMusic { get; set; }
    public bool NormalizeVoice { get; set; }
    public VoiceProcessing? Voice { get; set; }
    internal static readonly string[] RawFiles = ["screen.mp4", "system.wav", "mic.wav", "camera.mp4", CameraProfile.Filename, "pointer.csv", "camera.offset", "markers.txt", "manual-focus.txt", "capture-stats.json", "capture-cadence.csv", "mic-stats.json", "system-stats.json"];

    public string SourceFolder(Guid id) => id == Guid.Empty ? Folder : Path.Combine(Folder, "Sources", id.ToString("N"));
    public string Track(Clip clip, string file) => Path.Combine(SourceFolder(clip.SourceId), file);
    public RecordingSource? Source(Clip c) => c.SourceId == Guid.Empty ? null : Sources.FirstOrDefault(s => s.Id == c.SourceId);
    public double Limit(Clip c) => c.Frozen ? Math.Max(c.End, 3600) : Source(c)?.Duration ?? Duration;
    public ProjectAsset? VideoBackground(string? file) => file == null ? null : Assets.FirstOrDefault(a =>
        a.Kind == "video" && a.RecordingId == null && string.Equals(file, a.File, StringComparison.OrdinalIgnoreCase));
    public ProjectAsset? AssetById(Guid id) => Assets.Find(a => a.Id == id);
    public string? LayerFile(Layer layer)
    {
        var asset = AssetById(layer.AssetId);
        if (asset?.RecordingId is Guid id)
            return ValidRecordingAsset(asset) ? Path.Combine(SourceFolder(id), asset.File) : null;
        return Asset(asset?.Kind == "html" ? asset.Rendered : asset?.File);
    }
    static bool ValidRecordingAsset(ProjectAsset asset) => asset switch
    {
        { Kind: "video", File: "screen.mp4", HasAudio: false } => true,
        { Kind: "audio", File: "system.wav" or "mic.wav", HasAudio: true, InBin: false } => true,
        _ => false
    };
    public Project ForSource(Clip c)
    {
        if (Source(c) is not { } record) return this;
        return new Project
        {
            Folder = SourceFolder(record.Id), Width = record.Width, Height = record.Height, Duration = record.Duration,
            AudioLead = record.AudioLead, Markers = record.Markers, CameraContentCrop = record.CameraContentCrop
        };
    }

    // Clip effects are stored in source time. Snapping takes place on the
    // edited timeline, including cuts, reordered clips, speed and holds.
    internal IEnumerable<double> SnapTimes()
    {
        double at = 0;
        foreach (var clip in Clips)
        {
            yield return at;
            foreach (var effect in Effects.Where(e => e.Group == clip.Group && e.Start < clip.End && e.End > clip.Start))
            {
                if (effect.Start > clip.Start) yield return at + (effect.Start - clip.Start) / clip.Speed;
                if (effect.End < clip.End) yield return at + (effect.End - clip.Start) / clip.Speed;
            }
            at += clip.Length;
        }
        yield return at;
        foreach (var l in Layers) { yield return l.Start; yield return l.End; }
        foreach (var c in Captions) { yield return c.Start; yield return c.End; }
    }

    internal static void SaveJson(string file, string json)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(json));
                stream.Flush(flushToDisk: true);
            }
            PublishFile(temp, file, true, default);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void Validate()
    {
        static List<SyncAnchor> Points(List<SyncAnchor>? anchors) =>
            (anchors ?? []).Where(a => a != null && a.Time >= 0 && Math.Abs(a.Offset) <= 10)
                .DistinctBy(a => (a.SourceId, a.Time)).OrderBy(a => a.Time).ToList();
        CameraAnchors = Points(CameraAnchors);
        MicrophoneAnchors = Points(MicrophoneAnchors);
        MarkerLabels = (MarkerLabels ?? []).Where(m => m != null && m.Time >= 0 && !string.IsNullOrWhiteSpace(m.Name)).ToList();
        Sources ??= []; Captions ??= []; Layers ??= []; Assets ??= []; CaptionStyle ??= new();
        static bool ValidSize(int width, int height, double duration) =>
            width is >= 2 and <= 32768 && height is >= 2 and <= 32768 && duration is > 0 and < 1e8;
        if (Version != 1 || !ValidSize(Width, Height, Duration) || !File.Exists(Media) ||
            CameraContentCrop is { Valid: false } || Clips is not { Count: > 0 } ||
            Sources.Any(s => s == null || s.Id == Guid.Empty || s.Markers == null || s.CameraContentCrop is { Valid: false } ||
                !ValidSize(s.Width, s.Height, s.Duration)) || Sources.Select(s => s.Id).Distinct().Count() != Sources.Count ||
            Clips.Any(c => c == null || c.Scene == null || c.Start < 0 || c.End <= c.Start || c.Speed is < .25 or > 100 ||
                c.SourceId != Guid.Empty && Source(c) == null || c.End > Limit(c) + .001 ||
                c.FreezeFrame is double at && (at < 0 || at > (Source(c)?.Duration ?? Duration) + .001)) ||
            Assets.Any(a => a == null || !IsLocalFile(a.File) || a.Id == Guid.Empty || a.Rendered != null && !IsLocalFile(a.Rendered) || a.Kind is not ("image" or "video" or "audio" or "html")) ||
            Assets.Any(a => a.RecordingId is Guid id && (!ValidRecordingAsset(a) ||
                id != Guid.Empty && !Sources.Any(s => s.Id == id))) ||
            Assets.Select(a => a.Id).Distinct().Count() != Assets.Count)
            throw new InvalidDataException(L.Text("项目或原始素材无效", "Invalid project or source media"));
        foreach (var a in Assets)
        {
            if (a.Kind != "html") continue;
            if (a.CameraSlot is { Valid: false } || !HtmlMotion.IsPage(a.File) || a.Fields is { Count: > 128 } || a.ElementEdits is { Count: > 256 } ||
                a.Fields?.Any(kv => kv.Key.Length > 512 || kv.Value is null or { Length: > 65536 }) == true ||
                a.ElementEdits?.Any(kv => kv.Key.Length > 1024 || kv.Value == null || !kv.Value.Valid ||
                    kv.Value.ImageId is Guid imageId && AssetById(imageId)?.Kind != "image") == true)
                throw new InvalidDataException("Invalid HTML motion edits");
        }
        Opening = Opening?.Normalize();
        Voice = Voice?.Normalize();
        foreach (var clip in Clips) clip.Scene.ZoomEasing = clip.Scene.ZoomEasing?.Normalize();
        foreach (var effect in Effects)
        {
            if (effect?.Scene == null) throw new InvalidDataException("Invalid effect scene");
            effect.Scene.ZoomEasing = effect.Scene.ZoomEasing?.Normalize();
        }
        if (Length > 1e7) throw new InvalidDataException("Invalid timeline duration");
        CompleteEdit();
        foreach (var clip in Clips.DistinctBy(c => c.SourceId))
            if (!File.Exists(Track(clip, "screen.mp4"))) throw new FileNotFoundException(L.Text("找不到录屏源文件", "Missing source recording"), Track(clip, "screen.mp4"));
        Captions = Captions.Where(c => c != null && c.Start >= 0 && c.End > c.Start && !string.IsNullOrWhiteSpace(c.Text)).OrderBy(c => c.Start).ToList();
        if (Clips.Any(c => c.OverlayOrigin is { } origin && (origin.Kind is not ("image" or "video" or "html") ||
                origin.MainStyle != null || !origin.ValidMotion() || AssetById(origin.AssetId)?.Kind != origin.Kind)))
            throw new InvalidDataException("Invalid main track visual");
        if (Layers.Any(l => l == null || l.AudioOrigin is { } origin &&
            (l.Kind != "audio" || origin.Group == Guid.Empty || !double.IsFinite(origin.VideoZero) ||
             origin.VideoSecondsPerSecond is <= 0 or > 1e6 || origin.Rate is < .25 or > 100) ||
            l.MainStyle is { } look && (look.Scene == null ||
                look.SourceId != Guid.Empty && !Sources.Any(source => source.Id == look.SourceId)) || l.Kind is not ("image" or "video" or "audio" or "title" or "blur" or "spotlight" or "pixelate" or "html") ||
            l.SlotOverride is { Valid: false } || !l.ValidMotion() || l.Start < 0 || l.End <= l.Start || l.Offset < 0 || l.Speed is <= 0 or > 256 ||
            (l.Kind is "image" or "video" or "audio" or "html" && AssetById(l.AssetId) == null)))
            throw new InvalidDataException(L.Text("叠加轨素材或时间无效", "Invalid overlay or timing"));
    }

    public void Restore(Project state)
    {
        VideoExport = state.VideoExport;
        SmoothCuts = state.SmoothCuts;
        Opening = state.Opening; Clips = state.Clips; Effects = state.Effects; Ratio = state.Ratio; AudioLead = state.AudioLead; Title = state.Title;
        CameraContentCrop = state.CameraContentCrop;
        Assets = state.Assets; Layers = state.Layers; Captions = state.Captions; Sources = state.Sources; Markers = state.Markers; MarkerLabels = state.MarkerLabels;
        CameraAnchors = state.CameraAnchors; MicrophoneAnchors = state.MicrophoneAnchors; CaptionStyle = state.CaptionStyle; DuckMusic = state.DuckMusic; NormalizeVoice = state.NormalizeVoice; Voice = state.Voice;
    }

    internal IEnumerable<double> CutTimes()
    {
        double head = 0;
        yield return head;
        foreach (var c in Clips) { head += c.Length; yield return head; }
    }

    public IEnumerable<double> MarkerTimes() => VisibleMarkers(labels: false).Select(m => m.Time);

    public int InsertAt(double time, Clip insert)
    {
        if (time > Length) ExtendTo(time);
        time = Math.Clamp(time, 0, Length);
        var (i, source) = Map(time);
        var clip = Clips[i];
        if (clip.IsGap && !insert.IsGap && clip.End - source > .00001)
        {
            // Dragging into empty space fills it first. Only the portion
            // that does not fit moves subsequent material.
            Clips.RemoveAt(i);
            if (source - clip.Start > .00001) Clips.Insert(i++, clip with { End = source });
            Clips.Insert(i, insert);
            double resume = source + insert.Length * clip.Speed;
            if (clip.End - resume > .00001)
                Clips.Insert(i + 1, clip with { Start = resume, Scene = GapScene() });
            return i;
        }
        if (source - clip.Start > .00001 && clip.End - source > .00001)
        {
            Clips[i] = clip with { End = source };
            Clips.Insert(++i, clip with { Start = source, Scene = clip.Scene with { } });
        }
        else if (clip.End - source <= .00001) i++;
        Clips.Insert(i, insert);
        return i;
    }

    public int Freeze(double time, double seconds = 2)
    {
        var (i, t) = Map(time);
        var c = Clips[i];
        t = Math.Min(t, Math.Max(c.Start, c.End - .00001));
        var s = SceneAt(c, t);
        using var composer = new Composer(this);
        var pose = composer.InspectCamera(Begin(i) + (t - c.Start) / c.Speed);
        var card = composer.ScreenAt(c, t, s);
        var still = s with
        {
            FrozenScreen = card == ScreenPose.Rest ? null : card,
            Zoom = 1 / pose.Span, Crop = 0, Tilt = pose.Tilt, TiltY = pose.TiltY,
            FocusX = pose.Left + pose.Span / 2, FocusY = pose.Top + pose.Span / 2,
            FollowCursor = false, AutoZoom = false, PushIn = false, Intro = false, CameraIntro = false,
            EnterDuration = 0, ExitDuration = 0, SystemMuted = true, MicMuted = true
        };
        return InsertAt(time, new Clip(0, Math.Clamp(seconds, .05, 3600), 1, still)
        {
            SourceId = c.SourceId, Group = Guid.NewGuid(), FreezeFrame = c.Sample(t)
        });
    }

    public int PasteClip(double time, Clip original, IEnumerable<EffectSpan> effects)
    {
        Guid group = Guid.NewGuid();
        var clone = original with { Group = group, Lineage = Guid.NewGuid(), Scene = original.Scene with { },
            SoundBinding = original.SoundBinding is { } audio ? audio with { Group = Guid.NewGuid() } : null };
        foreach (var e in effects.Where(e => e.Group == original.Group && e.End > original.Start && e.Start < original.End).ToArray())
            Effects.Add(e with { Group = group, Id = Guid.NewGuid(), Scene = e.Scene with { } });
        return InsertAt(time, clone);
    }

    public bool RemoveRange(double start, double end)
    {
        double length = Length;
        start = Math.Clamp(start, 0, length);
        end = Math.Clamp(end, 0, length);
        if (end - start < .001 || length - (end - start) < .03) return false;
        List<Clip> kept = [];
        double head = 0;
        foreach (var c in Clips)
        {
            double left = Math.Clamp(start - head, 0, c.Length);
            double right = Math.Clamp(end - head, 0, c.Length);
            if (left > .00001) kept.Add(c with { End = Math.Min(c.End, c.Start + left * c.Speed) });
            if (right < c.Length - .00001) kept.Add(c with { Start = c.Start + right * c.Speed, Scene = c.Scene with { } });
            head += c.Length;
        }
        if (kept.Count == 0 || kept.All(c => c.IsGap)) return false;
        Clips = kept; return true;
    }

    // A split uses the old lineage only while mapping its parent ranges.
    // Later edits must keep the two children independent, even if one edge
    // gets extended across the other child's source interval.
    internal void CompleteEdit()
    {
        if (Effects.Any(effect => effect.LayoutLink != null))
            foreach (var links in Effects.Where(e => e.LayoutLink != null).GroupBy(e => (e.Group, e.LayoutLink)))
                if (links.Count() != 2 || links.Count(e => e.IsScreenMotion) != 1 || links.Count(e => e.Kind == EffectKind.Camera) != 1)
                    foreach (var item in links) item.LayoutLink = null;
        var seen = new HashSet<Guid>();
        for (int i = 0; i < Clips.Count; ++i)
        {
            var clip = Clips[i];
            if (clip.IsGap)
                Clips[i] = clip = clip with { Scene = GapScene(), PrimaryCamera = false, FreezeFrame = 0, PlainInsert = true, OverlayOrigin = null };
            if (clip.AudioInLayers && (!clip.Scene.MicMuted || !clip.Scene.SystemMuted))
                Clips[i] = clip = clip with { Scene = clip.Scene with { MicMuted = true, SystemMuted = true } };
            if (clip.Lineage != Guid.Empty && seen.Add(clip.Lineage)) continue;
            var key = Guid.NewGuid();
            Clips[i] = clip with { Lineage = key }; seen.Add(key);
        }
    }

    // All secondary lanes follow source ranges retained by a primary edit.
    // Lineage is copied on split and renewed on paste, so repeated takes
    // cannot steal another clip's captions or audio.
    readonly record struct Slice(double From, double To, double Target, double Rate)
    {
        public double Map(double time) => Target + (time - From) * Rate;
    }

    public void ReconcileTiming(Project old, bool keepBlankTime = false)
    {
        if (old.Captions.Count == 0 && old.Layers.Count == 0) return;
        if (Clips.Count == old.Clips.Count && Clips.Zip(old.Clips).All(pair =>
            pair.First.Lineage == pair.Second.Lineage && pair.First.Start == pair.Second.Start &&
            pair.First.End == pair.Second.End && pair.First.Speed == pair.Second.Speed)) return;
        var mapping = new List<Slice>();
        // Placing new media over an empty region keeps overlay titles,
        // captions and independent sound that were already on the gap.
        if (!keepBlankTime && old.Clips.Any(c => c.IsGap))
        {
            var material = old.Clips.Where(c => !c.IsGap).Select(c => c.Lineage).ToHashSet();
            keepBlankTime = Clips.Any(c => !c.IsGap && !material.Contains(c.Lineage));
        }
        double oldHead = 0;
        var prior = old.Clips.Select(c => { double at = oldHead; oldHead += c.Length; return (c, at); }).ToLookup(p => p.c.Lineage);
        double newHead = 0;
        foreach (var c in Clips)
        {
            foreach (var (was, at) in prior[c.Lineage].OrderBy(p => p.c.Start))
            {
                if (keepBlankTime && was.IsGap) continue;
                double lo = Math.Max(was.Start, c.Start), hi = Math.Min(was.End, c.End);
                if (lo >= hi) continue;
                var segment = new Slice(at + (lo - was.Start) / was.Speed, at + (hi - was.Start) / was.Speed,
                                        newHead + (lo - c.Start) / c.Speed, was.Speed / c.Speed);
                if (mapping.Count != 0 && Math.Abs(mapping[^1].To - segment.From) < 1e-7 &&
                    Math.Abs(mapping[^1].Map(segment.From) - segment.Target) < 1e-7 && Math.Abs(mapping[^1].Rate - segment.Rate) < 1e-7)
                    mapping[^1] = mapping[^1] with { To = segment.To };
                else mapping.Add(segment);
            }
            newHead += c.Length;
        }
        if (keepBlankTime)
        {
            foreach (var (was, at) in prior.SelectMany(group => group))
                if (was.IsGap) mapping.Add(new(at, at + was.Length, at, 1));
            mapping.Sort((a, b) => a.Target.CompareTo(b.Target));
        }
        var captions = new List<Caption>();
        var layers = new List<Layer>();
        var used = new HashSet<Guid>();
        Guid Once(Guid id) => used.Add(id) ? id : Guid.NewGuid();
        foreach (var slice in mapping)
        {
            foreach (var cue in old.Captions)
            {
                double a = Math.Max(slice.From, cue.Start), b = Math.Min(slice.To, cue.End);
                if (b - a < .0001) continue;
                double from = Math.Max(0, slice.Map(a)), to = slice.Map(b);
                if (captions.Count > 0 && captions[^1].Id == cue.Id && Math.Abs(captions[^1].End - from) < .00001)
                    captions[^1] = captions[^1] with { End = to };
                else captions.Add(cue with { Start = from, End = to, Id = Once(cue.Id) });
            }
            var remapped = new Dictionary<Guid, Guid>();
            var lane = new List<Layer>();
            foreach (var l in old.Layers)
            {
                if (l.AudioOrigin != null) continue;
                double a = Math.Max(slice.From, l.Start), b = Math.Min(slice.To, l.End);
                if (b - a < .0001) continue;
                remapped[l.Id] = Once(l.Id);
                lane.Add(l with
                {
                    Id = remapped[l.Id], Start = Math.Max(0, slice.Map(a)), End = slice.Map(b),
                    // A companion's fades run on its owner's clock. A
                    // standalone narration has user-set output seconds.
                    FadeIn = l.MainGroup.HasValue ? Math.Max(0, l.FadeIn - (a - l.Start)) * slice.Rate : l.FadeIn,
                    FadeOut = l.MainGroup.HasValue ? Math.Max(0, l.FadeOut - (l.End - b)) * slice.Rate : l.FadeOut,
                    Offset = l.Sample(a), Speed = Math.Clamp(l.Speed / slice.Rate, 1d / 256, 256)
                });
            }
            foreach (var l in lane)
                if (l.DetachedAudio is Guid audio) l.DetachedAudio = remapped.TryGetValue(audio, out Guid key) ? key : null;
            layers.AddRange(lane);
        }
        // Detached stems own their placement until the user reattaches.
        // Trimming or moving the picture must not split or cut off a free stem.
        double latest = 0;
        foreach (var sound in old.Layers.Where(l => l.AudioOrigin != null))
        {
            layers.Add(sound with { });
            latest = Math.Max(latest, sound.End);
        }
        if (latest > 0) ExtendTo(latest);
        Captions = captions.OrderBy(c => c.Start).ToList(); Layers = layers;
    }

    public void FreezeLayer(Layer l, double at, double duration)
    {
        if (at < l.Start || at > l.End || l.Kind != "video" || l.Frozen || duration <= 0) return;
        double end = l.End;
        double sample = l.Sample(at);
        if (at > l.Start + .001) l.End = at;
        else Layers.Remove(l);
        Layers.Add(l with
        {
            Id = Guid.NewGuid(), Start = at, End = at + duration, Offset = sample,
            Frozen = true, Speed = 1, Muted = true, DetachedAudio = null
        });
        if (end > at + .001)
            Layers.Add(l with { Id = Guid.NewGuid(), Start = at + duration, End = end + duration, Offset = sample });
        if (end + duration > Length) Freeze(Length, end + duration - Length);
    }

    public void ToggleLayerAudio(Layer layer)
    {
        if (layer.Kind is not ("video" or "html") || layer.Frozen || AssetById(layer.AssetId)?.HasAudio != true) return;
        if (layer.DetachedAudio is Guid audio)
        {
            Layers.RemoveAll(l => l.Id == audio); layer.DetachedAudio = null; layer.Muted = false;
        }
        else
        {
            var detached = layer with { Id = Guid.NewGuid(), Kind = "audio", Muted = false };
            layer.Muted = true;
            layer.DetachedAudio = detached.Id;
            Layers.Add(detached);
        }
    }
}
