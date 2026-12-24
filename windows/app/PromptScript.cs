using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DogSC;

// Adapted from DogSC StudioPrompterScript (MIT). Positions stay in UTF-16
// so editing, rewrapping, and a manual retake all point into the same draft.
internal sealed class PromptScript
{
    internal sealed record Line(int Offset, string Text, string Spoken);
    internal readonly List<Line> Lines = [];
    public int Position { get; private set; }
    public int Offset => Lines.Count == 0 ? 0 : Lines[Position].Offset;
    public bool OffScript { get; private set; }
    public string Language { get; }
    int consumed;
    string last = "";

    static readonly Regex units = new(
        @"[0-9０-９]+(?:[.,][0-9０-９]+)*(?:[ \t]*[十百千万亿萬億]+)?(?:[ \t]*[%％]|[ \t]+[A-Za-z]+)?|[A-Za-z]+(?:['’-][A-Za-z]+)*",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static string Spoken(string s)
    {
        var key = new StringBuilder();
        foreach (var rune in s.Normalize(NormalizationForm.FormKD).EnumerateRunes())
            if (Rune.IsLetterOrDigit(rune)) key.Append(Rune.ToUpperInvariant(rune));
        return key.ToString();
    }

    public PromptScript(string text, double em, int offset = 0)
    {
        em = Math.Clamp(em, 5, 20);
        var head = text.AsSpan(0, Math.Min(text.Length, 1200));
        int han = 0, letters = 0;
        foreach (char c in head)
            if (c is >= '\u3400' and <= '\u9fff') ++han;
            else if (char.IsAsciiLetter(c)) ++letters;
        Language = han > 0 && han * 4 >= letters ? "zh" : "en";
        // Budget by glyphs, then let WPF fit the actual font to the row.
        // In particular don't break inside a combined accent, emoji, or a
        // number and its unit when the whole token fits on the following line.
        int start = 0, clause = 0, nextWord = 0;
        double used = 0;
        var words = new List<(int Index, int Length)>();
        foreach (var w in units.EnumerateMatches(text)) words.Add((w.Index, w.Length));
        int which = 0;
        void Emit(int end)
        {
            int left = start;
            while (left < end && char.IsWhiteSpace(text[left])) ++left;
            if (end > left)
            {
                string literal = text[left..end].TrimEnd();
                Lines.Add(new(left, literal, Spoken(literal)));
            }
            start = end; clause = 0; used = 0;
        }
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            if (i == start && char.IsWhiteSpace(c)) { start = ++i; continue; }
            if (which < words.Count && words[which].Index == i)
            {
                var word = words[which++];
                nextWord = i + word.Length;
                double width = word.Length * .56;
                if (used > 0 && width <= em && used + width > em) Emit(i);
            }
            int end = i + StringInfo.GetNextTextElementLength(text.AsSpan(i));
            bool unit = i < nextWord;
            bool sentence = !unit && (c is '。' or '！' or '？' or '!' or '?' or ';' or '；' or '…' or '\n' or '\r' ||
                c == '.' && (end == text.Length || char.IsWhiteSpace(text[end])));
            bool comma = !unit && c is '，' or '、' or ',' or '：' or ':';
            double widthEm = char.IsWhiteSpace(c) ? .32 : c <= 127 ? .56 : 1;
            if (used + widthEm > em && !sentence && !comma && i > start)
            {
                int cut = clause > start ? clause : i;
                Emit(cut);
                // A clause can move part of the current line to the next one.
                if (cut < i)
                {
                    i = cut; nextWord = 0;
                    while (which > 0 && words[which - 1].Index >= cut) --which;
                }
                continue;
            }
            used += widthEm; i = end;
            if (sentence)
            {
                while (i < text.Length && "。！？!?….”’」』）)\"".Contains(text[i])) ++i;
                Emit(i);
            }
            else if (comma) clause = i;
        }
        Emit(text.Length);
        Seek(Math.Max(0, Lines.FindLastIndex(line => line.Offset <= offset)));
    }

    public void Seek(int index)
    {
        Position = Math.Clamp(index, 0, Math.Max(0, Lines.Count - 1));
        consumed = last.Length;
        OffScript = false;
    }

    public void Hear(string hypothesis, bool newPhrase)
    {
        if (newPhrase) { consumed = 0; last = ""; OffScript = false; }
        string heard = Spoken(hypothesis);
        if (heard.Length == 0 || last == heard || Lines.Count == 0) return;
        if (heard.Length < last.Length)
        {
            int prefix = Math.Min(4, heard.Length);
            consumed = heard.AsSpan(0, prefix).SequenceEqual(last.AsSpan(0, prefix)) ? Math.Min(heard.Length, consumed) : 0;
        }
        last = heard;
        int start = Math.Max(consumed, heard.Length - 64);
        if (start >= heard.Length) return;
        Match best = default;
        int pick = Position;
        void Try(int index)
        {
            var match = Align(Lines[index].Spoken, heard, start, Math.Abs(Position - index));
            if (match.Rank > best.Rank) { best = match; pick = index; }
        }
        for (int i = Position; i < Math.Min(Position + 5, Lines.Count); ++i) Try(i);
        if (Position > 0) Try(Position - 1);
        if (best.Rank == 0)
        {
            OffScript = Position + 1 < Lines.Count && heard.Length - consumed > Lines[Position].Spoken.Length + 8;
            return;
        }
        OffScript = false;
        Position = Math.Min(pick + (best.Done ? 1 : 0), Lines.Count - 1);
        consumed = best.Done ? best.End : Math.Max(consumed, best.Start);
        while (Position + 1 < Lines.Count && Lines[Position].Spoken.Length == 0) ++Position;
    }

    readonly record struct Match(int Rank, int Start, int End, bool Done);
    readonly record struct Cell(int Score, int Hits, int Start);
    static Match Align(string cue, string heard, int start, int distance)
    {
        bool cjk = cue.Any(c => c > 127);
        int need = distance == 0 ? Math.Min(cue.Length, cjk ? 4 : 7) : !cjk ? 8 : distance == 1 ? 4 : 5;
        if (need < 1 || cue.Length < need || heard.Length - start < need) return default;
        Match best = default;
        var prior = new Cell[cue.Length + 1];
        var row = new Cell[prior.Length];
        // Local alignment. Only the most recent speech can finish a line.
        for (int i = start; i < heard.Length; ++i)
        {
            int lag = heard.Length - i - 1;
            for (int j = 0; j < cue.Length; ++j)
            {
                bool same = cue[j] == heard[i];
                var prev = prior[j];
                var here = new Cell(prev.Score + (same ? 3 : -2), prev.Hits + (same ? 1 : 0), prev.Score == 0 ? i : prev.Start);
                if (lag <= 2 && here.Hits >= need && here.Score >= need * 2 && 3 * here.Hits >= 2 * (i + 1 - here.Start))
                {
                    bool done = j + 1 == cue.Length;
                    int rank = here.Score - lag * 3 + (done ? 1 : 0);
                    if (rank > best.Rank) best = new(rank, here.Start, i + 1, done);
                }
                var gap = prior[j + 1].Score > row[j].Score ? prior[j + 1] : row[j];
                if (gap.Score - 2 > here.Score) here = gap with { Score = gap.Score - 2 };
                row[j + 1] = here.Score > 0 ? here : default;
            }
            (row, prior) = (prior, row);
        }
        return best;
    }
}
