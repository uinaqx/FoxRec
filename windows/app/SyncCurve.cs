using System;
using System.Collections.Generic;
using System.Linq;

namespace DogSC;

// Calibration points are owned by the original take. A cut can hide one or
// show it repeatedly. Keep a small ordered index per source, not a copy of
// every point for every occurrence of that take on the timeline.
internal sealed class SyncCurve
{
    internal readonly record struct Segment(int Index, double Start, Clip Clip)
    {
        internal double End => Start + Clip.Length;
        internal double At(double source) => Start + (source - Clip.Start) / Clip.Speed;
        internal double Source(double time) => Math.Clamp(Clip.Start + (time - Start) * Clip.Speed, Clip.Start, Clip.End);
    }
    internal readonly record struct Point(Segment Segment, SyncAnchor Anchor)
    {
        internal double Time => Segment.At(Anchor.Time);
        internal Point Move(double time, double dy)
        {
            double source = Math.Min(Segment.Source(time), Math.Max(Segment.Clip.Start, Segment.Clip.End - .000001));
            return new(Segment, Anchor with { Time = source, Offset = Math.Clamp(Anchor.Offset - dy * .01, -10, 10) });
        }
    }
    internal readonly List<Segment> Segments = [];
    internal readonly SyncAnchor[] Points;
    internal readonly double DisplayRange;

    internal SyncCurve(Project p, Guid source, bool microphone, bool includeSegments = true)
    {
        Points = (microphone ? p.MicrophoneAnchors : p.CameraAnchors)
            .Where(a => a.SourceId == source).OrderBy(a => a.Time).ToArray();
        DisplayRange = Math.Max(.2, Points.Select(p => Math.Abs(p.Offset)).DefaultIfEmpty().Max());
        if (!includeSegments) return;
        double start = 0;
        for (int i = 0; i < p.Clips.Count; i++)
        {
            var c = p.Clips[i];
            if (!c.Frozen && c.SourceId == source) Segments.Add(new(i, start, c));
            start += c.Length;
        }
    }

    int LowerBound(double source)
    {
        int lo = 0, hi = Points.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Points[mid].Time < source) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
    internal double Shift(double source)
    {
        int i = LowerBound(source);
        if (i < Points.Length && Points[i].Time == source) return Points[i].Offset;
        double start = i == 0 ? 0 : Points[i - 1].Time;
        double offset = i == 0 ? 0 : Points[i - 1].Offset;
        if (i == Points.Length || Points[i].Time <= start + .000001) return offset;
        return offset + (Points[i].Offset - offset) * (source - start) / (Points[i].Time - start);
    }
    internal IEnumerable<Point> Within(Segment segment, double from, double to)
    {
        if (segment.End <= from || segment.Start > to) yield break;
        double last = segment.Source(to);
        for (int i = LowerBound(segment.Source(from)); i < Points.Length &&
            Points[i].Time < segment.Clip.End && Points[i].Time <= last; ++i)
            yield return new(segment, Points[i]);
    }
    internal Point? InsertAt(double time)
    {
        foreach (var segment in Segments)
        {
            if (time < segment.Start || time >= segment.End) continue;
            double source = segment.Source(time);
            return new(segment, new(segment.Clip.SourceId, source, Shift(source)));
        }
        return null;
    }
}
