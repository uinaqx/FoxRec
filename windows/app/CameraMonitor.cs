using System;
using System.IO.MemoryMappedFiles;
using System.Threading;
using System.Runtime.InteropServices;
using SkiaSharp;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed partial class CameraMonitor : IDisposable
{
    const int MaxPixels = 320 * 240;
    public readonly string Name = @"Local\FoxRec-preview-" + Guid.NewGuid().ToString("N");
    readonly MemoryMappedFile mapping;
    readonly MemoryMappedViewAccessor view;
    readonly byte[] pixels = new byte[MaxPixels * 4];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(65) };
    readonly Image image = new() { Stretch = Stretch.Uniform };
    Window? window;
    Grid? aperture;
    double scale = 1;
    WriteableBitmap? bitmap;
    int serial;
    CameraProfile profile = new();
    readonly CameraRetouch retouch = new();
    SKBitmap? raw, styled;
    public CameraProfile Profile
    {
        get => profile;
        set { profile = value.Valid(); if (bitmap != null) Display(); }
    }
    internal int InputWidth { get; private set; }
    internal int InputHeight { get; private set; }
    internal event Action? Frame;
    internal FrameworkElement Inline()
    {
        timer.Start();
        return image;
    }
    public bool Visible => window != null;
    public CameraMonitor()
    {
        mapping = MemoryMappedFile.CreateNew(Name, 16 + pixels.Length, MemoryMappedFileAccess.ReadWrite);
        view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        timer.Tick += (_, _) => Next();
    }
    void Next()
    {
        int before = view.ReadInt32(0);
        if (before == serial || (before & 1) != 0) return;
        int w = view.ReadInt32(4), h = view.ReadInt32(8);
        if (w is < 1 or > 320 || h is < 1 or > 240) return;
        int size = view.ReadInt32(12);
        int length = w * h * 4;
        view.ReadArray(16, pixels, 0, length);
        Thread.MemoryBarrier();
        if (before != view.ReadInt32(0)) return;
        serial = before; InputWidth = size >> 16; InputHeight = size & 65535;
        if (bitmap == null || w != bitmap.PixelWidth || h != bitmap.PixelHeight)
        {
            image.Source = bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            if (window != null) FitOverlay();
        }
        Display();
        Frame?.Invoke();
    }
    void Display()
    {
        if (bitmap == null) return;
        int w = bitmap.PixelWidth, h = bitmap.PixelHeight;
        if (profile is { Mirror: false, Smooth: 0, Light: 0 })
        {
            bitmap.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
            return;
        }
        if (raw == null || styled == null || raw.Width != w || raw.Height != h)
        {
            raw?.Dispose(); styled?.Dispose();
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
            raw = new SKBitmap(info); styled = new SKBitmap(info);
        }
        Marshal.Copy(pixels, 0, raw.GetPixels(), raw.ByteCount);
        raw.NotifyPixelsChanged();
        using var canvas = new SKCanvas(styled);
        using var filter = CameraProfile.Brighten(profile.Light);
        using var paint = new SKPaint { ColorFilter = filter };
        if (profile.Mirror) { canvas.Translate(w, 0); canvas.Scale(-1, 1); }
        var rect = SKRect.Create(w, h);
        canvas.DrawBitmap(raw, rect, paint);
        retouch.Apply(canvas, raw, rect, rect, paint, profile.Smooth, Environment.TickCount64 / 1000d, Guid.Empty, live: true);
        canvas.Flush();
        bitmap.WritePixels(new Int32Rect(0, 0, w, h), styled.GetPixels(), styled.ByteCount, styled.RowBytes);
    }
    public void Hide() => window?.Close();
    internal static (string Value, string Label, string? Icon)[] Shapes() =>
    [
        ("circle", Text("圆形", "Circle"), "shapeCircle"),
        ("roundedSquare", Text("圆角方形", "Rounded square"), "shapeRounded"),
        ("sourceAspect", Text("画面比例", "Source aspect"), "shapeWide")
    ];
    internal static (double Width, double Height, double Radius) Bubble(string shape, double aspect, double scale)
    {
        if (shape == "circle") return (240 * scale, 240 * scale, 120 * scale);
        if (shape != "sourceAspect") return (240 * scale, 240 * scale, 42 * scale);
        aspect = Math.Clamp(aspect, .25, 4);
        double w = 288 * Math.Min(1, aspect), h = 288 / Math.Max(1, aspect);
        return (w * scale, h * scale, Math.Min(28, Math.Min(w, h) * .16) * scale);
    }
    internal void FitOverlay()
    {
        if (window == null || aperture == null) return;
        var aspect = InputWidth > 0 && InputHeight > 0 ? InputWidth / (double)InputHeight : 16 / 9d;
        var (w, h, radius) = Bubble(SettingsStore.CameraShape, aspect, scale);
        double dw = w + 24 - window.Width, dh = h + 24 - window.Height;
        if (window.IsLoaded)
        {
            double nextX = window.Left - dw / 2, nextY = window.Top - dh / 2;
            window.Left = Math.Clamp(nextX, SystemParameters.VirtualScreenLeft,
                Math.Max(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - w - 24));
            window.Top = Math.Clamp(nextY, SystemParameters.VirtualScreenTop,
                Math.Max(SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - h - 24));
        }
        window.Width = w + 24; window.Height = h + 24;
        aperture.Width = w; aperture.Height = h;
        aperture.Clip = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius);
    }
    public bool Show(Desktop.Source target)
    {
        if (window != null) { window.Activate(); return true; }
        // Keep the view blank until Windows confirms capture exclusion.
        var host = new Grid { Visibility = Visibility.Hidden };
        aperture = new Grid { Background = SwiftViews.ColorBrush("#222221") };
        image.Stretch = Stretch.UniformToFill;
        var prompt = DS.Text(Text("等待摄像头…", "Waiting for camera…"), 12, Brushes.White);
        prompt.HorizontalAlignment = HorizontalAlignment.Center;
        aperture.Children.Add(prompt); aperture.Children.Add(image);
        host.Children.Add(aperture);
        var close = SwiftViews.Hit(Text("隐藏预览", "Hide preview"), "camera.close", new Border
        {
            Width = 25, Height = 25, CornerRadius = new CornerRadius(14), Background = SwiftViews.ColorBrush("#94000000"),
            Child = SwiftViews.Shared.Icon("close", 11, Brushes.White)
        }, _ => Hide());
        close.VerticalAlignment = VerticalAlignment.Top; close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(6);
        host.Children.Add(close);
        var win = window = new Window
        {
            Title = Text("摄像头预览", "Camera preview"), ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, Topmost = true, ShowActivated = false, Width = 264, Height = 264,
            AllowsTransparency = true, Background = Brushes.Transparent, Content = host, FontFamily = App.InterfaceFont, Cursor = Cursors.SizeAll
        };
        FitOverlay();
        win.MouseWheel += (_, e) =>
        {
            scale = Math.Clamp(scale * Math.Pow(1.08, e.Delta / 120d), .55, 1.6);
            FitOverlay(); e.Handled = true;
        };
        bool excluded = false;
        win.SourceInitialized += (_, _) =>
        {
            excluded = Desktop.SetWindowDisplayAffinity(new WindowInteropHelper(win).Handle, 0x11);
            if (excluded) host.Visibility = Visibility.Visible;
        };
        win.Loaded += (_, _) => Desktop.PositionOverlay(win, target, true);
        win.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && Mouse.LeftButton == MouseButtonState.Pressed) win.DragMove();
        };
        win.Closed += (_, _) =>
        {
            timer.Stop();
            aperture?.Children.Remove(image);
            aperture = null;
            image.Stretch = Stretch.Uniform;
            window = null; image.Source = bitmap = null; serial = 0;
        };
        win.Show();
        if (excluded) timer.Start(); else win.Close();
        return excluded;
    }
    public void Dispose() { timer.Stop(); Hide(); raw?.Dispose(); styled?.Dispose(); view.Dispose(); mapping.Dispose(); }
}
