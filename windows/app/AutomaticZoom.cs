// Editable automatic zoom planning, adapted from DogSC AutoZoomPlanner (MIT).
using System;
using System.Collections.Generic;
using System.Linq;
using static DogSC.L;

namespace DogSC;

public sealed partial class PointerTrack
{
    readonly record struct Region(double Start, double End, double X, double Y, double LastClick);

    // Plan on the edited occurrence's clock. Store spans back in source time
    // so copies, speed changes, trims and split clips retain the same gesture.
    internal List<EffectSpan> Plan(Clip clip, IEnumerable<EffectSpan> existing, double? stopClick = null, double scale = 1.6)
    {
        if (clip.Frozen || clicks.Count == 0) return [];
        scale = Math.Clamp(scale, 1.05, 6);
        double offset = clip.Start + clip.Scene.CursorOffset;
        double Local(double value) => (value - offset) / clip.Speed;
        double Source(double value) => Math.Clamp(clip.Start + value * clip.Speed, clip.Start, clip.End);
        var events = new List<CursorSample>();
        int k = Before(clicks, offset - .000001, x => x) + 1;
        for (; k < clicks.Count && Local(clicks[k]) < clip.Length; k++)
        {
            double t = clicks[k];
            if (k == clicks.Count - 1 && stopClick.HasValue && Math.Abs(stopClick.Value - t) <= .4) continue;
            var p = points[Before(points, t, x => x.T)];
            events.Add(p with { T = Math.Max(0, Local(t)) });
        }
        double enter = Math.Clamp(clip.Scene.EnterDuration, 0, 3);
        double exit = Math.Clamp(clip.Scene.ExitDuration, 0, 3);
        var planned = new List<Region>();
        for (int i = 0; i < events.Count;)
        {
            int last = i;
            while (last + 1 < events.Count && events[last + 1].T - events[last].T <= 1.4) ++last;
            var first = events[i];
            double start = Math.Max(planned.Count == 0 ? 0 : planned[^1].End + exit, first.T - enter * .18);
            double x1 = first.X, x2 = first.X, y1 = first.Y, y2 = first.Y;
            // Keep one stable target while nearby controls fit within the
            // viewport. Distant groups share the envelope and pan with the cursor.
            for (int n = i + 1; n <= last; ++n)
            {
                var next = events[n];
                if (Math.Max(x2, next.X) - Math.Min(x1, next.X) > .5 / scale ||
                    Math.Max(y2, next.Y) - Math.Min(y1, next.Y) > .7 / scale) break;
                x1 = Math.Min(x1, next.X); x2 = Math.Max(x2, next.X);
                y1 = Math.Min(y1, next.Y); y2 = Math.Max(y2, next.Y);
            }
            planned.Add(new(start, Math.Max(events[last].T + .9, start + enter),
                Math.Clamp((x1 + x2) / 2, .12, .88), Math.Clamp((y1 + y2) / 2, .12, .88), events[last].T));
            i = last + 1;
        }
        var merged = new List<Region>();
        for (int i = 0; i < planned.Count; i++)
        {
            var item = planned[i];
            double next = i + 1 < planned.Count ? planned[i + 1].Start : clip.Length;
            double active = item.LastClick;
            for (int m = Before(motion, active * clip.Speed + offset, x => x) + 1; m < motion.Count; ++m)
            {
                double t = Local(motion[m]);
                if (t >= next || t - active > 1.4) break;
                active = t;
            }
            item = item with { End = Math.Min(next, Math.Max(item.End, active + .55)) };
            if (merged.Count > 0 && item.Start - merged[^1].End < .12)
                merged[^1] = merged[^1] with { End = item.End };
            else merged.Add(item);
        }
        var busy = existing.Where(s => s.Kind == EffectKind.Motion && !s.IsIndependentMotion && s.Group == clip.Group)
            .OrderBy(s => s.Start).ToArray();
        var result = new List<EffectSpan>();
        int blocker = 0;
        for (int i = 0; i < merged.Count; ++i)
        {
            var region = merged[i];
            double next = i + 1 == merged.Count ? clip.Length : merged[i + 1].Start;
            double a = Source(region.Start), b = Source(Math.Min(region.End + exit, next));
            if (b - a < .05) continue;
            // Do not touch manually assigned moves or fill over their return.
            while (blocker < busy.Length && busy[blocker].End <= a) ++blocker;
            if (blocker < busy.Length && busy[blocker].Start < b) continue;
            var scene = clip.Scene with
            {
                AutoZoom = false, FollowCursor = true, ClickFocus = true, Zoom = scale,
                Tilt = 0, TiltY = 0, PushIn = false, MotionMode = "zoom", FocusX = region.X, FocusY = region.Y,
                ZoomEasing = clip.Scene.ZoomEasing ?? new ZoomCurve(),
                EnterDuration = Math.Min(enter, region.End - region.Start),
                ExitDuration = Math.Max(0, Math.Min(exit, next - region.End))
            };
            result.Add(new EffectSpan { Kind = EffectKind.Motion, Start = a, End = b, Scene = scene, Group = clip.Group });
        }
        return result;
    }
}

internal sealed partial class Editor
{
    void PlanClickZoom(Clip clip)
    {
        if (doc == null || clip.Frozen || operation != null) return;
        var planned = Composer.CachedPointer(doc.SourceFolder(clip.SourceId)).Plan(clip, doc.Effects);
        if (planned.Count == 0)
        {
            ShowToast(Text("没有可生成运镜的空白点击区间", "No uncovered clicks in this clip"));
            return;
        }
        Change(() =>
        {
            clip.Scene.AutoZoom = false;
            doc.Effects.AddRange(planned);
        }, retime: false);
        ShowToast(Text($"新增 {planned.Count} 段运镜，可逐段调整", $"Added {planned.Count} editable zooms"));
    }
}
