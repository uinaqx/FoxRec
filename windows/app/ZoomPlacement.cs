using System;
using System.Collections.Generic;
using System.Linq;

namespace DogSC;

// A cut with no change in media, source clock or speed should not create
// two independent handles for a zoom that was already on the screen.
internal readonly record struct ZoomTake(int First, int Last, Clip Clip, double Begin)
{
    internal static bool CanMove(EffectSpan e) => e is
        { DirectZoom: true, Kind: EffectKind.Motion, Timing: null, LayoutLink: null,
          Scene.MotionMode: "zoom", IsIndependentMotion: false };

    static bool Continues(Clip a, Clip b) =>
        !a.IsGap && !b.IsGap && !a.Frozen && !b.Frozen && !a.Scene.ScreenHidden && !b.Scene.ScreenHidden &&
        a.Group == b.Group && a.SourceId == b.SourceId && a.Speed == b.Speed && Math.Abs(a.End - b.Start) < 1e-8;

    internal static ZoomTake[] Index(Project p)
    {
        var result = new ZoomTake[p.Clips.Count];
        double position = 0;
        for (int i = 0; i < result.Length;)
        {
            int first = i;
            double begin = position;
            do { position += p.Clips[i++].Length; }
            while (i < result.Length && Continues(p.Clips[i - 1], p.Clips[i]));
            var c = p.Clips[first];
            if (i > first + 1) c = c with { End = p.Clips[i - 1].End };
            var take = new ZoomTake(first, i - 1, c, begin);
            Array.Fill(result, take, first, i - first);
        }
        return result;
    }

    internal static ZoomTake At(Project p, int index, EffectSpan span)
    {
        var c = p.Clips[index];
        if (CanMove(span) && (span.Start < c.Start || span.End > c.End))
            return Index(p)[index];
        return new(index, index, c, p.Begin(index));
    }
    internal double Output(double source) => Begin + (source - Clip.Start) / Clip.Speed;
    internal double Source(double output) => Clip.Start + (output - Begin) * Clip.Speed;
    internal bool Contains(EffectSpan e) => e.Group == Clip.Group && e.Start >= Clip.Start - 1e-8 && e.End <= Clip.End + 1e-8;
}

// Compute the available intervals once at mouse-down. An unrelated take
// may have a different source clock. Keep the screen duration in seconds
// and convert only the final endpoints to that take's source units.
internal sealed class ZoomPlacement
{
    readonly record struct Room(ZoomTake Take, double Begin, double End);
    internal readonly record struct Drop(EffectSpan Effect, double Begin, double End, double? Guide, bool Shortened);
    readonly EffectSpan original;
    readonly List<Room> rooms = [];
    readonly double[] snaps;
    readonly double length;
    readonly double end;
    internal double Start { get; }
    internal int Slot { get; }
    internal bool CanMove { get; }
    internal ZoomPlacement(Project p, ZoomTake[] takes, int index, EffectSpan span, double head)
    {
        original = span;
        var from = takes[index];
        Slot = p.Effects.FindIndex(e => e.Id == span.Id);
        Start = from.Output(span.Start);
        length = (span.End - span.Start) / from.Clip.Speed;
        end = p.Length;
        var targets = new List<double> { 0, end };
        if (head < Start || head > Start + length) targets.Add(head);
        targets.AddRange(p.MarkerTimes());
        var blocks = p.Effects.Where(e => e.Id != span.Id &&
            (e.Kind == EffectKind.Motion && !e.IsIndependentMotion || e.Kind == EffectKind.Canvas && e.Scene.ScreenHidden))
            .OrderBy(e => e.Start).ToLookup(e => e.Group);
        for (int i = 0; i < takes.Length;)
        {
            var take = takes[i];
            i = take.Last + 1;
            var c = take.Clip;
            if (c.IsGap || c.Scene.ScreenHidden) continue;
            double left = c.Start;
            void Include(double right)
            {
                if (right - left < .011) return;
                double a = take.Output(left), b = take.Output(right);
                targets.Add(a); targets.Add(b);
                rooms.Add(new(take, a, b));
            }
            foreach (var other in blocks[c.Group])
            {
                if (other.End <= left) continue;
                if (other.Start >= c.End) break;
                Include(other.Start);
                left = Math.Max(left, other.End);
            }
            Include(c.End);
        }
        snaps = targets.Distinct().Order().ToArray();
        CanMove = Slot >= 0 && ZoomTake.CanMove(span) && from.Contains(span) &&
            rooms.Any(r => r.Take.First == from.First && r.Begin <= Start + 1e-8 && r.End >= Start + length - 1e-8);
    }

    internal Drop? Move(double delta, double pointer, double radius)
    {
        if (!CanMove || !double.IsFinite(delta) || !double.IsFinite(pointer)) return null;
        double at = Math.Clamp(pointer, 0, Math.Max(0, end - 1e-8));
        int a = 0, b = rooms.Count;
        while (a < b)
        {
            int i = (a + b) / 2;
            if (rooms[i].End <= at) a = i + 1; else b = i;
        }
        if (a >= rooms.Count || rooms[a].Begin > at) return null;
        var room = rooms[a];
        double used = Math.Min(length, room.End - room.Begin);
        if (used * room.Take.Clip.Speed <= .01) return null;
        double requested = PrimaryPlacement.SnapEdges(snaps, Start + delta, used, radius, out var guide);
        double first = Math.Clamp(requested, room.Begin, Math.Max(room.Begin, room.End - used));
        double last = Math.Min(room.End, first + used);
        if (Math.Abs(first - requested) > .000001) guide = null;
        var c = room.Take.Clip;
        var placed = original with { Group = c.Group,
            Start = Math.Max(c.Start, room.Take.Source(first)), End = Math.Min(c.End, room.Take.Source(last)) };
        return new(placed, first, last, guide, used < length - .000001);
    }
}
