using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace DogSC;

// The crop is kept in source pixels. Window scale, letterboxing and the
// current output aspect ratio never enter the project coordinates.
internal sealed class CropSurface : FrameworkElement
{
    internal readonly Size Source;
    Rect selection;
    Rect before;
    Point origin;
    int handleX, handleY;
    double aspect;
    ImageSource? frame;
    internal event Action? Changed;
    internal ImageSource? Frame { set { frame = value; InvalidateVisual(); } }
    internal Rect Selection => selection;

    public CropSurface(int width, int height, Scene scene)
    {
        Source = new(width, height);
        var box = Composer.SourceCrop(scene);
        double inset = Math.Clamp(scene.Crop, 0, .4);
        selection = Fit(new Rect(width * (box.Left + box.Width * inset), height * (box.Top + box.Height * inset),
            width * box.Width * (1 - 2 * inset), height * box.Height * (1 - 2 * inset)), Source, 0);
        Focusable = true; ClipToBounds = true;
    }

    internal static Rect Fit(Rect rect, Size source, double aspect)
    {
        double w = Math.Clamp(rect.Width, source.Width * .02, source.Width);
        double h = Math.Clamp(rect.Height, source.Height * .02, source.Height);
        if (aspect > 0)
        {
            double max = Math.Min(source.Width, source.Height * aspect);
            double min = Math.Min(max, Math.Max(source.Width, source.Height * aspect) * .02);
            w = Math.Clamp(Math.Min(w, h * aspect), min, max);
            h = Math.Min(source.Height, w / aspect);
        }
        w = Math.Min(source.Width, Math.Max(1, Math.Round(w)));
        h = Math.Min(source.Height, Math.Max(1, Math.Round(h)));
        return new(Math.Clamp(Math.Round(rect.X + (rect.Width - w) / 2), 0, source.Width - w),
            Math.Clamp(Math.Round(rect.Y + (rect.Height - h) / 2), 0, source.Height - h), w, h);
    }

    internal void SetAspect(double ratio)
    {
        aspect = Math.Clamp(ratio, 0, 20);
        Set(aspect == 0 ? selection : Fit(new Rect(Source), Source, aspect));
    }

    internal void SetPixels(double x, double y, double width, double height, bool editHeight)
    {
        if (aspect > 0)
        {
            if (editHeight) width = height * aspect;
            else height = width / aspect;
        }
        Set(Fit(new Rect(x, y, Math.Max(1, width), Math.Max(1, height)), Source, aspect));
    }

    void Set(Rect value)
    {
        selection = value;
        InvalidateVisual(); Changed?.Invoke();
    }

    internal void Reset() { aspect = 0; Set(new Rect(Source)); }
    internal void Apply(Scene scene)
    {
        scene.Crop = 0;
        scene.CropLeft = selection.Left / Source.Width;
        scene.CropRight = 1 - selection.Right / Source.Width;
        scene.CropTop = selection.Top / Source.Height;
        scene.CropBottom = 1 - selection.Bottom / Source.Height;
    }

    double Scale => Math.Max(.00001, Math.Min((ActualWidth - 30) / Source.Width, (ActualHeight - 30) / Source.Height));
    Point Offset => new((ActualWidth - Source.Width * Scale) / 2, (ActualHeight - Source.Height * Scale) / 2);
    Rect View(Rect r) => new(Offset.X + r.X * Scale, Offset.Y + r.Y * Scale, r.Width * Scale, r.Height * Scale);
    (int X, int Y) Handles(Point p)
    {
        var box = View(selection);
        int Axis(double pos, double a, double b) => Math.Min(Math.Abs(pos - a), Math.Abs(pos - b)) > 11
            ? 0 : Math.Abs(pos - a) < Math.Abs(pos - b) ? -1 : 1;
        var area = box; area.Inflate(11, 11);
        if (!area.Contains(p)) return (0, 0);
        return (Axis(p.X, box.Left, box.Right), Axis(p.Y, box.Top, box.Bottom));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        origin = e.GetPosition(this);
        (handleX, handleY) = Handles(origin);
        if (handleX == 0 && handleY == 0 && !View(selection).Contains(origin)) return;
        before = selection;
        CaptureMouse(); e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!IsMouseCaptured)
        {
            var (x, y) = Handles(p);
            Cursor = x != 0 && y != 0 ? x == y ? Cursors.SizeNWSE : Cursors.SizeNESW :
                x != 0 ? Cursors.SizeWE : y != 0 ? Cursors.SizeNS : View(selection).Contains(p) ? Cursors.SizeAll : Cursors.Arrow;
            return;
        }
        Vector delta = (p - origin) / Scale;
        if (handleX == 0 && handleY == 0)
        {
            Set(Fit(new(before.X + delta.X, before.Y + delta.Y, before.Width, before.Height), Source, 0));
            return;
        }
        double x0 = handleX < 0 ? before.Right : before.Left;
        double y0 = handleY < 0 ? before.Bottom : before.Top;
        double maxW = handleX < 0 ? x0 : Source.Width - x0;
        double maxH = handleY < 0 ? y0 : Source.Height - y0;
        double w = Math.Clamp(before.Width + handleX * delta.X, Math.Min(maxW, Source.Width * .02), maxW);
        double h = Math.Clamp(before.Height + handleY * delta.Y, Math.Min(maxH, Source.Height * .02), maxH);
        double lockTo = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? before.Width / before.Height : aspect;
        if (lockTo > 0)
        {
            if (handleX == 0) maxW = Source.Width;
            if (handleY == 0) maxH = Source.Height;
            double max = Math.Min(maxW, maxH * lockTo);
            double min = Math.Min(max, Math.Max(Source.Width, Source.Height * lockTo) * .02);
            w = Math.Clamp(handleX == 0 || handleY != 0 && Math.Abs(delta.Y * lockTo) > Math.Abs(delta.X)
                ? h * lockTo : w, min, max);
            h = w / lockTo;
        }
        double left = handleX == 0 ? before.X + (before.Width - w) / 2 : x0 - (handleX < 0 ? w : 0);
        double top = handleY == 0 ? before.Y + (before.Height - h) / 2 : y0 - (handleY < 0 ? h : 0);
        Set(Fit(new(left, top, w, h), Source, 0));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        int x = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0;
        int y = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
        if (x == 0 && y == 0) return;
        Set(Fit(new(selection.X + x * step, selection.Y + y * step, selection.Width, selection.Height), Source, 0));
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (ActualWidth < 32 || ActualHeight < 32 || frame == null) return;
        var view = View(new Rect(Source));
        var box = View(selection);
        dc.DrawImage(frame, view);
        var shade = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(view), new RectangleGeometry(box));
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(166, 0, 0, 0)), null, shade);
        var guide = new Pen(new SolidColorBrush(Color.FromArgb(135, 255, 255, 255)), 1);
        dc.DrawRectangle(null, new Pen(Brushes.White, 1.2), box);
        for (int i = 1; i < 3; i++)
        {
            double x = box.X + box.Width * i / 3, y = box.Y + box.Height * i / 3;
            dc.DrawLine(guide, new(x, box.Top), new(x, box.Bottom));
            dc.DrawLine(guide, new(box.Left, y), new(box.Right, y));
        }
        var grip = new Pen(Brushes.White, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        double length = Math.Min(16, Math.Min(box.Width, box.Height) / 4);
        foreach (int x in new[] { -1, 1 })
        {
            double edgeX = x < 0 ? box.Left : box.Right;
            foreach (int y in new[] { -1, 1 })
            {
                var corner = new Point(edgeX, y < 0 ? box.Top : box.Bottom);
                dc.DrawLine(grip, corner, new(corner.X - x * length, corner.Y));
                dc.DrawLine(grip, corner, new(corner.X, corner.Y - y * length));
            }
            double edgeY = x < 0 ? box.Top : box.Bottom;
            dc.DrawLine(grip, new(edgeX, box.Y + box.Height / 2 - length / 2), new(edgeX, box.Y + box.Height / 2 + length / 2));
            dc.DrawLine(grip, new(box.X + box.Width / 2 - length / 2, edgeY), new(box.X + box.Width / 2 + length / 2, edgeY));
        }
    }
}
