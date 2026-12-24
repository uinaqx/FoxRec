using System;
using System.Linq;

namespace DogSC;

internal static partial class Verification
{
    static void CheckSchedule(Project sample)
    {
        var p = sample.Snapshot();
        var random = new Random(42);
        var groups = new[] { Guid.Empty, Guid.NewGuid(), Guid.NewGuid() };
        p.Clips = Enumerable.Range(0, 1024).Select(i => new Clip(0, 1 + i * .0003, .5 + i % 4, new Scene())
            { Group = groups[i % groups.Length] }).ToList();
        p.Effects = Enumerable.Range(0, 800).Select(i =>
        {
            double from = random.Next(0, 900) / 1000d;
            return new EffectSpan
            {
                Kind = (EffectKind)(i % 4), Group = groups[i % groups.Length], Start = from, End = from + random.Next(1, 150) / 1000d,
                Scene = new Scene { Padding = i * .0001, Zoom = 1 + i * .001, CursorScale = 1 + i * .002, CameraLead = i * .0005 }
            };
        }).ToList();
        using var renderer = new Composer(p);
        for (int i = p.Clips.Count - 1; i >= 0; i--)
        {
            var clip = p.Clips[i];
            double t = (i * 73 % 1001) / 1000d;
            Check(Math.Abs(renderer.ClipStart(i) - p.Begin(i)) < 1e-10, "cut index " + i);
            Check(renderer.SceneAt(clip, t) == p.SceneAt(clip, t), "overlapping effect precedence " + i);
        }
        Check(p.Map(-11).Index == 0 && p.Map(p.Length + 1).Source == p.Clips[^1].End, "clamp outside the sequence");
        p.Effects = [.. p.Effects.AsEnumerable().Reverse()];
        Check(renderer.SceneAt(p.Clips[0], .35) == p.SceneAt(p.Clips[0], .35), "edited effects order");
        p.Clips = [.. p.Clips.AsEnumerable().Reverse()];
        Check(Math.Abs(renderer.ClipStart(31) - p.Begin(31)) < 1e-10, "edited cut order");
    }
}
