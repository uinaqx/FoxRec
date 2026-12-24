using System;
using System.IO;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Composer
{
    // Adapt DogSC's SegmentAppearanceTransition and RecordingAspectTransitions.
    // The picture and the crop always belong to the incoming clip. Only the
    // frame, layout and camera measurements interpolate on the output clock.
    internal const double CardTime = .24;
    internal const double CameraTime = .36;
    readonly record struct ShapeChange(double Start, double From, double To)
    {
        internal double Value(double time) => Lerp(From, To, Smoothstep((time - Start) / CardTime));
    }
    ShapeChange[]? shapes;
    static bool Card(Clip clip) => !clip.Frozen && !clip.PlainInsert && !clip.PrimaryCamera && !clip.Scene.ScreenHidden;
    static string Family(string style) => style switch
    {
        "phone" or "tablet" => "device", "window" or "windowDark" or "windows" => "window",
        "browser" or "browserDark" => "browser", _ => ""
    };

    ShapeChange[] ShapeChanges()
    {
        var result = new ShapeChange[project.Clips.Count];
        Clip? previous = null;
        double start = 0;
        ShapeChange last = default;
        for (int i = 0; i < result.Length; ++i)
        {
            var clip = project.Clips[i];
            string family = Family(clip.Scene.MockupStyle);
            if (!Card(clip) || family.Length == 0 || clip.OverlayOrigin != null)
                previous = null;
            else
            {
                var source = project.Source(clip);
                var crop = SourceCrop(clip.Scene);
                double ratio = (source?.Width ?? project.Width) * (double)crop.Width /
                    Math.Max(.01, (source?.Height ?? project.Height) * (double)crop.Height);
                if (previous == null || Family(previous.Scene.MockupStyle) != family)
                    last = new(start, ratio, ratio);
                else if (previous.SourceId != clip.SourceId || previous.Scene.MockupStyle != clip.Scene.MockupStyle ||
                    Math.Abs(last.To - ratio) > 1e-7)
                    last = new(start, last.Value(start), ratio);
                result[i] = last;
                previous = clip;
            }
            start += clip.Length;
        }
        return result;
    }

    internal double CardAspect(int index, double time)
    {
        var transition = (shapes ??= ShapeChanges())[index];
        if (transition.From == transition.To || time >= transition.Start + CardTime) return 0;
        return transition.Value(time);
    }

    internal static SKRect FitCard(SKRect rect, double visibleAspect)
    {
        if (!(visibleAspect > 0)) return rect;
        float w = Math.Min(rect.Width, (float)(rect.Height * visibleAspect));
        float h = Math.Min(rect.Height, (float)(rect.Width / visibleAspect));
        return SKRect.Create(rect.MidX - w / 2, rect.MidY - h / 2, w, h);
    }

    static string Tint(string before, string after, double t)
    {
        if (before == after || !SKColor.TryParse(before, out var a) || !SKColor.TryParse(after, out var b)) return after;
        int Channel(byte x, byte y) => (int)Math.Round(Lerp(x, y, t), MidpointRounding.AwayFromZero);
        return $"#{Channel(a.Red, b.Red):X2}{Channel(a.Green, b.Green):X2}{Channel(a.Blue, b.Blue):X2}";
    }

    internal static Scene BlendCard(Scene a, Scene b, double elapsed)
    {
        if (elapsed < 0 || elapsed >= CardTime || a == b) return b;
        double t = Smoothstep(elapsed / CardTime);
        bool sameBackdrop = a.BackgroundImage == b.BackgroundImage && a.Material == b.Material;
        bool sameFrame = a.MockupStyle == b.MockupStyle;
        var detail = b.FrameDetail;
        if (sameFrame && a.FrameDetail is { } from && detail != null)
            detail = detail with
            {
                Toolbar = Lerp(from.Toolbar, detail.Toolbar, t),
                OuterRadius = Lerp(from.OuterRadius, detail.OuterRadius, t),
                ContentRadius = Lerp(from.ContentRadius, detail.ContentRadius, t)
            };
        double shadow = Lerp(a.Shadow ? a.ShadowStrength : 0, b.Shadow ? b.ShadowStrength : 0, t);
        return b with
        {
            Padding = Lerp(a.Padding, b.Padding, t), ContentScale = Lerp(a.ContentScale, b.ContentScale, t),
            ContentX = Lerp(a.ContentX, b.ContentX, t), ContentY = Lerp(a.ContentY, b.ContentY, t),
            Radius = Lerp(a.Radius, b.Radius, t), BorderWidth = Lerp(a.BorderWidth, b.BorderWidth, t),
            BorderColor = Tint(a.BorderColor, b.BorderColor, t), BorderOpacity = Lerp(a.BorderOpacity, b.BorderOpacity, t),
            Shadow = shadow > 0, ShadowStrength = shadow, BackgroundBlur = Lerp(a.BackgroundBlur, b.BackgroundBlur, t),
            MaterialScale = sameBackdrop ? Lerp(a.MaterialScale, b.MaterialScale, t) : b.MaterialScale,
            MaterialOpacity = sameBackdrop ? Lerp(a.MaterialOpacity, b.MaterialOpacity, t) : b.MaterialOpacity,
            FrameScale = sameFrame ? Lerp(a.FrameScale, b.FrameScale, t) : b.FrameScale, FrameDetail = detail
        };
    }

    static Scene BlendCamera(Scene a, Scene b, double t) => b with
    {
        CameraSize = Lerp(a.CameraSize, b.CameraSize, t),
        CameraX = Lerp(a.CameraX < 0 ? a.CameraCorner.EndsWith("L") ? 0 : 1 : a.CameraX,
                       b.CameraX < 0 ? b.CameraCorner.EndsWith("L") ? 0 : 1 : b.CameraX, t),
        CameraY = Lerp(a.CameraY < 0 ? a.CameraCorner.StartsWith("T") ? 0 : 1 : a.CameraY,
                       b.CameraY < 0 ? b.CameraCorner.StartsWith("T") ? 0 : 1 : b.CameraY, t),
        CameraRoundness = Lerp(a.CameraShape == "circle" ? 1 : a.CameraRoundness, b.CameraShape == "circle" ? 1 : b.CameraRoundness, t),
        CameraBorder = Lerp(a.CameraBorder, b.CameraBorder, t), CameraShadow = Lerp(a.CameraShadow, b.CameraShadow, t),
        CameraScaleDuringZoom = Lerp(a.CameraScaleDuringZoom, b.CameraScaleDuringZoom, t),
        CameraZoom = Lerp(a.CameraZoom, b.CameraZoom, t),
        CameraBeauty = Lerp(a.CameraBeauty, b.CameraBeauty, t), CameraLight = Lerp(a.CameraLight, b.CameraLight, t),
        CameraPanX = Lerp(a.CameraPanX, b.CameraPanX, t), CameraPanY = Lerp(a.CameraPanY, b.CameraPanY, t),
        CameraOpacity = Lerp(a.CameraOpacity, b.CameraOpacity, t)
    };

    internal Scene CutStyle(int index, double elapsed, Scene s, bool hasCamera, out Scene? previousCamera, out double cameraProgress)
    {
        previousCamera = null;
        cameraProgress = 1;
        if (index <= 0 || elapsed < 0 || elapsed >= CameraTime) return s;
        var before = project.Clips[index - 1];
        var clip = project.Clips[index];
        if (!Card(clip) || !Card(before)) return s;
        s = BlendCard(before.Scene, s, elapsed);
        double duration = Math.Min(clip.Length, CameraTime);
        if (!hasCamera || elapsed >= duration || s.CameraHidden || before.Scene.CameraHidden || clip.Scene == before.Scene ||
            !before.Scene.CameraDocked || !s.CameraDocked ||
            project.EffectAt(EffectKind.Camera, clip.Start + elapsed * clip.Speed, clip.Group) != null ||
            !File.Exists(project.Track(before, "camera.mp4"))) return s;
        cameraProgress = Smoothstep(elapsed / duration);
        previousCamera = before.Scene;
        return BlendCamera(before.Scene, s, cameraProgress);
    }
}
