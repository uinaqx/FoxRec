using System;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Composer
{
    readonly record struct Geometry(SKRect Crop, string Mockup, bool Window, float FrameScale,
        float TitleBar, SKRect Outer, SKRect Box, float Radius, SKMatrix Projection)
    {
        public FrameAppearance.Metrics? Trim { get; init; }
    }

    Geometry LayoutScreen(Clip clip, double source, Scene s, float w, float h, double camTiltX, double camTiltY, OpeningPose opening,
        double aspect = 0)
    {
        var input = project.Source(clip);
        float screenWidth = input?.Width ?? project.Width, screenHeight = input?.Height ?? project.Height;
        float unit = Math.Min(w, h);
        float pad = (float)Math.Clamp(s.Padding, 0, .35) * unit;
        double openingDur = Math.Clamp(s.OpeningDuration, .2, 4);
        bool legacy = project.Opening == null && s.Intro;
        double intro = legacy ? CubicBezierEase((source - project.EffectStart(EffectKind.Motion, clip, source)) / clip.Speed / openingDur) : 1;
        var crop = SourceCrop(s);
        if (aspect > 0) screenWidth = (float)(aspect * screenHeight * crop.Height / crop.Width);
        string mockup = !string.IsNullOrEmpty(s.MockupStyle) ? s.MockupStyle : (s.Frame ? "dark" : "");
        bool window = mockup is "window" or "windowDark" or "browser" or "browserDark" or "windows";
        float frameScale = (float)Math.Clamp(s.FrameScale, .4, 2);
        float titleBarH = window ? Math.Max(9, unit * (mockup.StartsWith("browser") ? .053f : .036f) * frameScale) : 0;
        if (window && s.FrameDetail is { } detail)
        {
            float edge = unit / 1080;
            float fitted = Math.Min(h - pad * 2, (w - pad * 2) * (screenHeight * crop.Height) / (screenWidth * crop.Width));
            titleBarH = Math.Clamp(46 * edge * frameScale * (float)Math.Clamp(detail.Toolbar, .65, 1.6),
                4 * edge, Math.Max(4 * edge, fitted * .25f));
        }
        double fit = Math.Min((w - pad * 2) / (screenWidth * crop.Width), Math.Max(1, h - pad * 2 - titleBarH) / (screenHeight * crop.Height))
            * (.9 + .1 * intro) * Math.Clamp(s.ContentScale, .1, 4);
        float sw = (float)(screenWidth * crop.Width * fit), sh = (float)(screenHeight * crop.Height * fit);
        float offsetX = legacy && s.OpeningPreset == "sideSlide" ? (float)((1 - intro) * w * .08) : 0;
        float offsetY = legacy && s.OpeningPreset == "converge" ? (float)((1 - intro) * h * .05) : 0;
        var frameBox = SKRect.Create((float)Math.Clamp(s.ContentX, 0, 1) * w - sw / 2 + offsetX,
            (float)Math.Clamp(s.ContentY, 0, 1) * h - (sh + titleBarH) / 2 + offsetY, sw, sh + titleBarH);
        if (opening != OpeningPose.Rest)
        {
            frameBox = opening.Move(frameBox, w, h);
            titleBarH *= (float)opening.Scale;
            frameScale *= (float)opening.Scale;
            sw *= (float)opening.Scale;
            sh *= (float)opening.Scale;
        }
        var box = SKRect.Create(frameBox.Left, frameBox.Top + titleBarH, sw, sh);
        float radius = (float)Math.Clamp(s.Radius, 0, .35) * unit * (float)opening.Scale;
        var trim = (window || mockup is "phone" or "tablet") && s.FrameDetail != null
            ? s.FrameDetail.Resolve(mockup, sw, sh, unit, (float)Math.Clamp(s.FrameScale, .4, 2), (float)opening.Scale)
            : (FrameAppearance.Metrics?)null;
        if (trim is { } border)
        {
            radius = border.Inner;
            frameBox.Inflate(border.Bezel, border.Bezel);
        }
        else if (mockup is "phone" or "tablet") radius = Math.Max(radius, Math.Min(sw, sh) * (mockup == "phone" ? .095f : .045f));
        var projection = SKMatrix.CreateIdentity();
        double tiltX = camTiltX + opening.RotateY + (legacy && s.OpeningPreset == "light3D" ? (1 - intro) * -14 : 0);
        double tiltY = camTiltY + opening.RotateX;
        if (Math.Abs(tiltX) > .01 || Math.Abs(tiltY) > .01)
        {
            float ax = (float)(Math.Clamp(tiltX, -35, 35) * Math.PI / 180);
            float ay = (float)(Math.Clamp(tiltY, -25, 25) * Math.PI / 180);
            var matrix = SKMatrix.CreateIdentity();
            matrix.ScaleX = (float)Math.Cos(ax);
            matrix.ScaleY = (float)Math.Cos(ay);
            matrix.Persp0 = (float)Math.Sin(ax) / Math.Max(w, h) * (.55f + (float)opening.Perspective);
            matrix.Persp1 = (float)Math.Sin(ay) / Math.Max(w, h) * (.55f + (float)opening.Perspective);
            projection = SKMatrix.Concat(SKMatrix.CreateTranslation(w / 2, h / 2),
                SKMatrix.Concat(matrix, SKMatrix.CreateTranslation(-w / 2, -h / 2)));
        }
        var card = ScreenAt(clip, source, s);
        if (card != ScreenPose.Rest)
        {
            var transform = card.Project(frameBox, w, h, (float)(s.BorderWidth * opening.Scale * unit / 600d), titleBarH);
            projection = SKMatrix.Concat(projection, transform);
        }
        return new(crop, mockup, window, frameScale, titleBarH, frameBox, box, radius, projection) { Trim = trim };
    }

    // Normalized recorded-screen coordinates into preview pixels. Use the
    // same layout and lens as rendering, including animation at this frame.
    internal SKMatrix ScreenMatrix(double time, float w, float h)
    {
        var (index, source) = project.Map(time);
        var clip = project.Clips[index];
        var scene = project.SceneAt(clip, source);
        var (left, top, span, tilt, tiltY) = InspectCamera(time);
        var frame = LayoutScreen(clip, source, scene, w, h, tilt, tiltY, Entrance("screen", time));
        var crop = frame.Crop;
        float sx = frame.Box.Width / ((float)span * crop.Width);
        float sy = frame.Box.Height / ((float)span * crop.Height);
        float tx = frame.Box.Left - (crop.Left + (float)left * crop.Width) * sx;
        float ty = frame.Box.Top - (crop.Top + (float)top * crop.Height) * sy;
        return SKMatrix.Concat(frame.Projection, SKMatrix.CreateScaleTranslation(sx, sy, tx, ty));
    }
}
