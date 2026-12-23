using System;
using System.Collections.Generic;
using System.Linq;

namespace DogSC;

internal sealed partial class Composer
{
    // Playback and export each own a project snapshot. Costly timeline queries
    // belong to that snapshot; an inspector still always creates a new composer.
    List<Clip>? timedClips;
    double[]? clipStarts;
    List<EffectSpan>? indexedEffects;
    int effectCount;
    Dictionary<Guid, RenderGroup>? groups;

    internal double ClipStart(int index)
    {
        if (index <= 0) return 0;
        var cuts = project.Clips;
        if (cuts.Count < 8) return project.Begin(index);
        if (timedClips != cuts || clipStarts?.Length != cuts.Count)
        {
            timedClips = cuts;
            clipStarts = new double[cuts.Count];
            for (int i = 1; i < cuts.Count; ++i) clipStarts[i] = clipStarts[i - 1] + cuts[i - 1].Length;
        }
        return clipStarts[index];
    }

    sealed class RenderGroup
    {
        readonly (EffectSpan Span, int Order)[] sorted;
        readonly double[] maxEnd;
        internal readonly EffectSpan[] Motion;
        internal RenderGroup(IEnumerable<EffectSpan> group)
        {
            sorted = group.Select((span, order) => (Span: span, Order: order)).OrderBy(t => t.Span.Start).ToArray();
            maxEnd = EndTimes(sorted.Select(t => t.Span));
            Motion = sorted.Select(t => t.Span).Where(e => e.Kind == EffectKind.Motion && e.End > e.Start + .01).ToArray();
            motionEnd = EndTimes(Motion);
        }
        readonly double[] motionEnd;
        static double[] EndTimes(IEnumerable<EffectSpan> items)
        {
            double end = double.NegativeInfinity;
            return items.Select(e => end = Math.Max(end, e.End)).ToArray();
        }

        internal int ActiveMotion(double source)
        {
            int left = 0, right = Motion.Length;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (Motion[mid].Start <= source) left = mid + 1;
                else right = mid;
            }
            for (int i = left - 1; i >= 0 && motionEnd[i] > source; --i)
                if (source < Motion[i].End) return i;
            return -1;
        }

        internal Scene At(Scene scene, double source)
        {
            int left = 0, right = sorted.Length;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (maxEnd[mid] <= source) left = mid + 1;
                else right = mid;
            }
            // Overlapping spans of the same kind are resolved by original
            // document order. The four kinds edit disjoint scene properties.
            Span<int> newest = stackalloc int[4];
            newest.Fill(-1);
            for (int i = left; i < sorted.Length && sorted[i].Span.Start <= source; i++)
            {
                var (e, order) = sorted[i];
                int k = (int)e.Kind;
                if (k < 0 || k >= newest.Length || source >= e.End) continue;
                if (newest[k] < 0 || sorted[newest[k]].Order < order) newest[k] = i;
            }
            foreach (int i in newest) if (i != -1) scene = sorted[i].Span.Apply(scene);
            return scene;
        }
    }

    RenderGroup? Group(Guid id)
    {
        var effects = project.Effects;
        if (effects.Count == 0) return null;
        if (effects != indexedEffects || effectCount != effects.Count)
        {
            indexedEffects = effects; effectCount = effects.Count;
            groups = effects.GroupBy(e => e.Group).ToDictionary(g => g.Key, g => new RenderGroup(g));
        }
        return groups!.GetValueOrDefault(id);
    }

    internal Scene SceneAt(Clip clip, double source) => project.Effects.Count < 24
        ? project.SceneAt(clip, source)
        : Group(clip.Group)?.At(clip.Scene, source) ?? clip.Scene;
}
