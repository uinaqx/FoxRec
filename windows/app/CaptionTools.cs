using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace DogSC;

// The prefix maximum also covers unsynchronised imported captions that overlap
// their neighbours. Cue lists are sorted by start on every structural edit.
internal sealed class CueIndex
{
    readonly List<Caption> cues;
    readonly double[] ends;
    internal CueIndex(List<Caption> sorted)
    {
        cues = sorted;
        ends = new double[cues.Count];
        for (int i = 0; i < ends.Length; i++) ends[i] = Math.Max(i == 0 ? 0 : ends[i - 1], cues[i].End);
    }
    internal int FirstPossible(double at)
    {
        int a = 0, b = ends.Length;
        while (a < b)
        {
            int mid = a + (b - a) / 2;
            if (ends[mid] <= at) a = mid + 1;
            else b = mid;
        }
        return a;
    }
    internal bool Overlaps(Caption c)
    {
        int i = FirstPossible(c.Start);
        return i < cues.Count && cues[i].Start < c.End;
    }
}

public static partial class Subtitles
{
    static readonly Regex vttTimes = new(@"^\s*((?:\d{1,6}:)?[0-5]\d:[0-5]\d\.\d{3})\s+-->\s+((?:\d{1,6}:)?[0-5]\d:[0-5]\d\.\d{3})(?:\s+.*)?$");
    static readonly Regex vttTag = new(@"</?(?:[biucvq]|ruby|rt|lang)(?:[. \t][^<>\r\n]*)?>|<(?:\d+:)?\d\d:\d\d\.\d{3}>", RegexOptions.CultureInvariant);
    static List<Caption> ParseVtt(string[] lines, double length)
    {
        var result = new List<Caption>();
        int i = 1;
        while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && !lines[i].Contains("-->")) i++;
        while (i < lines.Length)
        {
            while (i < lines.Length && string.IsNullOrWhiteSpace(lines[i])) i++;
            if (i >= lines.Length) break;
            if (lines[i] is "NOTE" or "STYLE" or "REGION" || lines[i].StartsWith("NOTE ") || lines[i].StartsWith("NOTE\t"))
            {
                while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i])) i++;
                continue;
            }
            if (!lines[i].Contains("-->")) i++; // optional cue identifier
            var times = vttTimes.Match(i < lines.Length ? lines[i] : "");
            if (!times.Success || !TryTime(times.Groups[1].Value, out double a) || !TryTime(times.Groups[2].Value, out double b) || b <= a)
                throw new InvalidDataException(L.Text($"WebVTT 第 {i + 1} 行时间无效。", $"Invalid WebVTT time on line {i + 1}."));
            int start = ++i;
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i])) i++;
            string text = WebUtility.HtmlDecode(vttTag.Replace(string.Join("\n", lines[start..i]), "")).Trim();
            if (text.Length > 0 && a < length) result.Add(new(a, Math.Min(b, length), text));
        }
        if (result.Count == 0) throw new InvalidDataException(L.Text("当前时间线内没有有效字幕。", "No captions fall inside this timeline."));
        return result.OrderBy(c => c.Start).ToList();
    }

    static readonly Regex commas = new(@"(?<![0-9])[，,]|,(?![0-9])|，(?![0-9]{3}(?![0-9]))");
    static readonly Regex ending = new(@"[。！？!?；;：:…\.]+\s*$", RegexOptions.RightToLeft);
    static readonly Regex fillers = new(@"^[啊呃嗯哦噢唉诶欸]+|[啊呃嗯哦噢唉诶欸]+$", RegexOptions.NonBacktracking);
    static readonly Regex spaces = new(@"\s+");
    internal static string CleanLine(string line)
    {
        string trimmed = ending.Replace(commas.Replace(line, " "), "").Trim();
        string normalized = spaces.Replace(fillers.Replace(trimmed, " "), " ").Trim();
        return string.Join(" ", normalized.Split(' ').Where(token => token.Any(c => !"啊呃嗯哦噢唉诶欸".Contains(c))));
    }

    internal static List<Caption> AlignToSpeech(List<Caption> cues, List<Speech.Segment> speech)
    {
        // Trim only a short quiet lead/tail within the cue, with padding for
        // consonants. Never move dialogue into an adjacent edit or fill silence.
        var result = new List<Caption>(cues.Count);
        int index = 0;
        foreach (var cue in cues)
        {
            while (index < speech.Count && speech[index].End <= cue.Start) index++;
            var next = cue;
            if (index < speech.Count && speech[index].Start < cue.End)
            {
                int last = index;
                while (last + 1 < speech.Count && speech[last + 1].Start < cue.End) last++;
                double lead = speech[index].Start - .07 - cue.Start;
                double tail = cue.End - speech[last].End - .10;
                double a = lead is >= .04 and <= .52 ? cue.Start + lead : cue.Start;
                double b = tail is >= .04 and <= .52 ? cue.End - tail : cue.End;
                if (b - a >= .28 && (a != cue.Start || b != cue.End)) next = cue with { Start = a, End = b, Edited = true };
            }
            result.Add(next);
        }
        return result;
    }

    // A replacement never promotes a translation to primary or silently drops
    // a whole cue. Explicit deletion stays a separate timeline operation.
    internal static Caption Revise(Caption cue, Func<string,string> edit, string language = "all")
    {
        string[] lines = cue.Text.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i == 0 && language == "translation" || i > 0 && language == "main") continue;
            string changed = edit(lines[i]);
            if (changed == lines[i]) continue;
            string next = changed.Trim();
            if (i == 0 && next.Length == 0) return cue;
            lines[i] = next;
        }
        string output = string.Join("\n", lines.Where(t => t.Length > 0));
        return output == cue.Text ? cue : cue with { Text = output, Edited = true };
    }
}
