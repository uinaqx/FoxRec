using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DogSC;

public static partial class Subtitles
{
    static bool IsWide(char c) => c is >= '\u2E80' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF' or >= '\uF900' and <= '\uFAFF';
    static bool IsPause(char c) => "。！？；：、，,.!?;:…".Contains(c);
    static int DisplayWidth(string text) => text.EnumerateRunes().Sum(r => r.IsAscii ? 1 : 2);
    internal static bool NeedsReview(Caption cue) => cue.Text.Split('\n').Any(line => DisplayWidth(line) > 50) ||
        cue.End - cue.Start > 6.5;

    // A manual cut uses the playhead fraction as a hint. Prefer nearby clause
    // breaks and whole words, and never split a surrogate or combining sequence.
    static (string First, string Second) SplitLine(string line, double ratio)
    {
        line = line.Trim();
        var at = StringInfo.ParseCombiningCharacters(line);
        int best = -1;
        double rank = double.MaxValue;
        for (int i = 1; i < at.Length; ++i)
        {
            int index = at[i];
            char l = line[index - 1], r = line[index];
            if (char.IsWhiteSpace(r) || IsPause(r)) continue;
            bool pause = IsPause(l) || (char.IsWhiteSpace(l) && index > 1 && IsPause(line[index - 2]));
            // Avoid breaking a decimal, version number, filename or acronym.
            if ((l == '.' || l == ',') && char.IsAsciiLetterOrDigit(r)) continue;
            if (!pause && !char.IsWhiteSpace(l) && !IsWide(l) && !IsWide(r)) continue;
            double score = Math.Abs(i / (double)at.Length - ratio) - (pause ? .16 : 0);
            if (score < rank) { best = index; rank = score; }
        }
        if (best == -1) return (line, line);
        return (line[..best].TrimEnd(), line[best..].TrimStart());
    }

    internal static (Caption First, Caption Second) Divide(Caption cue, double at)
    {
        double ratio = Math.Clamp((at - cue.Start) / (cue.End - cue.Start), 0, 1);
        var parts = cue.Text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => SplitLine(line, ratio)).ToArray();
        return (cue with { End = at, Text = string.Join("\n", parts.Select(p => p.First)), Edited = true },
            cue with { Start = at, Id = Guid.NewGuid(), Text = string.Join("\n", parts.Select(p => p.Second)), Edited = true });
    }

    internal static Caption Join(Caption a, Caption b)
    {
        string[] left = a.Text.ReplaceLineEndings("\n").Split('\n'), right = b.Text.ReplaceLineEndings("\n").Split('\n');
        var lines = new List<string>();
        for (int i = 0; i < Math.Max(left.Length, right.Length); ++i)
        {
            string l = left.ElementAtOrDefault(i)?.Trim() ?? "", r = right.ElementAtOrDefault(i)?.Trim() ?? "";
            bool space = l.Length > 0 && r.Length > 0 && char.IsAscii(l[^1]) && char.IsAscii(r[0]) && !IsPause(r[0]);
            lines.Add(l + (space ? " " : "") + r);
        }
        return a with { Text = string.Join("\n", lines).Trim(), End = Math.Max(a.End, b.End), Edited = true };
    }

    // Zipformer CTC emits a word-start symbol followed by one or more byte
    // pieces. Only use it when every Chinese character has an unambiguous
    // timestamp. Keep mixed text and untimed translations for manual review.
    internal static double[]? MandarinTimes(string text, string[]? tokens, float[]? timestamps)
    {
        if (tokens == null || timestamps == null || tokens.Length != timestamps.Length ||
            text.Length == 0 || !text.All(IsWide)) return null;
        var times = new List<double>();
        for (int i = 0; i < tokens.Length; ++i)
        {
            if (tokens[i]?.StartsWith('▁') != true) continue;
            if (!float.IsFinite(timestamps[i]) || timestamps[i] < 0 ||
                times.Count > 0 && timestamps[i] <= times[^1]) return null;
            times.Add(timestamps[i]);
        }
        return times.Count == text.Length ? times.ToArray() : null;
    }

    internal static IEnumerable<Caption> FromSpeech(Speech.Segment segment, double end)
    {
        string text = segment.Text.Trim();
        bool bilingual = !string.IsNullOrWhiteSpace(segment.English) &&
            !string.Equals(text, segment.English.Trim(), StringComparison.OrdinalIgnoreCase);
        if (bilingual || segment.TokenTimes is not { } times || times.Length != text.Length)
        {
            yield return new(segment.Start, end, bilingual ? text + "\n" + segment.English.Trim() : text);
            yield break;
        }
        int start = 0;
        double from = segment.Start;
        while (text.Length - start > 22)
        {
            int best = -1;
            double score = double.NegativeInfinity;
            for (int pos = start + 7; pos <= Math.Min(start + 22, text.Length - 6); ++pos)
            {
                double cutAt = segment.Start + times[pos];
                if (cutAt - from < .7 || end - cutAt < .7) continue;
                double silence = times[pos] - times[pos - 1];
                if (silence < .23) continue;
                double weight = Math.Min(silence, .7) - .015 * Math.Abs(pos - start - 15);
                if (weight > score) { best = pos; score = weight; }
            }
            if (best < 0) break;
            double to = segment.Start + times[best];
            yield return new(from, to, text[start..best]);
            from = to;
            start = best;
        }
        yield return new(from, end, text[start..]);
    }
}
