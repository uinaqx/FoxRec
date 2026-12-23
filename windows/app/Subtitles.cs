using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DogSC;

public static partial class Subtitles
{
    static readonly Regex cueLine = new(@"^\s*(\d{1,6}:[0-5]\d:[0-5]\d[,.]\d{1,3})\s*-->\s*(\d{1,6}:[0-5]\d:[0-5]\d[,.]\d{1,3})(?:\s+.*)?$", RegexOptions.CultureInvariant);
    public static string Timestamp(double seconds)
    {
        long ms = (long)Math.Round(Math.Max(0, seconds) * 1000, MidpointRounding.AwayFromZero);
        return $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00},{ms % 1000:000}";
    }
    public static bool TryTime(string text, out double seconds)
    {
        seconds = 0;
        string[] parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length is < 1 or > 3) return false;
        for (int i = 0; i < parts.Length; ++i)
        {
            if (!double.TryParse(parts[i], i == parts.Length - 1 ? NumberStyles.AllowDecimalPoint : NumberStyles.None,
                CultureInfo.InvariantCulture, out var n) || n < 0 || !double.IsFinite(n) || i > 0 && n >= 60) return false;
            seconds = seconds * 60 + n;
        }
        return seconds < 1e8;
    }
    public static List<Caption> Parse(string text, double length)
    {
        var lines = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        if (lines[0].TrimEnd() == "WEBVTT" || lines[0].StartsWith("WEBVTT ") || lines[0].StartsWith("WEBVTT\\t"))
            return ParseVtt(lines, length);
        var list = new List<Caption>();
        for (int i = 0; i < lines.Length;)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) { i++; continue; }
            if (int.TryParse(lines[i], out _)) i++;
            if (i >= lines.Length) throw FormatError(i);
            var match = cueLine.Match(lines[i]);
            if (!match.Success || !TryTime(match.Groups[1].Value, out double a) || !TryTime(match.Groups[2].Value, out double b) || b <= a)
                throw FormatError(i + 1);
            int start = ++i;
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && !cueLine.IsMatch(lines[i]) &&
                  !(i + 1 < lines.Length && int.TryParse(lines[i], out _) && cueLine.IsMatch(lines[i + 1]) && i > start)) i++;
            string value = string.Join("\n", lines[start..i]).Trim();
            if (value.Length == 0) throw FormatError(start + 1);
            if (a < length) list.Add(new(a, Math.Min(b, length), value));
        }
        if (list.Count == 0) throw new InvalidDataException(L.Text("当前时间线内没有有效字幕。", "No captions fall inside this timeline."));
        return list.OrderBy(c => c.Start).ToList();
    }
    static InvalidDataException FormatError(int line) => new(L.Text($"SRT 第 {line} 行格式错误。", $"Invalid SRT at line {line}."));
    public static string Format(IEnumerable<Caption> captions, bool webVtt = false, string language = "all")
    {
        var sb = new StringBuilder();
        if (webVtt) sb.Append("WEBVTT\r\n\r\n");
        int index = 0;
        string Stamp(double time) => webVtt ? Timestamp(time).Replace(',', '.') : Timestamp(time);
        foreach (var cue in captions.OrderBy(c => c.Start))
        {
            if (cue.End <= cue.Start || string.IsNullOrWhiteSpace(cue.Text)) continue;
            var lines = cue.Text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            string content = string.Join("\r\n", language switch { "main" => lines.Take(1), "translation" => lines.Skip(1), _ => lines.AsEnumerable() });
            if (content.Length == 0) continue;
            if (webVtt) content = content.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            else sb.Append(++index).Append("\r\n");
            sb.Append(Stamp(cue.Start)).Append(" --> ").Append(Stamp(Math.Max(cue.Start + .001, cue.End)))
              .Append("\r\n").Append(content).Append("\r\n\r\n");
        }
        return sb.ToString();
    }
    public static List<Caption> Read(string path, double length)
    {
        if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new InvalidDataException("Subtitle file exceeds 32 MB");
        string text;
        try { text = File.ReadAllText(path, new UTF8Encoding(false, true)); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            text = File.ReadAllText(path, Encoding.GetEncoding("GB18030"));
        }
        return Parse(text, length);
    }

    // Preserve corrections during re-transcription. Pick the overlapping cue
    // rather than relying on SRT numbering, which changes after a ripple edit.
    public static List<Caption> Merge(List<Caption> existing, List<Caption> generated, bool retainUnmatched = false)
    {
        var edited = existing.Where(c => c.Edited).ToList();
        var occupied = new CueIndex(edited.OrderBy(c => c.Start).ToList());
        var accepted = generated.Where(c => !occupied.Overlaps(c)).ToList();
        if (retainUnmatched)
        {
            var additions = new CueIndex(accepted.OrderBy(c => c.Start).ToList());
            edited.AddRange(existing.Where(c => !c.Edited && !additions.Overlaps(c)));
        }
        return edited.Concat(accepted).OrderBy(c => c.Start).ToList();
    }
}
