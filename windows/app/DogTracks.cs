using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using static DogSC.L;

namespace DogSC;

internal static partial class DogPackage
{
    // Swift encodes dictionaries keyed by UUID as alternating key/value
    // pairs. Also read manifests that spell UUIDs as JSON object keys.
    static Dictionary<Guid, JsonElement> OccurrenceMix(JsonElement timeline)
    {
        var result = new Dictionary<Guid, JsonElement>();
        var field = timeline.Get("primarySegmentAudioOverrides");
        void Add(string? name, JsonElement value)
        {
            if (!Guid.TryParse(name, out Guid id) || value.ValueKind != JsonValueKind.Object || !result.TryAdd(id, value))
                throw new InvalidDataException("Invalid per-segment audio override");
        }
        if (field.ValueKind == JsonValueKind.Object)
            foreach (var item in field.EnumerateObject()) Add(item.Name, item.Value);
        else if (field.ValueKind == JsonValueKind.Array)
        {
            string? name = null;
            foreach (var entry in field.EnumerateArray())
            {
                if (name != null) { Add(name, entry); name = null; }
                else if (entry.ValueKind == JsonValueKind.String) name = entry.GetString();
                else throw new InvalidDataException("Missing segment audio key");
            }
            if (name != null) throw new InvalidDataException("Missing segment audio value");
        }
        else if (field.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            throw new InvalidDataException("Invalid per-segment audio map");
        return result;
    }

    static Guid RecordingId(JsonElement segment)
    {
        var id = segment.Get("sourceID");
        if (id.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ||
            segment.Get("media").ValueKind == JsonValueKind.Object) return Guid.Empty;
        if (id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out Guid value))
            throw new InvalidDataException("Invalid recording ID");
        return value == Primary ? Guid.Empty : value;
    }

    // Framed videos may carry DogSC's factory card even when the user
    // never changed it. Those videos follow the programme's frame.
    static bool FactoryVideoCard(JsonElement media, JsonElement card) =>
        media.Flag("usesFrameStyle") && media.Str("imagePath") == "" && media.Str("motionPath") == "" &&
        media.Str("stillRole") == "" && card.Num("cornerRadius", 24) == 24 && card.Num("borderWidth") == 0 &&
        card.Str("borderColor", "#FFFFFF").TrimStart('#').Equals("FFFFFF", StringComparison.OrdinalIgnoreCase) &&
        card.Num("shadowStrength", .28) == .28 && card.Num("insetOpacity", .125) == .125 &&
        card.Str("screenFrame", "none") == "none" && card.Num("screenFrameScale", 1) == 1 &&
        card.Num("screenFrameToolbarScale", 1) == 1 && card.Str("screenFrameTitle") == "" &&
        card.Str("screenFrameBrowserAddress") == "" &&
        card.Get("screenFrameOuterCornerRadius").ValueKind != JsonValueKind.Number &&
        card.Get("screenFrameContentCornerRadius").ValueKind != JsonValueKind.Number;

    static string Role(JsonElement part) => part.Get("videoOrigin").Flag("normalizesAsVoice") ||
        part.Get("videoOrigin").Flag("microphone") ? "voice" :
        part.Str("kind") is "effect" or "音效" ? "effect" : "music";

    static AudioOrigin? DetachedOrigin(Project project, JsonElement item)
    {
        var source = item.Get("videoOrigin");
        Guid owner = source.Id("group");
        if (owner == Guid.Empty || !project.Clips.Any(c => c.SoundBinding?.Group == owner)) return null;
        double ratio = source.Num("videoSecondsPerAudioSecond", 1), rate = source.Num("videoRateAtDetach", 1);
        if (ratio is <= 0 or > 1e6 || rate is < .25 or > 100) return null;
        return new(owner, source.Num("videoTimeAtAudioZero"), ratio, rate);
    }

    // A detached video no longer supplies native audio. For linked parts,
    // intersect on the original video clock before mapping to edit time.
    // Gain, mute, trim and fades apply separately to each occurrence.
    static bool ImportAttachment(Project project, JsonElement owner, double start, double length, double offset,
        double speed, Guid? group, Scene? mix, double volume, Func<string, ProjectAsset> media, HashSet<string> notes)
    {
        var attachment = owner.Get("videoAudio");
        if (attachment.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return false;
        if (attachment.Get("detached").ValueKind == JsonValueKind.Object) return true;
        if (speed <= 0) throw new InvalidDataException("Invalid video attachment speed");
        var linked = attachment.Get("linked");
        var items = linked.Get("_0");
        if (items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Unknown DogSC audio attachment");
        foreach (var part in items.EnumerateArray())
        {
            var timing = part.Get("timing");
            double from = timing.Num("startTime"), to = from + timing.Num("duration");
            double a = Math.Max(from, offset), b = Math.Min(to, offset + length * speed);
            if (!(a < b)) continue;
            string path = part.Str("sourcePath");
            if (path == "" || Path.IsPathRooted(path) || HtmlMotion.IsPage(path))
            {
                notes.Add(Text("外部关联音频需重新导入 ", "Relink external soundtrack ") + Path.GetFileName(path));
                continue;
            }
            var asset = media(path);
            if (!asset.HasAudio) throw new InvalidDataException("Missing linked audio track");
            bool mic = part.Get("videoOrigin").Flag("microphone");
            double rate = part.Num("playbackRate", 1);
            if (rate <= 0 || rate * speed > 100) throw new InvalidDataException("Unsupported linked audio rate");
            var gain = mix == null ? volume : mic ? mix.MicVolume : mix.SystemVolume;
            project.Layers.Add(new Layer
            {
                Kind = "audio", MainGroup = group, AssetId = asset.Id,
                Start = start + (a - offset) / speed, End = start + (b - offset) / speed,
                Offset = Math.Max(0, part.Num("sourceStart") + (a - from) * rate), Speed = rate * speed,
                FadeIn = Math.Max(0, part.Num("fadeIn") - (a - from)) / speed,
                FadeOut = Math.Max(0, part.Num("fadeOut") - (to - b)) / speed,
                AudioRole = Role(part), Volume = Math.Clamp(part.Num("volume", 1) * gain, 0, 2),
                Muted = part.Flag("isMuted") || (mix != null && (mic ? mix.MicMuted : mix.SystemMuted))
            });
            if (part.Flag("ducksUnderSpeech")) project.DuckMusic = true;
        }
        return true;
    }

    static ProjectAsset RecordingOverlay(Project p, Guid id)
    {
        var existing = p.Assets.FirstOrDefault(a => a.RecordingId == id && a.Kind == "video");
        if (existing != null) return existing;
        var source = p.Sources.FirstOrDefault(s => s.Id == id);
        if (id != Guid.Empty && source == null) throw new InvalidDataException("Unknown overlay recording");
        var asset = new ProjectAsset(Guid.NewGuid(), source?.Name ?? p.DisplayTitle, "screen.mp4",
            "video", source?.Duration ?? p.Duration, source?.Width ?? p.Width, source?.Height ?? p.Height, false)
            { RecordingId = id, InBin = false };
        p.Assets.Add(asset);
        return asset;
    }
}
