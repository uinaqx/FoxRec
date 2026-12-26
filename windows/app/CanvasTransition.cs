using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace DogSC;

internal sealed partial class Editor
{
    readonly Canvas previewEdges = new() { IsHitTestVisible = false, ClipToBounds = true };
    RectangleGeometry? previewMask;
    Size? previousPicture;

    void ConnectCanvasTransition(Grid surface)
    {
        surface.Children.Add(previewEdges);
        still.SizeChanged += (_, _) =>
        {
            var prior = previousPicture;
            EndCanvasTransition();
            if (prior is not { Width: > 0, Height: > 0 } old || !SurfaceMotion.Enabled ||
                !still.IsLoaded || playing || still.ActualWidth < 1 || still.ActualHeight < 1) return;
            var size = still.RenderSize;
            var from = new Rect((size.Width - old.Width) / 2, (size.Height - old.Height) / 2, old.Width, old.Height);
            var to = new Rect(0, 0, size.Width, size.Height);
            var mask = previewMask = new RectangleGeometry(to);
            // Reveal the actual new frame without rescaling the source or the
            // cursor. The edge and clip share a geometry outside the renderer.
            var origin = still.TranslatePoint(default, surface);
            var edge = new Path { Data = mask, StrokeThickness = 1, Stroke = DS.Highlight, IsHitTestVisible = false };
            Canvas.SetLeft(edge, origin.X); Canvas.SetTop(edge, origin.Y);
            previewEdges.Children.Add(edge);
            still.Clip = mask;
            var duration = TimeSpan.FromMilliseconds(220);
            var change = new RectAnimation(from, to, duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            change.Completed += (_, _) => { if (previewMask == mask) EndCanvasTransition(); };
            mask.BeginAnimation(RectangleGeometry.RectProperty, change);
            edge.BeginAnimation(OpacityProperty, new DoubleAnimation(.45, 0, duration));
        };
        PreviewMouseDown += (_, _) => EndCanvasTransition();
    }

    void PrepareCanvasTransition(int w, int h)
    {
        if (!SurfaceMotion.Enabled || playing || isTimelineDragging || still.Source is not BitmapSource current) return;
        double ratio = w / (double)h;
        if (Math.Abs(ratio - current.PixelWidth / (double)current.PixelHeight) > ratio * .01)
            previousPicture = still.RenderSize;
    }

    void EndCanvasTransition()
    {
        previousPicture = null;
        if (previewMask == null) return;
        var mask = previewMask;
        previewMask = null;
        if (still.Clip == mask) still.Clip = null;
        mask.BeginAnimation(RectangleGeometry.RectProperty, null);
        previewEdges.Children.Clear();
    }
}
