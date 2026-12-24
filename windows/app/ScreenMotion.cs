using System;
using SkiaSharp;

namespace DogSC;

// DogSC ScreenMotionState and ScreenProjection. A pose moves the complete
// framed screen. It does not crop the source or replace an active zoom.
// Carry both position and position × scale so the projected centre travels
// linearly between two differently sized cards in any canvas aspect ratio.
public readonly record struct ScreenPose(double X, double Y, double Scale, double ScaledX, double ScaledY,
    double Pitch, double Yaw, double Roll, double Perspective)
{
    internal static ScreenPose Rest => new(0, 0, 1, 0, 0, 0, 0, 0, .65);
    internal static ScreenPose Target(Scene scene, double x, double y)
    {
        double dx = Math.Clamp(x, 0, 1) - .5, dy = Math.Clamp(y, 0, 1) - .5;
        double scale = Math.Clamp(scene.Zoom, .2, 4);
        bool live = scene.DynamicTilt && scene.FollowCursor;
        double pitch = live ? Math.Clamp(scene.TiltY + dy * 12, -35, 35) : Math.Clamp(scene.TiltY, -89, 89);
        double yaw = live ? Math.Clamp(scene.Tilt - dx * 16, -45, 45) : Math.Clamp(scene.Tilt, -89, 89);
        return new(dx, dy, scale, dx * scale, dy * scale, pitch, yaw, scene.Roll % 360,
            Math.Clamp(scene.Perspective, 0, 2));
    }

    internal ScreenPose To(ScreenPose target, double fraction)
    {
        double Mix(double a, double b) => a + (b - a) * fraction;
        return new(Mix(X, target.X), Mix(Y, target.Y), Mix(Scale, target.Scale),
            Mix(ScaledX, target.ScaledX), Mix(ScaledY, target.ScaledY),
            Mix(Pitch, target.Pitch), Mix(Yaw, target.Yaw), Mix(Roll, target.Roll), Mix(Perspective, target.Perspective));
    }

    internal SKMatrix Project(SKRect outer, float width, float height, float border)
    {
        double scale = Math.Clamp(Scale, .2, 4);
        double cx = outer.MidX + X * width - ScaledX * (outer.Width + border);
        double cy = outer.MidY + Y * height - ScaledY * (outer.Height + border);
        const double rad = Math.PI / 180;
        var (sx, cxr) = Math.SinCos(Math.Clamp(Pitch, -89, 89) * rad);
        var (sy, cyr) = Math.SinCos(Math.Clamp(Yaw, -89, 89) * rad);
        var (sz, czr) = Math.SinCos(Roll * rad);
        // X, then Y, then Z. For z=0 the projective denominator is linear
        // in x/y. Bound it over the four corners, even for extreme controls.
        double px = sy, py = -sx * cyr;
        double depth = Math.Clamp(Perspective, 0, 2) / (2 * Math.Max(1, Math.Max(outer.Width, outer.Height)));
        double extent = (Math.Abs(px) * outer.Width + Math.Abs(py) * outer.Height) / 2;
        if (extent * depth > .88) depth = .88 / extent;
        var m = SKMatrix.CreateIdentity();
        m.ScaleX = (float)(scale * cyr * czr);
        m.SkewX = (float)(scale * (sx * sy * czr - cxr * sz));
        m.SkewY = (float)(scale * cyr * sz);
        m.ScaleY = (float)(scale * (sx * sy * sz + cxr * czr));
        m.Persp0 = (float)(px * depth);
        m.Persp1 = (float)(py * depth);
        return SKMatrix.Concat(SKMatrix.CreateTranslation((float)cx, (float)cy),
            SKMatrix.Concat(m, SKMatrix.CreateTranslation(-outer.MidX, -outer.MidY)));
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
                return ScreenPose.Target(target, point.X, point.Y);
            }
            return ScreenPose.Target(target, target.FocusX, target.FocusY);
        }
        var goal = Target(s, time);
        const double adjacent = .12;
        bool inherited = index > 0 && Math.Abs(moves[index - 1].End - current.Start) <= adjacent;
        bool next = index + 1 < moves.Length && Math.Abs(moves[index + 1].Start - current.End) <= adjacent;
        double duration = Math.Max(.001, (current.End - current.Start) / clip.Speed);
        double progress = Math.Clamp((time - current.Start) / clip.Speed, 0, duration);
        double enter = Math.Clamp(s.EnterDuration, 0, 5), exit = next ? 0 : Math.Clamp(s.ExitDuration, 0, 5);
        double fit = duration / Math.Max(duration, enter + exit);
        enter = s.PushIn ? duration : enter * fit;
        exit = s.PushIn ? 0 : exit * fit;
        var easing = s.ZoomEasing ?? ZoomCurve.Legacy;
        if (enter > 0 && progress < enter)
        {
            var previous = inherited ? Target(moves[index - 1].Scene, current.Start) : rest;
            double t = s.PushIn ? CubicBezierEase(progress / enter, .28, .08, .72, .92) : easing.At(progress / enter);
            return previous.To(goal, t);
        }
        if (exit > 0 && progress > duration - exit) return goal.To(rest, easing.At(1 - (duration - progress) / exit));
        return goal;
    }
}
