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
    readonly CameraRetouch screenRetouch = new(), pipRetouch = new();
    readonly Dictionary<Guid, PointerTrack> tracks = new();
    PointerTrack Pointer(Clip clip)
    {
        if (!tracks.TryGetValue(clip.SourceId, out var track))
            tracks[clip.SourceId] = track = CachedPointer(project.SourceFolder(clip.SourceId));
        return track;
    }
    readonly SKPaint paint = new() { IsAntialias = true, FilterQuality = SKFilterQuality.Medium };
    SKPath? primaryClip;
    (SKRect Box, float Radius, bool FlatTop) primaryClipKey;
    SKPath PrimaryClip(SKRect box, float radius, bool flatTop)
    {
        var key = (box, radius, flatTop);
        if (primaryClip != null && primaryClipKey == key) return primaryClip;
        primaryClip ??= new SKPath();
        primaryClip.Rewind();
        ContinuousCorners.Append(primaryClip, box, radius, flatTop);
        primaryClipKey = key;
        return primaryClip;
    }

    public Composer(Project p) { project = p; }
    VideoInsetTrack? videoInsets;

    internal static void ReleasePointer(string folder) => pointerCache.TryRemove(folder, out _);
    internal static PointerTrack CachedPointer(string folder)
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

    internal static void ClearAssetCaches(string? keepPointer = null)
    {
        // A newly completed take has already read and indexed pointer.csv to
        // build editable zooms. Keep that track for its first preview.
        if (keepPointer == null) pointerCache.Clear();
        else foreach (var folder in pointerCache.Keys)
            if (!string.Equals(keepPointer, folder, StringComparison.OrdinalIgnoreCase))
                pointerCache.TryRemove(folder, out _);
        lock (assetGate)
        {
            ClearLayerCache();
            ClearBackdrops();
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
        static double Coordinate(double t, double a, double b)
        {
            double u = 1 - t;
            return 3 * u * u * t * a + 3 * u * t * t * b + t * t * t;
        }
        double t = targetX;
        for (int i = 0; i < 7; i++)
        {
            double inv = 1 - t;
            double err = Coordinate(t, x1, x2) - targetX;
            if (Math.Abs(err) < 1e-5) return Coordinate(t, y1, y2);
            double dx = 3 * inv * inv * x1 + 6 * inv * t * (x2 - x1) + 3 * t * t * (1 - x2);
            if (Math.Abs(dx) < 1e-5) break;
            double next = t - err / dx;
            if (next < 0 || next > 1) break;
            t = next;
        }
        // Custom handles can give a nearly flat tangent where Newton's
        // method cannot take a useful step. Monotone bisection is bounded.
        double lo = 0, hi = 1;
        for (int i = 0; i < 20; ++i)
        {
            t = (lo + hi) / 2;
            double xAt = Coordinate(t, x1, x2);
            if (Math.Abs(xAt - targetX) < 1e-7) break;
            if (xAt < targetX) lo = t; else hi = t;
        }
        return Coordinate(t, y1, y2);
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
        if (s.FollowCursor && s.ClickFocus)
        {
            // A quiet zone prevents small pointer movements from shaking
            // labels and input fields when many clicks share a camera move.
            double scale = Math.Max(1, s.Zoom);
            return new(scale, Math.Clamp(s.FocusX, smoothX - .25 / scale, smoothX + .25 / scale),
                Math.Clamp(s.FocusY, smoothY - .35 / scale, smoothY + .35 / scale), s.Tilt, s.TiltY, s.Crop);
        }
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
        var track = Group(clip.Group);
        var motionSpans = track?.Motion ?? Array.Empty<EffectSpan>();
        int activeIdx = track?.ActiveMotion(source) ?? -1;

        // Case 1: Inside a Motion effect span
        if (activeIdx >= 0)
        {
            var cur = motionSpans[activeIdx];
            var curPose = PoseForScene(effectiveScene, autoZoom, autoFx, autoFy, smoothX, smoothY);
            var basePose = PoseForScene(clip.Scene, autoZoom, autoFx, autoFy, smoothX, smoothY);

            int before = activeIdx - 1, after = activeIdx + 1;
            while (before >= 0 && motionSpans[before].Start >= cur.Origin - .00001) before--;
            while (after < motionSpans.Length && motionSpans[after].Start < cur.Finish - .00001) after++;
            double tolerance = cur.Timing?.Imported == true ? clip.Speed / 120 : adjTol;
            EffectSpan? prevSpan = before >= 0 && Math.Abs(motionSpans[before].End - cur.Origin) <= tolerance
                ? motionSpans[before] : null;
            bool touchesNext = after < motionSpans.Length && Math.Abs(cur.Finish - motionSpans[after].Start) <= tolerance;

            double rel = (source - cur.Origin) / clip.Speed;
            double dur = Math.Max(.05, (cur.Finish - cur.Origin) / clip.Speed);
            double reqEnter = cur.Scene.EnterDuration > .01 || cur.DirectZoom ? cur.Scene.EnterDuration : (prevSpan != null ? .7 : 0);
            double rawEnter = Math.Clamp(reqEnter, 0, 3);
            double rawExit = touchesNext ? 0 : Math.Clamp(cur.Scene.ExitDuration, 0, 3);
            double scale = rawEnter + rawExit > dur && rawEnter + rawExit > 0.001 ? dur / (rawEnter + rawExit) : 1.0;
            var easing = cur.Scene.ZoomEasing ?? ZoomCurve.Legacy;
            bool imported = cur.Timing?.Imported == true;
            double exit = cur.Scene.PushIn && !imported ? 0 : imported ? Math.Min(rawExit, dur) : rawExit * scale;
            double enter = cur.Scene.PushIn ? Math.Max(.001, dur - exit) : imported ? Math.Min(rawEnter, dur - exit) : rawEnter * scale;

            // Entry transition (from adjacent previous motion span OR previous clip end pose OR base clip)
            if (enter > .001 && rel < enter)
            {
                double phase = cur.Phase(rel / enter);
                double p = cur.Scene.PushIn ? CubicBezierEase(phase, .28, .08, .72, .92) : easing.At(phase);
                CameraPose fromPose;
                if (prevSpan != null)
                {
                    fromPose = PoseForScene(prevSpan.Scene, autoZoom, autoFx, autoFy, smoothX, smoothY);
                }
                else if (clipIndex > 0 && Math.Abs(cur.Origin - clip.Start) <= tolerance)
                {
                    var prevClip = project.Clips[clipIndex - 1];
                    double prevEndSample = Math.Max(prevClip.Start, prevClip.End - 0.005);
                    var prevScene = SceneAt(prevClip, prevEndSample);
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
                double p = 1 - easing.At(cur.Phase(1 - (dur - rel) / exit, true));
                return InterpolatePoses(basePose, curPose, p);
            }
            var held = FramedViewport(curPose);
            return (held.Left, held.Top, held.Span, curPose.Tilt, curPose.TiltY);
        }

        // Case 2: Base primary clip — check if previous clip (or a motion span at its end) had a different camera pose!
        var curBasePose = PoseForScene(effectiveScene, autoZoom, autoFx, autoFy, smoothX, smoothY);
        if (clipIndex > 0)
        {
            double clipRel = (source - clip.Start) / clip.Speed;
            double transDur = Math.Clamp(effectiveScene.EnterDuration > .05 ? effectiveScene.EnterDuration : .7,
                .15, Math.Max(.15, clip.Length * .85));
            if (clipRel < 0 || clipRel >= transDur)
            {
                var settled = FramedViewport(curBasePose);
                return (settled.Left, settled.Top, settled.Span, curBasePose.Tilt, curBasePose.TiltY);
            }
            var prevClip = project.Clips[clipIndex - 1];
            double prevEndSample = Math.Max(prevClip.Start, prevClip.End - 0.005);
            var prevScene = SceneAt(prevClip, prevEndSample);
            var prevPtr = Pointer(prevClip).At(prevClip.Sample(prevEndSample) + prevScene.CursorOffset);
            var prevSmooth = Pointer(prevClip).SmoothCursorAt(prevClip.Sample(prevEndSample) + prevScene.CursorOffset);
            var prevPose = PoseForScene(prevScene, prevPtr.Zoom, prevPtr.FocusX, prevPtr.FocusY, prevSmooth.X, prevSmooth.Y);

            bool differs =
                Math.Abs(prevPose.Zoom - curBasePose.Zoom) > 0.01 ||
                Math.Abs(prevPose.FocusX - curBasePose.FocusX) > 0.005 ||
                Math.Abs(prevPose.FocusY - curBasePose.FocusY) > 0.005 ||
                Math.Abs(prevPose.Tilt - curBasePose.Tilt) > 0.2 ||
                Math.Abs(prevPose.TiltY - curBasePose.TiltY) > 0.2;

            if (differs) return InterpolatePoses(prevPose, curBasePose, (effectiveScene.ZoomEasing ?? ZoomCurve.Legacy).At(clipRel / transDur));
        }
        else if (curBasePose.Zoom > 1.02)
        {
            // First clip with manual zoom: optional smooth entry if EnterDuration > 0
            double clipRel = (source - clip.Start) / clip.Speed;
            double transDur = Math.Clamp(effectiveScene.EnterDuration, 0, Math.Min(1.5, clip.Length * 0.5));
            if (transDur > 0.05 && clipRel >= 0 && clipRel < transDur)
            {
                double p = (effectiveScene.ZoomEasing ?? ZoomCurve.Legacy).At(clipRel / transDur);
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
        var scene = SceneAt(clip, source);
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

    public void Draw(SKBitmap output, SKBitmap screen, SKBitmap? camera, Clip clip, double source, int clipIndex = -1, bool fastQuality = false,
        int renderFps = 0, System.Threading.CancellationToken ct = default, Decoder? decoder = null)
    {
        if (clipIndex < 0) clipIndex = project.Clips.IndexOf(clip);
        var s = SceneAt(clip, source);
        double sample = clip.Sample(source);
        double timeline = ClipStart(clipIndex) + (source - clip.Start) / clip.Speed;
        Scene? previousCamera = null;
        double cameraProgress = 1, cardAspect = 0;
        if (clip.IsGap) camera = null;
        if (renderFps > 0 && project.SmoothCuts && clipIndex > 0 && !clip.IsGap && !project.Clips[clipIndex - 1].IsGap)
        {
            s = CutStyle(clipIndex, (source - clip.Start) / clip.Speed, s, camera != null, out previousCamera, out cameraProgress);
            if (!string.IsNullOrEmpty(s.MockupStyle)) cardAspect = CardAspect(clipIndex, timeline);
        }
        paint.FilterQuality = fastQuality ? SKFilterQuality.Low : SKFilterQuality.Medium;
        float w = output.Width, h = output.Height, unit = Math.Min(w, h);
        using var canvas = new SKCanvas(output);
        var bgFile = project.Asset(s.BackgroundImage);
        var movie = project.VideoBackground(s.BackgroundImage);
        SKBitmap? scaledBg;
        if (movie is { Duration: > 0 })
        {
            var layer = new Layer { Id = movie.Id, AssetId = movie.Id, Kind = "video", Muted = true, Frozen = clip.Frozen };
            double when = (clip.Frozen ? ClipStart(clipIndex) : timeline) % movie.Duration;
            if (clip.Frozen) layer.Offset = when;
            scaledBg = VideoLayer(layer, movie, when, output.Width, renderFps, fastQuality, ct);
        }
        else scaledBg = bgFile != null ? CachedScaledWallpaper(bgFile, output.Width, output.Height) : null;
        var treatment = BackdropForLayers(timeline);
        var opening = Entrance("screen", timeline);
        double inset = (camera != null && s.CameraFullscreen || clip.PrimaryCamera) && project.Layers.Count > 0
            ? (videoInsets ??= new VideoInsetTrack(project)).At(timeline) : -1;
        bool primaryAsCamera = VideoInsetTrack.UsePrimary(project, clip, source, timeline, inset);
        // A camera-only take has one MP4. Reuse its already decoded, masked
        // picture instead of opening a second decoder or showing it twice.
        if (primaryAsCamera) camera = s.ScreenHidden ? null : WithSourceMasks(screen, timeline);
        bool hidePrimary = clip.PrimaryCamera && (s.CameraHidden || treatment.HideCamera >= 1);
        double screenZoom = 1;
        if (!primaryAsCamera && !hidePrimary && !s.ScreenHidden && treatment.HideScreen < 1 && opening.Opacity > 0)
        {
            screen = WithSourceMasks(screen, timeline);
            double alpha = opening.Opacity * (1 - treatment.HideScreen);
            if (clip.PrimaryCamera) alpha *= s.CameraOpacity * (1 - treatment.HideCamera);
            using var screenTreatment = TreatmentPaint(alpha, treatment.ScreenBlur, unit);
            var spatialGroup = Group(clip.Group);
            int spatialIndex = spatialGroup?.ActiveSpatial(source) ?? -1;
            var blurScene = spatialIndex >= 0 && spatialGroup!.Spatial[spatialIndex].Scene.FocusBlur
                ? spatialGroup.Spatial[spatialIndex].Scene : s;
            var pointer = Pointer(clip);
            var (_, click, idle, auto, focusX, focusY) = pointer.At(sample + s.CursorOffset);
            // A hidden cursor can still steer the camera or the sharp spot.
            // Skip only the sprite's spring and tilt when no one needs them.
            var (p, rotation) = s.Cursor == "Hidden" && !blurScene.FocusBlur
                ? (default(CursorSample), 0d) : pointer.Display(sample + s.CursorOffset, s);
            var smooth = pointer.SmoothCursorAt(sample + s.CursorOffset);
            var (x, y, span, camTiltX, camTiltY) = EvaluateCamera(clip, clipIndex, source, s, auto, focusX, focusY, smooth.X, smooth.Y);
            screenZoom = (1 - Math.Clamp(s.Crop, 0, .4) * 2) / span;

            // Interpolate the rendered pointer across cuts without changing click times or the camera target.
            double sinceCut = (source - clip.Start) / clip.Speed;
            if (clipIndex > 0 && !clip.Frozen && p.Visible && sinceCut < .18)
            {
                var prev = project.Clips[clipIndex - 1];
                var end = Math.Max(prev.Start, prev.End - .001);
                var lastScene = SceneAt(prev, end);
                var before = Pointer(prev).Display(prev.Sample(end) + lastScene.CursorOffset, lastScene).Sample;
                if (before.Visible && lastScene.Cursor != "Hidden" && (prev.SourceId != clip.SourceId || Math.Abs(prev.End - clip.Start) > .002))
                {
                    double ease = Smoothstep(sinceCut / .18);
                    p = p with { X = Lerp(before.X, p.X, ease), Y = Lerp(before.Y, p.Y, ease) };
                }
            }

            var layout = LayoutScreen(clip, source, s, w, h, camTiltX, camTiltY, opening, cardAspect);
            var (crop, mockup, window, _, _, frameBox, box, radius, projection) = layout;
            var content = box;
            if (cardAspect > 0)
            {
                var take = project.Source(clip);
                content = FitCard(box, (take?.Width ?? project.Width) * (double)crop.Width /
                    ((take?.Height ?? project.Height) * (double)crop.Height));
            }
            float sw = box.Width, sh = box.Height;
            string title = mockup.StartsWith("browser", StringComparison.Ordinal) ? s.BrowserAddress ?? s.FrameTitle : s.FrameTitle;
            var style = new Chrome(layout, s.Shadow ? Math.Clamp(s.ShadowStrength, 0, 1) : 0, title);
            var src = SKRect.Create((crop.Left + (float)x * crop.Width) * screen.Width, (crop.Top + (float)y * crop.Height) * screen.Height,
                (float)span * crop.Width * screen.Width, (float)span * crop.Height * screen.Height);
            bool repeating = previousChrome == style;
            bool stable = CacheChrome && screenTreatment == null &&
                opening == OpeningPose.Rest && ReusableChrome(style, projection.IsIdentity && (!s.Intro || project.Opening != null)) &&
                (style.Shadow > .01 || mockup.Length != 0) && (long)output.Width * output.Height * 4 <= 40 * 1024 * 1024;
            bool fixedBackground = movie == null &&
                (scaledBg != null || s.Material is not ("cyberDriftGrid" or "starfieldDots" or "auroraFluid"));
            bool bake = stable && fixedBackground;
            // Source-attached redactions replace the screen bitmap. Require
            // the unmodified decoder view and an invariant drawing transform.
            BaseKey? key = null;
            if (CacheChrome && fixedBackground && cardAspect == 0 && !clip.PrimaryCamera && !blurScene.FocusBlur &&
                screenTreatment == null && opening == OpeningPose.Rest && projection.IsIdentity &&
                decoder is { PictureVersion: > 0 } && ReferenceEquals(screen, decoder.Frame) &&
                output.ColorType == SKColorType.Bgra8888 && output.AlphaType == SKAlphaType.Opaque &&
                output.RowBytes == output.Width * 4 && output.ByteCount <= 36 * 1024 * 1024)
                key = new(new(output.Width, output.Height, s.Background, s.Material, s.MaterialScale,
                    s.MaterialOpacity, s.BackgroundBlur, scaledBg, style, paint.FilterQuality), src, decoder.PictureVersion, s.Grade);
            bool reuse = TryRestoreBase(canvas, key, out bool saveBase);
            // The centre of an opaque screen replaces the background completely.
            // Avoid copying or scaling those hidden pixels. Keep a conservative
            // inset for rounded corners, anti-aliasing and fractional crop edges.
            bool cover = !reuse && cardAspect == 0 && CacheChrome && screenTreatment == null && !blurScene.FocusBlur &&
                screen.AlphaType == SKAlphaType.Opaque && src.Left >= 0 && src.Top >= 0 &&
                src.Right <= screen.Width && src.Bottom <= screen.Height && sw > 96 && sh > 96;
            if (cover)
            {
                var centre = CoveredCore(box, Math.Max(radius, layout.Trim?.Outer ?? 0), projection);
                if (!(centre.Width > 0 && centre.Height > 0 && centre.Width * centre.Height >= w * h * .16f)) cover = false;
                else
                {
                    canvas.Save();
                    canvas.ClipRect(centre, SKClipOperation.Difference);
                }
            }
            if (!reuse) Backdrop(canvas, s, output.Width, output.Height, scaledBg, movie != null, sample, bake ? style : null);
            // On a moving background, draw the reusable frame in the same
            // clipped pass. The screen will replace the opaque centre. Wait
            // for a repeated layout before allocating a separate shadow mask.
            bool separate = !bake && stable && repeating && projection.IsIdentity;
            if (separate) DrawChrome(canvas, unit, style, output.Width, output.Height);
            if (cover) canvas.Restore();
            if (screenTreatment != null) canvas.SaveLayer(screenTreatment);
            canvas.Save(); canvas.Concat(ref projection);
            if (!reuse && !bake && !separate) DrawChrome(canvas, unit, style);
            var clipPath = PrimaryClip(box, radius, window && layout.Trim == null);
            canvas.Save();
            if (layout.Trim is { Outer: > 0 } trim && trim.Outer > radius + trim.Bezel)
            {
                using var outside = ContinuousCorners.Create(frameBox, trim.Outer);
                canvas.ClipPath(outside, SKClipOperation.Intersect, true);
            }
            canvas.ClipPath(clipPath, SKClipOperation.Intersect, true);
            float px = content.Left + (float)((p.X * screen.Width - src.Left) / src.Width) * content.Width;
            float py = content.Top + (float)((p.Y * screen.Height - src.Top) / src.Height) * content.Height;
            using var primaryFilter = ColorGrade.Filter(s.Grade, clip.PrimaryCamera ? s.CameraLight : 0);
            if (primaryFilter != null) paint.ColorFilter = primaryFilter;
            if (clip.PrimaryCamera)
            {
                canvas.Save();
                if (s.CameraMirror) { canvas.Translate(2 * box.MidX, 0); canvas.Scale(-1, 1); }
            }
            if (blurScene.FocusBlur)
            {
                float sigma = Math.Max(1, unit * .01f * (float)Math.Clamp(blurScene.FocusStrength, .05, 1));
                using var blur = SKImageFilter.CreateBlur(sigma, sigma);
                paint.ImageFilter = blur; canvas.DrawBitmap(screen, src, content, paint); paint.ImageFilter = null;
                bool trackFocus = p.Visible && (blurScene.AutoZoom || blurScene.FollowCursor);
                canvas.Save(); using var focus = new SKPath(); focus.AddCircle(trackFocus ? px : box.MidX,
                    trackFocus ? py : box.MidY, unit * (float)Math.Clamp(blurScene.FocusRadius, .03, .7));
                canvas.ClipPath(focus, SKClipOperation.Intersect, true);
                canvas.DrawBitmap(screen, src, content, paint); canvas.Restore();
            }
            else if (!reuse) canvas.DrawBitmap(screen, src, content, paint);
            if (saveBase) SaveBase(canvas, output);
            if (clip.PrimaryCamera)
            {
                if (!fastQuality) screenRetouch.Apply(canvas, screen, src, box, paint, s.CameraBeauty, sample, clip.SourceId);
                canvas.Restore();
            }
            if (primaryFilter != null) paint.ColorFilter = null;
            if (p.Visible && s.Cursor != "Hidden" && (!s.HideIdle || idle < Math.Clamp(s.IdleDelay, .1, 10)))
            {
                double duration = PointerTrack.ClickDuration(s.ClickStyle);
                if (s.Clicks && duration > 0 && click < duration) ClickFeedback(canvas, s, px, py, unit, click / duration);
                double down = s.PressOnClick ? PointerTrack.PressScale(click) : 1;
                float cursorPx = Math.Max(10, unit * .037f * (float)(Math.Clamp(s.CursorScale, .25, 4) * down));
                DrawCursor(canvas, px, py, cursorPx, s.Cursor == "Recorded" ? p.Shape : s.Cursor, (float)rotation, sample);
            }
            if (mockup == "phone" && (layout.Trim == null ||
                Math.Min(sw, sh) > 4 && Math.Max(sw, sh) >= 1.75 * Math.Min(sw, sh)))
            {
                using var island = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                float edge = Math.Min(sw, sh);
                float a = edge * (layout.Trim == null ? .22f : .32f);
                float b = layout.Trim == null ? a * .25f : edge * .095f;
                float gap = layout.Trim == null ? b * .35f : edge * .028f;
                bool landscape = layout.Trim is { Landscape: true };
                var cutout = landscape ? SKRect.Create(box.Left + gap, box.MidY - a / 2, b, a)
                    : SKRect.Create(box.MidX - a / 2, box.Top + gap, a, b);
                canvas.DrawRoundRect(cutout, b / 2, b / 2, island);
                if (layout.Trim != null)
                {
                    float lensX = landscape ? cutout.MidX : cutout.Right - b / 2;
                    float lensY = landscape ? cutout.Top + b / 2 : cutout.MidY;
                    island.Color = new SKColor(18, 20, 31);
                    canvas.DrawCircle(lensX, lensY, b * .20f, island);
                    island.Color = new SKColor(140, 158, 217, 89);
                    canvas.DrawCircle(lensX - b * .032f, lensY - b * .072f, b * .064f, island);
                }
            }
            canvas.Restore();
            if (s.BorderWidth > .05)
            {
                if (!SKColor.TryParse(s.BorderColor, out var bc)) bc = SKColors.White;
                using var bp = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = (float)(s.BorderWidth * opening.Scale) * unit / 600f,
                    Color = bc.WithAlpha((byte)Math.Round(255 * Math.Clamp(s.BorderOpacity, 0, 1))), IsAntialias = true };
                float outside = layout.Trim?.Outer ?? radius;
                ContinuousCorners.Draw(canvas, frameBox, outside, bp);
            }
            canvas.Restore();
            if (screenTreatment != null) canvas.Restore();
        }
        else Backdrop(canvas, s, output.Width, output.Height, scaledBg, movie != null, sample, null);
        DrawLayers(canvas, output, timeline, true, renderFps, fastQuality, ct, clip, source);
        if (camera != null && s.CameraSize > 0 && treatment.HideCamera < 1 &&
            CameraLayout.Display(project, clip, source, s, w, h, camera.Width / (double)camera.Height,
                inset, screenZoom, previousCamera, cameraProgress) is { Opacity: > 0 } pose)
        {
            var frame = CameraFrame(project, timeline, w, h, pose, s);
            var cameraOpening = primaryAsCamera ? opening : Entrance("camera", timeline);
            var r = cameraOpening.Move(frame.Box, w, h);
            float camRadius = frame.Radius * (float)cameraOpening.Scale;
            using var cameraTransform = new SKAutoCanvasRestore(canvas);
            if (frame.Angle != 0) canvas.RotateDegrees(frame.Angle, r.MidX, r.MidY);
            using var opacity = TreatmentPaint(pose.Opacity * cameraOpening.Opacity * (1 - treatment.HideCamera), treatment.CameraBlur, unit);
            if (opacity != null) canvas.SaveLayer(opacity);
            // HTML apertures use CSS circular arcs. Keep them on the same
            // geometry as the authored transparent foreground.
            using var mask = ContinuousCorners.Create(r, camRadius, frame.Decoration < .99999f);
            bool insetDecoration = r.Width < w - .001 || r.Height < h - .001;
            if (insetDecoration && s.CameraShadow > 0 && frame.Decoration > 0)
            {
                using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(1, unit * .014f));
                using var shadow = new SKPaint { MaskFilter = blur, Color = SKColors.Black.WithAlpha((byte)(200 * frame.Decoration * Math.Clamp(s.CameraShadow, 0, 1))), IsAntialias = true };
                canvas.Save();
                canvas.Translate(0, unit * .01f);
                canvas.DrawPath(mask, shadow);
                canvas.Restore();
            }
            canvas.Save(); canvas.ClipPath(mask, SKClipOperation.Intersect, true);
            if (s.CameraMirror) { canvas.Translate(r.MidX, 0); canvas.Scale(-1, 1); canvas.Translate(-r.MidX, 0); }
            var camSrc = project.CameraAperture(clip) is { Enabled: true } crop
                ? crop.Bounds(camera.Width, camera.Height) : SKRect.Create(camera.Width, camera.Height);
            var camDst = Cover(r, camSrc.Width, camSrc.Height, frame.Zoom, frame.PanX, frame.PanY);
            using var camPaint = new SKPaint { IsAntialias = true, FilterQuality = paint.FilterQuality };
            using var brighten = primaryAsCamera ? ColorGrade.Filter(s.Grade, s.CameraLight) : CameraProfile.Brighten(s.CameraLight);
            camPaint.ColorFilter = brighten;
            canvas.DrawBitmap(camera, camSrc, camDst, camPaint);
            if (!fastQuality) pipRetouch.Apply(canvas, camera, camSrc, camDst, camPaint, s.CameraBeauty, sample, clip.SourceId);
            canvas.Restore();
            if (insetDecoration && s.CameraBorder > 0 && frame.Decoration > 0)
            {
                using var border = new SKPaint { Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Stroke,
                    StrokeWidth = (float)Math.Clamp(s.CameraBorder, 0, s.CameraDocked ? 18 : 24) * frame.Decoration * unit / (s.CameraDocked ? 1080 : 1000) };
                canvas.DrawPath(mask, border);
            }
            if (opacity != null) canvas.Restore();
        }
        var stickerImg = CachedRawImage(project.Asset(s.Sticker));
        if (stickerImg != null)
        {
            float portion = (float)Math.Clamp(s.StickerSize, .02, 1);
            float scale = Math.Min(w * portion / stickerImg.Width, h * portion / stickerImg.Height);
            var sticker = Entrance("stickers", timeline);
            var rect = SKRect.Create((float)s.StickerX * (w - stickerImg.Width * scale), (float)s.StickerY * (h - stickerImg.Height * scale), stickerImg.Width * scale, stickerImg.Height * scale);
            using var stickerPaint = new SKPaint { IsAntialias = true, FilterQuality = paint.FilterQuality,
                Color = SKColors.White.WithAlpha((byte)(255 * sticker.Opacity)) };
            canvas.DrawBitmap(stickerImg, sticker.Move(rect, w, h), stickerPaint);
        }
        DrawLayers(canvas, output, timeline, false, renderFps, fastQuality, ct, clip, source);
        DrawCaptions(canvas, output.Width, output.Height, timeline);
        canvas.Flush();
    }
    public void Dispose()
    {
        paint.Dispose(); primaryClip?.Dispose(); activeBackdrop?.Dispose(); shadowCoverage?.Dispose();
        stationaryScreen?.Dispose();
        fluid?.Dispose(); maskedScreen?.Dispose(); DisposeLayers();
    }
}
