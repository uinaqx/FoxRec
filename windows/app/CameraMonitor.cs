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
            if (window != null) window.Height = Math.Clamp(window.Width * h / w, 110, 320);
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
    public bool Show(Desktop.Source target)
    {
        if (window != null) { window.Activate(); return true; }
        // Keep the view blank until Windows confirms capture exclusion.
        var host = new Grid { Background = SwiftViews.ColorBrush("#222221"), Visibility = Visibility.Hidden };
        var prompt = DS.Text(Text("等待摄像头…", "Waiting for camera…"), 12, Brushes.White);
        prompt.HorizontalAlignment = HorizontalAlignment.Center;
        host.Children.Add(prompt); host.Children.Add(image);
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
            ResizeMode = ResizeMode.NoResize, Topmost = true, ShowActivated = false, Width = 250, Height = 150,
            Background = Brushes.Black, Content = host, FontFamily = App.InterfaceFont, Cursor = Cursors.SizeAll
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
            host.Children.Remove(image);
            window = null; image.Source = bitmap = null; serial = 0;
        };
        win.Show();
        if (excluded) timer.Start(); else win.Close();
        return excluded;
    }
    public void Dispose() { timer.Stop(); Hide(); raw?.Dispose(); styled?.Dispose(); view.Dispose(); mapping.Dispose(); }
}
