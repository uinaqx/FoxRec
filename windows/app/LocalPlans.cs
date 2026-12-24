using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using static DogSC.L;

namespace DogSC;

// These commands use only the timeline and transcript. Return a proposal
// even for a single edit, so partial acceptance and undo work exactly as
// they do with assistant-generated plans.
internal static class LocalPlans
{
    internal static EditPlan Repetitions(Project project, bool fillers)
    {
        string Normalize(string s) => string.Concat(s.Split('\n')[0].Where(char.IsLetterOrDigit)).ToLowerInvariant();
        var cues = project.Captions.OrderBy(a => a.Start).ToArray();
        var cuts = new List<Proposal>();
        var marks = project.MarkerTimes().Order().ToArray();
        double removed = 0;
        for (int i = 0; i < cues.Length && cuts.Count < 500; i++)
        {
            var c = cues[i];
            if (c.Edited || c.End - c.Start < .12 || c.End - c.Start > 12) continue;
            string phrase = Normalize(c.Text);
            bool filler = fillers && c.End - c.Start < 1.6 && phrase is "嗯" or "呃" or "额" or "嗯嗯" or "啊" or "呃呃" or "uh" or "um" or "umm" or "uhh";
            bool repeat = phrase.Length >= 3 && i + 1 < cues.Length && cues[i + 1].Start - c.End is >= 0 and <= 1.6 &&
                Normalize(cues[i + 1].Text) == phrase;
            if (!filler && !repeat) continue;
            if (i > 0 && cues[i - 1].End > c.Start || i + 1 < cues.Length && cues[i + 1].Start < c.End ||
                cues.Any(a => a.Edited && a.Start < c.End && c.Start < a.End) ||
                marks.Any(m => c.Start <= m && m < c.End)) continue;
            if (removed + c.End - c.Start >= project.Length - .2) break;
            removed += c.End - c.Start;
            cuts.Add(new("cut", c.Start, c.End, c.Text));
        }
        return new(cuts.Count == 0 ? Text("没有检测到可精简的独立字幕。请先生成字幕。", "No matching cues. Generate captions first if the transcript is empty.") :
            Text($"找到 {cuts.Count} 处可精简的字幕，共 {removed:0.0} 秒。请试听后勾选。", $"Found {cuts.Count} candidates totaling {removed:0.0} s. Listen before applying."), cuts);
    }

    internal static EditPlan Build(Project project, string request, double playhead, (double Start, double End)? range)
    {
        string command = request.Trim();
        if (command.Length is < 1 or > 2800) throw new InvalidDataException("Invalid command");
        var instructions = command.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new List<Proposal>();
        if (instructions.Length == 1 && command.ToLowerInvariant() is "删重复" or "去重" or "重复句" or "remove repeats")
            return Repetitions(project, false);
        if (instructions.Length == 1 && command.ToLowerInvariant() is "精简口头禅" or "精简口播" or "去口头禅" or "remove fillers")
            return Repetitions(project, true);
        double start = range?.Start ?? Math.Clamp(playhead, 0, Math.Max(0, project.Length - .05));
        double end = range?.End ?? Math.Min(project.Length, start + 3);
        foreach (var line in instructions)
        {
            var parsed = Regex.Match(line, @"^([^\s:：]+)[\s:：]*(.*)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            string keyword = parsed.Groups[1].Value.ToLowerInvariant(), argument = parsed.Groups[2].Value.Trim();
            Proposal Card()
            {
                double seconds = 2;
                string color = "#000000";
                foreach (string part in argument.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (part.StartsWith('#')) color = part;
                    else if (!double.TryParse(part.TrimEnd('秒', 's').Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
                        System.Globalization.CultureInfo.InvariantCulture, out seconds))
                        throw new InvalidDataException(Text("可输入「色卡 2 #134A62」。", "Try “solid 2 #134A62”."));
                }
                return new("solid", range?.Start ?? Math.Clamp(playhead, 0, project.Length), Amount: seconds, Accent: color);
            }
            Proposal Graphic(string style)
            {
                var text = argument.Split('|', 4, StringSplitOptions.TrimEntries);
                double stop = range?.End ?? Math.Min(project.Length, start + (style == "countdown" ? 3.5 : style == "presenter" ? 6 : 3));
                return new("graphic", start, stop, text[0], Style: style, Subtitle: text.ElementAtOrDefault(1), Badge: text.ElementAtOrDefault(2),
                    Accent: text.ElementAtOrDefault(3));
            }
            var op = keyword switch
            {
                "黑场" or "色卡" or "black" or "solid" => Card(),
                "步骤" or "step" => Graphic("step"),
                "名条" or "lower" => Graphic("lower"),
                "快捷键" or "keys" => Graphic("keys"),
                "片头" or "chapter" => Graphic("chapter"),
                "提示" or "idea" => Graphic("idea"),
                "数字" or "stat" => Graphic("stat"),
                "引言" or "quote" => Graphic("quote"),
                "讲解人" or "presenter" => Graphic("presenter"),
                "倒数" or "countdown" => Graphic("countdown"),
                "片尾" or "end" => Graphic("end"),
                "文字" or "标题" or "加标题" or "title" => new Proposal("title", start, end, argument),
                "字幕" or "caption" => new Proposal("caption", start, end, argument),
                "标记" or "章节" or "marker" => new Proposal("marker", start, Text: argument),
                "放大" or "缩放" or "zoom" or "3d" or "推进" =>
                    new Proposal(keyword is "3d" or "推进" ? "3d" : "zoom", start, end,
                        Amount: double.TryParse(argument.TrimEnd('x', '×', '倍'), out double scale) ? scale : 1.4),
                "聚光" or "spotlight" => new Proposal("spotlight", start, end),
                "模糊" or "blur" => new Proposal("blur", start, end),
                "马赛克" or "pixelate" => new Proposal("pixelate", start, end),
                "压低背景音" or "duck" => new Proposal("duck"),
                "响度均衡" or "均衡音量" or "level" => new Proposal("level"),
                "配音" or "narrate" => new Proposal("narrate", start, Text: argument),
                "音效" or "sound" => new Proposal("sound", start, Math.Min(project.Length, start + .5),
                    argument.Length == 0 ? "chime" : argument, Amount: 1),
                "剪掉选区" or "cut" when range.HasValue => new Proposal("cut", start, end),
                _ => throw new InvalidDataException(Text("本机指令可用“标题 内容”“标记 名称”“放大 1.5”“马赛克”“删重复”等。每行一条，更多指令请切换到外部助手。",
                    "Use one local command per line, such as title, marker, zoom 1.5, pixelate or remove repeats. For free-form requests select a CLI."))
            };
            result.Add(op);
        }
        var plan = new EditPlan(Text($"建议在当前时间线应用 {result.Count} 项本机编辑。", $"Review {result.Count} local edits."), result);
        plan.Validate(project);
        return plan;
    }
}
