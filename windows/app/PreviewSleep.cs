using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    // Use application activation, not an individual window's focus. The
    // full-screen monitor, palette and our own dialogs are still FoxRec.
    bool previewSleeping, waitingForPicture;
    int coverRevision;
    readonly Grid restingCover = new()
    {
        Visibility = Visibility.Collapsed, IsHitTestVisible = false, ClipToBounds = true,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
    };
    readonly Image restingImage = new() { Stretch = Stretch.UniformToFill, Opacity = .5 };

    void AttachRestingCover(Grid panel)
    {
        restingCover.Margin = still.Margin;
        AutomationProperties.SetAutomationId(restingCover, "preview.rest");
        var notice = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        notice.Children.Add(views.Icon("pause", 11, DS.SecondaryText));
        var label = DS.Text(Text("预览已暂停", "Preview paused"), 12, DS.SecondaryText);
        label.Margin = new Thickness(6, 0, 0, 0);
        notice.Children.Add(label);
        RenderOptions.SetBitmapScalingMode(restingImage, BitmapScalingMode.HighQuality);
        restingCover.Children.Add(restingImage);
        restingCover.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8), Height = 28, Child = notice, Padding = new Thickness(10, 0, 10, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            BorderBrush = DS.Hairline, BorderThickness = new Thickness(1), Background = DS.PanelSurface
        });
        panel.Children.Add(restingCover);
        if (!interactive || Application.Current is not { } app) return;

        bool foreground = true;
        void Update()
        {
            if (IsLoaded) PreviewActivity(IsVisible && WindowState != WindowState.Minimized,
                foreground || !SettingsStore.PauseOnSwitch);
        }
        void Enter(object? s, EventArgs e) { foreground = true; Update(); }
        void Leave(object? s, EventArgs e) { foreground = false; Update(); }
        app.Activated += Enter;
        app.Deactivated += Leave;
        StateChanged += (_, _) => Update();
        IsVisibleChanged += (_, _) => Update();
        Closed += (_, _) =>
        {
            app.Activated -= Enter;
            app.Deactivated -= Leave;
            ClearRestingCover();
        };
    }

    static BitmapSource? RestingCopy(ImageSource? source)
    {
        // The original resting monitor keeps just a 40 px thumbnail and
        // stretches it with smooth interpolation. No live blur or video.
        if (source is not BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } picture) return null;
        int h = Math.Clamp((int)Math.Round(40d * picture.PixelHeight / picture.PixelWidth), 1, 240);
        var drawing = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.HighQuality);
        using (var dc = drawing.RenderOpen()) dc.DrawImage(picture, new Rect(0, 0, 40, h));
        var copy = new RenderTargetBitmap(40, h, 96, 96, PixelFormats.Pbgra32);
        copy.Render(drawing);
        copy.Freeze();
        return copy;
    }

    void FadeRestingCover(double to, bool animate, Action done)
    {
        int revision = ++coverRevision;
        double from = restingCover.Opacity;
        restingCover.BeginAnimation(OpacityProperty, null);
        restingCover.Opacity = to;
        if (!animate || !SurfaceMotion.Enabled || Math.Abs(to - from) < .001) { done(); return; }
        var fade = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.Stop
        };
        fade.Completed += (_, _) => { if (coverRevision == revision) done(); };
        restingCover.BeginAnimation(OpacityProperty, fade);
    }

    void ClearRestingCover()
    {
        ++coverRevision;
        previewSleeping = waitingForPicture = false;
        restingCover.BeginAnimation(OpacityProperty, null);
        restingCover.Visibility = Visibility.Collapsed;
        restingCover.Opacity = 0;
        restingImage.Source = null;
    }

    void PreviewPictureReady()
    {
        if (!waitingForPicture || previewSleeping) return;
        waitingForPicture = false;
        FadeRestingCover(0, true, ClearRestingCover);
    }

    void RetirePreview()
    {
        still.Source = null;
        if (inspectorPreview != null) inspectorPreview.Source = null;
        previewBitmap = null;
        previewScratch?.Dispose(); previewScratch = null;
        skimPicture.Source = null; skimDisplay = null;
        skimScratch?.Dispose(); skimScratch = null;
    }

    void PreviewActivity(bool visible, bool active)
    {
        bool suspend = !visible || !active;
        if (!visible && previewSleeping && still.Source != null)
        {
            // Windows can deactivate us just before minimizing. An invisible
            // animation might not finish until the next foreground paint.
            FadeRestingCover(1, false, RetirePreview);
            return;
        }
        if (suspend == previewSleeping || doc == null) return;
        if (suspend)
        {
            // An export, recording or import owns its own cancellation
            // token. Only retire the editor's playback and still readers.
            if (recording || operation != null) return;
            previewSleeping = true;
            waitingForPicture = false;
            PausePlayer(refreshUi: false);
            stillTask?.Cancel();
            EndCanvasTransition();
            RefreshTransport();
            HideQuickEditor();
            layerOutline.Visibility = Visibility.Collapsed;
            restingCover.Background = darkStage ? SwiftViews.ColorBrush("#181817") : DS.PanelSurface;
            if (still.Source != null)
            {
                restingCover.Width = Math.Max(1, still.ActualWidth);
                restingCover.Height = Math.Max(1, still.ActualHeight);
                try { restingImage.Source = RestingCopy(still.Source); }
                catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
                { restingImage.Source = null; }
            }
            if (restingCover.Visibility != Visibility.Visible) restingCover.Opacity = 0;
            restingCover.Visibility = Visibility.Visible;
            FadeRestingCover(1, visible, RetirePreview);
        }
        else
        {
            // Returning invalidates even a fade whose completion is already
            // queued. Do not expose the grid until the current seek finishes.
            ++coverRevision;
            previewSleeping = false;
            waitingForPicture = true;
            if (operation != null || recording) { ClearRestingCover(); return; }
            SelectAt(seek.Value);
            QueueStill(true);
        }
    }
}
