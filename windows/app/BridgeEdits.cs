using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using static DogSC.L;

namespace DogSC;

internal static partial class BridgeCatalog
{
    internal static void CheckArguments(string name, JsonElement args)
    {
        if (!Definitions.TryGetValue(name, out var spec)) throw new InvalidDataException("Unknown tool.");
        ValidateArguments(spec.GetProperty("inputSchema"), args);
    }

    // Check the same nested shapes exposed to clients by tools/list.
    static void ValidateArguments(JsonElement schema, JsonElement value)
    {
        static InvalidDataException Bad() => new("Invalid tool arguments. See tools/list for supported fields, types and limits.");
        switch (schema.GetProperty("type").GetString())
        {
            case "object":
                if (value.ValueKind != JsonValueKind.Object) throw Bad();
                var fields = schema.GetProperty("properties");
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var input in value.EnumerateObject())
                {
                    if (!names.Add(input.Name) || !fields.TryGetProperty(input.Name, out var sub)) throw Bad();
                    ValidateArguments(sub, input.Value);
                }
                if (schema.TryGetProperty("required", out var required))
                    foreach (var key in required.EnumerateArray())
                        if (!names.Contains(key.GetString()!)) throw new InvalidDataException("Missing " + key.GetString());
                if (schema.TryGetProperty("minProperties", out var minFields) && names.Count < minFields.GetInt32()) throw Bad();
                break;
            case "array":
                if (value.ValueKind != JsonValueKind.Array ||
                    schema.TryGetProperty("minItems", out var min) && value.GetArrayLength() < min.GetInt32() ||
                    schema.TryGetProperty("maxItems", out var max) && value.GetArrayLength() > max.GetInt32()) throw Bad();
                var items = schema.GetProperty("items");
                HashSet<string>? unique = schema.TryGetProperty("uniqueItems", out var dedup) && dedup.GetBoolean() ? new() : null;
                foreach (var child in value.EnumerateArray())
                {
                    ValidateArguments(items, child);
                    if (unique != null && !unique.Add(child.GetString()!)) throw Bad();
                }
                break;
            case "string":
                if (value.ValueKind != JsonValueKind.String || schema.TryGetProperty("enum", out var choices) &&
                    !choices.EnumerateArray().Any(k => k.GetString() == value.GetString())) throw Bad();
                break;
            case "boolean":
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Bad();
                break;
            case "integer":
            case "number":
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double n) || !double.IsFinite(n) ||
                    schema.GetProperty("type").ValueEquals("integer") && !value.TryGetInt32(out _) ||
                    schema.TryGetProperty("minimum", out var lo) && n < lo.GetDouble() ||
                    schema.TryGetProperty("maximum", out var hi) && n > hi.GetDouble()) throw Bad();
                break;
            default: throw Bad();
        }
    }

    internal static EditPlan Propose(string name, JsonElement args, Project p)
    {
        var commands = new List<Proposal>();
        double Get(string key, double defaultValue) =>
            args.TryGetProperty(key, out var val) ? val.GetDouble() : defaultValue;
        string Option(string key, string fallback) =>
            args.TryGetProperty(key, out var val) ? val.GetString() ?? fallback : fallback;
        double start = Get("start", 0), end = Get("end", 0);
        double x = Get("x", .5), y = Get("y", .5);
        string summary;
        switch (name)
        {
            case "settings_set":
            case "subtitles_style":
                var options = name == "settings_set" ? args.GetProperty("patch") : args;
                foreach (var option in options.EnumerateObject())
                    if (option.Name != "revision") commands.Add(Setting(option));
                if (commands.Count == 0) throw new InvalidDataException("Provide at least one setting.");
                summary = name == "settings_set" ? Text("修改当前工程的设置", "Change project settings") :
                    Text("调整字幕样式", "Adjust subtitle appearance");
                break;
            case "subtitles_set":
                summary = Text("整组替换自动字幕，保留人工修订", "Replace automatic captions and retain manual edits");
                commands.Add(ReplaceCaptions(args.GetProperty("cues"), p));
                break;
            case "html_create":
                if (args.TryGetProperty("html", out _) || !args.TryGetProperty("start", out _) || Option("placement", "overlay") != "overlay")
                    throw new InvalidDataException("Inline pages, speech anchors and main-track placement need separate review.");
                var template = MotionTemplate.All(English).FirstOrDefault(t => t.Key == Option("templatePath", ""))
                    ?? throw new InvalidDataException("Unknown packaged template.");
                summary = Text("添加可编辑的模板动效", "Add an editable template");
                commands.Add(new("graphic", start, start + Get("duration", template.Duration), Option("name", ""), Style: template.Key,
                    Subtitle: Option("subtitle", ""), Badge: args.TryGetProperty("badge", out var badge) ? badge.GetString() : null,
                    Accent: args.TryGetProperty("accent", out var accent) ? accent.GetString() : null));
                break;
            case "sound_create":
                summary = args.TryGetProperty("start", out _) ? Text("合成音效并加入时间线", "Create and place a sound") :
                    Text("合成音效并保存到项目素材", "Create a sound in the project bin");
                commands.Add(Sound(args));
                break;
            case "timeline_insert_black":
                summary = Text("在主轨插入黑场", "Insert black on the main track");
                commands.Add(new("solid", start, Amount: Get("duration", 2), Accent: "#000000"));
                break;
            case "timeline_cut":
                summary = Text("剪掉所列范围并合拢主轨", "Cut these intervals and close the gaps");
                foreach (var r in args.GetProperty("ranges").EnumerateArray())
                    commands.Add(new("cut", r.GetProperty("start").GetDouble(), r.GetProperty("end").GetDouble()));
                break;
            case "timeline_update":
                var updates = new HashSet<Guid>();
                var staged = new List<TimelinePatch>();
                foreach (var change in args.GetProperty("changes").EnumerateArray())
                {
                    if (!change.GetProperty("id").TryGetGuid(out var target) || target == Guid.Empty || !updates.Add(target))
                        throw new InvalidDataException("Use one patch per timeline item.");
                    staged.Add(new TimelinePatch(target, change.GetProperty("patch").Clone()));
                }
                commands = TimelinePatch.Apply(p.Snapshot(), staged);
                summary = Text("修改时间线上的选定对象", "Update selected timeline items");
                break;
            case "timeline_remove":
                var ids = Selection(args.GetProperty("ids"));
                double at = 0;
                foreach (var c in p.Clips)
                {
                    if (ids.Remove(c.Lineage)) commands.Add(new("cut", at, at + c.Length));
                    at += c.Length;
                }
                if (ids.Count != 0)
                {
                    var removable = p.Snapshot();
                    foreach (var id in ids) commands.Add(new TimelinePatch(id, default).Change(removable));
                }
                summary = Text("移除所选时间线对象", "Remove selected timeline items");
                break;
            case "zoom_add":
            case "motion3d_add":
                summary = Text("添加运镜片段", "Add camera movement");
                commands.Add(new(name == "zoom_add" ? "zoom" : "3d", start, end, X: x, Y: y, Amount: Get("scale", 1.4)));
                break;
            case "highlight_add":
                var kind = Option("style", "spotlight");
                if (kind is not ("spotlight" or "blur" or "pixelate")) throw new InvalidDataException("Unsupported mask type.");
                double w = Get("width", 0), h = Get("height", 0);
                if (x < 0 || y < 0 || w <= 0 || h <= 0 || x + w > 1.000001 || y + h > 1.000001)
                    throw new InvalidDataException("Mask outside canvas.");
                summary = Text("为画面添加区域效果", "Apply a mask on the canvas");
                commands.Add(new(kind, start, end, X: x + w / 2, Y: y + h / 2, Width: w, Height: h));
                break;
            case "timeline_add_sticker":
            case "timeline_add_audio":
            case "timeline_add_video":
                string type = name == "timeline_add_sticker" ? "image" : name == "timeline_add_audio" ? "audio" : "video";
                var asset = p.AssetById(args.GetProperty("assetId").GetGuid());
                if (asset is not { InBin: true } || asset.Kind != type) throw new InvalidDataException("Unknown asset for this track.");
                string role = type == "audio" ? Option("kind", "music") : type;
                summary = Text("从当前项目添加素材", "Place media from this project");
                commands.Add(new("asset", start, end, asset.Name, x, y, Get("volume", 1),
                    Style: role, MediaId: asset.Id, Width: Get("width", .38), Opacity: Get("opacity", 1)));
                break;
            case "subtitles_update_text":
                var positions = p.Captions.Select((item, i) => (item, i)).ToDictionary(pair => pair.item.Id);
                var edited = new HashSet<Guid>();
                foreach (var patch in args.GetProperty("cues").EnumerateArray())
                {
                    var id = patch.GetProperty("id").GetGuid();
                    if (!positions.TryGetValue(id, out var pair) || !edited.Add(id)) throw new InvalidDataException("Unknown or duplicate cue.");
                    if (pair.item.Edited) throw new InvalidDataException("Manual caption protected. Exclude it from the request.");
                    var old = pair.item.Text.Split('\n', 2);
                    bool primary = patch.TryGetProperty("text", out var first);
                    bool secondary = patch.TryGetProperty("secondary", out var second);
                    string? a = primary ? first.GetString() : old[0];
                    string? b = secondary ? second.GetString() : old.ElementAtOrDefault(1);
                    if (!primary && !secondary || string.IsNullOrWhiteSpace(a)) throw new InvalidDataException("Missing caption text.");
                    commands.Add(new("correct", Text: string.IsNullOrWhiteSpace(b) ? a : a + "\n" + b, Cue: pair.i + 1));
                }
                summary = Text("校对字幕，保留未修改的语言", "Correct captions and keep unspecified languages");
                break;
            default: throw new InvalidDataException("Unknown proposal tool.");
        }
        var plan = new EditPlan(summary, commands);
        plan.Validate(p);
        return plan;
    }
}
