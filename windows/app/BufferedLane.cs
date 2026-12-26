using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DogSC;

internal sealed partial class Editor
{
    // Keep the authored items for snapping and marquee selection. Only create
    // WPF controls for legible items near the viewport. Subpixel cues share a
    // drawing until the pointer needs to interact with one of them.
    sealed class BufferedLane : Canvas
    {
        readonly record struct Span(double Start, double End, Target Key, Caption? Cue, Layer? Item);
        readonly Span[] entries;
        readonly double[] maxEnd;
        readonly double duration;
        readonly Brush fill;
        readonly Guid? selected;
        readonly Dictionary<int, Border> visible = [];
        readonly List<Rect> miniature = [];
        Func<Caption?, Layer?, Border>? build;
        double lastWidth, lastLeft = double.NaN, lastViewport;
        int hover = -1;
        internal readonly List<(Border Pill, double Begin, double End)> Bars = [];
        internal bool Buffered => entries.Length > 192;
        internal int Miniatures => miniature.Count;
        double Pixels => Width / duration;

        internal BufferedLane(List<(Caption? Cue, Layer? Item)> items, double length, Brush paint, Guid? selection)
        {
            duration = Math.Max(.001, length);
            fill = paint;
            selected = selection;
            entries = items.Select(e => e.Cue is { } c
                ? new Span(c.Start, c.End, new(Part.Caption, c.Id), c, null)
                : new Span(e.Item!.Start, e.Item.End, new(Part.Layer, e.Item.Id), null, e.Item))
                .OrderBy(e => e.Start).ToArray();
            maxEnd = new double[entries.Length];
            for (int i = 0; i < entries.Length; ++i)
                maxEnd[i] = Math.Max(i == 0 ? 0 : maxEnd[i - 1], entries[i].End);
            Tag = "marquee"; Height = 33; Background = Brushes.Transparent;
            if (!Buffered) return;
            PreviewMouseMove += (_, e) =>
            {
                if (Mouse.Captured == null) Hover(e.GetPosition(this));
            };
            MouseLeave += (_, _) => { if (Mouse.Captured == null) RetireHover(); };
            // A touch or pen can arrive without a prior mouse-move event.
            MouseLeftButtonDown += (_, e) => Forward(e, MouseLeftButtonDownEvent);
            MouseRightButtonUp += (_, e) => Forward(e, MouseRightButtonUpEvent);
        }

        void Forward(MouseButtonEventArgs e, RoutedEvent kind)
        {
            if (e.OriginalSource != this || Hover(e.GetPosition(this)) is not { } pill) return;
            e.Handled = true;
            UpdateLayout();
            pill.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, e.ChangedButton) { RoutedEvent = kind });
        }

        void RetireHover()
        {
            if (hover < 0 || !visible.TryGetValue(hover, out var old) || old.IsMouseCaptured) return;
            visible.Remove(hover); Children.Remove(old);
            Bars.RemoveAll(bar => bar.Pill == old); hover = -1;
        }

        Border? Hover(Point point)
        {
            int index = Find(point);
            if (hover != index) RetireHover();
            if (index < 0) return null;
            if (visible.TryGetValue(index, out var existing)) return existing;
            hover = index;
            return Mount(index);
        }

        int First(double time)
        {
            int a = 0, b = entries.Length;
            while (a < b)
            {
                int m = (a + b) / 2;
                if (maxEnd[m] <= time) a = m + 1; else b = m;
            }
            return a;
        }

        int Find(Point point)
        {
            if (point.Y < 3 || point.Y >= 29 || point.X < 0 || point.X > Width) return -1;
            double time = point.X / Pixels;
            int hit = -1;
            for (int i = First(time); i < entries.Length && entries[i].Start <= time; i++)
                if (entries[i].End > time) hit = i;
            return hit;
        }

        internal Target? At(Point point)
        {
            int i = Find(point);
            return i >= 0 ? entries[i].Key : null;
        }
        internal IEnumerable<double> Edges(Guid except)
        {
            foreach (var e in entries)
                if (e.Key.Id != except) { yield return e.Start; yield return e.End; }
        }
        internal void AddBounds(UIElement tracks, List<Hit> hits)
        {
            if (!IsVisible) return;
            var start = TranslatePoint(new Point(0, 3), tracks);
            double pixels = Pixels;
            foreach (var e in entries)
                hits.Add(new(e.Key, new Rect(start.X + e.Start * pixels, start.Y,
                    Math.Max(.5, (e.End - e.Start) * pixels - 1), 26)));
        }

        Border Mount(int index)
        {
            var e = entries[index];
            var pill = build!(e.Cue, e.Item);
            if (Buffered)
            {
                pill.Width = Math.Max(1, (e.End - e.Start) * Pixels - 1);
                pill.ClipToBounds = true;
                if (pill.Width < 15) pill.Padding = new Thickness(0);
            }
            SetLeft(pill, e.Start * Pixels); SetTop(pill, 3);
            pill.Tag = e.Key;
            visible.Add(index, pill); Bars.Add((pill, e.Start, e.End)); Children.Add(pill);
            return pill;
        }

        internal void Bind(Func<Caption?, Layer?, Border> factory, double width, double left, double viewport)
        {
            build = factory;
            Width = width;
            if (Buffered) Update(width, left, viewport);
            else for (int i = 0; i < entries.Length; ++i) Mount(i);
        }

        internal void Update(double width, double left, double viewport)
        {
            if (!Buffered || IsMouseCaptureWithin || build == null) return;
            viewport = viewport > 40 ? viewport : Math.Min(1600, width);
            if (width == lastWidth && viewport == lastViewport && Math.Abs(left - lastLeft) < viewport * .35) return;
            Width = lastWidth = width;
            lastViewport = viewport;
            lastLeft = left;
            hover = -1; visible.Clear(); Children.Clear(); Bars.Clear(); miniature.Clear();
            double px = Pixels;
            double from = Math.Max(0, left - viewport * .55) / px, to = (left + viewport * 1.55) / px;
            for (int i = First(from); i < entries.Length && entries[i].Start <= to; ++i)
            {
                var e = entries[i];
                if (e.End <= from) continue;
                double x = e.Start * px, end = e.End * px;
                if ((end - x >= 9 && visible.Count < 512) || e.Key.Id == selected) { Mount(i); continue; }
                var rect = new Rect(x, 3, Math.Max(1, end - x - 1), 26);
                if (miniature.Count > 0 && miniature[^1].Right >= x - .5) miniature[^1] = Rect.Union(miniature[^1], rect);
                else miniature.Add(rect);
            }
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext context)
        {
            base.OnRender(context);
            foreach (var rect in miniature) context.DrawRoundedRectangle(fill, null, rect, 2, 2);
        }
    }

    void RefreshBufferedLanes()
    {
        syncLane?.InvalidateVisual();
        if (isTimelineDragging) return;
        foreach (var (lane, _) in laneLayouts)
            if (lane is BufferedLane { Buffered: true } row)
                row.Update(TrackWidth(), timelineScroll.HorizontalOffset, timelineScroll.ViewportWidth);
    }
}
