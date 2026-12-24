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

internal sealed class AreaSelection : Window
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
    int anchorX, anchorY, horizontal, vertical, rw, rh;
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
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        label.Margin = new Thickness(6, 0, 10, 0);
        controls.Children.Add(label);
        var aspect = new ComboBox { Width = 94, ItemsSource = new[] { Text("自由", "Free"), "16:9", "9:16", "4:3", "1:1" }, SelectedIndex = 0 };
        aspect.SelectionChanged += (_, _) =>
        {
            (rw, rh) = aspect.SelectedIndex switch { 1 => (16, 9), 2 => (9, 16), 3 => (4, 3), 4 => (1, 1), _ => (0, 0) };
            var fitted = AreaGeometry.Fit(box.L, box.T, width, height, maxW, maxH, rw, rh);
            if (fitted.R - fitted.L < 16 || fitted.B - fitted.T < 16)
                fitted = AreaGeometry.Fit(0, 0, maxW, maxH, maxW, maxH, rw, rh);
            box = fitted; Draw();
        };
        controls.Children.Add(aspect);
        controls.Children.Add(DS.PillButton(Text("取消", "Cancel"), () => Close(), id: "area.cancel"));
        controls.Children.Add(DS.PillButton(Text("开始录制", "Record"), Confirm, "record", id: "area.confirm"));
        toolbar = new Border
        {
            Background = SwiftViews.ColorBrush("#EF252525"), CornerRadius = new CornerRadius(18), Child = controls,
            Padding = new Thickness(7, 4, 7, 4), Cursor = Cursors.Arrow
        };
        surface.Children.Add(toolbar);
        SourceInitialized += (_, _) => Desktop.Place(this, r);
        Loaded += (_, _) => { Desktop.Place(this, r); Draw(); };
        surface.SizeChanged += (_, _) => Draw();
        surface.MouseLeftButtonDown += (_, e) =>
        {
            if (toolbar.IsMouseOver) return;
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
                var fitted = AreaGeometry.Fit(0, 0, Math.Abs(x - ax), Math.Abs(y - ay), maxW, maxH, rw, rh);
                box = AreaGeometry.Fit(x < ax ? ax - fitted.R : ax, y < ay ? ay - fitted.B : ay, fitted.R, fitted.B, maxW, maxH);
            }
            Draw();
        };
        surface.MouseLeftButtonUp += (_, _) => { if (surface.IsMouseCaptured) surface.ReleaseMouseCapture(); };
        surface.LostMouseCapture += (_, _) => { drawing = moving = false; Draw(); };
        PreviewKeyDown += (_, e) =>
        {
            if (aspect.IsDropDownOpen) return;
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Enter) { Confirm(); e.Handled = true; }
            else if (valid && e.Key is Key.Up or Key.Down or Key.Right or Key.Left)
            {
                int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                box = AreaGeometry.Fit(box.L + (e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0),
                    box.T + (e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0), width, height, maxW, maxH);
                Draw(); e.Handled = true;
            }
        };
    }
    void Confirm() { if (valid) DialogResult = true; }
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
        return ((int)Math.Clamp(Math.Round(p.X * sx), 0, maxW), (int)Math.Clamp(Math.Round(p.Y * sy), 0, maxH));
    }
    static void Place(UIElement element, double x, double y) { Canvas.SetLeft(element, x); Canvas.SetTop(element, y); }
    void Draw()
    {
        double w = surface.ActualWidth, h = surface.ActualHeight;
        if (w < 1 || h < 1) return;
        var rect = new Rect(box.L / sx, box.T / sy, width / sx, height / sy);
        shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, w, h)), new RectangleGeometry(rect));
        prompt.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        prompt.Measure(new Size(w, h));
        Place(prompt, (w - prompt.DesiredSize.Width) / 2, 42);
        Place(outline, rect.Left, rect.Top);
        outline.Width = rect.Width; outline.Height = rect.Height;
        toolbar.Visibility = valid && !surface.IsMouseCaptured ? Visibility.Visible : Visibility.Collapsed;
        int k = 0;
        for (int i = 0; i <= 2; i++)
            for (int j = 0; j <= 2; j++)
                if (i != 1 || j != 1)
                {
                    var dot = grips[k++];
                    dot.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;
                    Place(dot, rect.X + i * rect.Width / 2 - 5, rect.Y + j * rect.Height / 2 - 5);
                }
        if (!valid) return;
        label.Text = $"{width} × {height}   ·   ≈ {CaptureDevices.Estimate(width, height, fps, false, inputs)}";
        toolbar.Measure(new Size(w, h));
        var size = toolbar.DesiredSize;
        double top = rect.Bottom + size.Height + 12 <= h ? rect.Bottom + 10 : rect.Top > size.Height + 12 ? rect.Top - size.Height - 10 : h - size.Height - 12;
        Place(toolbar, Math.Clamp(rect.X + (rect.Width - size.Width) / 2, 4, Math.Max(4, w - size.Width - 4)), Math.Max(0, top));
    }
}
