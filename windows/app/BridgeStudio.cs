using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using static DogSC.L;

namespace DogSC;

// These actions are constructed locally after schema validation. They are
// never deserialized as executable commands from external assistant output.
internal sealed record ProjectOption(string Key, double Value, string? Ratio = null)
{
    public void Apply(Project p)
    {
        bool on = Value == 1;
        switch (Key)
        {
            case "ratio": p.Ratio = Ratio!; break;
            case "normalizeVoice": p.NormalizeVoice = on; break;
            case "duckMusic": p.DuckMusic = on; break;
            case "captions": p.CaptionStyle.Visible = on; break;
            case "showTranslation": case "showsSecondary": p.CaptionStyle.ShowTranslation = on; break;
            case "backgroundOpacity": p.CaptionStyle.Backdrop = Value; break;
            case "bottomMargin":
                p.CaptionStyle.BottomAligned = true;
                p.CaptionStyle.Y = 1 - Value;
                break;
            case "fontScale": p.CaptionStyle.Scale = Value / .046; break;
            default: throw new InvalidDataException("Unknown project setting");
        }
    }
}

internal static partial class BridgeCatalog
{
    static IEnumerable<JsonElement> StudioTools()
    {
        object Choice(params string[] keys) => new { type = "string", @enum = keys };
        object Range(double minimum, double maximum) => new { type = "number", minimum, maximum };
        var flag = new { type = "boolean" };
        var time = new { type = "number", minimum = 0 };
        const string edit = " The user must review and approve. Use the current revision.";
        yield return Spec("app_help", "Read local Windows instructions for recording, captions, speech edits and motion graphics.",
            new { topic = Choice("使用说明", "口播剪辑", "字幕", "动效包装", "guide", "speech", "captions", "motion") });
        yield return Spec("template_read", "Browse packaged layouts. Pass a returned templatePath as path to inspect its defaults. Only bundled templates are available.",
            new { path = StringSchema, includeSource = flag });
        yield return Spec("pointer_events", "Recorded clicks and optional moves on the edited timeline. Requires separate cursor sharing. Times are in seconds. Coordinates are normalized in the recording.",
            new { from = time, to = time, offset = Offset, limit = Limit, revision = StringSchema,
                kinds = new { type = "array", minItems = 1, maxItems = 2, uniqueItems = true, items = Choice("click", "move") } });
        var gain = Range(0, 2);
        var position = Range(0, 1);
        var patch = new
        {
            type = "object", minProperties = 1, additionalProperties = false,
            properties = new
            {
                source = new { type = "object", minProperties = 1, additionalProperties = false,
                    properties = new { start = time, end = time, speed = Range(.25, 100) } },
                micMuted = flag, micVolume = gain, systemMuted = flag, systemVolume = gain,
                start = time, end = time, x = position, y = position, width = Range(.01, 1), height = Range(.01, 1),
                opacity = position, volume = gain, muted = flag, fadeIn = time, fadeOut = time,
                cameraMode = Choice("pictureInPicture", "videoInFront"), maskShape = Choice("矩形", "圆角矩形", "圆形"),
                maskCornerRadius = Range(0, .5), scale = Range(1, 6), enterDuration = Range(0, 3), exitDuration = Range(0, 3),
                hideIdle = flag, clicks = flag, cameraHidden = flag, cameraMirror = flag, shadow = flag
            }
        };
        yield return Spec("timeline_update", "Patch timeline_inspect IDs. Main clips use source {start,end,speed} and mic/system levels. Existing layers and automatic captions use output times before main changes. Position keys are preserved. Motion uses x,y,scale and transition durations." + edit,
            new { revision = StringSchema, changes = new { type = "array", minItems = 1, maxItems = 2000,
                items = new { type = "object", additionalProperties = false, required = new[] { "id", "patch" },
                    properties = new { id = StringSchema, patch } } } }, "revision", "changes");
        yield return Spec("settings_set", "Patch project-only presentation and mixing settings. Each field can be reviewed separately." + edit,
            new { revision = StringSchema, patch = new { type = "object", additionalProperties = false, minProperties = 1,
                properties = new { ratio = Choice("Source", "16:9", "9:16", "4:3", "3:4", "1:1", "4:5", "21:9", "2.39:1", "1:2.39"),
                    captions = flag, showTranslation = flag, normalizeVoice = flag, duckMusic = flag } } }, "revision", "patch");
        yield return Spec("subtitles_style", "Adjust subtitle style. fontScale and bottomMargin are fractions. Setting a margin anchors legacy captions to the bottom. Other styling is retained." + edit,
            new { revision = StringSchema, fontScale = Range(.0138, .115), bottomMargin = Range(.01, .95),
                backgroundOpacity = Range(0, 1), showsSecondary = flag }, "revision");
        yield return Spec("subtitles_set", "Replace automatic captions as one reviewed operation. Preserve manually edited cues. Supply non-overlapping cues in order. Each ID, when present, must belong to this project." + edit,
            new { revision = StringSchema, cues = new { type = "array", minItems = 1, items = new
            {
                type = "object", properties = new { id = StringSchema, start = time, end = time, text = StringSchema, secondary = StringSchema },
                required = new[] { "start", "end", "text" }, additionalProperties = false
            } } }, "revision", "cues");
        yield return Spec("html_create", "Choose a packaged templatePath with text fields, or supply complete HTML with a dogsc-duration meta tag. Specify start or a transcript speechAnchor. Main inserts a clip. Inline HTML and main placement request separate review via review_result." + edit,
            new { revision = StringSchema, name = StringSchema, templatePath = StringSchema, html = StringSchema, placement = Choice("overlay", "main"),
                start = time, duration = Range(.4, 20), subtitle = StringSchema, badge = StringSchema, accent = StringSchema,
                speechAnchor = new { type = "object", additionalProperties = false, required = new[] { "analysisId", "word" },
                    properties = new { analysisId = StringSchema, word = new { type = "integer", minimum = 1 }, localTime = time } } },
            "revision", "name");
        yield return Spec("sound_create", "Synthesize a 48 kHz stereo sound asset from timed events. Optional start places it on the timeline. Relative times in seconds, pitch in Hz, pan -1 left to 1 right. Limit 60 s including a 50 ms tail." + edit,
            new { revision = StringSchema, name = StringSchema, start = time, volume = Range(0, 1.5),
                events = new { type = "array", minItems = 1, maxItems = 256, items = new
                {
                    type = "object", additionalProperties = false, required = new[] { "type" }, properties = new
                    {
                        type = Choice(SoundSynth.Styles.Select(x => x.Key).ToArray()), at = Range(0, 60), duration = Range(.01, 60),
                        pitch = Range(20, 20000), pan = Range(-1, 1), volume = Range(0, 1.5)
                    }
                } } }, "revision", "name", "events");
    }

    static string Help(JsonElement args)
    {
        string topic = args.TryGetProperty("topic", out var key) ? key.GetString()! : English ? "guide" : "使用说明";
        bool english = topic is "guide" or "speech" or "motion" or "captions";
        string instructions = topic switch
        {
            "字幕" => "打开字幕栏，在本机识别或导入 SRT。读取字幕用 subtitles_get，按编号校对用 subtitles_update_text。全篇重新切句用 subtitles_set，保留手动修订。用 subtitles_style 调整显示。",
            "captions" => "Open Captions to transcribe locally or import SRT. Page with subtitles_get. Use subtitles_update_text for corrections or subtitles_set for a new sequence. Manual cues are protected. Adjust visibility and appearance with subtitles_style.",
            "口播剪辑" => "按 Ctrl+K 打开本机口播剪辑，选语言与停顿阈值，复核后应用。用 timeline_cut 提议剪掉选定的时间区间。剪辑后重新读取时间线，以新的版本号继续。按 Ctrl+Z 撤销。",
            "speech" => "Press Ctrl+K to choose the local speech language and pause threshold. Review before applying. Use timeline_cut to suggest output time ranges. Read the new revision before the next edit. Undo with Ctrl+Z.",
            "动效包装" => "在素材库中选择动效模板。用 template_read 查看模板编号，html_create 生成带标题的可编辑动效，sound_create 合成分层立体声音效。点击画布文字可继续修改。",
            "motion" => "Choose a motion template in Media. Browse template_read, create a title with html_create and layer effects with sound_create. Click the rendered text to continue editing.",
            "guide" => "Choose the display, window, region or camera from the recorder. Ctrl+Alt+M marks a moment, Ctrl+Alt+P pauses, Ctrl+Alt+S stops. Open Edit from the preview card. Use S to split, Q/W to trim, Ctrl+E to export and F1 for a tour.",
            _ => "从浮条选择显示器、窗口、区域或摄像头。Ctrl+Alt+M 打标，Ctrl+Alt+P 暂停，Ctrl+Alt+S 结束。点击预览卡进入编辑，S 分割，Q 或 W 修剪，Ctrl+E 导出，F1 打开引导。"
        };
        return JsonSerializer.Serialize(new { topic, instructions, topics = english
            ? new[] { "guide", "speech", "captions", "motion" } : new[] { "使用说明", "口播剪辑", "字幕", "动效包装" } });
    }

    static string Templates(JsonElement args)
    {
        var cards = MotionTemplate.All(English);
        if (!args.TryGetProperty("path", out var path))
            return JsonSerializer.Serialize(new { templates = cards.Select(c => new { templatePath = c.Key, name = c.Name,
                detail = c.Detail, duration = c.Duration }) });
        var card = cards.FirstOrDefault(c => c.Key == path.GetString()) ?? throw new InvalidDataException("Use a packaged template ID.");
        var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(MotionScore.Script(card.Source, "dogsc-params")!);
        return JsonSerializer.Serialize(new { templatePath = card.Key, name = card.Name, detail = card.Detail,
            duration = card.Duration, fields, cameraSlot = MotionScore.Script(card.Source, "dogsc-camera-slot") != null,
            soundCues = MotionScore.Script(card.Source, "dogsc-sound") != null,
            source = args.TryGetProperty("includeSource", out var include) && include.GetBoolean() ? card.Source : null });
    }

    static Proposal Setting(JsonProperty change)
    {
        string label = change.Name switch
        {
            "ratio" => Text("画布比例", "Aspect ratio"),
            "captions" => Text("显示并导出字幕", "Show and burn in"),
            "showTranslation" or "showsSecondary" => Text("显示第二语言", "Show translation"),
            "normalizeVoice" => Text("人声响度自适应", "Normalize voice"),
            "duckMusic" => Text("人声压低背景", "Duck background"),
            "fontScale" => Text("字幕大小", "Caption size"),
            "bottomMargin" => Text("字幕离底部", "Bottom margin"),
            "backgroundOpacity" => Text("字幕底色深度", "Caption backdrop"),
            _ => throw new InvalidDataException("Unknown setting.")
        };
        JsonElement item = change.Value;
        var value = item.ValueKind == JsonValueKind.String ? new ProjectOption(change.Name, 0, item.GetString()) :
            new ProjectOption(change.Name, item.ValueKind == JsonValueKind.Number ? item.GetDouble() : item.GetBoolean() ? 1 : 0);
        var display = value.Ratio ?? (item.ValueKind == JsonValueKind.Number ? $"{value.Value:P2}" :
            value.Value == 1 ? Text("开启", "On") : Text("关闭", "Off"));
        return new Proposal("setting", Text: label + " → " + display) { Option = value };
    }

    static Proposal Sound(JsonElement args)
    {
        static double? NumberAt(JsonElement el, string key) => el.TryGetProperty(key, out var value) ? value.GetDouble() : null;
        var events = args.GetProperty("events").EnumerateArray().Select(e => new SoundEvent(e.GetProperty("type").GetString()!,
            NumberAt(e, "at") ?? 0, NumberAt(e, "duration"), NumberAt(e, "volume") ?? .8,
            NumberAt(e, "pitch"), NumberAt(e, "pan") ?? 0)).ToArray();
        double? start = NumberAt(args, "start");
        var score = new SoundScore(args.GetProperty("name").GetString()!, events, start.HasValue);
        score.Validate();
        if (!start.HasValue && args.TryGetProperty("volume", out _)) throw new InvalidDataException("Layer volume requires a start time.");
        string details = Text($"{score.Name} · {events.Length} 层 · {score.Duration:0.00} 秒", $"{score.Name} · {events.Length} layers · {score.Duration:0.00} s");
        return new Proposal("score", start ?? 0, (start + score.Duration) ?? 0, details, Amount: NumberAt(args, "volume") ?? .7)
            { Score = score };
    }

    static Proposal ReplaceCaptions(JsonElement cues, Project p)
    {
        double length = p.Length;
        var existing = p.Captions.ToDictionary(c => c.Id);
        var kept = p.Captions.Where(c => c.Edited).ToDictionary(c => c.Id);
        var items = new List<Caption>();
        var ids = new HashSet<Guid>();
        foreach (var input in cues.EnumerateArray())
        {
            double start = input.GetProperty("start").GetDouble(), end = input.GetProperty("end").GetDouble();
            string primary = input.GetProperty("text").GetString()!;
            string? second = input.TryGetProperty("secondary", out var other) ? other.GetString() : null;
            string text = string.IsNullOrWhiteSpace(second) ? primary : primary + "\n" + second;
            if (end - start < .01 || end > length || string.IsNullOrWhiteSpace(primary) || text.Length > 5000 ||
                items.Count > 0 && start < items[^1].End)
                throw new InvalidDataException("Check caption text, ordering and time range.");
            var c = new Caption(start, end, text);
            if (input.TryGetProperty("id", out var key))
            {
                if (!key.TryGetGuid(out var id) || !ids.Add(id) || !existing.TryGetValue(id, out var old))
                    throw new InvalidDataException("Unknown or duplicate cue ID.");
                c = c with { Id = id, Edited = old.Edited };
                if (old.Edited && c != old) throw new InvalidDataException("Manual caption protected.");
                kept.Remove(id);
            }
            items.Add(c);
        }
        items.AddRange(kept.Values);
        items.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (int i = 1; i < items.Count; ++i)
            if (items[i].Start < items[i - 1].End) throw new InvalidDataException("Manual caption overlaps the new sequence.");
        int manual = items.Count(c => c.Edited);
        return new Proposal("captionList", Text: Text($"整组更新为 {items.Count} 条字幕，保留 {manual} 条人工修订。",
            $"Replace the sequence with {items.Count} cues, keeping {manual} manual edits.")) { Captions = items.ToArray() };
    }
}
