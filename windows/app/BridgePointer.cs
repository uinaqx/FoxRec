using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DogSC;

public sealed partial class PointerTrack
{
    internal IEnumerable<(CursorSample Point, bool Click)> Events(double from, double to, bool click, bool move)
    {
        double before = Math.BitDecrement(from);
        if (!move)
        {
            // The default query need not scan an hour of motion samples.
            for (int i = Before(clicks, before, t => t) + 1; i < clicks.Count && clicks[i] < to; i++)
            {
                int j = Before(points, clicks[i], p => p.T);
                if (j >= 0 && points[j].Visible) yield return (points[j], true);
            }
            yield break;
        }
        for (int i = Before(points, before, p => p.T) + 1; i < points.Count && points[i].T < to; i++)
        {
            var point = points[i];
            if (!point.Visible) continue;
            var prior = i == 0 ? default : points[i - 1];
            bool pressed = (point.Buttons & ~prior.Buttons) != 0;
            if (pressed)
            {
                if (click) yield return (point, true);
            }
            else if (prior.Visible && Math.Abs(point.X - prior.X) + Math.Abs(point.Y - prior.Y) > .001)
                yield return (point, false);
        }
    }
}

internal static partial class BridgeCatalog
{
    readonly record struct PointerWindow(string Folder, double TimelineStart, double Origin, double Speed,
        double From, double To);

    internal static Task<string> Pointers(Project project, string revision, JsonElement args)
    {
        if (args.TryGetProperty("revision", out var old) && old.GetString() != revision)
            throw new InvalidDataException("Timeline changed. Restart at offset zero.");
        bool click = true, move = false;
        if (args.TryGetProperty("kinds", out var kinds))
        {
            click = kinds.EnumerateArray().Any(k => k.ValueEquals("click"));
            move = kinds.EnumerateArray().Any(k => k.ValueEquals("move"));
        }
        double from = args.TryGetProperty("from", out var first) ? first.GetDouble() : 0;
        double to = args.TryGetProperty("to", out var last) ? last.GetDouble() : project.Length;
        if (to <= from) throw new InvalidDataException("Expected a positive time range.");
        double start = 0;
        var spans = new List<PointerWindow>();
        foreach (var c in project.Clips)
        {
            double end = start + c.Length;
            if (start >= to) break;
            if (!c.Frozen && !c.PrimaryCamera && c.OverlayOrigin == null && end > from)
            {
                var origin = c.Start + c.Scene.CursorOffset;
                spans.Add(new(project.SourceFolder(c.SourceId), start, origin, c.Speed,
                    origin + Math.Max(0, from - start) * c.Speed,
                    Math.Min(c.End + c.Scene.CursorOffset, origin + (to - start) * c.Speed)));
            }
            start = end;
        }
        // Snapshot only the time mapping on the UI thread. CSV parsing,
        // cache lookups, filtering and serialization stay off that thread.
        IEnumerable<object> Rows()
        {
            var sources = new Dictionary<string, PointerTrack>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in spans)
            {
                if (!sources.TryGetValue(s.Folder, out var track))
                    sources.Add(s.Folder, track = Composer.CachedPointer(s.Folder));
                foreach (var (p, pressed) in track.Events(s.From, s.To, click, move))
                {
                    double time = s.TimelineStart + (p.T - s.Origin) / s.Speed;
                    if (time >= from && time < to)
                        yield return new { time, kind = pressed ? "click" : "move", x = p.X, y = p.Y };
                }
            }
        }
        return Task.Run(() =>
        {
            try { return Page(args, revision, Rows()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { throw new InvalidDataException("Unable to read recorded pointer events."); }
        });
    }
}
