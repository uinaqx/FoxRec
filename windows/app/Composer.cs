using System;
using System.IO;
using System.Linq;
using SkiaSharp;

namespace DogSC;

internal sealed class Composer : IDisposable
{
    readonly Project project;
    readonly PointerTrack pointer;
    readonly SKPaint paint = new() { IsAntialias = true, FilterQuality = SKFilterQuality.Medium };
    SKBitmap? background;
    string? backgroundFile;
    SKBitmap? sticker;
    string? stickerFile;
    public Composer(Project p) { project = p; pointer = new(p.Folder); }

    static double Smoothstep(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    // Exact match to macOS DogSC ZoomBezierCurve.cubic (0.65, 0, 0.35, 1):
    // nonlinear ease-in-out with smooth acceleration and gentle deceleration.
    internal static double CubicBezierEase(double x, double x1 = 0.65, double y1 = 0.0, double x2 = 0.35, double y2 = 1.0)
    {
        double targetX = Math.Clamp(x, 0, 1);
        if (targetX <= 0 || targetX >= 1) return targetX;
        double t = targetX;
        for (int i = 0; i < 7; i++)
        {
            double inv = 1 - t;
            double cx = 3 * inv * inv * t * x1 + 3 * inv * t * t * x2 + t * t * t;
            double err = cx - targetX;
            if (Math.Abs(err) < 1e-5) break;
            double dx = 3 * inv * inv * x1 + 6 * inv * t * (x2 - x1) + 3 * t * t * (1 - x2);
            if (Math.Abs(dx) < 1e-5) break;
            double next = t - err / dx;
            if (next < 0 || next > 1) break;
            t = next;
        }
        double u = 1 - t;
        return Math.Clamp(3 * u * u * t * y1 + 3 * u * t * t * y2 + t * t * t, 0, 1);
    }

    static double Lerp(double a, double b, double t) => a + (b - a) * t;

    readonly record struct CameraPose(double Zoom, double FocusX, double FocusY, double Tilt, double TiltY, double Crop);

    // Frame a camera pose into a clamped normalized viewport rect [0..1]^2 before interpolation
    // (mirrors macOS ZoomViewportTransform.make so edge-to-edge pans move smoothly without boundary dwell).
    static (double Left, double Top, double Span) FramedViewport(CameraPose pose)
    {
        double zoom = Math.Clamp(pose.Zoom, 1, 6);
        double span = (1 - Math.Clamp(pose.Crop, 0, .4) * 2) / zoom;
        double left = Math.Clamp(pose.FocusX - span / 2, 0, 1 - span);
        double top = Math.Clamp(pose.FocusY - span / 2, 0, 1 - span);
        return (left, top, span);
    }

    CameraPose PoseForScene(Scene s, double autoZoom, double autoFx, double autoFy)
    {
        double zoom = Math.Max(1, s.Zoom) * (1 + (s.AutoZoom ? .6 * autoZoom : 0));
        double fx = s.AutoZoom && autoZoom > 0 ? autoFx : s.FocusX;
        double fy = s.AutoZoom && autoZoom > 0 ? autoFy : s.FocusY;
        return new(zoom, Math.Clamp(fx, 0, 1), Math.Clamp(fy, 0, 1), s.Tilt, s.TiltY, s.Crop);
    }

    // Evaluates the final nonlinearly interpolated camera viewport & 3D tilt, handling:
    // 1. Adjacent Motion effect spans (seamless hand-off without pulling back to 1x)
    // 2. Standalone Motion effect spans (cubic-bezier enter, hold, exit)
    // 3. Adjacent Primary Clips with different manual zoom/focus/tilt (nonlinear glide across clip cuts!)
    (double Left, double Top, double Span, double Tilt, double TiltY) EvaluateCamera(
        Clip clip, int clipIndex, double source, Scene effectiveScene, double autoZoom, double autoFx, double autoFy)
    {
        const double adjTol = 0.12;
        var motionSpans = project.Effects
            .Where(e => e.Kind == EffectKind.Motion && e.End > e.Start + 0.01)
            .OrderBy(e => e.Start)
            .ToList();

        int activeIdx = -1;
        for (int i = motionSpans.Count - 1; i >= 0; i--)
        {
            if (source >= motionSpans[i].Start && source < motionSpans[i].End) { activeIdx = i; break; }
        }

        // Case 1: Inside a Motion effect span
        if (activeIdx >= 0)
        {
            var cur = motionSpans[activeIdx];
            var curPose = PoseForScene(cur.Scene, autoZoom, autoFx, autoFy);
            var basePose = PoseForScene(clip.Scene, autoZoom, autoFx, autoFy);

            EffectSpan? prevSpan = activeIdx > 0 && Math.Abs(motionSpans[activeIdx - 1].End - cur.Start) <= adjTol
                ? motionSpans[activeIdx - 1] : null;
            bool touchesNext = activeIdx + 1 < motionSpans.Count && Math.Abs(cur.End - motionSpans[activeIdx + 1].Start) <= adjTol;

            double rel = (source - cur.Start) / clip.Speed;
            double dur = Math.Max(.05, (cur.End - cur.Start) / clip.Speed);
            double reqEnter = cur.Scene.EnterDuration > .01 ? cur.Scene.EnterDuration : (prevSpan != null ? .7 : 0);
            double enter = Math.Clamp(reqEnter, 0, Math.Min(3, dur));
            double exit = touchesNext ? 0 : Math.Clamp(cur.Scene.ExitDuration, 0, Math.Min(3, Math.Max(0, dur - enter * .5)));

            // Entry transition (from adjacent previous motion span OR previous clip end pose OR base clip)
            if (enter > .001 && rel < enter)
            {
                double p = CubicBezierEase(rel / enter);
                CameraPose fromPose;
                if (prevSpan != null)
                {
                    fromPose = PoseForScene(prevSpan.Scene, autoZoom, autoFx, autoFy);
                }
                else if (clipIndex > 0 && Math.Abs(cur.Start - clip.Start) <= adjTol)
                {
                    var prevClip = project.Clips[clipIndex - 1];
                    double prevEndSample = Math.Max(prevClip.Start, prevClip.End - 0.005);
                    var prevScene = project.SceneAt(prevClip, prevEndSample);
                    var prevPtr = pointer.At(prevEndSample + prevScene.CursorOffset);
                    fromPose = PoseForScene(prevScene, prevPtr.Zoom, prevPtr.FocusX, prevPtr.FocusY);
                }
                else
                {
                    fromPose = basePose;
                }
                return InterpolatePoses(fromPose, curPose, p);
            }
            // Exit transition (only when NOT touching a following motion span)
            if (exit > .001 && rel > dur - exit)
            {
                double p = CubicBezierEase((dur - rel) / exit);
                return InterpolatePoses(basePose, curPose, p);
            }
            var held = FramedViewport(curPose);
            return (held.Left, held.Top, held.Span, curPose.Tilt, curPose.TiltY);
        }

        // Case 2: Base primary clip — check if previous clip (or a motion span at its end) had a different camera pose!
        var curBasePose = PoseForScene(effectiveScene, autoZoom, autoFx, autoFy);
        if (clipIndex > 0)
        {
            var prevClip = project.Clips[clipIndex - 1];
            double prevEndSample = Math.Max(prevClip.Start, prevClip.End - 0.005);
            var prevScene = project.SceneAt(prevClip, prevEndSample);
            var prevPtr = pointer.At(prevEndSample + prevScene.CursorOffset);
            var prevPose = PoseForScene(prevScene, prevPtr.Zoom, prevPtr.FocusX, prevPtr.FocusY);

            bool differs =
                Math.Abs(prevPose.Zoom - curBasePose.Zoom) > 0.01 ||
                Math.Abs(prevPose.FocusX - curBasePose.FocusX) > 0.005 ||
                Math.Abs(prevPose.FocusY - curBasePose.FocusY) > 0.005 ||
                Math.Abs(prevPose.Tilt - curBasePose.Tilt) > 0.2 ||
                Math.Abs(prevPose.TiltY - curBasePose.TiltY) > 0.2;

            if (differs)
            {
                double clipRel = (source - clip.Start) / clip.Speed;
                double transDur = Math.Clamp(
                    effectiveScene.EnterDuration > 0.05 ? effectiveScene.EnterDuration : 0.7,
                    0.15,
                    Math.Max(0.15, clip.Length * 0.85));
                if (clipRel >= 0 && clipRel < transDur)
                {
                    double p = CubicBezierEase(clipRel / transDur);
                    return InterpolatePoses(prevPose, curBasePose, p);
                }
            }
        }
        else if (curBasePose.Zoom > 1.02)
        {
            // First clip with manual zoom: optional smooth entry if EnterDuration > 0
            double clipRel = (source - clip.Start) / clip.Speed;
            double transDur = Math.Clamp(effectiveScene.EnterDuration, 0, Math.Min(1.5, clip.Length * 0.5));
            if (transDur > 0.05 && clipRel >= 0 && clipRel < transDur)
            {
                double p = CubicBezierEase(clipRel / transDur);
                var neutral = new CameraPose(1, curBasePose.FocusX, curBasePose.FocusY, 0, 0, curBasePose.Crop);
                return InterpolatePoses(neutral, curBasePose, p);
            }
        }

        var vp = FramedViewport(curBasePose);
        return (vp.Left, vp.Top, vp.Span, curBasePose.Tilt, curBasePose.TiltY);
    }

    internal (double Left, double Top, double Span, double Tilt, double TiltY) InspectCamera(double timeline)
    {
        var (clipIndex, source) = project.Map(timeline);
        var clip = project.Clips[clipIndex];
        var scene = project.SceneAt(clip, source);
        var ptr = pointer.At(source + scene.CursorOffset);
        return EvaluateCamera(clip, clipIndex, source, scene, ptr.Zoom, ptr.FocusX, ptr.FocusY);
    }

    static (double Left, double Top, double Span, double Tilt, double TiltY) InterpolatePoses(CameraPose from, CameraPose to, double ease)
    {
        var a = FramedViewport(from);
        var b = FramedViewport(to);
        // Interpolate in viewport center + log-scale space so zoom feels perceptually constant while panning smoothly!
        double aCx = a.Left + a.Span / 2, aCy = a.Top + a.Span / 2;
        double bCx = b.Left + b.Span / 2, bCy = b.Top + b.Span / 2;
        double span = Math.Exp(Lerp(Math.Log(Math.Max(0.05, a.Span)), Math.Log(Math.Max(0.05, b.Span)), ease));
        double cx = Lerp(aCx, bCx, ease);
        double cy = Lerp(aCy, bCy, ease);
        double left = Math.Clamp(cx - span / 2, 0, 1 - span);
        double top = Math.Clamp(cy - span / 2, 0, 1 - span);
        return (left, top, span, Lerp(from.Tilt, to.Tilt, ease), Lerp(from.TiltY, to.TiltY, ease));
    }

    public void Draw(SKBitmap output, SKBitmap screen, SKBitmap? camera, Clip clip, double source, int clipIndex = -1)
    {
        if (clipIndex < 0) clipIndex = project.Clips.IndexOf(clip);
        var s = project.SceneAt(clip, source);
        float w = output.Width, h = output.Height, unit = Math.Min(w, h);
        using var canvas = new SKCanvas(output);
        if (!SKColor.TryParse(s.Background, out var bg)) bg = new SKColor(23, 54, 87);
        canvas.Clear(bg);
        using (var shader = SKShader.CreateLinearGradient(new(0, 0), new(w, h), [bg.WithAlpha(0), new SKColor(0, 0, 0, 100)], null, SKShaderTileMode.Clamp))
        {
            using var gradient = new SKPaint { Shader = shader }; canvas.DrawRect(0, 0, w, h, gradient);
        }
        if (s.Material != null) Materials.Draw(canvas, w, h, s, source);
        var bgFile = project.Asset(s.BackgroundImage);
        if (bgFile != backgroundFile)
        {
            background?.Dispose(); background = bgFile != null && File.Exists(bgFile) ? SKBitmap.Decode(bgFile) : null; backgroundFile = bgFile;
        }
        if (background != null)
        {
            float fill = Math.Max(w / background.Width, h / background.Height);
            var destination = SKRect.Create((w - background.Width * fill) / 2, (h - background.Height * fill) / 2, background.Width * fill, background.Height * fill);
            canvas.DrawBitmap(background, destination, paint);
        }
        var (p, click, idle, auto, focusX, focusY) = pointer.At(source + s.CursorOffset);
        var (x, y, span, camTiltX, camTiltY) = EvaluateCamera(clip, clipIndex, source, s, auto, focusX, focusY);

        float pad = (float)Math.Clamp(s.Padding, 0, .35) * unit;
        double openingDur = Math.Clamp(s.OpeningDuration, .2, 4);
        double intro = s.Intro ? CubicBezierEase((source - project.EffectStart(EffectKind.Motion, clip, source)) / clip.Speed / openingDur) : 1;
        double fit = Math.Min((w - pad * 2) / project.Width, (h - pad * 2) / project.Height) * (.9 + .1 * intro);
        float sw = (float)(project.Width * fit), sh = (float)(project.Height * fit);
        float offsetX = s.Intro && s.OpeningPreset == "sideSlide" ? (float)((1 - intro) * w * .08) : 0;
        float offsetY = s.Intro && s.OpeningPreset == "converge" ? (float)((1 - intro) * h * .05) : 0;
        var box = SKRect.Create((w - sw) / 2 + offsetX, (h - sh) / 2 + offsetY, sw, sh);
        float radius = (float)Math.Clamp(s.Radius, 0, .35) * unit;
        string mockup = !string.IsNullOrEmpty(s.MockupStyle) ? s.MockupStyle : (s.Frame ? "dark" : "");
        float titleBarH = mockup == "window" ? Math.Max(14, unit * .034f) : 0;
        var frameBox = mockup == "window" ? SKRect.Create(box.Left, box.Top - titleBarH * .5f, box.Width, box.Height + titleBarH) : box;
        if (mockup == "window") box = SKRect.Create(frameBox.Left, frameBox.Top + titleBarH, frameBox.Width, frameBox.Height - titleBarH);
        canvas.Save();
        double tiltX = camTiltX + (s.Intro && s.OpeningPreset == "light3D" ? (1 - intro) * -14 : 0);
        double tiltY = camTiltY;
        if (Math.Abs(tiltX) > .01 || Math.Abs(tiltY) > .01)
        {
            float ax = (float)(Math.Clamp(tiltX, -35, 35) * Math.PI / 180);
            float ay = (float)(Math.Clamp(tiltY, -25, 25) * Math.PI / 180);
            var matrix = SKMatrix.CreateIdentity();
            matrix.ScaleX = (float)Math.Cos(ax);
            matrix.ScaleY = (float)Math.Cos(ay);
            matrix.Persp0 = (float)Math.Sin(ax) / Math.Max(w, h) * .55f;
            matrix.Persp1 = (float)Math.Sin(ay) / Math.Max(w, h) * .55f;
            canvas.Translate(w / 2, h / 2); canvas.Concat(ref matrix); canvas.Translate(-w / 2, -h / 2);
        }
        double shadowStrength = s.Shadow ? Math.Clamp(s.ShadowStrength, 0, 1) : 0;
        if (shadowStrength > .01)
        {
            using var shadow = new SKPaint { Color = new SKColor(0, 0, 0, (byte)(210 * shadowStrength)), IsAntialias = true };
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(1, unit * .018f * (float)(.6 + shadowStrength * .6)));
            shadow.MaskFilter = blur;
            var r = frameBox; r.Offset(0, unit * .014f); canvas.DrawRoundRect(r, radius, radius, shadow);
        }
        if (mockup == "dark")
        {
            using var bezel = new SKPaint { Color = new SKColor(28, 30, 35), IsAntialias = true };
            var r = box; r.Inflate(unit * .011f, unit * .011f); canvas.DrawRoundRect(r, radius + unit * .011f, radius + unit * .011f, bezel);
        }
        else if (mockup == "window")
        {
            using var winClip = new SKPath(); winClip.AddRoundRect(frameBox, radius, radius);
            canvas.Save(); canvas.ClipPath(winClip, SKClipOperation.Intersect, true);
            using var barFill = new SKPaint { Color = new SKColor(246, 247, 249), IsAntialias = true };
            canvas.DrawRect(SKRect.Create(frameBox.Left, frameBox.Top, frameBox.Width, titleBarH), barFill);
            float dotR = Math.Max(2.2f, titleBarH * .18f);
            float dotY = frameBox.Top + titleBarH * .5f;
            SKColor[] dots = [new(255, 95, 86), new(255, 189, 46), new(39, 201, 63)];
            for (int i = 0; i < 3; i++)
            {
                using var dp = new SKPaint { Color = dots[i], IsAntialias = true };
                canvas.DrawCircle(frameBox.Left + titleBarH * .55f + i * dotR * 3.1f, dotY, dotR, dp);
            }
            using var lineP = new SKPaint { Color = new SKColor(0, 0, 0, 18), StrokeWidth = 1 };
            canvas.DrawLine(frameBox.Left, frameBox.Top + titleBarH, frameBox.Right, frameBox.Top + titleBarH, lineP);
            canvas.Restore();
        }
        using var clipPath = new SKPath();
        if (mockup == "window")
        {
            var rrect = new SKRoundRect();
            rrect.SetRectRadii(box, [new(0, 0), new(0, 0), new(radius, radius), new(radius, radius)]);
            clipPath.AddRoundRect(rrect);
        }
        else clipPath.AddRoundRect(box, radius, radius);
        canvas.Save();
        canvas.ClipPath(clipPath, SKClipOperation.Intersect, true);
        var src = SKRect.Create((float)x * screen.Width, (float)y * screen.Height, (float)span * screen.Width, (float)span * screen.Height);
        float px = box.Left + (float)((p.X - x) / span) * sw, py = box.Top + (float)((p.Y - y) / span) * sh;
        if (s.FocusBlur)
        {
            using var blur = SKImageFilter.CreateBlur(Math.Max(1, unit * .005f), Math.Max(1, unit * .005f));
            paint.ImageFilter = blur; canvas.DrawBitmap(screen, src, box, paint); paint.ImageFilter = null;
            canvas.Save(); using var focus = new SKPath(); focus.AddCircle(p.Visible ? px : box.MidX, p.Visible ? py : box.MidY, unit * .20f);
            canvas.ClipPath(focus, SKClipOperation.Intersect, true);
            canvas.DrawBitmap(screen, src, box, paint); canvas.Restore();
        }
        else canvas.DrawBitmap(screen, src, box, paint);
        if (p.Visible && s.Cursor != "Hidden" && (!s.HideIdle || idle < 1.5))
        {
            if (s.Clicks && click < .42)
            {
                if (!SKColor.TryParse(s.ClickColor, out var cc)) cc = new SKColor(91, 219, 242);
                using var ring = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = unit * .004f, Color = cc.WithAlpha((byte)(210 * (1 - click / .42))), IsAntialias = true };
                canvas.DrawCircle(px, py, unit * (.012f + .055f * (float)(click / .42)), ring);
            }
            float cursorPx = Math.Max(10, unit * .037f * (float)Math.Clamp(s.CursorScale, .25, 4));
            DrawCursor(canvas, px, py, cursorPx, s.Cursor == "Recorded" ? p.Shape : s.Cursor);
        }
        canvas.Restore();
        if (s.BorderWidth > .05)
        {
            if (!SKColor.TryParse(s.BorderColor, out var bc)) bc = SKColors.White;
            using var bp = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = (float)s.BorderWidth * unit / 600f, Color = bc.WithAlpha(220), IsAntialias = true };
            canvas.DrawRoundRect(frameBox, radius, radius, bp);
        }
        canvas.Restore();
        if (camera != null && !s.CameraHidden && s.CameraSize > 0)
        {
            float cw = w * (float)s.CameraSize;
            float ch = s.CameraShape == "circle" ? cw : cw * camera.Height / camera.Width;
            float gap = unit * .035f;
            float cx = s.CameraCorner.EndsWith("L") ? gap : w - gap - cw, cy = s.CameraCorner.StartsWith("T") ? gap : h - gap - ch;
            if (s.CameraIntro) cy += (float)(1 - Smoothstep((source - project.EffectStart(EffectKind.Camera, clip, source)) / clip.Speed / .45)) * ch;
            var r = SKRect.Create(cx, cy, cw, ch);
            float camRadius = s.CameraShape == "circle" ? cw / 2 : (float)(Math.Min(cw, ch) * .5 * Math.Clamp(s.CameraRoundness, 0, 1));
            using var mask = new SKPath(); mask.AddRoundRect(r, camRadius, camRadius);
            canvas.Save(); canvas.ClipPath(mask, SKClipOperation.Intersect, true);
            if (s.CameraMirror) { canvas.Translate(r.MidX, 0); canvas.Scale(-1, 1); canvas.Translate(-r.MidX, 0); }
            float fill = Math.Max(r.Width / camera.Width, r.Height / camera.Height);
            var camDst = SKRect.Create(r.MidX - camera.Width * fill / 2, r.MidY - camera.Height * fill / 2, camera.Width * fill, camera.Height * fill);
            canvas.DrawBitmap(camera, camDst, paint);
            canvas.Restore();
        }
        var file = project.Asset(s.Sticker);
        if (file != stickerFile) { sticker?.Dispose(); sticker = file != null && File.Exists(file) ? SKBitmap.Decode(file) : null; stickerFile = file; }
        if (sticker != null)
        {
            float portion = (float)Math.Clamp(s.StickerSize, .02, 1);
            float scale = Math.Min(w * portion / sticker.Width, h * portion / sticker.Height);
            canvas.DrawBitmap(sticker, SKRect.Create((float)s.StickerX * (w - sticker.Width * scale), (float)s.StickerY * (h - sticker.Height * scale), sticker.Width * scale, sticker.Height * scale), paint);
        }
        canvas.Flush();
    }
    static void DrawCursor(SKCanvas c, float x, float y, float size, string? shape)
    {
        c.Save(); c.Translate(x, y); c.Scale(size / 24);
        using var pen = new SKPaint { IsAntialias = true, Color = SKColors.White, StrokeWidth = 2, StrokeJoin = SKStrokeJoin.Round };
        if (shape == "Dot") { c.DrawCircle(0, 0, 5, pen); pen.Color = SKColors.Black; c.DrawCircle(0, 0, 3, pen); }
        else if (shape == "text" || shape == "cross")
        {
            c.DrawLine(0, -8, 0, 8, pen);
            if (shape == "cross") c.DrawLine(-8, 0, 8, 0, pen); else { c.DrawLine(-4, -8, 4, -8, pen); c.DrawLine(-4, 8, 4, 8, pen); }
        }
        else
        {
            using var path = new SKPath(); path.MoveTo(0, 0);
            if (shape == "hand") { path.LineTo(3, -2); path.LineTo(5, 7); path.LineTo(14, 8); path.LineTo(14, 16); path.LineTo(9, 22); path.LineTo(4, 20); path.LineTo(-3, 10); path.LineTo(1, 10); }
            else { path.LineTo(2, 21); path.LineTo(7, 15); path.LineTo(11, 23); path.LineTo(15, 21); path.LineTo(11, 13); path.LineTo(19, 12); }
            path.Close(); pen.Style = SKPaintStyle.Stroke; c.DrawPath(path, pen); pen.Style = SKPaintStyle.Fill; pen.Color = SKColors.Black; c.DrawPath(path, pen);
        }
        c.Restore();
    }
    public void Dispose() { paint.Dispose(); sticker?.Dispose(); background?.Dispose(); }
}
