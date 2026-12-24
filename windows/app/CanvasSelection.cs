using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace DogSC;

internal sealed partial class Editor
{
    readonly Canvas layerOutline = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly Border selectionBox = new() { BorderThickness = new Thickness(1.5), BorderBrush = DS.Highlight };
    readonly List<Ellipse> handles = [];

    void ConnectLayerOutline()
    {
        layerOutline.Children.Add(selectionBox);
        for (int i = 0; i < 4; ++i)
        {
            var handle = new Ellipse { Width = 10, Height = 10, StrokeThickness = 1.5, Stroke = DS.Highlight, Fill = Brushes.White };
            layerOutline.Children.Add(handle);
            handles.Add(handle);
        }
        stageHost.Children.Add(layerOutline);
        quickBar.Child = quickContents;
        quickHost.Children.Add(quickBar);
        stageHost.Children.Add(quickHost);
        // Letterboxing and sidebar visibility can change the image origin,
        // without necessarily changing the source bitmap.
        still.SizeChanged += (_, _) => RefreshLayerOutline();
        stageHost.SizeChanged += (_, _) => RefreshLayerOutline();
    }

    Rect LayerRect(Layer item)
    {
        if (doc == null || still.Source is not BitmapSource source || still.ActualWidth < 1 || still.ActualHeight < 1)
            return Rect.Empty;
        SkiaSharp.SKRect bounds;
        if (item.SourceAttached)
        {
            var (index, t) = doc.Map(seek.Value);
            var clip = doc.Clips[index];
            if (doc.SceneAt(clip, t).ScreenHidden) return Rect.Empty;
            var take = doc.Source(clip);
            int w = take?.Width ?? doc.Width, h = take?.Height ?? doc.Height;
            var r = Composer.MeasureLayer(item, null, seek.Value, w, h).Bounds;
            using var layout = new Composer(doc);
            bounds = layout.ScreenMatrix(seek.Value, source.PixelWidth, source.PixelHeight)
                .MapRect(new SkiaSharp.SKRect(r.Left / w, r.Top / h, r.Right / w, r.Bottom / h));
            bounds.Intersect(SkiaSharp.SKRect.Create(source.PixelWidth, source.PixelHeight));
            if (bounds.IsEmpty) return Rect.Empty;
        }
        else if (item.Kind == "video" && doc.Effects.Any(e => e.IsVideoZoom))
        {
            using var layout = new Composer(doc);
            bounds = layout.VideoBounds(item, seek.Value, source.PixelWidth, source.PixelHeight);
        }
        else
        {
            OpeningPose? opening = null;
            if (item.Kind == "image" && doc.Opening?.Enabled == true)
            {
                using var context = new Composer(doc);
                opening = context.StickerOpening(item, seek.Value);
            }
            bounds = Composer.MeasureLayer(item, doc.AssetById(item.AssetId), seek.Value, source.PixelWidth, source.PixelHeight, opening).Bounds;
        }
        double sx = still.ActualWidth / source.PixelWidth, sy = still.ActualHeight / source.PixelHeight;
        return new Rect(bounds.Left * sx, bounds.Top * sy, bounds.Width * sx, bounds.Height * sy);
    }

    (Caption Cue, Rect Bounds)? CaptionRect(Point? hit = null, Guid? id = null)
    {
        if (doc == null || !doc.CaptionStyle.Visible || doc.Captions.Count == 0 ||
            still.Source is not BitmapSource source || still.ActualWidth < 1 || still.ActualHeight < 1) return null;
        double sx = still.ActualWidth / source.PixelWidth, sy = still.ActualHeight / source.PixelHeight;
        SkiaSharp.SKPoint? point = hit is Point p ? new((float)(p.X / sx), (float)(p.Y / sy)) : null;
        using var layout = new Composer(doc);
        if (layout.CaptionAt(source.PixelWidth, source.PixelHeight, seek.Value, point, id) is not { } match) return null;
        var r = match.Bounds;
        return (match.Cue, new Rect(r.Left * sx, r.Top * sy, r.Width * sx, r.Height * sy));
    }

    void RefreshLayerOutline()
    {
        if (handles.Count != 4 || playing || skimTarget.HasValue) { layerOutline.Visibility = Visibility.Collapsed; HideQuickEditor(); return; }
        Rect box;
        bool caption = selectedCue != null;
        if (caption && CaptionRect(id: selectedCue) is { } match) box = match.Bounds;
        else if (!caption && ActiveLayer is { } layer && layer.Kind != "audio" && seek.Value >= layer.Start && seek.Value < layer.End)
            box = LayerRect(layer);
        else box = Rect.Empty;
        var origin = still.TranslatePoint(new Point(), stageHost);
        ShowQuickEditor(box, origin);
        if (box.IsEmpty) { layerOutline.Visibility = Visibility.Collapsed; return; }
        foreach (var grip in handles) grip.Visibility = caption ? Visibility.Collapsed : Visibility.Visible;
        layerOutline.Visibility = Visibility.Visible;
        Canvas.SetLeft(selectionBox, origin.X + box.Left);
        Canvas.SetTop(selectionBox, origin.Y + box.Top);
        selectionBox.Width = box.Width;
        selectionBox.Height = box.Height;
        for (int i = 0; i < 4; ++i)
        {
            Canvas.SetLeft(handles[i], origin.X + ((i & 1) == 0 ? box.Left : box.Right) - 5);
            Canvas.SetTop(handles[i], origin.Y + (i < 2 ? box.Top : box.Bottom) - 5);
        }
    }

    static int CornerAt(Rect box, Point point)
    {
        if (box.IsEmpty) return -1;
        double left = Math.Abs(point.X - box.Left), right = Math.Abs(point.X - box.Right);
        double top = Math.Abs(point.Y - box.Top), bottom = Math.Abs(point.Y - box.Bottom);
        if (Math.Min(left, right) > Math.Clamp(box.Width * .25, 4, 10) ||
            Math.Min(top, bottom) > Math.Clamp(box.Height * .25, 4, 10)) return -1;
        return (left < right ? 0 : 1) + (top < bottom ? 0 : 2);
    }

    static void ScaleLayer(Layer layer, double width, double height, double factor, double time = 0)
    {
        if (!double.IsFinite(factor) || factor <= 0) return;
        var pose = layer.Pose(time);
        layer.SetPose(pose with
        {
            Size = Math.Clamp(width * factor, .01, layer.Kind == "image" ? 2 : 1),
            Height = layer.Shape == "rect" && layer.Kind != "title" ? Math.Clamp(height * factor, .01, 1) : pose.Height
        });
    }

    // A pair of neighboring objects (or a canvas edge and an object)
    // defines a gap. Show the two equal margins only when they actually fit.
    internal static (double Center, double Left, double Right)? EvenGap(
        IEnumerable<(double A, double B)> peers, double center, double halfSize, double extent)
    {
        if (halfSize <= 0 || extent < 1) return null;
        double left = 0, right = extent;
        foreach (var (a, b) in peers)
        {
            if (b <= center - halfSize + 5) left = Math.Max(b, left);
            if (a >= center + halfSize - 5) right = Math.Min(a, right);
        }
        double midpoint = (left + right) / 2;
        if (left == 0 && right == extent || Math.Abs(center - midpoint) > 5 || right - left < 2 * halfSize + 8) return null;
        return (midpoint, left, right);
    }

    // Snap visible edges and centres, including rotated and cropped items.
    // The returned guide is in display pixels, not the layer's local space.
    internal static (double Center, double Guide)? AlignVisual(
        IEnumerable<(double A, double B)> peers, double center, double half, double extent)
    {
        if (extent < 1 || half <= 0 || !double.IsFinite(center)) return null;
        double best = 5.00001, target = center, guide = center;
        void Try(double from, double to)
        {
            double delta = to - from;
            if (to < 0 || to > extent || Math.Abs(delta) >= best || center + delta < 0 || center + delta > extent) return;
            best = Math.Abs(delta); target = center + delta; guide = to;
        }
        Try(center, extent / 2); Try(center - half, 0); Try(center + half, extent);
        foreach (var (a, b) in peers)
        {
            Try(center, (a + b) / 2);
            Try(center - half, a); Try(center + half, b);
            Try(center - half, b); Try(center + half, a);
        }
        return best > 5 ? null : (target, guide);
    }

    void ContrastGuide(double x1, double y1, double x2, double y2, bool dotted)
    {
        void Stroke(Brush color, double thickness, bool dashes)
        {
            var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                Stroke = color, StrokeThickness = thickness, IsHitTestVisible = false };
            if (dashes) line.StrokeDashArray = new DoubleCollection { 4, 2 };
            canvasGuides.Children.Add(line);
        }
        Stroke(SwiftViews.ColorBrush("#B5121212"), 3, false);
        Stroke(Brushes.White, 1.2, dotted);
    }

    double? SnapSpacing(Layer current, double value, bool vertical, Point origin)
    {
        if (doc == null) return null;
        var box = LayerRect(current);
        if (box.IsEmpty) return null;
        double extent = vertical ? still.ActualWidth : still.ActualHeight;
        double half = (vertical ? box.Width : box.Height) / 2;
        var peers = doc.Layers.Where(l => l.Id != current.Id && l.Kind is "image" or "video" or "html" or "title" &&
            l.Start <= seek.Value && l.End > seek.Value && l.Pose(seek.Value).Opacity > 0)
            .Select(LayerRect).Where(b => !b.IsEmpty)
            .Select(b => vertical ? (b.Left, b.Right) : (b.Top, b.Bottom)).ToArray();
        if (EvenGap(peers, value * extent, half, extent) is not { } gap)
        {
            if (AlignVisual(peers, value * extent, half, extent) is not { } aligned) return null;
            double x = origin.X + (vertical ? aligned.Guide : 0), y = origin.Y + (vertical ? 0 : aligned.Guide);
            ContrastGuide(x, y, x + (vertical ? 0 : still.ActualWidth), y + (vertical ? still.ActualHeight : 0), false);
            return Math.Clamp(aligned.Center / extent, 0, 1);
        }
        double cross = vertical ? (box.Top + box.Bottom) / 2 : (box.Left + box.Right) / 2;
        void Rule(double a, double b)
        {
            ContrastGuide(origin.X + (vertical ? a : cross), origin.Y + (vertical ? cross : a),
                origin.X + (vertical ? b : cross), origin.Y + (vertical ? cross : b), true);
            var tag = new Border { Background = DS.Highlight, CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 1, 4, 1),
                Child = DS.Text($"{(b-a) / extent:P1}", 10, Brushes.White) };
            Canvas.SetLeft(tag, origin.X + (vertical ? (a + b) / 2 - 18 : cross + 4));
            Canvas.SetTop(tag, origin.Y + (vertical ? cross - 21 : (a + b) / 2 - 8));
            canvasGuides.Children.Add(tag);
        }
        Rule(gap.Left, gap.Center - half);
        Rule(gap.Center + half, gap.Right);
        return gap.Center / extent;
    }
}
