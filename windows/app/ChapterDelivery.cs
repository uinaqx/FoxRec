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

internal readonly record struct Chapter(string Title, ExportInterval Range)
{
    // A name can come from an external project. The numeric prefix makes
    // duplicate titles and reserved DOS device names harmless on Windows.
    internal string Stem(int number)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var text = new StringBuilder(number.ToString("D3", CultureInfo.InvariantCulture) + " - ");
        foreach (var rune in Title.EnumerateRunes())
        {
            if (text.Length + rune.Utf16SequenceLength > 86) break;
            if (Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format ||
                rune.IsBmp && invalid.Contains((char)rune.Value)) continue;
            text.Append(rune);
        }
        return text.ToString().TrimEnd(' ', '.');
    }
}

internal static class ChapterDelivery
{
    // Round each boundary once against the *same* edit clock. Rounding each
    // clip length independently can lose or duplicate frames in a long take.
    internal static List<Chapter> Plan(Project p, ExportInterval interval, bool audio, int fps)
    {
        interval.Validate(p);
        if (fps is not (30 or 60)) throw new ArgumentOutOfRangeException(nameof(fps));
        int rate = audio ? 48000 : fps;
        long total = audio ? Math.Max(1, (long)Math.Round(interval.Duration * rate)) : interval.FrameCount(p, fps);
        var points = new SortedDictionary<long, string>();
        foreach (var marker in p.VisibleMarkers())
        {
            if (marker.Time < interval.Start || marker.Time >= interval.End) continue;
            long frame = (long)Math.Round((marker.Time - interval.Start) * rate);
            if (frame >= total) continue;
            string title = marker.Name.ReplaceLineEndings(" ").Trim();
            if (!points.TryAdd(frame, title) && points[frame].Length == 0) points[frame] = title;
        }
        points.TryAdd(0, Text("开场", "Intro"));
        var list = new List<Chapter>();
        foreach (var (frame, name) in points)
        {
            double start = interval.Start + frame / (double)rate;
            if (list.Count > 0)
            {
                var last = list[^1];
                list[^1] = last with { Range = new(last.Range.Start, start) };
            }
            int n = list.Count + 1;
            list.Add(new(name.Length > 0 ? name : Text($"章节 {n}", $"Chapter {n}"), new(start, interval.End)));
        }
        return list;
    }

    internal static void Export(Project p, string destination, ExportInterval interval, int height, int fps, bool audio,
        bool captions, ExportProfile profile, CancellationToken ct, Action<double> progress, Action<string>? status = null)
    {
        ct.ThrowIfCancellationRequested();
        var list = Plan(p, interval, audio, fps);
        if (list.Count < 2)
            throw new InvalidOperationException(Text("请先在导出范围内添加章节标记。", "Add a marker within the export range first."));
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException(Text("章节目录已存在，请更换名称。", "Choose a new folder name for the chapters."));
        Media.ValidateMedia(p, audio, interval);
        var parent = Path.GetDirectoryName(target) ?? throw new IOException("Missing export folder");
        string stage = Path.Combine(parent, ".foxrec-chapters-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var manifest = new List<object>();
            var cues = captions ? p.Captions.OrderBy(c => c.Start).ToArray() : [];
            int firstCue = 0;
            for (int i = 0; i < list.Count; ++i)
            {
                ct.ThrowIfCancellationRequested();
                var chapter = list[i];
                string stem = chapter.Stem(i + 1);
                string filename = stem + (audio ? ".m4a" : ".mp4");
                var range = chapter.Range;
                string prefix = Text($"章节 {i+1}/{list.Count}", $"Chapter {i+1}/{list.Count}");
                status?.Invoke(prefix);
                Media.ExportWithProfile(p, Path.Combine(stage, filename), height, fps, audio, profile, ct, value =>
                    progress(.995 * (range.Start - interval.Start + value * range.Duration) / interval.Duration),
                    range, codec => status?.Invoke(prefix + "  " + codec));
                ct.ThrowIfCancellationRequested();
                string? subs = null;
                while (firstCue < cues.Length && cues[firstCue].End <= range.Start) ++firstCue;
                if (firstCue < cues.Length)
                {
                    var part = new List<Caption>();
                    for (int j = firstCue; j < cues.Length && cues[j].Start < range.End; ++j)
                    {
                        var cue = cues[j];
                        double start = Math.Max(0, cue.Start - range.Start);
                        double end = Math.Min(range.Duration, cue.End - range.Start);
                        if (end - start >= .001) part.Add(cue with { Start = start, End = end });
                    }
                    if (part.Count > 0)
                    {
                        subs = stem + ".srt";
                        File.WriteAllText(Path.Combine(stage, subs), Subtitles.Format(part), new UTF8Encoding(true));
                    }
                }
                manifest.Add(new { index = i + 1, title = chapter.Title, file = filename, subtitles = subs,
                    startSeconds = range.Start, endSeconds = range.End });
            }
            File.WriteAllText(Path.Combine(stage, "chapters.json"), JsonSerializer.Serialize(manifest, Project.Json));
            ct.ThrowIfCancellationRequested();
            // A same-volume rename publishes the set only after the last
            // successful encode. Directory.Move refuses a competing writer.
            Directory.Move(stage, target);
            progress(1);
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                try { Directory.Delete(stage, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
