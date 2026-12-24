using System;
using System.Collections.Generic;
using System.Linq;

namespace DogSC;

// Video backgrounds can host a fullscreen camera as an inset. Join touching
// spans before easing, so splitting or replacing B-roll doesn't briefly
// restore the camera to fullscreen. Built once per playback/export snapshot.
internal sealed class VideoInsetTrack
{
    readonly List<(double Start, double End)> ranges = [];
    readonly double length;
    internal VideoInsetTrack(Project project)
    {
        length = project.Length;
        foreach (var layer in project.Layers.Where(l => l.Kind == "video" && l.BehindCamera &&
            !l.HidesCamera && l.Opacity > 0 && l.End > l.Start).OrderBy(l => l.Start))
        {
            if (ranges.Count > 0 && layer.Start <= ranges[^1].End + .000001)
                ranges[^1] = (ranges[^1].Start, Math.Max(ranges[^1].End, layer.End));
            else ranges.Add((layer.Start, layer.End));
        }
    }

    // A negative value is outside B-roll. Zero is the first frame of a
    // transition, where the full camera must already be above the video.
    internal double At(double time)
    {
        int lo = 0, hi = ranges.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (ranges[mid].End <= time) lo = mid + 1; else hi = mid;
        }
        if (lo >= ranges.Count || time < ranges[lo].Start) return -1;
        var (start, end) = ranges[lo];
        bool enter = start > .0001, leave = end < length - .0001;
        double duration = Math.Min(.36, (end - start) / (enter && leave ? 2 : 1));
        return Math.Min(enter ? Math.Clamp((time - start) / duration, 0, 1) : 1,
            leave ? Math.Clamp((end - time) / duration, 0, 1) : 1);
    }

    internal static bool UsePrimary(Project p, Clip clip, double source, double time, double weight) =>
        clip.PrimaryCamera && (clip.Scene.PrimaryInset || weight >= 0 ||
            p.EffectAt(EffectKind.Camera, source, clip.Group) != null || Composer.SlotAt(p, time) != null);
}
