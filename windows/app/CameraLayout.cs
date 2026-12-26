using System;
using System.Linq;
using SkiaSharp;

namespace DogSC;

// The editor hit test, scrubbing and full-resolution compositor use the same
// rectangle, including intermediate positions during a camera transition.
internal readonly record struct CameraLayout(SKRect Box, float Radius, float Opacity)
{
    static float Edge(Scene s, float stage, float dimension, float unit) =>
        Math.Min(unit * .035f + (float)Math.Clamp(s.CameraBorder, 0, 18) * unit / 1080, Math.Max(0, (stage - dimension) / 2));

    internal static double Position(Scene s, double center, float stage, float dimension, float unit)
    {
        if (!s.CameraDocked) return Math.Clamp(center, 0, 1);
        var margin = Edge(s, stage, dimension, unit);
        var travel = stage - dimension - 2 * margin;
        return Math.Abs(travel) < .0001 ? .5 : Math.Clamp((center * stage - dimension / 2 - margin) / travel, 0, 1);
    }

    // DogSC CameraMotion.resolve and CompositionScene.evaluateCamera.
    // A position of 0 or 1 docks the card with its border inside the stage.
    internal static float DockAspect(string shape, double aspect) => shape switch
    {
        "circle" or "square" => 1, "wide" => 1.5f, "portrait" => .72f, _ => (float)Math.Max(.01, aspect)
    };

    static CameraLayout Dock(Scene s, float w, float h, double aspect, float alpha, double magnification)
    {
        float unit = Math.Min(w, h);
        float height = unit * (float)Math.Clamp(s.CameraSize * magnification, 72d / 1080, 1.2);
        float width = height * DockAspect(s.CameraShape, aspect);
        float fit = Math.Min(1, Math.Min(w * 1.2f / width, h * 1.2f / height));
        width *= fit; height *= fit;
        float insetX = Edge(s, w, width, unit), insetY = Edge(s, h, height, unit);
        float x = s.CameraX < 0 ? (s.CameraCorner.EndsWith("L") ? 0 : 1) : (float)Math.Clamp(s.CameraX, 0, 1);
        float y = s.CameraY < 0 ? (s.CameraCorner.StartsWith("T") ? 0 : 1) : (float)Math.Clamp(s.CameraY, 0, 1);
        float radius = Math.Min(width, height) * .5f * (s.CameraShape == "circle" ? 1 : (float)Math.Clamp(s.CameraRoundness, 0, 1));
        return new(SKRect.Create(insetX + x * (w - width - 2 * insetX),
            insetY + y * (h - height - 2 * insetY), width, height), radius, alpha);
    }

    static CameraLayout Resolve(Scene s, float w, float h, double aspect, double screenZoom, bool? forceFullscreen = null)
    {
        float alpha = s.CameraHidden ? 0 : (float)Math.Clamp(s.CameraOpacity, 0, 1);
        if (forceFullscreen ?? s.CameraFullscreen) return new(SKRect.Create(w, h), 0, alpha);
        double progress = Math.Clamp((screenZoom - 1) / .565, 0, 1);
        double linked = 1 + (Math.Clamp(s.CameraScaleDuringZoom, .1, 2) - 1) * progress;
        if (s.CameraDocked) return Dock(s, w, h, aspect, alpha, linked);
        float width = w * (float)Math.Clamp(s.CameraSize * linked, .02, .95);
        float height = s.CameraShape switch
        {
            "circle" or "square" => width,
            "portrait" => width * 4 / 3,
            "wide" => width * 9 / 16,
            _ => width / (float)Math.Max(.01, aspect)
        };
        float gap = Math.Min(w, h) * .035f;
        float scale = Math.Min(1, Math.Min((w - 2 * gap) / width, (h - 2 * gap) / height));
        width *= scale; height *= scale;
        float x = s.CameraCorner.EndsWith("L") ? gap : w - gap - width;
        float y = s.CameraCorner.StartsWith("T") ? gap : h - gap - height;
        if (s.CameraX >= 0) x = (float)Math.Clamp(s.CameraX * w - width / 2, 0, Math.Max(0, w - width));
        if (s.CameraY >= 0) y = (float)Math.Clamp(s.CameraY * h - height / 2, 0, Math.Max(0, h - height));
        float radius = s.CameraShape == "circle" ? width / 2 : (float)(Math.Min(width, height) * .5 * Math.Clamp(s.CameraRoundness, 0, 1));
        return new(SKRect.Create(x, y, width, height), radius, alpha);
    }
    static CameraLayout Mix(CameraLayout a, CameraLayout b, double progress)
    {
        double t = Composer.CubicBezierEase(progress);
        float Blend(float start, float end) => (float)(start + (end - start) * t);
        if (b.Opacity < .01f) return a with { Opacity = Blend(a.Opacity, 0) };
        if (a.Opacity < .01f) return b with { Opacity = Blend(0, b.Opacity) };
        return new(new SKRect(Blend(a.Box.Left, b.Box.Left), Blend(a.Box.Top, b.Box.Top), Blend(a.Box.Right, b.Box.Right),
            Blend(a.Box.Bottom, b.Box.Bottom)), Blend(a.Radius, b.Radius), Blend(a.Opacity, b.Opacity));
    }
    internal static CameraLayout At(Project p, Clip clip, double source, float width, float height, double aspect, double screenZoom = 1)
    {
        if (p.CameraAperture(clip) is { Enabled: true } crop) aspect *= crop.Width / crop.Height;
        var basis = Resolve(clip.Scene, width, height, aspect, screenZoom, clip.PrimaryCamera ? !clip.Scene.PrimaryInset : null);
        var span = p.EffectAt(EffectKind.Camera, source, clip.Group);
        if (span == null)
        {
            if (!clip.Scene.CameraIntro || (clip.PrimaryCamera ? !clip.Scene.PrimaryInset : clip.Scene.CameraFullscreen) || clip.Frozen ||
                p.Opening is { Enabled: true } opening && opening.Included.Contains("camera")) return basis;
            double u = Math.Clamp((source - clip.Start) / clip.Speed / .45, 0, 1);
            var rect = basis.Box;
            rect.Offset(0, (float)(1 - u * u * (3 - 2 * u)) * rect.Height);
            return basis with { Box = rect };
        }
        var target = Resolve(span.Scene, width, height, aspect, screenZoom);
        double elapsed = (source - span.Origin) / clip.Speed, duration = (span.Finish - span.Origin) / clip.Speed;
        double leave = Math.Clamp(span.Scene.CameraExitDuration, 0, duration);
        double enter = Math.Clamp(span.Scene.CameraEnterDuration, 0, duration - leave);
        if (elapsed < enter && enter > .00001)
        {
            var previous = p.Effects.LastOrDefault(e => e.Kind == EffectKind.Camera && e.Group == clip.Group &&
                e.Id != span.Id && Math.Abs(e.End - span.Origin) < .0001 && e.Scene.CameraExitDuration < .0001);
            if (previous != null) basis = Resolve(previous.Scene, width, height, aspect, screenZoom);
            return Mix(basis, target, span.Phase(elapsed / enter));
        }
        return leave > .00001 && elapsed > duration - leave ? Mix(basis, target, 1 - span.Phase(1 - (duration - elapsed) / leave, true)) : target;
    }

    internal static CameraLayout Display(Project p, Clip clip, double source, Scene scene, float width, float height,
        double aspect, double insetWeight, double screenZoom = 1, Scene? previous = null, double progress = 1)
    {
        var native = At(p, clip, source, width, height, aspect, screenZoom);
        if (previous != null && progress < 1)
        {
            double ratio = aspect;
            if (p.CameraAperture(clip) is { Enabled: true } aperture) ratio *= aperture.Width / aperture.Height;
            double Aspect(Scene s) => s.CameraFullscreen ? width / height : DockAspect(s.CameraShape, ratio);
            double full = (previous.CameraFullscreen ? 1 - progress : 0) + (scene.CameraFullscreen ? progress : 0);
            float corners = (float)((previous.CameraFullscreen ? 0 : previous.CameraShape == "circle" ? 1 : previous.CameraRoundness) *
                (1 - progress) + (scene.CameraFullscreen ? 0 : clip.Scene.CameraShape == "circle" ? 1 : clip.Scene.CameraRoundness) * progress);
            var shaped = Resolve(scene with { CameraShape = "rounded" }, width, height,
                Aspect(previous) * (1 - progress) + Aspect(scene) * progress, screenZoom, false);
            var r = shaped.Box;
            float LerpTo(float a, float b) => (float)(a + (b - a) * full);
            var rect = new SKRect(LerpTo(r.Left, 0), LerpTo(r.Top, 0), LerpTo(r.Right, width), LerpTo(r.Bottom, height));
            native = new(rect, Math.Min(rect.Width, rect.Height) * .5f * Math.Clamp(corners, 0, 1), shaped.Opacity);
        }
        if (insetWeight <= 0 || native.Box.Width < width - .001f || native.Box.Height < height - .001f) return native;
        if (p.CameraAperture(clip) is { Enabled: true } crop) aspect *= crop.Width / crop.Height;
        return Mix(native, Resolve(scene, width, height, aspect, screenZoom, false), insetWeight);
    }
}
