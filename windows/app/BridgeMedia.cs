using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

internal sealed partial class BridgeRequest
{
    static object Details(ProjectAsset asset) => new
    {
        assetId = asset.Id, kind = asset.Kind, duration = asset.Duration, width = asset.Width, height = asset.Height, hasAudio = asset.HasAudio
    };
    internal async Task Execute(Project project, Imports imports, string[] picked, SpeechEvidence? previous, CancellationToken ct)
    {
        if (!Running) throw new InvalidOperationException("Review the request first.");
        ct.ThrowIfCancellationRequested();
        switch (Name)
        {
            case "media_import":
                if (picked.Length is < 1 or > 32) throw new InvalidDataException(Text("请选 1 至 32 个文件。", "Pick 1 to 32 files."));
                // The suggestions in Args are never passed to a file API.
                result = new { items = picked.Select(file => Details(imports.ImportAsset(file, deferMotion: true))).ToArray() };
                break;
            case "image_download":
            case "sound_download":
                var downloaded = await BridgeDownload.Fetch(this, Path.GetDirectoryName(FileFor("input"))!, ct);
                result = Details(imports.ImportAsset(downloaded));
                break;
            case "html_create":
                result = CreateMotion(project, imports);
                break;
            case "html_update":
                result = Details(UpdateMotion(project, imports));
                break;
            case "html_preview":
                result = await PreviewMotion(project, ct);
                break;
            case "audio_export":
                var audio = FileFor("mix.m4a");
                Media.ExportWithProfile(project, audio, 0, 30, true, ExportProfile.Default, ct, _ => { }, new(From, To));
                result = new { path = audio, start = From, end = To };
                break;
            case "canvas_snapshot":
                result = Snapshot(project, ct);
                break;
            case "audio_transcribe":
            case "audio_analyze_edits":
                var data = !Include("refresh") && previous?.Revision == Revision && previous.Language == Language
                    ? previous : SpeechEvidence.Measure(project.Snapshot(), Revision, Language, ct);
                Transcript = new(this, project, data);
                break;
            case "subtitles_align_to_speech":
                var speech = Speech.Analyze(project.Snapshot(), "pauses", "auto", ct);
                Proposal = Alignment(project, speech);
                result = new { proposed = Proposal != null, reviewInEditor = true };
                break;
            default: throw new InvalidOperationException("Unsupported review task.");
        }
        ct.ThrowIfCancellationRequested();
        if (Writes) project.Validate();
    }

    internal static EditPlan? Alignment(Project project, List<Speech.Segment> speech)
    {
        var aligned = Subtitles.AlignToSpeech(project.Captions, speech);
        var changes = project.Captions.Select((c, i) => (Before: c, After: aligned[i]))
            .Where(pair => !pair.Before.Edited && pair.Before != pair.After)
            .Select(pair => new { id = pair.Before.Id, patch = new { start = pair.After.Start, end = pair.After.End } }).ToArray();
        if (changes.Length == 0) return null;
        if (changes.Length > 2000)
        {
            // Keep the entire timing pass atomic even for long transcripts.
            var cues = aligned.Select((c, i) => project.Captions[i].Edited ? project.Captions[i] : c with { Edited = false }).ToArray();
            var plan = new EditPlan(Text("按语音校准字幕", "Align captions to speech"),
                [new Proposal("captionList", Text: Text($"校准 {changes.Length} 条自动字幕", $"Align {changes.Length} automatic captions")) { Captions = cues }]);
            plan.Validate(project);
            return plan;
        }
        return BridgeCatalog.Propose("timeline_update", JsonSerializer.SerializeToElement(new { changes }), project);
    }

    ProjectAsset Motion(Project project)
    {
        if (!Guid.TryParse(Value("id"), out var id)) throw new InvalidDataException("Supply a motion ID.");
        var asset = project.AssetById(id) ?? project.AssetById(project.Layers.FirstOrDefault(l => l.Id == id)?.AssetId ??
            project.Clips.FirstOrDefault(c => c.Lineage == id)?.OverlayOrigin?.AssetId ?? Guid.Empty);
        return asset is { Kind: "html" } ? asset : throw new InvalidDataException("Use a motion from this project.");
    }

    double[] Times => Args.TryGetProperty("times", out var times) ?
        times.EnumerateArray().Select(t => t.GetDouble()).ToArray() : [0];
    string MotionDetails(Project project)
    {
        if (Name == "html_preview" && (Code != null) == Args.TryGetProperty("id", out _))
            throw new InvalidDataException("Supply either inline HTML or a motion ID.");
        if (Code == null)
        {
            var asset = Motion(project);
            if (asset.Rendered == null || Times.Any(t => t >= asset.Duration))
                throw new InvalidDataException("Render the asset in FoxRec first and use times before the end.");
            return Text($"从已渲染的动效「{asset.Name}」共享 {Times.Length} 张图片。", $"Share {Times.Length} frames of rendered motion “{asset.Name}”.");
        }
        if (Name == "html_preview") return Text($"运行下方页面，向客户端共享 {Times.Length} 张预览图。",
            $"Run the page below and share {Times.Length} preview frames.");
        var current = Motion(project);
        return Text($"运行下方页面，替换「{current.Name}」在此工程的全部用例。可撤销。",
            $"Run this page and replace all uses of “{current.Name}” in this project. Undo is available.");
    }

    ProjectAsset UpdateMotion(Project project, Imports imports)
    {
        var current = Motion(project);
        var path = FileFor("updated.html");
        File.WriteAllText(path, Code);
        var next = HtmlMotion.Describe(path);
        if (Math.Abs(current.Duration - next.Duration) > .001)
            throw new InvalidDataException(Text("请保留原动效的时长。", "Keep the original motion duration."));
        // Preserve the user's changed parameters, letting new defaults take
        // effect for untouched fields. Original files remain available to undo.
        var previous = HtmlMotion.Describe(project.Asset(current.File)!);
        var overrides = (current.Fields ?? []).Where(pair => !previous.Fields.TryGetValue(pair.Key, out var value) || pair.Value != value)
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        var asset = imports.ImportAsset(path, current.Id, overrides);
        if (!current.InBin) project.Assets[project.Assets.IndexOf(asset)] = asset with { InBin = false };
        return asset;
    }

    async Task<object> PreviewMotion(Project project, CancellationToken ct)
    {
        var output = new List<object>();
        if (Code == null)
        {
            var asset = Motion(project);
            foreach (double time in Times)
            {
                string path = FileFor($"frame-{output.Count}.png");
                double sample = Math.Floor(time * 30) / 30;
                await File.WriteAllBytesAsync(path, Decode(project.Asset(asset.Rendered)!, sample, 1280, 720, true, ct), ct);
                output.Add(new { time, path, renderedTime = sample });
            }
        }
        else
        {
            var source = FileFor("preview.html");
            File.WriteAllText(source, Code);
            var info = HtmlMotion.Describe(source);
            if (Times.Any(t => t >= info.Duration)) throw new InvalidDataException("Preview time exceeds the motion.");
            using var session = await HtmlMotion.Session.Open(ct);
            await session.Prepare(Code, info.Fields);
            foreach (double time in Times)
            {
                string path = FileFor($"frame-{output.Count}.png");
                await File.WriteAllBytesAsync(path, await session.Frame(time), ct);
                output.Add(new { time, path, renderedTime = time });
            }
        }
        return new { frames = output };
    }

    static byte[] Decode(string source, double at, int w, int h, bool alpha, CancellationToken ct)
    {
        // Reuse the editor's VFR seek and last-frame handling. An original
        // image cannot appear in a client-readable file before approval.
        using var decoder = new Decoder(source, at, w, h, 30, ct, alpha: alpha, single: true);
        decoder.Next();
        using var image = SKImage.FromBitmap(decoder.Frame);
        using var bytes = image.Encode(SKEncodedImageFormat.Png, 100);
        return bytes.ToArray();
    }

    object Snapshot(Project project, CancellationToken ct)
    {
        string path = FileFor("frame.png");
        string view = Value("view", "canvas");
        int maximum = (int)Number("maxDimension", 1280);
        double time = Math.Min(From, Math.Max(0, project.Length - .00001));
        var (i, t) = project.Map(time);
        var clip = project.Clips[i];
        double sourceTime = clip.Sample(t);
        var input = project.ForSource(clip);
        if (view == "source")
        {
            sourceTime = Math.Clamp(sourceTime, 0, Math.Max(0, input.Duration - .00001));
            double scale = Math.Min(1, maximum / (double)Math.Max(input.Width, input.Height));
            FramePng = Decode(input.Media, sourceTime, Math.Max(1, (int)(scale * input.Width)),
                Math.Max(1, (int)(scale * input.Height)), false, ct);
        }
        else
        {
            Media.ValidateMedia(project, false, new(time, time + .000001));
            var (w, h) = project.Size(0);
            int shortEdge = Math.Clamp((int)Math.Round(maximum * Math.Min(w, h) / (double)Math.Max(w, h)), 2, 4608);
            using var frame = Media.RenderStillBitmap(project, time, shortEdge, ct);
            double scale = maximum / (double)Math.Max(frame.Width, frame.Height);
            using var resize = scale >= 1 ? null : frame.Resize(new SKImageInfo(Math.Max(1, (int)(frame.Width * scale)),
                Math.Max(1, (int)(frame.Height * scale))), SKFilterQuality.High);
            using var image = SKImage.FromBitmap(resize ?? frame);
            using var bytes = image.Encode(SKEncodedImageFormat.Png, 100);
            FramePng = bytes.ToArray();
        }
        using var file = new MemoryStream(FramePng, writable: false);
        using var codec = SKCodec.Create(file) ?? throw new IOException("Invalid snapshot.");
        PreviewPath = path;
        return new { path, view, requestedTime = From, renderedTime = time, sourceTime,
            clipId = clip.Lineage, sourceId = clip.SourceId, width = codec.Info.Width, height = codec.Info.Height };
    }
}
