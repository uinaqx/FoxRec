using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Windows.Controls;
using static DogSC.L;

namespace DogSC;

// A cut can give several surviving pictures the same audio owner.
// A paste or a project merge always gets a new owner.
public sealed record SoundBinding(Guid Group, bool Native, bool SystemMuted, bool MicMuted);
public sealed record AudioOrigin(Guid Group, double VideoZero, double VideoSecondsPerSecond, double Rate);

public sealed partial record Layer
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AudioOrigin? AudioOrigin { get; init; }
}

public sealed partial class Project
{
    internal bool CanDetachSound(int index)
    {
        if (index < 0 || index >= Clips.Count || Clips[index] is not { Frozen: false, SoundBinding: null } clip) return false;
        if (!clip.ExternalMix && (File.Exists(Track(clip, "system.wav")) || File.Exists(Track(clip, "mic.wav")))) return true;
        double at = Begin(index);
        return Layers.Any(l => l.Kind == "audio" && l.MainGroup == clip.Group && l.Start < at + clip.Length && l.End > at);
    }

    // WAVs already belong to the take. Store a project-relative reference
    // instead of copying an hour of raw sound into the media bin.
    ProjectAsset Stem(Clip clip, string file)
    {
        var existing = Assets.FirstOrDefault(a => a.RecordingId == clip.SourceId && a.File == file && a.Kind == "audio");
        if (existing != null) return existing;
        var take = Source(clip);
        string label = file == "mic.wav" ? Text("麦克风", "Microphone") : Text("系统声音", "System audio");
        var asset = new ProjectAsset(Guid.NewGuid(), label + " · " + (take?.Name ?? DisplayTitle), file, "audio",
            Math.Max(.001, (take?.Duration ?? Duration) + (take?.AudioLead ?? AudioLead)), 0, 0, true)
            { RecordingId = clip.SourceId, InBin = false };
        Assets.Add(asset);
        return asset;
    }

    IEnumerable<Layer> NativeParts(Clip clip, double at)
    {
        double lead = Source(clip)?.AudioLead ?? AudioLead;
        foreach (bool mic in new[] { false, true })
        {
            string file = mic ? "mic.wav" : "system.wav";
            if (!File.Exists(Track(clip, file))) continue;
            var asset = Stem(clip, file);
            IEnumerable<double> boundaries = mic ? MicrophoneAnchors.Where(m => m.SourceId == clip.SourceId && m.Time > clip.Start &&
                m.Time < clip.End).Select(m => m.Time).Order().Append(clip.End) : [clip.End];
            double source = clip.Start;
            foreach (double end in boundaries)
            {
                double from = source; source = end;
                var (shift, rate) = mic ? MicCorrection(clip.SourceId, from) : (0d, 1d);
                if (rate <= .000001 || end <= from) continue;
                double speed = clip.Speed * rate;
                if (speed > 256) throw new InvalidDataException(Text("请先减小麦克风校准点之间的速度差。", "Reduce the rate change between microphone sync points first."));
                double offset = from + lead + shift;
                double start = at + (from - clip.Start) / clip.Speed + Math.Max(0, -offset) / speed;
                double finish = at + (end - clip.Start) / clip.Speed;
                if (finish - start <= .000001) continue;
                yield return new Layer
                {
                    Kind = "audio", AssetId = asset.Id, Start = start, End = finish,
                    Offset = Math.Max(0, offset), Speed = speed, AudioRole = mic ? "voice" : "music",
                    Volume = mic ? clip.Scene.MicVolume : clip.Scene.SystemVolume,
                    Muted = mic ? clip.Scene.MicMuted : clip.Scene.SystemMuted
                };
            }
        }
    }

    static Layer PartOf(Layer layer, double from, double to) => layer with
    {
        Id = Guid.NewGuid(), Start = from, End = to, Offset = layer.Sample(from),
        FadeIn = Math.Max(0, layer.FadeIn - (from - layer.Start)),
        FadeOut = Math.Max(0, layer.FadeOut - (layer.End - to))
    };

    internal Layer? DetachSound(int index)
    {
        if (!CanDetachSound(index)) return null;
        var clip = Clips[index];
        double at = Begin(index), ending = at + clip.Length;
        var linked = Layers.Where(l => l.Kind == "audio" && l.MainGroup == clip.Group &&
            l.Start < ending - .000001 && l.End > at + .000001).ToArray();
        var parts = clip.ExternalMix ? new List<Layer>() : NativeParts(clip, at).ToList();
        var owner = new SoundBinding(Guid.NewGuid(), parts.Count > 0 && linked.Length == 0,
            clip.Scene.SystemMuted, clip.Scene.MicMuted);
        foreach (var layer in linked)
        {
            Layers.Remove(layer);
            if (layer.Start < at) Layers.Add(PartOf(layer, layer.Start, at));
            if (layer.End > ending) Layers.Add(PartOf(layer, ending, layer.End));
            parts.Add(PartOf(layer, Math.Max(at, layer.Start), Math.Min(ending, layer.End)));
        }
        if (parts.Count == 0) return null;
        Layer? first = null;
        foreach (var part in parts)
        {
            double rate = clip.Speed / part.Speed;
            double video = clip.Start + (part.Start - at) * clip.Speed;
            var separate = part with
            {
                MainGroup = null, DetachedAudio = null,
                AudioOrigin = new(owner.Group, video - part.Offset * rate, rate, clip.Speed)
            };
            Layers.Add(separate);
            first ??= separate;
        }
        Clips[index] = clip with { SoundBinding = owner,
            Scene = clip.Scene with { MicMuted = true, SystemMuted = true } };
        return first;
    }

    // Moving an audio clip in output time has no effect on its original
    // sync point. Trimming, level, fades and speed are source edits.
    static bool SamePart(Layer a, Layer b) => a.AssetId == b.AssetId && a.Muted == b.Muted && a.AudioRole == b.AudioRole &&
        Math.Abs(a.Volume - b.Volume) < 1e-8 && Math.Abs(a.Speed - b.Speed) < 1e-8 &&
        Math.Abs(a.Offset - b.Offset) < .000001 && Math.Abs((a.End - a.Start) - (b.End - b.Start)) < .000001 &&
        a.FadeIn == b.FadeIn && a.FadeOut == b.FadeOut;

    internal int ReattachSound(Guid group)
    {
        var parts = Layers.Where(l => l.Kind == "audio" && l.AudioOrigin?.Group == group).ToList();
        var indices = Enumerable.Range(0, Clips.Count).Where(i => Clips[i].SoundBinding?.Group == group).ToArray();
        if (indices.Length == 0) return -1;
        if (parts.Count == 0)
        {
            if (indices.Any(i => !Clips[i].SoundBinding!.Native)) return -1;
            foreach (int i in indices)
            {
                var clip = Clips[i]; var binding = clip.SoundBinding!;
                Clips[i] = clip with { SoundBinding = null,
                    Scene = clip.Scene with { SystemMuted = binding.SystemMuted, MicMuted = binding.MicMuted } };
            }
            return indices[0];
        }
        var linked = new List<Layer>();
        foreach (int i in indices)
        {
            var clip = Clips[i];
            var binding = clip.SoundBinding!;
            var restored = clip with { SoundBinding = null,
                Scene = clip.Scene with { SystemMuted = binding.SystemMuted, MicMuted = binding.MicMuted } };
            double at = Begin(i);
            if (binding.Native && indices.Length == 1)
            {
                var native = NativeParts(restored, at).ToList();
                if (native.Count == parts.Count && native.Zip(parts).All(pair => SamePart(pair.First, pair.Second)))
                {
                    Clips[i] = restored;
                    Layers.RemoveAll(l => l.AudioOrigin?.Group == group);
                    return i;
                }
            }
            foreach (var part in parts)
            {
                var origin = part.AudioOrigin!;
                double start = origin.VideoZero + part.Offset * origin.VideoSecondsPerSecond;
                double end = start + (part.End - part.Start) * origin.Rate;
                double a = Math.Max(start, clip.Start), b = Math.Min(end, clip.End);
                if (b - a <= .000001) continue;
                double scale = origin.Rate / clip.Speed;
                linked.Add(part with
                {
                    Id = Guid.NewGuid(), MainGroup = clip.Group, AudioOrigin = null,
                    Start = at + (a - clip.Start) / clip.Speed, End = at + (b - clip.Start) / clip.Speed,
                    Offset = part.Offset + (a - start) * part.Speed / origin.Rate,
                    Speed = part.Speed / scale,
                    FadeIn = Math.Max(0, part.FadeIn - (a - start) / origin.Rate) * scale,
                    FadeOut = Math.Max(0, part.FadeOut - (end - b) / origin.Rate) * scale
                });
            }
        }
        // Do not discard edits without any surviving source interval.
        if (linked.Count == 0 || linked.Any(l => l.Speed is <= 0 or > 256)) return -1;
        Layers.RemoveAll(l => l.AudioOrigin?.Group == group);
        Layers.AddRange(linked);
        foreach (int i in indices)
            Clips[i] = Clips[i] with { ExternalMix = true, SoundBinding = null,
                Scene = Clips[i].Scene with { MicMuted = true, SystemMuted = true } };
        return indices[0];
    }
}

internal sealed partial class Editor
{
    void SeparateSound(int index)
    {
        if (doc == null || !doc.CanDetachSound(index)) return;
        Layer? first = null;
        Change(() => first = doc.DetachSound(index), retime: false);
        if (first == null) { ShowToast(Text("此处没有可分离的声音", "No sound in this interval")); return; }
        if (hiddenRows.Remove("audio")) { Gutter(); RememberTracks(); }
        SelectLayer(first, true);
        timelineScroll.ScrollToBottom();
        ShowToast(Text("声音已分离，可独立拖动、修剪和调音量", "Audio detached. Move, trim or adjust its level."));
    }
    void LinkSound(Guid binding)
    {
        if (doc == null) return;
        int first = -1;
        Change(() => first = doc.ReattachSound(binding), retime: false);
        if (first < 0) { ShowToast(Text("音频与原视频没有重叠，已保留独立音轨", "No matching picture interval. The audio was kept.")); return; }
        ClearSecondarySelection(); overview = true;
        JumpTo(doc.Begin(first)); RefreshClipSelectionVisuals(); DrawLanes(); Inspect();
        ShowToast(Text("已按原视频时间重新关联声音", "Audio realigned to the original picture"));
    }
    Button? SourceSoundButton(int index)
    {
        if (doc == null || index < 0) return null;
        if (doc.Clips[index].SoundBinding is { } split)
            return DS.PillButton(Text("重新关联到原视频", "Reattach to video"), () => LinkSound(split.Group), "link", id: "audio.reattach");
        if (!doc.CanDetachSound(index)) return null;
        return DS.PillButton(Text("分离音频", "Detach audio"), () => SeparateSound(index), "waveform", id: "audio.detach");
    }
}
