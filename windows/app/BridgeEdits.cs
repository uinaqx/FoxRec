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
        if (args.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected an arguments object.");
        var schema = spec.GetProperty("inputSchema");
        foreach (var key in schema.GetProperty("required").EnumerateArray())
            if (!args.TryGetProperty(key.GetString()!, out _)) throw new InvalidDataException("Missing " + key.GetString());
        foreach (var param in args.EnumerateObject())
            if (!schema.GetProperty("properties").TryGetProperty(param.Name, out _))
                throw new InvalidDataException("Unexpected tool argument. Use only the fields in tools/list.");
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
            case "timeline_insert_black":
                summary = Text("在主轨插入黑场", "Insert black on the main track");
                commands.Add(new("solid", start, Amount: Get("duration", 2), Accent: "#000000"));
                break;
            case "timeline_cut":
                summary = Text("剪掉所列范围并合拢主轨", "Cut these intervals and close the gaps");
                foreach (var r in args.GetProperty("ranges").EnumerateArray())
                    commands.Add(new("cut", r.GetProperty("start").GetDouble(), r.GetProperty("end").GetDouble()));
                break;
            case "timeline_remove":
                var ids = Selection(args.GetProperty("ids"));
                double at = 0;
                foreach (var c in p.Clips)
                {
                    if (ids.Remove(c.Lineage)) commands.Add(new("cut", at, at + c.Length));
                    at += c.Length;
                }
                if (ids.Count != 0) throw new InvalidDataException("Missing primary clip.");
                summary = Text("移除所选主片段", "Remove selected main clips");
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
