using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static DogSC.L;

namespace DogSC;

internal static partial class BridgeCatalog
{
    static IEnumerable<JsonElement> RequestTools()
    {
        var time = new { type = "number", minimum = 0 };
        var word = new { type = "integer", minimum = 1 };
        var flag = new { type = "boolean" };
        var lang = new { type = "string", @enum = new[] { "auto", "zh", "en" } };
        const string approval = " Requires user approval in FoxRec. Pass the active revision. Poll review_result with the returned requestId.";
        yield return Spec("review_result", "Read one approved job by its private requestId. Status is pending, running, ready, declined or failed. Results expire on revocation, project change or the next job. Page with offset and nextOffset.",
            new { requestId = StringSchema, offset = Offset, limit = Limit, section = new { type = "string",
                @enum = new[] { "words", "phrases", "pauses", "joins", "repeats", "waveform" } } }, "requestId");
        yield return Spec("canvas_snapshot", "Render a PNG at output seconds without moving the playhead. Default view canvas includes edits. Source bypasses cropping and masks. Returns a temporary file." + approval,
            new { revision = StringSchema, time, view = new { type = "string", @enum = new[] { "canvas", "source" } },
                maxDimension = new { type = "integer", minimum = 64, maximum = 8192 } }, "revision");
        yield return Spec("audio_export", "Export edited audio to a temporary M4A. Optional from/to are output seconds." + approval,
            new { revision = StringSchema, from = time, to = time }, "revision");
        yield return Spec("media_import", "Ask the user to pick media for the bin. Optional paths are only suggested names. The client cannot select or read local paths. Returns project IDs." + approval,
            new { revision = StringSchema, paths = new { type = "array", items = StringSchema, minItems = 1, maxItems = 32 } }, "revision");
        yield return Spec("image_download", "Import a direct public HTTPS PNG, JPEG, WebP or standalone SVG. Include the source page URL. Returns a project asset ID." + approval,
            new { revision = StringSchema, url = StringSchema, sourceURL = StringSchema, name = StringSchema }, "revision", "url", "sourceURL");
        yield return Spec("sound_download", "Import a CC0 WAV, MP3, FLAC or Ogg sound up to 120 seconds. Supply direct HTTPS URL, source page and verified CC0 license URL. Returns a project asset ID." + approval,
            new { revision = StringSchema, url = StringSchema, sourceURL = StringSchema, licenseURL = StringSchema, name = StringSchema },
            "revision", "url", "sourceURL", "licenseURL");
        yield return Spec("html_update", "Revise a motion asset by bin ID or instance ID. Supply complete HTML. Keeps duration, per-instance edits and IDs. User reviews the source before rendering." + approval,
            new { revision = StringSchema, id = StringSchema, html = StringSchema }, "revision", "id", "html");
        yield return Spec("html_preview", "Request PNGs at local motion times. Supply either an existing rendered project ID or inline HTML for user review. No file paths." + approval,
            new { revision = StringSchema, id = StringSchema, html = StringSchema,
                times = new { type = "array", minItems = 1, maxItems = 8, items = time } }, "revision");
        yield return Spec("audio_transcribe", "Transcribe on device. Poll review_result for numbered words (i,s,e,t), timing quality and phrases. Use the returned analysisId with subtitles_set_from_words." + approval,
            new { revision = StringSchema, language = lang, refresh = flag }, "revision");
        yield return Spec("audio_analyze_edits", "Inspect pauses, repeats, joins and speech in an output window, default 180 s, maximum 300 s. Request sections with review_result. No automatic deletion." + approval,
            new { revision = StringSchema, language = lang, from = time, to = time, includeWords = flag, includeWaveform = flag, refresh = flag }, "revision");
        yield return Spec("subtitles_set_from_words", "Propose caption ranges from the current approved transcript. IDs from/to are inclusive. Manual captions are protected. Optional text overrides the recognized wording.",
            new { revision = StringSchema, analysisId = StringSchema, cues = new { type = "array", minItems = 1, maxItems = 50000,
                items = new { type = "object", additionalProperties = false, required = new[] { "from", "to" },
                    properties = new { from = word, to = word, text = StringSchema, secondary = StringSchema, holdToNext = flag, start = time, end = time } } } },
            "revision", "analysisId", "cues");
        yield return Spec("subtitles_align_to_speech", "Measure speech edges on device and propose short trims to automatic cues. Does not share speech or change manual edits." + approval,
            new { revision = StringSchema }, "revision");
    }

    internal static EditPlan FromWords(BridgeRequest? request, JsonElement args, Project project, string revision)
    {
        if (request?.Transcript == null || !request.Ready || request.Revision != revision ||
            request.Id != args.GetProperty("analysisId").GetString() || !request.Transcript.ShowWords)
            throw new InvalidDataException("Use a current approved word analysis.");
        var cues = JsonSerializer.SerializeToElement(request.Transcript.Captions(args.GetProperty("cues")));
        var patch = ReplaceCaptions(cues, project);
        double start = cues[0].GetProperty("start").GetDouble(), end = cues[cues.GetArrayLength() - 1].GetProperty("end").GetDouble();
        var all = patch.Captions!.Concat(project.Captions.Where(c => !c.Edited && (c.End <= start || c.Start >= end))).OrderBy(c => c.Start).ToArray();
        var plan = new EditPlan(Text("按口播词序生成字幕，保留所选范围外的字幕", "Caption the word range, retaining other cues"),
            [patch with { Captions = all, Text = Text($"第 {start:F2} 至 {end:F2} 秒的 {cues.GetArrayLength()} 条字幕",
                $"{cues.GetArrayLength()} cues from {start:F2} to {end:F2} s") }]);
        plan.Validate(project);
        return plan;
    }
}

// Exactly one project-bound handoff is retained. A pipe call never blocks
// waiting for a user, a file picker, the network or an offline speech model.
internal sealed partial class BridgeRequest : IDisposable
{
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal string Name { get; }
    internal string Revision { get; private set; }
    internal JsonElement Args { get; }
    internal string Summary { get; }
    internal string? Code => Args.TryGetProperty("html", out var source) ? source.GetString() : null;
    internal bool Writes => Name is "media_import" or "image_download" or "sound_download" or "html_update" or "html_create";
    internal bool Pending => status == "pending";
    internal bool Running => status == "running";
    internal bool Ready => status == "ready";
    internal BridgeTranscript? Transcript { get; private set; }
    internal EditPlan? Proposal { get; private set; }
    internal double From { get; }
    internal double To { get; }
    internal string Language => Value("language", "auto");
    internal bool Include(string key) => Args.TryGetProperty(key, out var v) && v.GetBoolean();
    internal bool IsSpeech => Name is "audio_transcribe" or "audio_analyze_edits";
    internal static bool Recognizes(string name) => name is "media_import" or "image_download" or "sound_download" or
        "html_update" or "html_preview" or "canvas_snapshot" or "audio_export" or "audio_transcribe" or
        "audio_analyze_edits" or "subtitles_align_to_speech";

    string status = "pending";
    object? result;
    DirectoryInfo? files;
    internal string Value(string key, string fallback = "") => Args.TryGetProperty(key, out var value) ? value.GetString()! : fallback;
    double Number(string key, double fallback) => Args.TryGetProperty(key, out var value) ? value.GetDouble() : fallback;
    string FileFor(string name) => Path.Combine((files ??= Directory.CreateTempSubdirectory("FoxRec-review-")).FullName, name);
    internal BridgeRequest(string name, JsonElement args, Project project, string revision, double playhead)
    {
        if (!(Recognizes(name) || name == "html_create") || args.GetProperty("revision").GetString() != revision)
            throw new InvalidDataException("Request a new project revision.");
        Name = name;
        Args = args.Clone();
        Revision = revision;
        From = Name == "canvas_snapshot" ? Number("time", playhead) : Name == "html_create" ? Number("start", -1) : Number("from", 0);
        To = Number("to", Name == "audio_analyze_edits" ? Math.Min(From + 180, project.Length) : project.Length);
        if (From < 0 || From > project.Length || To > project.Length ||
            Name is "audio_export" or "audio_analyze_edits" && To - From < .01 ||
            Name == "audio_analyze_edits" && To - From > 300)
            throw new InvalidDataException("Check time range against project duration.");
        if (Code is string code && (string.IsNullOrWhiteSpace(code) || code.Length > 512 * 1024 || code.Contains('\0')))
            throw new InvalidDataException("Provide a complete motion of up to 512K characters.");
        Summary = name switch
        {
            "media_import" => PickerDetails(),
            "image_download" or "sound_download" => BridgeDownload.Details(this),
            "html_create" => CreateDetails(),
            "html_update" or "html_preview" => MotionDetails(project),
            "canvas_snapshot" when Value("view") == "source" =>
                Text($"共享 {From:F3} 秒处未遮挡的原图。会绕过裁切、模糊和隐私遮罩。", $"Share the original frame at {From:F3} s. Bypasses crops, blur and privacy masks."),
            "canvas_snapshot" => Text($"共享 {From:F3} 秒处的成片截图。包含可见字幕和摄像头。", $"Share the edited frame at {From:F3} s, including visible captions and camera."),
            "audio_export" => Text($"共享第 {From:F2} 至 {To:F2} 秒的成片声音（M4A）。", $"Share the final mix from {From:F2} to {To:F2} s (M4A)."),
            "audio_transcribe" => Text($"在本机转写并共享全片语音文字与词时间（{Language}）。", $"Transcribe locally and share the full transcript and word times ({Language})."),
            "audio_analyze_edits" => Text($"共享 {From:F2} 至 {To:F2} 秒内的口播、停顿、重复句、切点和声音峰值。",
                $"Share speech, pauses, repeats, joins and voice peaks from {From:F2} to {To:F2} s."),
            _ => Text("在本机检测语音。只建议收紧自动字幕的边界，保留手工修订。", "Measure speech locally. Suggest shorter automatic captions, preserving manual edits.")
        };
    }

    string PickerDetails()
    {
        var description = Text("由你选择要导入的素材。客户端只获得素材编号、类型、尺寸和时长。",
            "Choose the media to import. The client receives IDs, types, dimensions and durations.");
        if (!Args.TryGetProperty("paths", out var paths)) return description;
        var suggestions = paths.EnumerateArray().Select(x => Path.GetFileName(x.GetString()!)).ToArray();
        if (suggestions.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 200 || x.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)))
            throw new InvalidDataException("Invalid suggested file name.");
        return description + "\n" + Text("建议文件名", "Suggested names") + "\n" + string.Join("\n", suggestions);
    }

    internal string Read(JsonElement args)
    {
        if (args.GetProperty("requestId").GetString() != Id || status == "expired")
            throw new InvalidDataException("Missing or expired request.");
        if (Ready && Transcript != null) return Transcript.Page(Id, Revision, args);
        return JsonSerializer.Serialize(new { requestId = Id, revision = Revision, status, result = Ready ? result : null });
    }

    internal string PendingReply() => JsonSerializer.Serialize(new { requestId = Id, status, poll = "review_result" });
    internal void Start()
    {
        if (!Pending) throw new InvalidOperationException("This request is no longer pending.");
        status = "running";
    }
    internal string? PreviewPath { get; private set; }
    internal byte[]? FramePng { get; private set; }
    internal async Task WriteApprovedFrame(CancellationToken token)
    {
        if (!Running || FramePng == null || PreviewPath == null) throw new InvalidOperationException("Missing reviewed frame.");
        await using var stream = new FileStream(PreviewPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        await stream.WriteAsync(FramePng, token);
        FramePng = null;
    }
    internal void ReviewFrame()
    {
        if (!Running || Name != "canvas_snapshot" || FramePng == null) throw new InvalidOperationException("No frame to review.");
        status = "pending";
    }
    internal void Complete(string revision)
    {
        if (!Running || FramePng != null) throw new InvalidOperationException("Unfinished request.");
        Revision = revision;
        status = "ready";
    }
    internal void Decline(bool failed = false)
    {
        status = failed ? "failed" : "declined";
        Clear();
    }
    public void Dispose()
    {
        status = "expired";
        Clear();
    }
    void Clear()
    {
        Transcript = null; Proposal = null; result = null; PreviewPath = null; FramePng = null;
        if (files == null) return;
        _ = RemoveExports(files);
        files = null;
    }

    static async Task RemoveExports(DirectoryInfo directory)
    {
        for (int attempt = 0; attempt < 8; ++attempt)
        {
            try { directory.Delete(true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The client may still be closing a reader. Revoke the
                // request immediately without stalling the dispatcher.
                await Task.Delay(60 << attempt).ConfigureAwait(false);
            }
        }
    }
}
