using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static DogSC.L;
using Box = DogSC.Desktop.Rect;

namespace DogSC;

internal static class AreaGeometry
{
    public static int Pixel(double position, double extent, int pixels) =>
        (int)Math.Clamp(Math.Round(position * (pixels / Math.Max(1, extent))), 0, pixels);
    // Positions and dimensions here are physical pixels relative to one
    // monitor. Do not round in DIPs, including at 125% and 150% scale.
    public static Box Center(Box current, int w, int h, int maxW, int maxH)
    {
        w &= ~1; h &= ~1;
        int x = current.R > current.L ? current.L + current.R : maxW;
        int y = current.B > current.T ? current.T + current.B : maxH;
        return Fit((x - w) / 2, (y - h) / 2, w, h, maxW, maxH);
    }
    public static Box Preset(Box current, int maxW, int maxH, double aspect)
    {
        double area = (current.R - current.L) * (double)(current.B - current.T);
        double w = area > 0 ? Math.Sqrt(area * aspect) : Math.Min(maxW * .72, maxH * .78 * aspect);
        w = Math.Min(Math.Clamp(w, Math.Min(maxW, 64 * Math.Max(1, aspect)), maxW), maxH * aspect);
        return Center(current, (int)Math.Round(w), (int)Math.Round(w / aspect), maxW, maxH);
    }
    public static Box Resize(Box original, int ax, int ay, int x, int y, bool sideX, bool sideY, double aspect, int maxW, int maxH)
    {
        int w = Math.Abs(x - ax), h = Math.Abs(y - ay);
        if (aspect > 0)
        {
            int limitW = sideY ? maxW : x < ax ? ax : maxW - ax;
            int limitH = sideX ? maxH : y < ay ? ay : maxH - ay;
            double desired = sideX ? w : sideY ? h * aspect : Math.Max(w, h * aspect);
            desired = Math.Min(desired, Math.Min(limitW, limitH * aspect));
            w = (int)Math.Round(desired); h = (int)Math.Round(desired / aspect);
        }
        w &= ~1; h &= ~1;
        int left = sideY ? (original.R + original.L - w) / 2 : x < ax ? ax - w : ax;
        int top = sideX ? (original.B + original.T - h) / 2 : y < ay ? ay - h : ay;
        return Fit(left, top, w, h, maxW, maxH);
    }
    public static Box Fit(int x, int y, int w, int h, int maxW, int maxH, int rw = 0, int rh = 0)
    {
        w = Math.Clamp(w, 0, maxW) & ~1;
        h = Math.Clamp(h, 0, maxH) & ~1;
        if (rw > 0 && rh > 0)
        {
            int multiple = Math.Min(w / rw, h / rh) & ~1;
            w = multiple * rw;
            h = multiple * rh;
        }
        int l = Math.Clamp(x, 0, maxW - w), t = Math.Clamp(y, 0, maxH - h);
        return new() { L = l, T = t, R = l + w, B = t + h };
    }
}

internal sealed partial class AreaSelection : Window
{
    readonly Canvas surface = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
    readonly Path shade = new() { Fill = SwiftViews.ColorBrush("#85000000"), IsHitTestVisible = false };
    readonly Rectangle outline = new() { Stroke = Brushes.White, StrokeThickness = 1.5, IsHitTestVisible = false };
    readonly Border toolbar;
    readonly int inputs;
    readonly TextBlock label = DS.Text("", 12, Brushes.White, FontWeights.Medium);
    readonly Ellipse[] grips = new Ellipse[8];
    readonly int maxW, maxH, fps;
    Box box, original;
    int anchorX, anchorY, horizontal, vertical;
    bool moving, drawing;
    double sx => maxW / Math.Max(1, surface.ActualWidth);
    double sy => maxH / Math.Max(1, surface.ActualHeight);
    int width => box.R - box.L;
    int height => box.B - box.T;
    bool valid => width >= 16 && height >= 16;
    readonly TextBlock prompt = DS.Text("", 14, Brushes.White, FontWeights.Medium);

    public AreaSelection(Window owner, Desktop.Source display, int fps, int inputs = 0)
    {
        this.inputs = inputs;
        Owner = owner;
        FontFamily = App.InterfaceFont;
        surface.Focusable = true;
        this.fps = fps;
        var r = display.Bounds;
        maxW = r.R - r.L; maxH = r.B - r.T;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        Title = Text("选择录制区域", "Select recording area");
        Cursor = Cursors.Cross;
        Content = surface;
        surface.Children.Add(shade);
        surface.Children.Add(outline);
        prompt.Text = Text("拖动框选区域，按 Esc 取消", "Drag to select an area. Press Esc to cancel.");
        prompt.IsHitTestVisible = false;
        surface.Children.Add(prompt);
        for (int i = 0; i < grips.Length; ++i)
        {
            grips[i] = new Ellipse { Width = 10, Height = 10, Fill = Brushes.White, Stroke = DS.SecondaryText, StrokeThickness = .8, IsHitTestVisible = false };
            surface.Children.Add(grips[i]);
        }
        toolbar = BuildControls();
        surface.Children.Add(toolbar);
        SourceInitialized += (_, _) => Desktop.Place(this, r);
        Loaded += (_, _) => { Desktop.Place(this, r); surface.Focus(); Draw(); };
        surface.SizeChanged += (_, _) => Draw(false);
        surface.MouseLeftButtonDown += (_, e) =>
        {
            if (toolbar.IsMouseOver) return;
            surface.Focus();
            var (x, y) = Pixel(e);
            Hit(x, y);
            moving = valid && horizontal == 0 && vertical == 0 && Inside(x, y);
            original = box;
            anchorX = x; anchorY = y;
            if (!moving && horizontal == 0 && vertical == 0) { drawing = true; box = new() { L = x, R = x, T = y, B = y }; }
            surface.CaptureMouse();
            Draw();
            e.Handled = true;
        };
        surface.MouseMove += (_, e) =>
        {
            var (x, y) = Pixel(e);
            if (!surface.IsMouseCaptured) { Hit(x, y); return; }
            if (moving)
                box = AreaGeometry.Fit(original.L + x - anchorX, original.T + y - anchorY, width, height, maxW, maxH);
            else
            {
                int ax = drawing ? anchorX : horizontal < 0 ? original.R : original.L;
                int ay = drawing ? anchorY : vertical < 0 ? original.B : original.T;
                if (!drawing && horizontal == 0) x = original.R;
                if (!drawing && vertical == 0) y = original.B;
                box = AreaGeometry.Resize(original, ax, ay, x, y,
                    !drawing && vertical == 0, !drawing && horizontal == 0, lockedAspect, maxW, maxH);
            }
            Draw();
        };
        surface.MouseLeftButtonUp += (_, _) => { if (surface.IsMouseCaptured) surface.ReleaseMouseCapture(); };
        surface.LostMouseCapture += (_, _) => { drawing = moving = false; Draw(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (Keyboard.FocusedElement is TextBox edit)
            {
                if (e.Key == Key.Enter) { if (ApplyDimensions()) surface.Focus(); e.Handled = true; }
                else if (e.Key is Key.Up or Key.Down)
                {
                    int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 2;
                    if (int.TryParse(edit.Text, out int value))
                        edit.Text = Math.Clamp(value + (e.Key == Key.Up ? step : -step), 16, edit == widthInput ? maxW : maxH).ToString();
                    e.Handled = true;
                }
            }
            else if (Keyboard.FocusedElement is Button && e.Key is Key.Enter or Key.Space) return;
            else if (e.Key is Key.Enter or Key.Space && !e.IsRepeat && !surface.IsMouseCaptured)
            { Confirm(); e.Handled = true; }
            else if (valid && e.Key is Key.Up or Key.Down or Key.Right or Key.Left)
            {
                int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                box = AreaGeometry.Fit(box.L + (e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0),
                    box.T + (e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0), width, height, maxW, maxH);
                Draw(); e.Handled = true;
            }
        };
    }
    void Confirm() { if (pendingDimensions && !ApplyDimensions()) return; if (valid) DialogResult = true; }
    internal Box? Select() => ShowDialog() == true ? box : null;
    bool Inside(int x, int y) => x >= box.L && x <= box.R && y >= box.T && y <= box.B;
    void Hit(int x, int y)
    {
        horizontal = vertical = 0;
        if (valid && x >= box.L - 8 * sx && x <= box.R + 8 * sx && y >= box.T - 8 * sy && y <= box.B + 8 * sy)
        {
            horizontal = Math.Abs(x - box.L) <= 7 * sx ? -1 : Math.Abs(x - box.R) <= 7 * sx ? 1 : 0;
            vertical = Math.Abs(y - box.T) <= 7 * sy ? -1 : Math.Abs(y - box.B) <= 7 * sy ? 1 : 0;
        }
        Cursor = (horizontal, vertical) switch
        {
            (0, 0) => valid && Inside(x, y) ? Cursors.SizeAll : Cursors.Cross,
            (0, _) => Cursors.SizeNS, (_, 0) => Cursors.SizeWE, _ => horizontal == vertical ? Cursors.SizeNWSE : Cursors.SizeNESW
        };
    }
    (int X, int Y) Pixel(MouseEventArgs e)
    {
        var p = e.GetPosition(surface);
        return (AreaGeometry.Pixel(p.X, surface.ActualWidth, maxW), AreaGeometry.Pixel(p.Y, surface.ActualHeight, maxH));
    }
    static void Place(UIElement element, double x, double y) { Canvas.SetLeft(element, x); Canvas.SetTop(element, y); }
    void Draw(bool refresh = true)
    {
        double w = surface.ActualWidth, h = surface.ActualHeight;
        if (w < 1 || h < 1) return;
        var rect = new Rect(box.L / sx, box.T / sy, width / sx, height / sy);
        shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, w, h)), new RectangleGeometry(rect));
        prompt.Visibility = surface.IsMouseCaptured ? Visibility.Collapsed : Visibility.Visible;
        prompt.Text = valid ? Text("按空格开始录制，按 Esc 取消", "Press Space to record or Esc to cancel")
            : Text("拖动框选区域，按 Esc 取消", "Drag to select an area. Press Esc to cancel.");
        prompt.Measure(new Size(w, h));
        Place(prompt, (w - prompt.DesiredSize.Width) / 2, 42);
        Place(outline, rect.Left, rect.Top);
        outline.Width = rect.Width; outline.Height = rect.Height;
        toolbar.Visibility = !surface.IsMouseCaptured ? Visibility.Visible : Visibility.Collapsed;
        int k = 0;
        for (int i = 0; i <= 2; i++)
            for (int j = 0; j <= 2; j++)
                if (i != 1 || j != 1)
                {
                    var dot = grips[k++];
                    dot.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;
                    Place(dot, rect.X + i * rect.Width / 2 - 5, rect.Y + j * rect.Height / 2 - 5);
                }
        if (surface.IsMouseCaptured) return;
        if (refresh) ShowDimensions();
        toolbar.MaxWidth = Math.Max(1, w - 8);
        toolbar.Measure(new Size(w, h));
        var size = toolbar.DesiredSize;
        double top = !valid ? h - size.Height - 42 :
            rect.Bottom + size.Height + 12 <= h ? rect.Bottom + 10 :
            rect.Top > size.Height + 12 ? rect.Top - size.Height - 10 : h - size.Height - 12;
        double center = valid ? rect.X + rect.Width / 2 : w / 2;
        Place(toolbar, Math.Clamp(center - size.Width / 2, 4, Math.Max(4, w - size.Width - 4)), Math.Max(0, top));
        if (top < 72 && top + size.Height > 32) Place(prompt, (w - prompt.DesiredSize.Width) / 2, Math.Max(0, h - 48));
    }
}
