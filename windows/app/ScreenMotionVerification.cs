using System;
using System.Linq;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void VerifyScreenMotion(Project original)
    {
        var frame = SKRect.Create(100, 100, 400, 200);
        var spin = ScreenPose.Target(new Scene { Zoom = .5, Roll = 90 }, .5, .5);
        var point = spin.Project(frame, 600, 400, 0).MapPoint(400, 200);
        Check(Math.Abs(point.X - 300) < .01 && Math.Abs(point.Y - 250) < .01, "screen Z rotation around card centre");
        var edge = ScreenPose.Target(new Scene { Zoom = .5 }, 1, 0).Project(frame, 600, 400, 4);
        point = edge.MapPoint(500, 100);
        Check(Math.Abs(point.X - 599) < .01 && Math.Abs(point.Y - 1) < .01, "scaled card lost edge border");
        var upper = ScreenPose.Target(new() { Zoom = 3, Tilt = 25, TiltY = 12, Roll = -18 }, 1, 0);
        point = upper.Project(frame, 600, 400, 0, 20).MapPoint(500, 120);
        Check(Math.Abs(point.X - 414) < .01 && Math.Abs(point.Y - 165.4) < .01,
            "high zoom projected around the toolbar instead of the content anchor");
        var near = ScreenPose.Target(new() { Roll = 179 }, .1, .3);
        var far = ScreenPose.Target(new() { Roll = -179 }, .9, .8);
        Check(near.To(far, .5).Roll == 180 && ScreenPose.Rest.To(near, .01).X == near.X &&
            far.To(ScreenPose.Rest, .99).Y == far.Y, "long rotation path or wandering tilt anchor");
        var scaled = ScreenPose.Target(new() { Zoom = .5 }, .5, .5, .5);
        Check(scaled.Scale == 1, "screen size compounded with project scale");
        var follow = ScreenPose.Target(new Scene { FollowCursor = true, DynamicTilt = true }, 0, 1);
        Check(follow is { Pitch: 6, Yaw: 8 }, "cursor parallax");
        foreach (int pitch in new[] { -89, 0, 89 })
            foreach (int yaw in new[] { -89, 0, 89 })
            {
                var projection = ScreenPose.Target(new() { TiltY = pitch, Tilt = yaw, Roll = 36,
                    Perspective = 2, Zoom = 3.5 }, .5, .5).Project(frame, 600, 400, 0);
                foreach (var corner in new[] { (100, 100), (100, 300), (500, 100), (500, 300) })
                {
                    var mapped = projection.MapPoint(corner.Item1, corner.Item2);
                    Check(float.IsFinite(mapped.X) && float.IsFinite(mapped.Y), "non-finite projection");
                }
            }
        var project = original.Snapshot();
        var clip = project.Clips.Single();
        clip.Scene.Cursor = "Hidden";
        var zoom = new EffectSpan { Kind = EffectKind.Motion, Group = clip.Group, Start = .5, End = 2.5,
            Scene = new Scene { AutoZoom = false, Zoom = 2, EnterDuration = 0, ExitDuration = 0 } };
        var card = new EffectSpan { Kind = EffectKind.Motion, Group = clip.Group, Start = .5, End = 2.5,
            Scene = new Scene { MovesCard = true, MotionMode = "screen3D", Zoom = .7, Tilt = 13, TiltY = -17,
                Roll = 5, Perspective = 1.1, EnterDuration = .4, ExitDuration = .4, AutoZoom = false,
                ZoomEasing = new() { Preset = "linear" } } };
        project.Effects = [zoom, card];
        using var renderer = new Composer(project);
        var spatial = renderer.ScreenAt(clip, 1, clip.Scene);
        Check(spatial is { Roll: 5, Scale: .7 } && Math.Abs(renderer.InspectCamera(1).Span - .5) < .0001,
            "3D replaced the active zoom");
        Check(Math.Abs(renderer.ScreenAt(clip, .7, clip.Scene).Scale - .85) < .0001 &&
            Math.Abs(renderer.ScreenAt(clip, 2.3, clip.Scene).Scale - .85) < .0001, "independent 3D easing");
        using var source = new SKBitmap(256, 144);
        using var first = new SKBitmap(640, 360);
        using var second = new SKBitmap(640, 360);
        source.Erase(SKColors.Lime);
        renderer.Draw(first, source, null, clip, 1, 0);
        var matrix = renderer.ScreenMatrix(1, 640, 360);
        var center = matrix.MapPoint(.5f, .5f);
        Check(first.GetPixel((int)center.X, (int)center.Y).Green > 240, "composited screen and hit map disagree");
        project.Effects = [card, zoom, .. Enumerable.Range(0, 24).Select(i => new EffectSpan
            { Start = 10 + i, End = 10.5 + i, Kind = EffectKind.Motion })];
        using (var indexed = new Composer(project))
        {
            indexed.Draw(second, source, null, clip, 1, 0);
            Check(first.GetPixelSpan().SequenceEqual(second.GetPixelSpan()), "indexed 3D and zoom depend on insertion order");
        }
        int frozen = project.Freeze(1, .6);
        Check(project.Clips[frozen].Scene.FrozenScreen == spatial, "frozen card lost its projected pose");
        using var final = new Composer(project);
        final.Draw(second, source, null, project.Clips[frozen], 0, frozen);
        Check(first.GetPixelSpan().SequenceEqual(second.GetPixelSpan()), "freeze changed the projected screen pixels");
    }

    static void VerifyLinkedTiming(Project original)
    {
        var p = original.Snapshot();
        var clip = p.Clips.Single();
        p.Effects.Clear();
        var camera = p.PlaceLayout(clip, .22, LayoutPreset.Split(true), true)!;
        var card = p.Partner(camera)!;
        Check(camera.Kind == EffectKind.Camera && card.IsScreenMotion && camera.LayoutLink != null, "missing linked pair");
        var zoom = new EffectSpan { Group = clip.Group, Start = .22, End = camera.End, Kind = EffectKind.Motion,
            Scene = clip.Scene with { Zoom = 2.1, AutoZoom = false, EnterDuration = 1, ExitDuration = .5 } };
        p.Effects.Add(zoom);
        var reference = p.Snapshot();
        using var before = new Composer(reference);
        p.SplitEffect(camera, .39);
        p.SplitEffect(zoom, .62);
        p.CompleteEdit();
        Check(p.Effects.Count == 6 && p.Effects.Count(e => p.Partner(e) != null) == 4, "split link membership");
        using var after = new Composer(p);
        for (int i = 0; i < 170; i++)
        {
            double t = i / 60d;
            var c1 = CameraLayout.At(reference, reference.Clips[0], t, 1280, 720, 1.6);
            var c2 = CameraLayout.At(p, clip, t, 1280, 720, 1.6);
            var s1 = before.ScreenAt(reference.Clips[0], t, clip.Scene);
            var s2 = after.ScreenAt(clip, t, clip.Scene);
            Check(Math.Abs(c1.Box.MidX - c2.Box.MidX) < .001 && Math.Abs(c1.Box.Width - c2.Box.Width) < .001 &&
                Math.Abs(c1.Opacity - c2.Opacity) < .0001 && Math.Abs(s1.Scale - s2.Scale) < .000001 &&
                Math.Abs(s1.CanvasX - s2.CanvasX) < .000001 &&
                Math.Abs(before.InspectCamera(t).Span - after.InspectCamera(t).Span) < .000001,
                "paired timing restarted at frame " + i);
        }
        var custom = LayoutPreset.From(" user ", camera.Scene, card.Scene);
        Check(custom.Name == "user" && custom.ScreenX == 1 && custom.Scale == .66 && custom.CameraX == .16,
            "layout did not round-trip");
        p.Unlink(camera);
        Check(p.Partner(camera) == null && card.LayoutLink == null && p.Effects.Count(e => e.LayoutLink != null) == 2,
            "unlink modified the other pair");
        var source = new ProjectAsset(Guid.NewGuid(), "Overlay", "screen.mp4", "video", 4, 1920, 1080, false) { RecordingId = Guid.Empty };
        p.Assets.Add(source);
        var lower = new Layer { Kind = "video", Start = .1, End = 3, AssetId = source.Id, X = .25, Y = .5, Size = .3, Shape = "original" };
        var active = lower with { Id = Guid.NewGuid(), Start = .2, End = 2.8, X = .6, Size = .25 };
        p.Layers.AddRange([lower, active]);
        p.Effects.Add(new() { Group = clip.Group, Kind = EffectKind.Motion, Start = .5, End = 2.5,
            Scene = new() { ZoomOverlay = true, Zoom = 2, FocusX = .5, FocusY = .5,
                EnterDuration = .5, ExitDuration = .5, ZoomEasing = new() { Preset = "linear" } } });
        using var overlays = new Composer(p);
        foreach (var (t, size) in new[] { (.25, .25), (.75, .375), (1.0, .5), (1.9, .5), (2.25, .375), (2.6, .25) })
            Check(Math.Abs(overlays.VideoBounds(active, t, 1280, 720).Width - 1280 * size) < .01 &&
                Math.Abs(overlays.VideoBounds(lower, t, 1280, 720).Width - 384) < .01 &&
                Math.Abs(before.InspectCamera(t).Span - overlays.InspectCamera(t).Span) < .0001,
                "top video zoom interfered with the screen or lower video");
        active.Opacity = 0;
        Check(p.FrontVideo(1.3) == lower && Math.Abs(overlays.VideoBounds(lower, 1.3, 1280, 720).Width - 768) < .01,
            "hidden video took the overlay zoom");
    }
}
