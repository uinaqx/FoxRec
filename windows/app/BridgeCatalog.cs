using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DogSC;

// Project-scoped DogSC tool names. Page cursors are item offsets and are
// valid only for the same revision. Keep media references opaque on Windows.
internal static partial class BridgeCatalog
{
    static readonly object Number = new { type = "number" };
    static readonly object StringSchema = new { type = "string" };
    static readonly object Ids = new { type = "array", items = StringSchema, minItems = 1, uniqueItems = true };
    static readonly object Offset = new { type = "integer", minimum = 0 };
    static readonly object Limit = new { type = "integer", minimum = 1, maximum = 200 };
    static readonly object TimeRanges = new { type = "array", minItems = 1, items = new
    {
        type = "object", properties = new { start = Number, end = Number },
        required = new[] { "start", "end" }, additionalProperties = false
    } };
    static readonly object Patches = new { type = "array", minItems = 1, items = new
    {
        type = "object", properties = new { id = StringSchema, text = StringSchema, secondary = StringSchema },
        required = new[] { "id" }, additionalProperties = false
    } };

    internal static readonly Dictionary<string, JsonElement> Definitions =
        Tools().Concat(StudioTools()).Concat(RequestTools()).ToDictionary(tool => tool.GetProperty("name").GetString()!, StringComparer.Ordinal);

    static JsonElement Spec(string name, string description, object properties, params string[] required) =>
        JsonSerializer.SerializeToElement(new { name, description,
            inputSchema = new { type = "object", properties, required, additionalProperties = false } });

    static IEnumerable<JsonElement> Tools()
    {
        const string edit = " Submit for user review using the current project revision. Times are seconds. No direct edits.";
        var page = new { offset = Offset, limit = Limit, revision = StringSchema };
        yield return Spec("project_summary", "Read the playhead, canvas size, counts, duration and revision.", new { });
        yield return Spec("settings_get", "Read active project presentation and mixing options. No machine settings.", new { });
        yield return Spec("timeline_get", "Page through main clips in playback order, then layers, source effects and captions. Use nextOffset and revision.", page);
        yield return Spec("timeline_inspect", "Page through main clips, layers, captions and source-time effects. Optionally filter by IDs.",
            new { offset = Offset, limit = Limit, revision = StringSchema, ids = Ids });
        yield return Spec("subtitles_get", "Read a page of captions, secondary text and edited flags with stable IDs.", page);
        yield return Spec("media_list", "Read project-bin IDs, types and dimensions for placement. No paths, names or file contents.",
            new { offset = Offset, limit = Limit, revision = StringSchema, scope = new { type = "string", @enum = new[] { "project" } },
                kind = new { type = "string", @enum = new[] { "video", "image", "audio", "html", "animation" } } });
        yield return Spec("timeline_cut", "Remove non-overlapping output ranges." + edit,
            new { revision = StringSchema, ranges = TimeRanges }, "revision", "ranges");
        yield return Spec("timeline_remove", "Remove main clips, layers, effects and non-manual captions by ID from timeline_get." + edit,
            new { revision = StringSchema, ids = Ids }, "revision", "ids");
        yield return Spec("timeline_insert_black", "Insert a black card, duration defaults to two seconds." + edit,
            new { revision = StringSchema, start = Number, duration = Number }, "revision", "start");
        yield return Spec("subtitles_update_text", "Correct cues by ID, preserving manual edits and unspecified languages." + edit,
            new { revision = StringSchema, cues = Patches }, "revision", "cues");
        var motion = new { revision = StringSchema, start = Number, end = Number, x = Number, y = Number, scale = Number };
        yield return Spec("zoom_add", "Zoom at normalised x and y on the recording. Scale is 1 to 6." + edit,
            motion, "revision", "start", "end");
        yield return Spec("motion3d_add", "Add a 3D push towards normalised x and y. Scale is 1 to 6." + edit,
            motion, "revision", "start", "end");
        yield return Spec("highlight_add", "Apply spotlight, blur or pixelate. Normalised top left x, y and rectangle width, height." + edit,
            new { revision = StringSchema, start = Number, end = Number, x = Number, y = Number, width = Number, height = Number,
                style = new { type = "string", @enum = new[] { "spotlight", "blur", "pixelate" } } },
            "revision", "start", "end", "x", "y", "width", "height");
        var visual = new { revision = StringSchema, assetId = StringSchema, start = Number, end = Number, width = Number, x = Number, y = Number, opacity = Number };
        yield return Spec("timeline_add_sticker", "Place an existing image by media_list ID, normalised centre and width." + edit,
            visual, "revision", "assetId", "start", "end");
        yield return Spec("timeline_add_video", "Place an existing video by media_list ID as a muted overlay." + edit,
            visual, "revision", "assetId", "start", "end");
        yield return Spec("timeline_add_audio", "Place an existing audio asset by media_list ID. Volume is 0 to 2." + edit,
            new { revision = StringSchema, assetId = StringSchema, start = Number, end = Number, volume = Number,
                kind = new { type = "string", @enum = new[] { "music", "effect", "voice" } } },
            "revision", "assetId", "start", "end");
    }

    static HashSet<Guid> Selection(JsonElement ids)
    {
        var result = new HashSet<Guid>();
        foreach (var item in ids.EnumerateArray())
            if (!item.TryGetGuid(out var id) || !result.Add(id)) throw new InvalidDataException("Invalid or duplicate ID.");
        if (result.Count == 0) throw new InvalidDataException("Supply at least one ID.");
        return result;
    }

    static IEnumerable<(Guid Id, object Item)> Items(Project project)
    {
        double at = 0;
        foreach (var c in project.Clips)
        {
            double stop = at + c.Length;
            yield return (c.Lineage, new { id = c.Lineage, kind = "main", start = at, end = stop, speed = c.Speed,
                frozen = c.Frozen, group = c.Group, sourceStart = c.Start, sourceEnd = c.End,
                source = new { start = c.Start, end = c.End, speed = c.Speed }, sourceLimit = project.Limit(c),
                micVolume = c.Scene.MicVolume, micMuted = c.Scene.MicMuted, systemVolume = c.Scene.SystemVolume,
                systemMuted = c.Scene.SystemMuted });
            at = stop;
        }
        foreach (var l in project.Layers)
            yield return (l.Id, new { id = l.Id, kind = l.Kind, start = l.Start, end = l.End, x = l.X, y = l.Y,
                size = l.Size, width = l.Size, height = l.Height, opacity = l.Opacity, muted = l.Muted, assetId = l.AssetId,
                volume = l.Volume, fadeIn = l.FadeIn, fadeOut = l.FadeOut, keyframes = l.Keys?.Length ?? 0,
                cameraMode = l.BehindCamera ? "pictureInPicture" : "videoInFront", maskCornerRadius = l.Radius / 2,
                maskShape = l.Shape == "circle" ? "圆形" : l.Radius > 0 ? "圆角矩形" : "矩形" });
        foreach (var item in project.Effects)
            yield return (item.Id, new { id = item.Id, kind = "effect", effect = item.Kind.ToString(),
                group = item.Group, sourceStart = item.Start, sourceEnd = item.End, scale = item.Scene.Zoom,
                x = item.Scene.FocusX, y = item.Scene.FocusY, enterDuration = item.Scene.EnterDuration,
                exitDuration = item.Scene.ExitDuration, cameraHidden = item.Scene.CameraHidden, cameraMirror = item.Scene.CameraMirror,
                hideIdle = item.Scene.HideIdle, clicks = item.Scene.Clicks, shadow = item.Scene.Shadow });
        foreach (var cue in project.Captions)
            yield return (cue.Id, new { id = cue.Id, kind = "caption", start = cue.Start, end = cue.End, edited = cue.Edited });
    }

    static string Page(JsonElement args, string revision, IEnumerable<object> rows)
    {
        int first = args.TryGetProperty("offset", out var offset) ? offset.GetInt32() : 0;
        int count = args.TryGetProperty("limit", out var limit) ? limit.GetInt32() : 100;
        if (first < 0 || count is < 1 or > 200) throw new InvalidDataException("Bad offset or page size.");
        var items = rows.Skip(first).Take(count + 1).ToArray();
        for (int n = Math.Min(count, items.Length); ; n /= 2)
        {
            var body = JsonSerializer.Serialize(new { revision, offset = first,
                nextOffset = items.Length > n ? (int?)(first + n) : null, items = items.Take(n) });
            if (LocalBridge.Fits(body)) return body;
            if (n <= 1) throw new InvalidDataException("Single entry exceeds the transfer limit.");
        }
    }

    internal static string Read(string name, JsonElement args, Project project, string revision, double playhead)
    {
        if (args.TryGetProperty("revision", out var old) && old.GetString() != revision)
            throw new InvalidDataException("Timeline changed. Restart at offset zero.");
        var size = project.Size(0);
        var overview = new { revision, duration = project.Length, playhead, canvas = new { width = size.W, height = size.H },
            counts = new { clips = project.Clips.Count, captions = project.Captions.Count, layers = project.Layers.Count,
                effects = project.Effects.Count, media = project.Assets.Count(a => a.InBin) } };
        switch (name)
        {
            case "app_help": return Help(args);
            case "template_read": return Templates(args);
            case "project_summary": return JsonSerializer.Serialize(overview);
            case "settings_get": return JsonSerializer.Serialize(new { revision, ratio = project.Ratio,
                captions = project.CaptionStyle.Visible, showTranslation = project.CaptionStyle.ShowTranslation,
                normalizeVoice = project.NormalizeVoice, duckMusic = project.DuckMusic,
                captionStyle = new { fontScale = project.CaptionStyle.Scale * .046, showsSecondary = project.CaptionStyle.ShowTranslation,
                    backgroundOpacity = project.CaptionStyle.Backdrop, bottomAligned = project.CaptionStyle.BottomAligned,
                    bottomMargin = project.CaptionStyle.BottomAligned ? (double?)(1 - project.CaptionStyle.Y) : null } });
            case "timeline_get":
            case "timeline_inspect":
                var ids = args.TryGetProperty("ids", out var list) ? Selection(list) : null;
                return Page(args, revision, Items(project)
                    .Where(x => ids == null || ids.Contains(x.Id)).Select(x => x.Item));
            case "subtitles_get":
                return Page(args, revision, project.Captions.Select((c, index) =>
                {
                    var parts = c.Text.Split('\n', 2);
                    return new { id = c.Id, cue = index + 1, start = c.Start, end = c.End, text = parts[0],
                        secondary = parts.Length > 1 ? parts[1] : "", edited = c.Edited, segmentationReview = Subtitles.NeedsReview(c) };
                }));
            case "media_list":
                var kind = args.TryGetProperty("kind", out var filter) ? filter.GetString() : null;
                if (kind == "animation") kind = "html";
                return Page(args, revision, project.Assets.Where(a => a.InBin && (kind == null || a.Kind == kind)).Select(a =>
                    new { id = a.Id, kind = a.Kind, duration = a.Duration, width = a.Width, height = a.Height, hasAudio = a.HasAudio }));
            case "read_timeline":
                // Retain the v1 response for small projects. Never return
                // half of a transcript as if it were the complete timeline.
                if (project.Captions.Count + project.Clips.Count <= 10000 &&
                    project.Captions.Sum(c => (long)c.Text.Length) <= 1_000_000)
                {
                    string body = JsonSerializer.Serialize(new
                    {
                        revision, duration = project.Length, playhead,
                        clips = project.Clips.Select(c => new { duration = c.Length, speed = c.Speed, frozen = c.Frozen }),
                        markers = project.MarkerTimes(), captions = project.Captions.Select((c, i) =>
                            new { cue = i + 1, start = c.Start, end = c.End, text = c.Text, edited = c.Edited })
                    });
                    if (LocalBridge.Fits(body)) return body;
                }
                return JsonSerializer.Serialize(new { revision, paged = true, summary = overview,
                    next = "Read timeline_get and subtitles_get with offset 0. Repeat with nextOffset and this revision." });
            default: throw new InvalidDataException("Unknown tool.");
        }
    }
}
