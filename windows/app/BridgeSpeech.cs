using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed record SpeechEvidence(string Revision, string Language, List<Speech.Segment> Speech, PeakIndex? Peaks)
{
    internal static SpeechEvidence Measure(Project project, string revision, string language, CancellationToken ct)
    {
        PeakIndex? peaks = null;
        var segments = DogSC.Speech.Analyze(project, "speech", language, ct, p => peaks = p);
        return new(revision, language, segments, peaks);
    }
}

internal sealed class BridgeTranscript
{
    // Keep original spacing for a range of words without cutting a grapheme
    // cluster. Report interpolated token times separately from CTC onsets.
    sealed record Word(int i, double s, double e, string t, string timing, bool breakBefore, bool spaceBefore);
    readonly List<Word> words = [];
    readonly Dictionary<string, List<object>> sections = new();
    readonly double from, to;
    internal bool ShowWords { get; }
    internal SpeechEvidence Evidence { get; }
    readonly string initial;

    internal BridgeTranscript(BridgeRequest job, Project project, SpeechEvidence evidence)
    {
        Evidence = evidence;
        from = job.From; to = job.To;
        bool edits = job.Name == "audio_analyze_edits";
        ShowWords = !edits || job.Include("includeWords");
        initial = edits ? "pauses" : "words";
        var phrases = sections["phrases"] = [];
        var speech = evidence.Speech;
        // Exclude text straddling a requested window boundary. Waveform and
        // cut suggestions are trimmed independently to the approved interval.
        foreach (var part in speech)
        {
            if (part.Start < from || Math.Min(part.End, project.Length) > to ||
                part.Start >= to || string.IsNullOrWhiteSpace(part.Text)) continue;
            int first = words.Count + 1;
            double end = Math.Min(part.End, to);
            if (end <= part.Start) continue;
            if (ShowWords) AppendWords(part, end);
            phrases.Add(new { s = part.Start, e = end, t = part.Text,
                from = ShowWords ? (int?)first : null, to = ShowWords ? (int?)words.Count : null });
        }
        if (ShowWords) sections["words"] = [..words];
        if (!edits) return;
        var pauses = sections["pauses"] = [];
        var joins = sections["joins"] = [];
        var repeats = sections["repeats"] = [];
        double? Db(double a, double b)
        {
            if (evidence.Peaks is not { } data) return null;
            double peak = data.Peak(Math.Max(a, from), Math.Min(b, to));
            return Math.Round(20 * Math.Log10(Math.Max(peak, .00001)), 1);
        }
        double threshold = to - from <= 30 ? .12 : .18;
        double head = 0;
        int index = 0, cursor = 0;
        double[] boundaries = new double[project.Clips.Count];
        for (int i = 1; i < boundaries.Length; i++)
        {
            double at = boundaries[i] = boundaries[i - 1] + project.Clips[i - 1].Length;
            if (at < from || at >= to) continue;
            joins.Add(new { time = at, left = project.Clips[i - 1].Lineage, right = project.Clips[i].Lineage,
                beforeDbFS = Db(at - .05, at), afterDbFS = Db(at, at + .05) });
        }
        void Gap(double start, double end)
        {
            double a = Math.Max(start, from), b = Math.Min(end, to);
            if (b - a < threshold) return;
            while (cursor + 1 < boundaries.Length && boundaries[cursor + 1] <= a) cursor++;
            var peakDbFS = Db(a, b);
            double left = start <= 0 ? a : a + .18, right = end >= project.Length ? b : b - .15;
            var candidate = right - left >= .05 && peakDbFS is < -24 &&
                (cursor + 1 == boundaries.Length || right <= boundaries[cursor + 1]) &&
                !project.Captions.Any(c => c.Edited && c.Start < right && c.End > left);
            pauses.Add(new { id = ++index, start = a, end = b, duration = b - a, peakDbFS, clip = project.Clips[cursor].Lineage,
                cut = candidate ? new { start = left, end = right } : null });
        }
        static string Normalize(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        Speech.Segment? last = null;
        foreach (var part in speech)
        {
            Gap(head, part.Start);
            head = Math.Max(head, part.End);
            if (last != null && last.Start >= from && part.End <= to && part.Start - last.End is >= 0 and <= 2 &&
                Normalize(part.Text) is { Length: >= 3 } normalized && Normalize(last.Text) == normalized)
                repeats.Add(new { start = last.Start, end = last.End, next = part.Start, text = last.Text });
            last = part;
        }
        Gap(head, project.Length);
        if (job.Include("includeWaveform") && evidence.Peaks != null)
        {
            var waveform = sections["waveform"] = [];
            double step = to - from <= 30 ? .02 : .1;
            for (int i = 0; from + i * step < to; i++)
            {
                double start = from + i * step, end = Math.Min(to, from + (i + 1) * step);
                waveform.Add(new { start, end, peakDbFS = Db(start, end) });
            }
        }
    }

    void AppendWords(Speech.Segment segment, double end)
    {
        var text = segment.Text;
        int[] indices = StringInfo.ParseCombiningCharacters(text);
        var starts = new List<int>();
        static bool Wide(char c) => c is >= '\u2E80' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF' or >= '\uF900' and <= '\uFAFF';
        foreach (var i in indices)
        {
            if (char.IsWhiteSpace(text[i])) continue;
            if (starts.Count == 0 || char.IsWhiteSpace(text[i - 1]) || Wide(text[i]) ||
                Wide(text[i - 1]) && char.IsLetterOrDigit(text[i])) starts.Add(i);
        }
        if (starts.Count == 0) return;
        var times = segment.TokenTimes;
        bool measured = times?.Length == text.Length && times.Length > 0 &&
            times[0] >= 0 && segment.Start + times[^1] < end && times.All(double.IsFinite) &&
            Enumerable.Range(1, times.Length - 1).All(i => times[i] > times[i - 1]);
        double At(int offset) => offset == text.Length ? end :
            segment.Start + (measured ? times![offset] : (end - segment.Start) * offset / text.Length);
        for (int i = 0; i < starts.Count; ++i)
        {
            int begin = starts[i], stop = i + 1 < starts.Count ? starts[i + 1] : text.Length;
            double a = At(begin), b = At(stop);
            if (words.Count >= 1_000_000) throw new InvalidDataException("Please analyze a shorter range.");
            bool split = i == 0 && words.Count > 0 && a - words[^1].e >= .5;
            bool space = begin > 0 && char.IsWhiteSpace(text[begin - 1]) ||
                i == 0 && words.Count > 0 && char.IsAsciiLetterOrDigit(text[begin]) && char.IsAsciiLetterOrDigit(words[^1].t[^1]);
            words.Add(new(words.Count + 1, a, b, text[begin..stop].TrimEnd(), measured ? "ctc" : "estimated", split, space));
        }
    }

    internal string Page(string id, string revision, JsonElement args)
    {
        string section = args.TryGetProperty("section", out var key) ? key.GetString()! : initial;
        if (!sections.TryGetValue(section, out var entries)) throw new InvalidDataException("Section was not requested or unavailable.");
        int first = args.TryGetProperty("offset", out var start) ? start.GetInt32() : 0;
        int count = args.TryGetProperty("limit", out var size) ? size.GetInt32() : 100;
        for (int n = Math.Min(count, Math.Max(0, entries.Count - first)); ; n /= 2)
        {
            var result = JsonSerializer.Serialize(new { status = "ready", requestId = id, analysisId = id, revision, from, to,
                section, available = sections.Keys, offset = first, total = entries.Count, items = entries.Skip(first).Take(n),
                nextOffset = first + n < entries.Count ? (int?)(first + n) : null });
            if (LocalBridge.Fits(result)) return result;
            if (n <= 1) throw new InvalidDataException("Entry exceeds the message limit.");
        }
    }

    internal double Anchor(int number, double localTime)
    {
        if (!ShowWords || number < 1 || number > words.Count || localTime < 0 || words[number - 1].s < localTime)
            throw new InvalidDataException("Invalid spoken word anchor.");
        return words[number - 1].s - localTime;
    }

    internal object[] Captions(JsonElement cues)
    {
        int previous = 0;
        var output = new List<(double Start, double End, string Primary, string Secondary, bool Hold)>();
        foreach (var cue in cues.EnumerateArray())
        {
            int a = cue.GetProperty("from").GetInt32(), b = cue.GetProperty("to").GetInt32();
            if (a <= previous || b < a || b > words.Count) throw new InvalidDataException("Check inclusive word ranges.");
            previous = b;
            var line = new StringBuilder();
            for (int i = a - 1; i < b; i++)
            {
                if (i != a - 1 && words[i].breakBefore) throw new InvalidDataException("Start a new caption at each breakBefore.");
                if (line.Length != 0 && words[i].spaceBefore) line.Append(' ');
                line.Append(words[i].t);
            }
            double start = cue.TryGetProperty("start", out var delay) ? delay.GetDouble() : words[a - 1].s;
            bool explicitEnd = cue.TryGetProperty("end", out var stop);
            double end = explicitEnd ? stop.GetDouble() : words[b - 1].e;
            if (start < words[a - 1].s || start >= words[b - 1].e || end > to || end <= start)
                throw new InvalidDataException("Caption is outside its speech range.");
            string primary = cue.TryGetProperty("text", out var text) ? text.GetString()! : Subtitles.CleanLine(line.ToString());
            string secondary = cue.TryGetProperty("secondary", out var second) ? second.GetString()! : "";
            output.Add((start, end, primary, secondary, !explicitEnd && cue.TryGetProperty("holdToNext", out var hold) && hold.GetBoolean()));
        }
        return output.Select((entry, i) => (object)new { start = entry.Start,
            end = entry.Hold && i + 1 < output.Count ? output[i + 1].Start : entry.End,
            text = entry.Primary, secondary = entry.Secondary }).ToArray();
    }
}
