using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

public sealed partial class Project
{
    // Video zoom affects only the top visible video. Cross-camera layer
    // ordering is the same as in DrawLayers. Stickers and HTML are separate.
    internal Layer? FrontVideo(double time)
    {
        Layer? behind = null;
        for (int i = Layers.Count - 1; i >= 0; i--)
        {
            var item = Layers[i];
            if (item.Kind != "video" || item.SourceAttached || time < item.Start || time >= item.End || item.Pose(time).Opacity <= 0) continue;
            if (!item.BehindCamera) return item;
            behind ??= item;
        }
        return behind;
    }
}

internal sealed partial class Composer
{
    readonly record struct OverlayTransform(double Scale, double X, double Y)
    {
        internal static OverlayTransform Rest => new(1, 0, 0);
        internal OverlayTransform To(OverlayTransform next, double t)
        {
            t = Math.Clamp(t, 0, 1);
            return new(Scale + (next.Scale - Scale) * t, X + (next.X - X) * t, Y + (next.Y - Y) * t);
        }
    }

    static OverlayTransform OverlayTarget(Scene s, SKRect box, SKRect fill, float width, float height)
    {
        // The focus picker uses the uncropped file. Convert to coordinates
        // inside the visible mask first, then move and scale the whole card.
        double scale = Math.Clamp(s.Zoom, 1, 6);
        if (scale <= 1 || box.Width <= 0 || box.Height <= 0) return OverlayTransform.Rest;
        bool covers = box.Left <= .001 && box.Top <= .001 && box.Right >= width - .001 && box.Bottom >= height - .001;
        double Shift(double focus, float origin, float extent, float start, float size, float canvas)
        {
            double part = Math.Clamp((origin + focus * extent - start) / size, 0, 1);
            double shift = Math.Clamp(part, .3, .7) - (.5 + scale * (part - .5));
            if (!covers) return shift;
            double low = (canvas - start) / size - .5 - scale / 2;
            double high = -start / size - .5 + scale / 2;
            return Math.Clamp(shift, Math.Min(low, high), Math.Max(low, high));
        }
        return new(scale, Shift(s.FocusX, fill.Left, fill.Width, box.Left, box.Width, width),
            Shift(s.FocusY, fill.Top, fill.Height, box.Top, box.Height, height));
    }

    internal LayerMetrics ZoomVideo(LayerMetrics original, Layer layer, ProjectAsset? asset, Clip clip,
        double source, double time, float width, float height)
    {
        if (layer.Kind != "video" || asset is not { Width: > 0, Height: > 0 }) return original;
        var track = Group(clip.Group);
        int index = track?.ActiveVideoZoom(source) ?? -1;
        if (index < 0 || project.FrontVideo(time)?.Id != layer.Id) return original;
        var spans = track!.VideoZoom;
        var span = spans[index];
        var s = span.Scene;
        var box = original.Box;
        var fill = Cover(box, asset.Width, asset.Height, FrameZoom(layer, time), layer.PanX, layer.PanY);
        var target = OverlayTarget(s, box, fill, width, height);
        int before = index - 1, after = index + 1;
        while (before >= 0 && spans[before].Start >= span.Origin - .00001) before--;
        while (after < spans.Length && spans[after].Start < span.Finish - .00001) after++;
        bool follows = before >= 0 && Math.Abs(span.Origin - spans[before].End) <= clip.Speed / 120;
        bool handoff = after < spans.Length && Math.Abs(span.Finish - spans[after].Start) <= clip.Speed / 120;
        double elapsed = (source - span.Origin) / clip.Speed;
        double duration = Math.Max(.001, (span.Finish - span.Origin) / clip.Speed);
        double leave = handoff ? 0 : Math.Clamp(s.ExitDuration, 0, Math.Min(5, duration));
        double enter = s.PushIn ? duration - leave : Math.Clamp(s.EnterDuration, 0, duration - leave);
        var curve = s.ZoomEasing ?? ZoomCurve.Legacy;
        if (elapsed < enter && enter > .0001)
        {
            var from = follows ? OverlayTarget(spans[before].Scene, box, fill, width, height) : OverlayTransform.Rest;
            double phase = span.Phase(elapsed / enter);
            target = from.To(target, s.PushIn ? CubicBezierEase(phase, .28, .08, .72, .92) : curve.At(phase));
        }
        else if (elapsed > duration - leave && leave > .0001)
            target = target.To(OverlayTransform.Rest, curve.At(span.Phase(1 - (duration - elapsed) / leave, true)));
        float size = (float)target.Scale;
        float x = box.MidX + (float)target.X * box.Width, y = box.MidY + (float)target.Y * box.Height;
        return original with { Box = SKRect.Create(x - box.Width * size / 2, y - box.Height * size / 2,
            box.Width * size, box.Height * size) };
    }

    internal SKRect VideoBounds(Layer item, double time, int width, int height)
    {
        var asset = project.AssetById(item.AssetId);
        var metrics = MeasureLayer(item, asset, time, width, height);
        var (index, source) = project.Map(time);
        return ZoomVideo(metrics, item, asset, project.Clips[index], source, time, width, height).Bounds;
    }

    internal SKPath VideoOutline(Layer item, double time, int width, int height)
    {
        var asset = project.AssetById(item.AssetId);
        var original = MeasureLayer(item, asset, time, width, height);
        var (index, source) = project.Map(time);
        var active = ZoomVideo(original, item, asset, project.Clips[index], source, time, width, height);
        var r = active.Box;
        var path = ContinuousCorners.Create(r, LayerRadius(item, r, Math.Min(width, height) / 1080f, original.Box.Width));
        if (active.Rotation != 0) path.Transform(SKMatrix.CreateRotationDegrees((float)active.Rotation, r.MidX, r.MidY));
        return path;
    }
}

internal sealed partial class Editor
{
    Action? updateOverlayFocus;
    void FocusVideo(EffectSpan effect, Image preview)
    {
        if (doc is not { } project) return;
        var region = GroupExtent(project, [new(Part.Effect, effect.Id)]);
        double first = project.Layers.Where(l => l.Kind == "video" && l.Opacity > 0 && l.End > region.Start && l.Start < region.End)
            .Select(l => Math.Max(l.Start, region.Start)).DefaultIfEmpty(region.Start).Min();
        var missing = DS.InfoNote("film", Text("此处没有可缩放的叠加视频。", "No overlay video to zoom here."));
        missing.Visibility = Visibility.Collapsed;
        inspector.Children.Add(missing);
        CancellationTokenSource? pending = null;
        Guid lastId = Guid.Empty;
        double previous = -1;
        async void Update()
        {
            if (!preview.IsLoaded || playing || doc != project || ActiveEffect?.Id != effect.Id) return;
            double at = seek.Value >= region.Start && seek.Value < region.End ? seek.Value : first;
            if (project.FrontVideo(at) is not { } layer || project.AssetById(layer.AssetId) is not { } asset ||
                project.LayerFile(layer) is not { } path)
            {
                pending?.Cancel();
                previous = -1; lastId = Guid.Empty; preview.Source = null;
                missing.Visibility = Visibility.Visible; return;
            }
            double sample = Math.Clamp(layer.Sample(at), 0, Math.Max(0, asset.Duration - .00001));
            if (layer.Id == lastId && Math.Abs(previous - sample) < .00001) return;
            missing.Visibility = Visibility.Collapsed;
            if (layer.Id != lastId) preview.Source = null;
            previous = sample; lastId = layer.Id;
            pending?.Cancel();
            using var stop = pending = new CancellationTokenSource();
            try
            {
                // Coalesce scrub events. A late decode must never update a
                // different layer or replace the map of a newer selection.
                await System.Threading.Tasks.Task.Delay(90, stop.Token);
                var image = await DecodeMediaPicture(path, asset, stop.Token, sample);
                if (preview.IsLoaded && !stop.IsCancellationRequested && doc == project && ActiveEffect?.Id == effect.Id)
                    preview.Source = image;
            }
            catch (OperationCanceledException) { }
            finally { if (pending == stop) pending = null; }
        }
        preview.Loaded += (_, _) => { updateOverlayFocus = Update; Update(); };
        preview.Unloaded += (_, _) =>
        {
            pending?.Cancel(); previous = -1;
            if (updateOverlayFocus == Update) updateOverlayFocus = null;
        };
    }
}
