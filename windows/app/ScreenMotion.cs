using System;
using SkiaSharp;

namespace DogSC;

// DogSC ScreenMotionState and ScreenProjection. A pose moves the complete
// framed screen. It does not crop the source or replace an active zoom.
// Carry both position and position × scale so the projected centre travels
// linearly between two differently sized cards in any canvas aspect ratio.
public readonly record struct ScreenPose(double X, double Y, double Scale, double ScaledX, double ScaledY,
    double Pitch, double Yaw, double Roll, double Perspective, double CanvasX, double CanvasY,
    double DecorationX, double DecorationY, double Placement)
{
    internal static ScreenPose Rest => new(0, 0, 1, 0, 0, 0, 0, 0, .65, 0, 0, 0, 0, 1);
    internal static ScreenPose Target(Scene scene, double x, double y, double baseScale = 1)
    {
        double dx = Math.Clamp(x, 0, 1) - .5, dy = Math.Clamp(y, 0, 1) - .5;
        double scale = Math.Clamp(scene.Zoom, .2, 4);
        bool live = scene.DynamicTilt && scene.FollowCursor;
        double pitch = live ? Math.Clamp(scene.TiltY + dy * 12, -35, 35) : Math.Clamp(scene.TiltY, -89, 89);
        double yaw = live ? Math.Clamp(scene.Tilt - dx * 16, -45, 45) : Math.Clamp(scene.Tilt, -89, 89);
        // The camera pivots at the chosen content point. Large magnifications
        // move that point into the central safe area instead of hiding it
        // behind the frame. Never divide by (canvas width - card width).
        double inset = 1 - Math.Clamp((scale - 1) / 2, 0, 1) * .62;
        double relative = scale / Math.Clamp(baseScale, .1, 4);
        return new(dx, dy, relative, dx * relative, dy * relative, pitch, yaw, scene.Roll % 360,
            Math.Clamp(scene.Perspective, 0, 2), dx * inset, dy * inset, dx * inset * relative, dy * inset * relative, 0);
    }

    internal ScreenPose To(ScreenPose target, double fraction)
    {
        double Mix(double a, double b) => a + (b - a) * fraction;
        double Angle(double a, double b) => a + Math.IEEERemainder(b - a, 360) * fraction;
        bool fromBase = Placement == 1;
        double Anchor(double a, double b) => fromBase ? b : target.Placement == 1 ? a : Mix(a, b);
        return new(Anchor(X, target.X), Anchor(Y, target.Y), Mix(Scale, target.Scale),
            Mix(ScaledX, target.ScaledX), Mix(ScaledY, target.ScaledY),
            Angle(Pitch, target.Pitch), Angle(Yaw, target.Yaw), Angle(Roll, target.Roll), Mix(Perspective, target.Perspective),
            Mix(CanvasX, target.CanvasX), Mix(CanvasY, target.CanvasY), Mix(DecorationX, target.DecorationX),
            Mix(DecorationY, target.DecorationY), Mix(Placement, target.Placement));
    }

    internal SKMatrix Project(SKRect outer, float width, float height, float border, float titleBar = 0)
    {
        double scale = Math.Clamp(Scale, .05, 40);
        double cx = width / 2 + Placement * (outer.MidX - width / 2) + CanvasX * width
            - ScaledX * outer.Width - DecorationX * border;
        double cy = height / 2 + Placement * (outer.MidY - height / 2) + CanvasY * height
            - ScaledY * (outer.Height - titleBar) - DecorationY * (titleBar + border);
        double pivotX = X * outer.Width;
        double pivotY = Y * (outer.Height - titleBar) + titleBar / 2;
        const double rad = Math.PI / 180;
        var (sx, cxr) = Math.SinCos(Math.Clamp(Pitch, -89, 89) * rad);
        var (sy, cyr) = Math.SinCos(Math.Clamp(Yaw, -89, 89) * rad);
        var (sz, czr) = Math.SinCos(Roll * rad);
        // X, then Y, then Z. For z=0 the projective denominator is linear
        // in x/y. Bound it over the four corners, even for extreme controls.
        double px = sy, py = -sx * cyr;
        double depth = Math.Clamp(Perspective, 0, 2) / (2 * Math.Max(1, Math.Max(outer.Width, outer.Height)));
        double extent = (Math.Abs(px) * outer.Width + Math.Abs(py) * outer.Height) / 2 + px * pivotX + py * pivotY;
        if (extent * depth > .88) depth = .88 / extent;
        var m = SKMatrix.CreateIdentity();
        m.ScaleX = (float)(scale * cyr * czr);
        m.SkewX = (float)(scale * (sx * sy * czr - cxr * sz));
        m.SkewY = (float)(scale * cyr * sz);
        m.ScaleY = (float)(scale * (sx * sy * sz + cxr * czr));
        m.Persp0 = (float)(px * depth);
        m.Persp1 = (float)(py * depth);
        return SKMatrix.Concat(SKMatrix.CreateTranslation((float)(cx + scale * pivotX), (float)(cy + scale * pivotY)),
            SKMatrix.Concat(m, SKMatrix.CreateTranslation((float)(-outer.MidX - pivotX), (float)(-outer.MidY - pivotY))));
    }
}

internal sealed partial class Composer
{
    internal ScreenPose ScreenAt(Clip clip, double time, Scene scene)
    {
        var rest = scene.FrozenScreen ?? ScreenPose.Rest;
        var track = Group(clip.Group);
        if (track == null) return rest;
        int index = track.ActiveSpatial(time);
        if (index < 0) return rest;
        var moves = track.Spatial;
        var current = moves[index];
        var s = current.Scene;
        ScreenPose Target(Scene target, double t)
        {
            if (target.FollowCursor)
            {
                var point = Pointer(clip).SmoothCursorAt(clip.Sample(t) + scene.CursorOffset);
                return ScreenPose.Target(target, point.X, point.Y, scene.ContentScale);
            }
            return ScreenPose.Target(target, target.FocusX, target.FocusY, scene.ContentScale);
        }
        var goal = Target(s, time);
        double adjacent = clip.Speed / 120;
        int before = index - 1, after = index + 1;
        while (before >= 0 && moves[before].Start >= current.Origin - .00001) before--;
        while (after < moves.Length && moves[after].Start < current.Finish - adjacent) after++;
        bool inherited = before >= 0 && Math.Abs(moves[before].End - current.Origin) <= adjacent;
        bool next = after < moves.Length && Math.Abs(moves[after].Start - current.Finish) <= adjacent;
        double duration = Math.Max(.001, (current.Finish - current.Origin) / clip.Speed);
        double progress = Math.Clamp((time - current.Origin) / clip.Speed, 0, duration);
        double enter = Math.Clamp(s.EnterDuration, 0, 5), exit = next ? 0 : Math.Clamp(s.ExitDuration, 0, 5);
        double fit = duration / Math.Max(duration, enter + exit);
        bool imported = current.Timing?.Imported == true;
        exit = s.PushIn && !imported ? 0 : imported ? Math.Min(duration, exit) : exit * fit;
        enter = s.PushIn ? Math.Max(.001, duration - exit - (current.Timing?.Hold ?? 0) / clip.Speed) :
            imported ? Math.Min(enter, duration - exit) : enter * fit;
        var easing = s.ZoomEasing ?? ZoomCurve.Legacy;
        if (enter > 0 && progress < enter)
        {
            var previous = inherited ? Target(moves[before].Scene, current.Origin) : rest;
            double phase = current.Phase(progress / enter);
            double t = s.PushIn ? CubicBezierEase(phase, .28, .08, .72, .92) : easing.At(phase);
            return previous.To(goal, t);
        }
        if (exit > 0 && progress > duration - exit) return goal.To(rest, easing.At(current.Phase(1 - (duration - progress) / exit, true)));
        return goal;
    }
}
