using System;
using System.IO;
using System.Linq;

namespace DogSC;

internal static partial class Verification
{
    static void CheckZoom(Project sample, string folder)
    {
        var p = sample.Snapshot();
        p.Clips = [new(0, 4, 1, new Scene { AutoZoom = false })];
        foreach (var name in new[] { "linear", "quadratic", "cubic", "quintic", "spring", "custom" })
        {
            var curve = new ZoomCurve { Preset = name, X1 = .05, Y1 = .5, X2 = .4, Y2 = .6 };
            Check(curve.At(-1) == 0 && curve.At(1.1) == 1, "zoom easing endpoint");
            double previous = 0;
            for (int n = 1; n <= 200; ++n)
            {
                double value = curve.At(n / 200.0);
                Check(value >= previous && value <= 1, "nonmonotone zoom response " + name);
                previous = value;
            }
            p.Effects = [new EffectSpan { Kind = EffectKind.Motion, Start = .25, End = 3.25, Scene = new Scene
                { AutoZoom = false, Zoom = 2, ZoomEasing = curve, EnterDuration = 1, ExitDuration = 1 } }];
            using var composer = new Composer(p);
            Check(Math.Abs(composer.InspectCamera(.5).Span - Math.Pow(.5, curve.At(.25))) < 1e-5, "zoom entering " + name);
            Check(Math.Abs(composer.InspectCamera(2.5).Span - Math.Pow(.5, 1 - curve.At(.25))) < 1e-5, "zoom leaving " + name);
            Check(composer.InspectCamera(1.5).Span == .5 && composer.InspectCamera(3.3).Span == 1, "zoom rest " + name);
        }
        // x=t^3, y=t. The Newton step from 0.001 would run out of bounds.
        Check(Math.Abs(Composer.CubicBezierEase(.001, 0, 1d/3, 0, 2d/3) - .1) < 1e-5, "flat curve inversion");
        var clamped = new ZoomCurve { X1 = -1, Y1 = 10, Mass = 0, Stiffness = -3 }.Normalize();
        Check(clamped.X1 == 0 && clamped.Y1 == 1 && double.IsFinite(clamped.At(.8)), "invalid curve constraints");
        var root = Directory.CreateDirectory(Path.Combine(folder, "click-zoom")).FullName;
        File.WriteAllText(Path.Combine(root, "pointer.csv"), """
            time,x,y,buttons,visible,shape
            0.01,0.20,0.35,0,1,arrow
            0.60,0.20,0.35,1,1,arrow
            0.70,0.20,0.35,0,1,arrow
            0.80,0.30,0.45,2,1,arrow
            0.85,0.30,0.45,0,1,arrow
            1.80,0.38,0.35,0,1,arrow
            2.40,0.75,0.80,0,1,arrow
            4.50,0.50,0.60,1,1,arrow
            4.55,0.50,0.60,0,1,arrow
            7.97,0.97,0.05,1,1,arrow
            """);
        var track = new PointerTrack(root);
        var id = Guid.NewGuid();
        var clip = new Clip(0, 8, 1, new Scene()) { Group = id };
        var auto = track.Plan(clip, [], 8);
        Check(auto.Count == 2 && auto[0].Group == id && auto[0].Scene is { ClickFocus: true, FollowCursor: true, Zoom: 1.6, AutoZoom: false } &&
            auto[0].Scene.ZoomEasing?.Preset == "spring" && Math.Abs(auto[0].Start - .474) < .0001 && Math.Abs(auto[0].End - 3.65) < .0001 &&
            Math.Abs(auto[0].Scene.FocusX - .25) < .0001 && Math.Abs(auto[0].Scene.FocusY - .4) < .0001, "click bounds, tracking and activity hold");
        Check(track.Plan(clip, [], null).Count == 3 && track.Plan(clip, auto, 8).Count == 0 &&
            track.Plan(clip, [auto[0]], 8).Single().Start == auto[1].Start && track.Plan(clip with { FreezeFrame = 4.5 }, []).Count == 0,
            "shortcut stop, protected moves and freeze");
        var twice = track.Plan(clip with { Start = 4.2, End = 6.8, Speed = 2 }, []);
        Check(twice.Count == 1 && Math.Abs(twice[0].Start - (4.5 - 2 * .126)) < .0001 && twice[0].End == 6.8 &&
            Math.Abs(twice[0].Scene.ExitDuration - .25) < .001, "retained occurrence and speed");
        File.Copy(sample.Media, Path.Combine(root, "screen.mp4"));
        var created = Project.Create(root, recorded: true, stopClick: 8);
        var reopen = Project.Open(created.ProjectFile);
        Check(reopen.Effects.Count == 2 && reopen.Effects[0].Scene.ClickFocus && !reopen.Clips[0].Scene.AutoZoom, "new editable recording");
        using var old = new Composer(reopen);
        var cut = reopen.Snapshot();
        cut.Split(1.6);
        using var split = new Composer(cut);
        foreach (double t in new[] { .8, 1.59, 1.60, 1.65, 1.90, 2.3, 3.2 })
            Check(old.InspectCamera(t) == split.InspectCamera(t), "click zoom restarted after split");
    }
}
