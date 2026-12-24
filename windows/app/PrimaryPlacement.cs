using System;
using System.Collections.Generic;
using System.Linq;

namespace DogSC;

// One set of positions drives both the drag preview and the committed edit.
// Positions are on the output clock. Clip.Start and End stay on the source clock.
internal sealed class PrimaryPlacement
{
    readonly Clip[] clips;
    readonly int first, last;
    readonly double[] original, placed;
    readonly double[] snaps;
    internal double Start => original[first];
    internal double Length { get; }
    internal double Destination { get; private set; }
    internal double? Guide { get; private set; }
    internal bool Pushed { get; private set; }
    internal bool Moved => Math.Abs(Destination - Start) > .000001;
    internal double Shift(int index) => placed[index] - original[index];
    internal bool Picked(int index) => index >= first && index <= last;
    internal bool Fits(Project p) => p.Clips.Count == clips.Length &&
        p.Clips.Select((c, i) => c.Lineage == clips[i].Lineage && c.Start == clips[i].Start &&
            c.End == clips[i].End && c.Speed == clips[i].Speed).All(same => same);

    internal PrimaryPlacement(Project p, int first, int last, double playhead)
    {
        clips = p.Clips.ToArray();
        if (first < 0 || last < first || last >= clips.Length || clips[first].IsGap || clips[last].IsGap)
            throw new ArgumentOutOfRangeException(nameof(first));
        this.first = first; this.last = last;
        original = new double[clips.Length];
        placed = new double[clips.Length];
        var targets = new List<double> { 0 };
        double pos = 0;
        for (int i = 0; i < clips.Length; i++)
        {
            original[i] = placed[i] = pos;
            var c = clips[i];
            if (!Picked(i) && !c.IsGap) { targets.Add(pos); targets.Add(pos + c.Length); }
            pos += c.Length;
        }
        Length = placed[last] + clips[last].Length - Start;
        Destination = Start;
        // Ignore the moving material's own markers, playhead and cut edges.
        bool Outside(double t) => t < Start - .000001 || t > Start + Length + .000001;
        if (Outside(playhead)) targets.Add(playhead);
        targets.AddRange(p.MarkerTimes().Where(Outside));
        snaps = targets.Distinct().Order().ToArray();
    }

    internal static double SnapEdges(double[] targets, double start, double length, double tolerance, out double? guide)
    {
        double? aligned = null;
        double nearest = tolerance, adjusted = start;
        void Snap(double edge)
        {
            int i = Array.BinarySearch(targets, edge);
            if (i < 0) i = ~i;
            for (int j = Math.Max(0, i - 1); j < Math.Min(targets.Length, i + 1); j++)
            {
                double shift = targets[j] - edge;
                if (start + shift < 0 || Math.Abs(shift) >= nearest) continue;
                nearest = Math.Abs(shift); adjusted = start + shift; aligned = targets[j];
            }
        }
        if (tolerance > 0) { Snap(start); if (length > 0) Snap(start + length); }
        guide = aligned;
        return adjusted;
    }

    internal void Move(double requested, double tolerance = 0)
    {
        if (!double.IsFinite(requested)) throw new ArgumentOutOfRangeException(nameof(requested));
        Destination = SnapEdges(snaps, Math.Max(0, requested), Length, tolerance, out var guide);
        Guide = guide;
        // Keep every other take at its old position when there is room.
        // Occupied space shifts right, consuming blank space before pushing
        // another clip. This never overwrites, trims, or splits footage.
        double cursor = Destination + Length;
        Pushed = false;
        for (int i = 0; i < clips.Length; i++)
        {
            var c = clips[i];
            if (Picked(i)) placed[i] = Destination + (original[i] - Start);
            else if (c.IsGap || original[i] + c.Length <= Destination + .0000001) placed[i] = original[i];
            else
            {
                placed[i] = Math.Max(cursor, original[i]);
                Pushed |= placed[i] > original[i] + .000001;
                cursor = placed[i] + c.Length;
            }
        }
    }

    internal (List<Clip> Clips, int Index) Build()
    {
        if (!Moved) return (clips.ToList(), first);
        var result = new List<Clip>();
        double cursor = 0;
        int index = -1;
        foreach (int i in Enumerable.Range(0, clips.Length).Where(i => !clips[i].IsGap || Picked(i)).OrderBy(i => placed[i]))
        {
            double gap = placed[i] - cursor;
            if (gap > .000001) { result.Add(Project.Gap(gap)); cursor += gap; }
            if (i == first) index = result.Count;
            result.Add(clips[i]);
            cursor += clips[i].Length;
        }
        if (cursor > 1e7) throw new InvalidOperationException(L.Text("时间线过长", "Timeline is too long"));
        return (result, index);
    }
}

public sealed partial class Project
{
    internal int MaterialCount => Clips.Count(c => !c.IsGap);
    internal int MaterialNumber(int index) => Clips.Take(index + 1).Count(c => !c.IsGap);
    internal static Scene GapScene() => new()
    {
        ScreenHidden = true, CameraHidden = true, CameraSize = 0, AutoZoom = false, Cursor = "Hidden",
        MicMuted = true, SystemMuted = true, MicVolume = 0, SystemVolume = 0, Background = "#000000",
        Padding = 0, Radius = 0, Shadow = false, CameraIntro = false, Intro = false
    };
    internal static Clip Gap(double length)
    {
        if (!(length > 0 && length <= 1e7)) throw new ArgumentOutOfRangeException(nameof(length));
        return new Clip(0, length, 1, GapScene())
        {
            IsGap = true, PlainInsert = true, FreezeFrame = 0, Group = Guid.NewGuid()
        };
    }

    internal void ExtendTo(double end)
    {
        if (!double.IsFinite(end) || end > 1e7) throw new ArgumentOutOfRangeException(nameof(end));
        double extra = end - Length;
        if (extra <= .000001) return;
        if (Clips.LastOrDefault() is { IsGap: true } tail)
            Clips[^1] = tail with { End = tail.End + extra * tail.Speed };
        else Clips.Add(Gap(extra));
    }

    internal void PlacePrimary(List<Clip> order, Project previous)
    {
        Clips = order;
        ReconcileTiming(previous, keepBlankTime: true);
        // Preserve independently authored notes and voice on empty time,
        // including when the last take has moved to an earlier position.
        double last = Math.Max(Layers.Select(l => l.End).DefaultIfEmpty().Max(), Captions.Select(c => c.End).DefaultIfEmpty().Max());
        if (last > Length) ExtendTo(last);
    }

    internal bool CanRemove(int index) => Clips.Count > 1 &&
        (Clips[index].IsGap || Clips.Where((_, i) => i != index).Any(c => !c.IsGap));
}
