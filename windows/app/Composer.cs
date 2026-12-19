using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Composer : IDisposable
{
    static readonly object assetGate = new();
    static readonly ConcurrentDictionary<string, (long Len, long Ticks, PointerTrack Track)> pointerCache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<(string Path, long Len, long Ticks), SKBitmap> rawImageCache = new();
    static readonly Dictionary<(string Path, long Len, long Ticks, int W, int H), SKBitmap> scaledBgCache = new();
    static readonly LinkedList<(string Path, long Len, long Ticks, int W, int H)> scaledBgOrder = new();

    readonly Project project;
    readonly Dictionary<Guid, PointerTrack> tracks = new();
    PointerTrack Pointer(Clip clip)
    {
        if (!tracks.TryGetValue(clip.SourceId, out var track))
            tracks[clip.SourceId] = track = CachedPointer(project.SourceFolder(clip.SourceId));
        return track;
    }
    readonly SKPaint paint = new() { IsAntialias = true, FilterQuality = SKFilterQuality.Medium };

    public Composer(Project p) { project = p; }

    static PointerTrack CachedPointer(string folder)
    {
        var csv = Path.Combine(folder, "pointer.csv");
        long len = 0, ticks = 0;
        if (File.Exists(csv))
        {
            var fi = new FileInfo(csv);
            len = fi.Length; ticks = fi.LastWriteTimeUtc.Ticks;
        }
        if (pointerCache.TryGetValue(folder, out var hit) && hit.Len == len && hit.Ticks == ticks)
            return hit.Track;
        var track = new PointerTrack(folder);
        pointerCache[folder] = (len, ticks, track);
        return track;
    }

    internal static bool ImageReadable(string? path) => CachedRawImage(path) != null;
    static SKBitmap? CachedRawImage(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        var fi = new FileInfo(path);
        var key = (path, fi.Length, fi.LastWriteTimeUtc.Ticks);
        lock (assetGate)
        {
            if (rawImageCache.TryGetValue(key, out var hit)) return hit;
        }
        var bmp = SKBitmap.Decode(path);
        if (bmp == null) return null;
        bmp.SetImmutable();
        lock (assetGate)
        {
            if (rawImageCache.TryGetValue(key, out var existing)) { bmp.Dispose(); return existing; }
            if (rawImageCache.Count >= 16)
            {
                var firstKey = rawImageCache.Keys.First();
                rawImageCache.Remove(firstKey); // let GC collect if unused; avoid mid-draw dispose
            }
            rawImageCache[key] = bmp;
            return bmp;
        }
    }

    static SKBitmap? CachedScaledWallpaper(string? path, int w, int h)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path) || w <= 0 || h <= 0) return null;
        var fi = new FileInfo(path);
        var key = (path, fi.Length, fi.LastWriteTimeUtc.Ticks, w, h);
        lock (assetGate)
        {
            if (scaledBgCache.TryGetValue(key, out var hit)) return hit;
        }
        var raw = CachedRawImage(path);
        if (raw == null) return null;
        var scaled = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(scaled))
        using (var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Medium })
        {
            float fill = Math.Max(w / (float)raw.Width, h / (float)raw.Height);
            var dst = SKRect.Create((w - raw.Width * fill) / 2, (h - raw.Height * fill) / 2, raw.Width * fill, raw.Height * fill);
            c.DrawBitmap(raw, dst, p);
        }
        scaled.SetImmutable();
        lock (assetGate)
        {
            if (scaledBgCache.TryGetValue(key, out var existing)) { scaled.Dispose(); return existing; }
            scaledBgCache[key] = scaled;
            scaledBgOrder.AddLast(key);
            while (scaledBgOrder.Count > 12)
            {
                var oldest = scaledBgOrder.First!.Value;
                scaledBgOrder.RemoveFirst();
                scaledBgCache.Remove(oldest);
            }
            return scaled;
        }
    }

    internal static void ClearAssetCaches()
    {
        pointerCache.Clear();
        lock (assetGate)
        {
            ClearLayerCache();
            rawImageCache.Clear();
            scaledBgCache.Clear();
            scaledBgOrder.Clear();
        }
    }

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
        double left = Math.Clamp(pose.FocusX - span / 2, 0, Math.Max(0, 1 - span));
        double top = Math.Clamp(pose.FocusY - span / 2, 0, Math.Max(0, 1 - span));
        return (left, top, span);
    }

    CameraPose PoseForScene(Scene s, double autoZoom, double autoFx, double autoFy, double smoothX, double smoothY)
    {
        if (s.FollowCursor)
            return new(Math.Max(1.0, s.Zoom), Math.Clamp(smoothX, 0, 1), Math.Clamp(smoothY, 0, 1), s.Tilt, s.TiltY, s.Crop);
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
        Clip clip, int clipIndex, double source, Scene effectiveScene, double autoZoom, double autoFx, double autoFy, double smoothX, double smoothY)
    {
        const double adjTol = 0.12;
        if (clip.Frozen && project.EffectAt(EffectKind.Motion, source, clip.Group) == null)
        {
            var still = FramedViewport(PoseForScene(effectiveScene, 0, .5, .5, smoothX, smoothY));
            return (still.Left, still.Top, still.Span, effectiveScene.Tilt, effectiveScene.TiltY);
        }
        var motionSpans = project.Effects
            .Where(e => e.Group == clip.Group && e.Kind == EffectKind.Motion && e.End > e.Start + 0.01)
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
            var curPose = PoseForScene(effectiveScene, autoZoom, autoFx, autoFy, smoothX, smoothY);
            var basePose = PoseForScene(clip.Scene, autoZoom, autoFx, autoFy, smoothX, smoothY);

            EffectSpan? prevSpan = activeIdx > 0 && Math.Abs(motionSpans[activeIdx - 1].End - cur.Start) <= adjTol
                ? motionSpans[activeIdx - 1] : null;
            bool touchesNext = activeIdx + 1 < motionSpans.Count && Math.Abs(cur.End - motionSpans[activeIdx + 1].Start) <= adjTol;

            double rel = (source - cur.Start) / clip.Speed;
            double dur = Math.Max(.05, (cur.End - cur.Start) / clip.Speed);
            double reqEnter = cur.Scene.EnterDuration > .01 ? cur.Scene.EnterDuration : (prevSpan != null ? .7 : 0);
            double rawEnter = Math.Clamp(reqEnter, 0, 3);
            double rawExit = touchesNext ? 0 : Math.Clamp(cur.Scene.ExitDuration, 0, 3);
            double scale = rawEnter + rawExit > dur && rawEnter + rawExit > 0.001 ? dur / (rawEnter + rawExit) : 1.0;
            double enter = cur.Scene.PushIn ? dur : rawEnter * scale;
            double exit = cur.Scene.PushIn ? 0 : rawExit * scale;

            // Entry transition (from adjacent previous motion span OR previous clip end pose OR base clip)
            if (enter > .001 && rel < enter)
            {
                double p = cur.Scene.PushIn ? CubicBezierEase(rel / enter, .28, .08, .72, .92) : CubicBezierEase(rel / enter);
                CameraPose fromPose;
                if (prevSpan != null)
                {
                    fromPose = PoseForScene(prevSpan.Scene, autoZoom, autoFx, autoFy, smoothX, smoothY);
                }
                else if (clipIndex > 0 && Math.Abs(cur.Start - clip.Start) <= adjTol)
                {
                    var prevClip = project.Clips[clipIndex - 1];
                    double prevEndSample = Math.Max(prevClip.Start, prevClip.End - 0.005);
                    var prevScene = project.SceneAt(prevClip, prevEndSample);
                    var prevPtr = Pointer(prevClip).At(prevClip.Sample(prevEndSample) + prevScene.CursorOffset);
                    var prevSmooth = Pointer(prevClip).SmoothCursorAt(prevClip.Sample(prevEndSample) + prevScene.CursorOffset);
                    fromPose = PoseForScene(prevScene, prevPtr.Zoom, prevPtr.FocusX, prevPtr.FocusY, prevSmooth.X, prevSmooth.Y);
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
        var curBasePose = PoseForScene(effectiveScene, autoZoom, autoFx, autoFy, smoothX, smoothY);
        if (clipIndex > 0)
        {
            var prevClip = project.Clips[clipIndex - 1];
            double prevEndSample = Math.Max(prevClip.Start, prevClip.End - 0.005);
            var prevScene = project.SceneAt(prevClip, prevEndSample);
            var prevPtr = Pointer(prevClip).At(prevClip.Sample(prevEndSample) + prevScene.CursorOffset);
            var prevSmooth = Pointer(prevClip).SmoothCursorAt(prevClip.Sample(prevEndSample) + prevScene.CursorOffset);
            var prevPose = PoseForScene(prevScene, prevPtr.Zoom, prevPtr.FocusX, prevPtr.FocusY, prevSmooth.X, prevSmooth.Y);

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
        var pointer = Pointer(clip);
        var ptr = pointer.At(clip.Sample(source) + scene.CursorOffset);
        var smooth = pointer.SmoothCursorAt(clip.Sample(source) + scene.CursorOffset);
        return EvaluateCamera(clip, clipIndex, source, scene, ptr.Zoom, ptr.FocusX, ptr.FocusY, smooth.X, smooth.Y);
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
        double left = Math.Clamp(cx - span / 2, 0, Math.Max(0, 1 - span));
        double top = Math.Clamp(cy - span / 2, 0, Math.Max(0, 1 - span));
        return (left, top, span, Lerp(from.Tilt, to.Tilt, ease), Lerp(from.TiltY, to.TiltY, ease));
    }

    public void Draw(SKBitmap output, SKBitmap screen, SKBitmap? camera, Clip clip, double source, int clipIndex = -1, bool fastQuality = false, int renderFps = 0, System.Threading.CancellationToken ct = default)
    {
        if (clipIndex < 0) clipIndex = project.Clips.IndexOf(clip);
        var s = project.SceneAt(clip, source);
        var pointer = Pointer(clip);
        double sample = clip.Sample(source);
        double timeline = project.Begin(Math.Max(0, clipIndex)) + (source - clip.Start) / clip.Speed;
        var input = project.Source(clip);
        int screenWidth = input?.Width ?? project.Width, screenHeight = input?.Height ?? project.Height;
        paint.FilterQuality = fastQuality ? SKFilterQuality.Low : SKFilterQuality.Medium;
        float w = output.Width, h = output.Height, unit = Math.Min(w, h);
        using var canvas = new SKCanvas(output);
        var bgFile = project.Asset(s.BackgroundImage);
        var movie = project.VideoBackground(s.BackgroundImage);
        SKBitmap? scaledBg;
        if (movie is { Duration: > 0 })
        {
            var layer = new Layer { Id = movie.Id, AssetId = movie.Id, Kind = "video", Muted = true, Frozen = clip.Frozen };
            double when = (clip.Frozen ? project.Begin(clipIndex) : timeline) % movie.Duration;
            if (clip.Frozen) layer.Offset = when;
            scaledBg = VideoLayer(layer, movie, when, output.Width, renderFps, fastQuality, ct);
        }
        else scaledBg = bgFile != null ? CachedScaledWallpaper(bgFile, output.Width, output.Height) : null;
        if (scaledBg != null)
        {
            float sigma = (float)Math.Clamp(s.BackgroundBlur, 0, 1) * unit * .05f;
            using var blur = sigma > .01f ? SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp) : null;
            using var backgroundPaint = new SKPaint { ImageFilter = blur, FilterQuality = paint.FilterQuality };
            canvas.DrawBitmap(scaledBg, Cover(SKRect.Create(w, h), scaledBg.Width, scaledBg.Height, 1, .5, .5), backgroundPaint);
        }
        else
        {
            if (!SKColor.TryParse(s.Background, out var bg)) bg = new SKColor(23, 54, 87);
            canvas.Clear(bg);
            using (var shader = SKShader.CreateLinearGradient(new(0, 0), new(w, h), [bg.WithAlpha(0), new SKColor(0, 0, 0, 100)], null, SKShaderTileMode.Clamp))
            {
                using var gradient = new SKPaint { Shader = shader }; canvas.DrawRect(0, 0, w, h, gradient);
            }
            if (s.Material != null) Materials.Draw(canvas, w, h, s, sample);
        }
        if (!s.ScreenHidden)
        {
            var (p, click, idle, auto, focusX, focusY) = pointer.At(sample + s.CursorOffset);
            var smooth = pointer.SmoothCursorAt(sample + s.CursorOffset);
            var (x, y, span, camTiltX, camTiltY) = EvaluateCamera(clip, clipIndex, source, s, auto, focusX, focusY, smooth.X, smooth.Y);

            // Interpolate the rendered pointer across cuts without changing click times or the camera target.
            double sinceCut = (source - clip.Start) / clip.Speed;
            if (clipIndex > 0 && !clip.Frozen && p.Visible && sinceCut < .18)
            {
                var prev = project.Clips[clipIndex - 1];
                var end = Math.Max(prev.Start, prev.End - .001);
                var lastScene = project.SceneAt(prev, end);
                var before = Pointer(prev).At(prev.Sample(end) + lastScene.CursorOffset).P;
                if (before.Visible && lastScene.Cursor != "Hidden" && (prev.SourceId != clip.SourceId || Math.Abs(prev.End - clip.Start) > .002))
                {
                    double ease = Smoothstep(sinceCut / .18);
                    p = p with { X = Lerp(before.X, p.X, ease), Y = Lerp(before.Y, p.Y, ease) };
                }
            }

            float pad = (float)Math.Clamp(s.Padding, 0, .35) * unit;
            double openingDur = Math.Clamp(s.OpeningDuration, .2, 4);
            double intro = s.Intro ? CubicBezierEase((source - project.EffectStart(EffectKind.Motion, clip, source)) / clip.Speed / openingDur) : 1;
            var crop = SourceCrop(s);
            string mockup = !string.IsNullOrEmpty(s.MockupStyle) ? s.MockupStyle : (s.Frame ? "dark" : "");
            bool window = mockup is "window" or "windowDark" or "browser" or "browserDark" or "windows";
            float frameScale = (float)Math.Clamp(s.FrameScale, .4, 2);
            float titleBarH = window ? Math.Max(9, unit * (mockup.StartsWith("browser") ? .053f : .036f) * frameScale) : 0;
            double fit = Math.Min((w - pad * 2) / (screenWidth * crop.Width), Math.Max(1, h - pad * 2 - titleBarH) / (screenHeight * crop.Height))
                * (.9 + .1 * intro) * Math.Clamp(s.ContentScale, .1, 4);
            float sw = (float)(screenWidth * crop.Width * fit), sh = (float)(screenHeight * crop.Height * fit);
            float offsetX = s.Intro && s.OpeningPreset == "sideSlide" ? (float)((1 - intro) * w * .08) : 0;
            float offsetY = s.Intro && s.OpeningPreset == "converge" ? (float)((1 - intro) * h * .05) : 0;
            var frameBox = SKRect.Create((float)Math.Clamp(s.ContentX, 0, 1) * w - sw / 2 + offsetX,
                (float)Math.Clamp(s.ContentY, 0, 1) * h - (sh + titleBarH) / 2 + offsetY, sw, sh + titleBarH);
            var box = SKRect.Create(frameBox.Left, frameBox.Top + titleBarH, sw, sh);
            float radius = (float)Math.Clamp(s.Radius, 0, .35) * unit;
            if (mockup is "phone" or "tablet") radius = Math.Max(radius, Math.Min(sw, sh) * (mockup == "phone" ? .095f : .045f));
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
            if (mockup is "dark" or "phone" or "tablet")
            {
                float inset = unit * frameScale * (mockup == "tablet" ? .026f : .011f);
                using var bezel = new SKPaint { Color = new SKColor(23, 23, 25), IsAntialias = true };
                var r = box; r.Inflate(inset, inset); canvas.DrawRoundRect(r, radius + inset, radius + inset, bezel);
                bezel.Style = SKPaintStyle.Stroke; bezel.StrokeWidth = Math.Max(1, inset * .21f);
                bezel.Color = new SKColor(100, 100, 103); canvas.DrawRoundRect(r, radius + inset, radius + inset, bezel);
            }
            else if (window) WindowDecoration(canvas, frameBox, radius, titleBarH, mockup, s.FrameTitle);
            using var clipPath = new SKPath();
            if (window)
            {
                using var rrect = new SKRoundRect();
                rrect.SetRectRadii(box, [new(0, 0), new(0, 0), new(radius, radius), new(radius, radius)]);
                clipPath.AddRoundRect(rrect);
            }
            else clipPath.AddRoundRect(box, radius, radius);
            canvas.Save();
            canvas.ClipPath(clipPath, SKClipOperation.Intersect, true);
            var src = SKRect.Create((crop.Left + (float)x * crop.Width) * screen.Width, (crop.Top + (float)y * crop.Height) * screen.Height,
                (float)span * crop.Width * screen.Width, (float)span * crop.Height * screen.Height);
            float px = box.Left + (float)((p.X * screen.Width - src.Left) / src.Width) * sw;
            float py = box.Top + (float)((p.Y * screen.Height - src.Top) / src.Height) * sh;
            if (s.FocusBlur)
            {
                float sigma = Math.Max(1, unit * .01f * (float)Math.Clamp(s.FocusStrength, .05, 1));
                using var blur = SKImageFilter.CreateBlur(sigma, sigma);
                paint.ImageFilter = blur; canvas.DrawBitmap(screen, src, box, paint); paint.ImageFilter = null;
                canvas.Save(); using var focus = new SKPath(); focus.AddCircle(p.Visible && (s.AutoZoom || s.FollowCursor) ? px : box.MidX, p.Visible && (s.AutoZoom || s.FollowCursor) ? py : box.MidY, unit * (float)Math.Clamp(s.FocusRadius, .03, .7));
                canvas.ClipPath(focus, SKClipOperation.Intersect, true);
                canvas.DrawBitmap(screen, src, box, paint); canvas.Restore();
            }
            else canvas.DrawBitmap(screen, src, box, paint);
            if (p.Visible && s.Cursor != "Hidden" && (!s.HideIdle || idle < Math.Clamp(s.IdleDelay, .1, 10)))
            {
                if (s.Clicks && click < .42) ClickFeedback(canvas, s, px, py, unit, click / .42);
                double down = s.PressOnClick && click < .2 ? 1 - .16 * Math.Sin(Math.PI * click / .2) : 1;
                float cursorPx = Math.Max(10, unit * .037f * (float)(Math.Clamp(s.CursorScale, .25, 4) * down));
                DrawCursor(canvas, px, py, cursorPx, s.Cursor == "Recorded" ? p.Shape : s.Cursor);
            }
            if (mockup == "phone")
            {
                using var island = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                float a = Math.Min(sw, sh) * .22f, b = a * .25f;
                canvas.DrawRoundRect(SKRect.Create(box.MidX - a / 2, box.Top + b * .35f, a, b), b / 2, b / 2, island);
            }
            canvas.Restore();
            if (s.BorderWidth > .05)
            {
                if (!SKColor.TryParse(s.BorderColor, out var bc)) bc = SKColors.White;
                using var bp = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = (float)s.BorderWidth * unit / 600f, Color = bc.WithAlpha(220), IsAntialias = true };
                canvas.DrawRoundRect(frameBox, radius, radius, bp);
            }
            canvas.Restore();
        }
        DrawLayers(canvas, output, timeline, true, renderFps, fastQuality, ct);
        if (camera != null && !s.CameraHidden && s.CameraSize > 0)
        {
            var pose = CameraLayout.At(project, clip, source, w, h, camera.Width / (double)camera.Height);
            var r = pose.Box;
            float camRadius = pose.Radius;
            using var opacity = pose.Opacity < .999f ? new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * pose.Opacity)) } : null;
            if (opacity != null) canvas.SaveLayer(opacity);
            using var mask = new SKPath(); mask.AddRoundRect(r, camRadius, camRadius);
            if (!s.CameraFullscreen && s.CameraShadow > 0)
            {
                using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(1, unit * .014f));
                using var shadow = new SKPaint { MaskFilter = blur, Color = SKColors.Black.WithAlpha((byte)(200 * Math.Clamp(s.CameraShadow, 0, 1))), IsAntialias = true };
                var shadowBox = r; shadowBox.Offset(0, unit * .01f);
                canvas.DrawRoundRect(shadowBox, camRadius, camRadius, shadow);
            }
            canvas.Save(); canvas.ClipPath(mask, SKClipOperation.Intersect, true);
            if (s.CameraMirror) { canvas.Translate(r.MidX, 0); canvas.Scale(-1, 1); canvas.Translate(-r.MidX, 0); }
            var camDst = Cover(r, camera.Width, camera.Height, s.CameraZoom, s.CameraPanX, s.CameraPanY);
            using var camPaint = new SKPaint { IsAntialias = true, FilterQuality = paint.FilterQuality };
            float light = (float)Math.Clamp(s.CameraLight, 0, 1);
            float gain = 1 - light * .16f, lift = light * 46;
            using var brighten = light > .001f ? SKColorFilter.CreateColorMatrix([
                gain,0,0,0,lift, 0,gain,0,0,lift, 0,0,gain,0,lift, 0,0,0,1,0]) : null;
            camPaint.ColorFilter = brighten;
            canvas.DrawBitmap(camera, camDst, camPaint);
            if (s.CameraBeauty > 0 && !fastQuality)
            {
                float sigma = Math.Max(1, unit * .0028f);
                using var blur = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
                camPaint.ImageFilter = blur;
                camPaint.Color = SKColors.White.WithAlpha((byte)(Math.Clamp(s.CameraBeauty, 0, 1) * 155));
                canvas.DrawBitmap(camera, camDst, camPaint);
            }
            canvas.Restore();
            if (!s.CameraFullscreen && s.CameraBorder > 0)
            {
                using var border = new SKPaint { Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Stroke,
                    StrokeWidth = (float)Math.Clamp(s.CameraBorder, 0, 24) * unit / 1000 };
                canvas.DrawRoundRect(r, camRadius, camRadius, border);
            }
            if (opacity != null) canvas.Restore();
        }
        var stickerImg = CachedRawImage(project.Asset(s.Sticker));
        if (stickerImg != null)
        {
            float portion = (float)Math.Clamp(s.StickerSize, .02, 1);
            float scale = Math.Min(w * portion / stickerImg.Width, h * portion / stickerImg.Height);
            canvas.DrawBitmap(stickerImg, SKRect.Create((float)s.StickerX * (w - stickerImg.Width * scale), (float)s.StickerY * (h - stickerImg.Height * scale), stickerImg.Width * scale, stickerImg.Height * scale), paint);
        }
        DrawLayers(canvas, output, timeline, false, renderFps, fastQuality, ct);
        DrawCaptions(canvas, w, h, timeline);
        canvas.Flush();
    }
    static void DrawCursor(SKCanvas c, float x, float y, float size, string? shape)
    {
        c.Save(); c.Translate(x, y); c.Scale(size / 24);
        using var pen = new SKPaint { IsAntialias = true, Color = SKColors.White, StrokeWidth = 2, StrokeJoin = SKStrokeJoin.Round };
        if (shape == "Dot") { c.DrawCircle(0, 0, 5, pen); pen.Color = SKColors.Black; c.DrawCircle(0, 0, 3, pen); }
        else if (shape == "text" || shape == "cross")
        {
            foreach (var color in new[] { SKColors.White, SKColors.Black })
            {
                pen.Color = color; pen.StrokeWidth = color == SKColors.White ? 3 : 1.3f;
                c.DrawLine(0, -8, 0, 8, pen);
                if (shape == "cross") c.DrawLine(-8, 0, 8, 0, pen);
                else { c.DrawLine(-4, -8, 4, -8, pen); c.DrawLine(-4, 8, 4, 8, pen); }
            }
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
    public void Dispose() { paint.Dispose(); DisposeLayers(); }
}
