using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    static readonly SwiftViews views = SwiftViews.Shared;
    readonly ContentControl tabStrip = new(), transport = new(), titleHost = new(), savedBadgeHost = new(), presetHost = new();
    readonly StackPanel stageHudRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Stack<string> redo = new();
    readonly List<Border> slotHosts = [];
    readonly Grid workspaceRoot = new();
    readonly Canvas ruler = new() { Height = 24, ClipToBounds = true, Background = Brushes.Transparent, Cursor = Cursors.Hand };
    readonly Grid filmTracks = new() { ClipToBounds = true };
    readonly StackPanel effectGutter = new();
    readonly ScrollViewer timelineScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly Canvas timelineScrollbarTrack = new() { Height = 12, ClipToBounds = true, Background = Brushes.Transparent, Cursor = Cursors.Hand };
    readonly Border timelineScrollbarThumb = new()
    {
        Height = 6, CornerRadius = new CornerRadius(3), Background = SwiftViews.ColorBrush("#4A000000"),
        Cursor = Cursors.Hand
    };
    bool draggingScrollbar;
    double scrollbarGrabOffset;
    readonly ScrollViewer inspectorScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly TranslateTransform playheadShift = new();
    readonly TranslateTransform hoverGuideShift = new();
    readonly Grid playheadOverlay = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, Width = 10 };
    readonly Canvas timelineOverlay = new() { IsHitTestVisible = false, ClipToBounds = false };
    readonly Border hoverGuide = new() { Width = 1, Background = SwiftViews.ColorBrush("#2E000000"), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    TextBlock? hudRatioText;
    readonly Border snapGuide = new() { Width = 1.6, Background = SwiftViews.ColorBrush("#E02F80ED"), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly TextBlock dragHudText = new() { Foreground = Brushes.White, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
    readonly Border dragHudPill = new()
    {
        Background = SwiftViews.ColorBrush("#EB1C1D21"), CornerRadius = new CornerRadius(8),
        Padding = new Thickness(7, 2.5, 7, 2.5), Visibility = Visibility.Collapsed,
        IsHitTestVisible = false, Effect = DS.SoftShadow(10, 3, .22)
    };
    readonly TranslateTransform toastShift = new();
    readonly Border toastBorder = new()
    {
        Background = SwiftViews.ColorBrush("#E61F1F1F"), CornerRadius = new CornerRadius(14),
        Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 0, 0),
        Visibility = Visibility.Collapsed, IsHitTestVisible = false, Effect = DS.SoftShadow(10, 3, .18)
    };
    readonly TextBlock toastText = new() { Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.Medium };
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(2.4) };
    bool isTimelineDragging;

    static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };

    static void AnimateDouble(IAnimatable target, DependencyProperty prop, double to, double ms = 150)
    {
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = EaseOut,
            FillBehavior = FillBehavior.HoldEnd
        };
        target.BeginAnimation(prop, anim, HandoffBehavior.SnapshotAndReplace);
    }

    void ShowSnapGuide(double x)
    {
        snapGuide.Height = Math.Max(60, filmTracks.ActualHeight);
        Canvas.SetLeft(snapGuide, Math.Clamp(x - 0.8, 0, Math.Max(0, TrackWidth() - 2)));
        Canvas.SetTop(snapGuide, 0);
        snapGuide.Visibility = Visibility.Visible;
    }

    void HideSnapGuide() => snapGuide.Visibility = Visibility.Collapsed;

    void ShowDragHud(double x, double y, string text)
    {
        dragHudText.Text = text;
        dragHudPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double pillW = dragHudPill.DesiredSize.Width;
        double maxLeft = Math.Max(4, TrackWidth() - pillW - 4);
        Canvas.SetLeft(dragHudPill, Math.Clamp(x - pillW / 2, 4, maxLeft));
        Canvas.SetTop(dragHudPill, Math.Max(2, y));
        dragHudPill.Visibility = Visibility.Visible;
    }

    void HideDragHud() => dragHudPill.Visibility = Visibility.Collapsed;
    bool darkStage = SettingsStore.DarkStage;
    bool snapEnabled = SettingsStore.TimelineSnap;
    double timelineZoom = 1.0;
    string tabKey = "画面", frameKey = "背景";
    Grid stageHost = null!;
    DockPanel inspectorHost = null!;
    DockPanel filmHost = null!;
    Image? inspectorPreview;
    readonly Grid timelineTopBar = new() { Height = 36, Margin = new Thickness(10, 2, 10, 2) };
    readonly StackPanel timelineLeftTools = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly ContentControl timelineCenterMode = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    readonly StackPanel timelineRightTools = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
    Slider? timelineZoomSlider;

    double TrackWidth()
    {
        double vp = timelineScroll.ActualWidth > 40 ? timelineScroll.ActualWidth - 4 : Math.Max(480, ActualWidth - 64);
        return Math.Round(Math.Max(160, vp) * Math.Clamp(timelineZoom, 1, 8));
    }

    void ShowToast(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => ShowToast(message)); return; }
        toastText.Text = message;
        toastBorder.Visibility = Visibility.Visible;
        toastBorder.Opacity = 0;
        toastShift.Y = -6;
        AnimateDouble(toastBorder, UIElement.OpacityProperty, 1, 140);
        AnimateDouble(toastShift, TranslateTransform.YProperty, 0, 160);
        toastTimer.Stop(); toastTimer.Start();
    }

    void PrepareWorkspace()
    {
        MinWidth = 840; MinHeight = 600;
        FontFamily = App.InterfaceFont;
        Content = workspaceRoot;
        toastBorder.Child = toastText;
        toastBorder.RenderTransform = toastShift;
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); toastBorder.Visibility = Visibility.Collapsed; };
        dragHudPill.Child = dragHudText;

        stageHost = new Grid();
        stageHost.RowDefinitions.Add(new());
        stageHost.RowDefinitions.Add(new() { Height = GridLength.Auto });
        stage.Children.Add(still);
        stage.Children.Add(toastBorder);
        stageHost.Children.Add(stage);

        var hudPill = new Border
        {
            Background = SwiftViews.ColorBrush("#EEFDFDFE"), CornerRadius = new CornerRadius(22),
            Height = 44, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(8, 2, 8, 14),
            HorizontalAlignment = HorizontalAlignment.Center, BorderBrush = DS.Hairline, BorderThickness = new Thickness(0.75),
            Effect = DS.SoftShadow(16, 5, .11), Child = stageHudRow
        };
        Grid.SetRow(hudPill, 1); stageHost.Children.Add(hudPill);
        StageBrush();

        inspectorScroll.Content = inspector;
        inspectorHost = new DockPanel { LastChildFill = true, Background = DS.PanelSurface };
        DockPanel.SetDock(tabStrip, Dock.Top);
        inspectorHost.Children.Add(tabStrip);
        inspectorHost.Children.Add(inspectorScroll);

        // Accessible RangeValuePattern playhead synced transparently inside ruler
        AutomationProperties.SetAutomationId(seek, "editor.playhead");
        seek.Height = 24; seek.Opacity = 0.001; seek.Margin = new Thickness(0); seek.IsHitTestVisible = false;

        var headCap = new Border { Width = 6, Height = 12, CornerRadius = new CornerRadius(3), Background = SwiftViews.ColorBrush("#EC5048"), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        var headLine = new Border { Width = 1.6, Background = SwiftViews.ColorBrush("#EC5048"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        playheadOverlay.Children.Add(headLine);
        playheadOverlay.Children.Add(headCap);

        var rulerLayer = new Grid();
        rulerLayer.Children.Add(ruler);
        rulerLayer.Children.Add(seek);
        var rows = new StackPanel();
        rows.Children.Add(rulerLayer);
        rows.Children.Add(primaryTrack);
        rows.Children.Add(effectLanes);
        playheadOverlay.RenderTransform = playheadShift;
        hoverGuide.RenderTransform = hoverGuideShift;
        Canvas.SetLeft(hoverGuide, 0);
        Canvas.SetTop(hoverGuide, 18);
        timelineOverlay.Children.Add(hoverGuide);
        timelineOverlay.Children.Add(snapGuide);
        timelineOverlay.Children.Add(dragHudPill);
        Panel.SetZIndex(playheadOverlay, 190);
        Panel.SetZIndex(timelineOverlay, 200);

        filmTracks.Children.Add(rows);
        filmTracks.Children.Add(playheadOverlay);
        filmTracks.Children.Add(timelineOverlay);
        timelineScroll.Content = filmTracks;

        filmTracks.MouseMove += (_, e) =>
        {
            if (doc == null || isTimelineDragging) { hoverGuide.Visibility = Visibility.Collapsed; return; }
            double x = e.GetPosition(filmTracks).X;
            if (x >= 0 && x <= TrackWidth())
            {
                hoverGuide.Height = Math.Max(60, filmTracks.ActualHeight);
                hoverGuideShift.X = x;
                hoverGuide.Visibility = Visibility.Visible;
            }
        };
        filmTracks.MouseLeave += (_, _) => hoverGuide.Visibility = Visibility.Collapsed;

        // Smooth wheel zoom (Ctrl+Wheel) and horizontal scroll (Wheel) on timeline!
        timelineScroll.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                double factor = e.Delta > 0 ? 1.25 : 1 / 1.25;
                timelineZoom = Math.Clamp(timelineZoom * factor, 1, 8);
                if (timelineZoomSlider != null) timelineZoomSlider.Value = timelineZoom;
                ResizeFilm();
                e.Handled = true;
            }
            else if (timelineZoom > 1.01)
            {
                timelineScroll.ScrollToHorizontalOffset(timelineScroll.HorizontalOffset - e.Delta * 0.7);
                e.Handled = true;
            }
        };

        // Left 34px track icon gutter matching editor.png
        var gutter = new StackPanel { Width = 34, Margin = new Thickness(4, 0, 4, 0) };
        gutter.Children.Add(new Border { Height = 24, Child = views.Icon("layers", 13, DS.TertiaryText) });
        gutter.Children.Add(new Border
        {
            Height = 54,
            Child = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Background = DS.ControlWell, Child = views.Icon("display", 12, DS.SecondaryText) }
        });
        gutter.Children.Add(effectGutter);

        var trackArea = new DockPanel { Margin = new Thickness(4, 0, 10, 4) };
        DockPanel.SetDock(gutter, Dock.Left);
        trackArea.Children.Add(gutter);

        // Permanent slim rounded horizontal scrollbar always visible below the timeline tracks
        var scrollRail = new Border
        {
            Height = 6, CornerRadius = new CornerRadius(3), Background = SwiftViews.ColorBrush("#14000000"),
            IsHitTestVisible = false
        };
        Canvas.SetTop(scrollRail, 3);
        Canvas.SetTop(timelineScrollbarThumb, 3);
        timelineScrollbarTrack.Children.Add(scrollRail);
        timelineScrollbarTrack.Children.Add(timelineScrollbarThumb);
        timelineScrollbarTrack.SizeChanged += (_, _) => { scrollRail.Width = Math.Max(0, timelineScrollbarTrack.ActualWidth); UpdateTimelineScrollbar(); };
        timelineScroll.ScrollChanged += (_, _) => UpdateTimelineScrollbar();

        timelineScrollbarThumb.MouseEnter += (_, _) => { if (!draggingScrollbar) timelineScrollbarThumb.Background = SwiftViews.ColorBrush("#6E000000"); };
        timelineScrollbarThumb.MouseLeave += (_, _) => { if (!draggingScrollbar) timelineScrollbarThumb.Background = SwiftViews.ColorBrush("#4A000000"); };
        timelineScrollbarTrack.MouseLeftButtonDown += (_, e) =>
        {
            double tw = timelineScrollbarTrack.ActualWidth;
            double extent = timelineScroll.ExtentWidth, vp = timelineScroll.ViewportWidth;
            if (tw <= 1 || extent <= vp + 0.5) return;
            double clickX = e.GetPosition(timelineScrollbarTrack).X;
            double thumbLeft = Canvas.GetLeft(timelineScrollbarThumb);
            if (double.IsNaN(thumbLeft)) thumbLeft = 0;
            double thumbW = timelineScrollbarThumb.Width;
            draggingScrollbar = true;
            timelineScrollbarThumb.Background = SwiftViews.ColorBrush("#8C000000");
            if (clickX >= thumbLeft && clickX <= thumbLeft + thumbW)
            {
                scrollbarGrabOffset = clickX - thumbLeft;
            }
            else
            {
                scrollbarGrabOffset = thumbW / 2;
                double maxThumbLeft = Math.Max(1, tw - thumbW);
                double ratio = Math.Clamp((clickX - scrollbarGrabOffset) / maxThumbLeft, 0, 1);
                timelineScroll.ScrollToHorizontalOffset(ratio * timelineScroll.ScrollableWidth);
            }
            timelineScrollbarTrack.CaptureMouse();
            e.Handled = true;
        };
        timelineScrollbarTrack.MouseMove += (_, e) =>
        {
            if (!draggingScrollbar) return;
            double tw = timelineScrollbarTrack.ActualWidth;
            double thumbW = timelineScrollbarThumb.Width;
            double maxThumbLeft = Math.Max(1, tw - thumbW);
            double curX = e.GetPosition(timelineScrollbarTrack).X;
            double ratio = Math.Clamp((curX - scrollbarGrabOffset) / maxThumbLeft, 0, 1);
            timelineScroll.ScrollToHorizontalOffset(ratio * timelineScroll.ScrollableWidth);
        };
        timelineScrollbarTrack.MouseLeftButtonUp += (_, _) =>
        {
            if (!draggingScrollbar) return;
            draggingScrollbar = false;
            timelineScrollbarTrack.ReleaseMouseCapture();
            timelineScrollbarThumb.Background = timelineScrollbarThumb.IsMouseOver ? SwiftViews.ColorBrush("#6E000000") : SwiftViews.ColorBrush("#4A000000");
        };

        var scrollHost = new DockPanel();
        var scrollBarWrap = new Border { Margin = new Thickness(0, 4, 0, 2), Child = timelineScrollbarTrack };
        DockPanel.SetDock(scrollBarWrap, Dock.Bottom);
        scrollHost.Children.Add(scrollBarWrap);
        scrollHost.Children.Add(timelineScroll);
        trackArea.Children.Add(scrollHost);

        timelineTopBar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        timelineTopBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        timelineTopBar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(timelineLeftTools, 0); Grid.SetColumn(timelineCenterMode, 1); Grid.SetColumn(timelineRightTools, 2);
        timelineTopBar.Children.Add(timelineLeftTools); timelineTopBar.Children.Add(timelineCenterMode); timelineTopBar.Children.Add(timelineRightTools);

        filmHost = new DockPanel { Background = DS.PanelSurface };
        DockPanel.SetDock(timelineTopBar, Dock.Top);
        filmHost.Children.Add(timelineTopBar);
        var divider = new Border { Height = 1, Background = DS.Hairline, Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(divider, Dock.Top);
        filmHost.Children.Add(divider);
        filmHost.Children.Add(trackArea);

        timelineScroll.SizeChanged += (_, _) => ResizeFilm();
        ruler.MouseLeftButtonDown += (_, e) =>
        {
            PausePlayer(); isTimelineDragging = true; hoverGuide.Visibility = Visibility.Collapsed;
            ruler.CaptureMouse(); Scrub(e, true); e.Handled = true;
        };
        ruler.MouseMove += (_, e) => { if (ruler.IsMouseCaptured) Scrub(e, false); };
        ruler.MouseLeftButtonUp += (_, _) =>
        {
            if (ruler.IsMouseCaptured)
            {
                ruler.ReleaseMouseCapture(); isTimelineDragging = false;
                HideDragHud(); HideSnapGuide();
                SnapPlayhead();
                QueueStill(immediate: true);
            }
        };
        void Scrub(MouseEventArgs e, bool forcePreview)
        {
            if (doc != null && ruler.ActualWidth > 0)
            {
                double x = Math.Clamp(e.GetPosition(ruler).X, 0, ruler.ActualWidth);
                double t = x / ruler.ActualWidth * doc.Length;
                SetTime(t, select: true);
                ShowDragHud(x, 2, TimeSpan.FromSeconds(t).ToString(@"mm\:ss\.ff"));
                RenderScrubPreview(forcePreview);
            }
        }
    }

    void SnapPlayhead()
    {
        if (doc == null || !snapEnabled) return;
        double t = seek.Value;
        var edges = Enumerable.Range(0, doc.Clips.Count).Select(doc.Begin).Append(doc.Length).Concat(MarkerTimes())
            .Concat(doc.Effects.SelectMany(e => new[] { e.Start, e.End }));
        var near = edges.MinBy(v => Math.Abs(t - v));
        if (Math.Abs(near - t) < doc.Length * 7 / Math.Max(100, TrackWidth())) seek.Value = near;
    }

    void StageBrush()
    {
        var color = SwiftViews.ColorBrush(darkStage ? "#202126" : "#ECEDEF");
        var dots = new DrawingGroup();
        dots.Children.Add(new GeometryDrawing(color, null, new RectangleGeometry(new Rect(0, 0, 18, 18))));
        dots.Children.Add(new GeometryDrawing(SwiftViews.ColorBrush(darkStage ? "#18FFFFFF" : "#1C000000"), null, new EllipseGeometry(new Point(9, 9), .75, .75)));
        stageHost.Background = new DrawingBrush(dots) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 18, 18), Stretch = Stretch.None };
    }

    void ResizeFilm()
    {
        if (doc == null) return;
        double width = TrackWidth();
        filmTracks.Width = width;
        primaryTrack.Width = width;
        LayoutPrimaryTrack();
        LayoutEffectLanes();

        ruler.Children.Clear();
        double raw = doc.Length * 78 / width;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, 0.01))));
        double norm = raw / mag;
        double step = (norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10) * mag;
        for (double t = 0; t <= doc.Length + 1e-6; t += step / 2)
        {
            bool major = Math.Abs(t / step - Math.Round(t / step)) < 0.01;
            double x = Math.Min(width - 1, t / doc.Length * width);
            if (major)
            {
                var value = new TextBlock { Text = TimeSpan.FromSeconds(t).ToString(step < 1 ? @"m\:ss\.f" : @"m\:ss"), FontSize = 10, Foreground = DS.TertiaryText, IsHitTestVisible = false };
                Canvas.SetLeft(value, x + 3); Canvas.SetTop(value, 3); ruler.Children.Add(value);
            }
            var mark = new Border { Width = 1, Height = major ? 6 : 3, Background = SwiftViews.ColorBrush(major ? "#22000000" : "#12000000"), IsHitTestVisible = false };
            Canvas.SetLeft(mark, x); Canvas.SetTop(mark, major ? 17 : 20); ruler.Children.Add(mark);
        }
        PositionHead();
        UpdateTimelineScrollbar();
    }

    void UpdateTimelineScrollbar()
    {
        double tw = timelineScrollbarTrack.ActualWidth;
        if (tw <= 4) return;
        double vp = Math.Max(1, timelineScroll.ViewportWidth > 1 ? timelineScroll.ViewportWidth : tw);
        double extent = Math.Max(vp, timelineScroll.ExtentWidth > 1 ? timelineScroll.ExtentWidth : TrackWidth());
        if (extent <= vp + 0.5)
        {
            timelineScrollbarThumb.Width = tw;
            Canvas.SetLeft(timelineScrollbarThumb, 0);
            timelineScrollbarThumb.Opacity = 0.55;
        }
        else
        {
            double thumbW = Math.Clamp(tw * (vp / extent), Math.Min(36, tw), tw);
            double maxScroll = Math.Max(1, extent - vp);
            double ratio = Math.Clamp(timelineScroll.HorizontalOffset / maxScroll, 0, 1);
            timelineScrollbarThumb.Width = thumbW;
            Canvas.SetLeft(timelineScrollbarThumb, ratio * (tw - thumbW));
            timelineScrollbarThumb.Opacity = 1.0;
        }
    }

    void PositionHead()
    {
        double w = TrackWidth();
        double x = doc == null || doc.Length <= 0 ? 0 : Math.Max(0, (w - 2) * seek.Value / doc.Length);
        playheadShift.X = Math.Max(0, x - 5);
    }

    string DurationText => TimeSpan.FromSeconds(doc?.Length ?? 0).ToString(@"mm\:ss\.ff");

    void RefreshTransport()
    {
        stageHudRow.Children.Clear();
        hudRatioText = null;
        if (doc != null)
        {
            var ratioInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            ratioInner.Children.Add(views.Icon("aspect", 13.5, DS.SecondaryText));
            var rLbl = DS.Text(doc.Ratio == "Source" ? Text("原始", "Auto") : doc.Ratio, 12, DS.SecondaryText, FontWeights.Medium);
            hudRatioText = rLbl;
            rLbl.Margin = new Thickness(5, 0, 3, 0); ratioInner.Children.Add(rLbl);
            ratioInner.Children.Add(views.Icon("chevronDown", 9, DS.TertiaryText));
            var ratioBtn = SwiftViews.Hit(Text("画布比例", "Aspect ratio"), "hud.ratio",
                new Border { Padding = new Thickness(9, 0, 8, 0), Height = 30, Child = ratioInner },
                b => Menu(b, new[] { ("Source", Text("原始比例", "Auto")), ("16:9", "16:9"), ("9:16", "9:16"), ("1:1", "1:1"), ("4:3", "4:3") }
                    .Select(r => (r.Item2, (Action)(() => CommitScene(() => doc.Ratio = r.Item1, rebuildInspector: true))))));
            stageHudRow.Children.Add(ratioBtn);

            var cropInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            cropInner.Children.Add(views.Icon("crop", 13.5, DS.SecondaryText));
            var cLbl = DS.Text(Text("裁切", "Crop"), 12, DS.SecondaryText, FontWeights.Medium);
            cLbl.Margin = new Thickness(5, 0, 0, 0); cropInner.Children.Add(cLbl);
            var cropBtn = SwiftViews.Hit(Text("裁切", "Crop"), "hud.crop",
                new Border { Padding = new Thickness(8, 0, 8, 0), Height = 30, Child = cropInner },
                _ => { tabKey = "画面"; frameKey = "布局"; Inspect(); });
            stageHudRow.Children.Add(cropBtn);

            var addBtn = Tool("plus", Text("添加到画面", "Add to canvas"), b => Menu(b, [
                (Text("添加运镜效果片段", "Add motion effect"), () => AddEffect(EffectKind.Motion)),
                (Text("添加画面效果片段", "Add canvas effect"), () => AddEffect(EffectKind.Canvas)),
                (Text("导入贴图…", "Import sticker…"), () => { tabKey = "画面"; frameKey = "布局"; Inspect(); })
            ]));
            stageHudRow.Children.Add(addBtn);

            var qualBtn = Tool("sliders", Text("预览画质", "Preview quality"), b => Menu(b, [
                ((SettingsStore.PreviewHeight == 360 ? "✓ " : "   ") + Text("流畅预览 (360p)", "Fast (360p)"), () => { SettingsStore.PreviewHeight = 360; QueueStill(immediate: true); }),
                ((SettingsStore.PreviewHeight == 720 ? "✓ " : "   ") + Text("高清预览 (720p)", "Sharp (720p)"), () => { SettingsStore.PreviewHeight = 720; QueueStill(immediate: true); })
            ]));
            stageHudRow.Children.Add(qualBtn);

            stageHudRow.Children.Add(new Border { Width = 1, Height = 16, Background = DS.Hairline, Margin = new Thickness(5, 0, 5, 0) });
        }

        time = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = DS.PrimaryText, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        transport.Content = views.Draw(views.Transport[playing ? 1 : 0], new()
        {
            Clock = time, Duration = DurationText, Available = _ => doc != null,
            Invoke = (id, _, _) =>
            {
                if (doc == null) return;
                if (id == "上一帧" || id == "下一帧")
                {
                    PausePlayer();
                    int mult = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 5 : 1;
                    seek.Value = Math.Clamp(seek.Value + (id == "下一帧" ? mult : -mult) / Math.Max(1, sourceFps), 0, doc.Length);
                }
                else Play();
            }
        });
        stageHudRow.Children.Add(transport);
        Clock();
    }

    double sourceFps = 30;

    void RefreshTitleBarWidgets()
    {
        string titleTxt = doc?.DisplayTitle ?? "FoxRec";
        var titleInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var tb = DS.Text(titleTxt, 13, DS.PrimaryText, FontWeights.SemiBold);
        tb.MaxWidth = 190; tb.TextTrimming = TextTrimming.CharacterEllipsis;
        titleInner.Children.Add(tb);
        if (doc != null)
        {
            var pen = views.Icon("pencil", 11, DS.TertiaryText); pen.Margin = new Thickness(7, 0, 0, 0);
            titleInner.Children.Add(pen);
        }
        var titleBtn = SwiftViews.Hit(Text("重命名项目", "Rename project"), "editor.project.title",
            new Border { Padding = new Thickness(8, 0, 8, 0), Height = 28, Child = titleInner }, _ => BeginTitleEdit());
        titleHost.Content = titleBtn;

        var savedInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var chk = views.Icon("check", 12, DS.SecondaryText); chk.Margin = new Thickness(0, 0, 5, 0);
        savedInner.Children.Add(chk);
        savedInner.Children.Add(DS.Text(Text("已保存", "Saved"), 11.5, DS.SecondaryText, FontWeights.Medium));
        var savedPill = new Border
        {
            Background = DS.ControlWell, CornerRadius = new CornerRadius(12), Height = 24,
            Padding = new Thickness(9, 0, 10, 0), Child = savedInner
        };
        savedBadgeHost.Content = SwiftViews.Hit(Text("保存", "Save"), "editor.save", savedPill, _ =>
        {
            if (doc != null) { FlushSave(); ShowToast(Text("项目已保存", "Project saved")); }
        });

        var presetInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        presetInner.Children.Add(views.Icon("presets", 14, DS.SecondaryText));
        var pLbl = DS.Text(Text("场景预设", "Presets"), 12, DS.SecondaryText, FontWeights.Medium);
        pLbl.Margin = new Thickness(6, 0, 4, 0); presetInner.Children.Add(pLbl);
        presetInner.Children.Add(views.Icon("chevronDown", 9, DS.TertiaryText));
        presetHost.Content = SwiftViews.Hit(Text("场景预设", "Scene presets"), "editor.presets",
            new Border { Padding = new Thickness(9, 0, 8, 0), Height = 30, Child = presetInner }, PresetMenu);
    }

    void BeginTitleEdit()
    {
        if (doc == null) return;
        var box = new TextBox
        {
            Text = doc.DisplayTitle, FontSize = 13, FontWeight = FontWeights.Medium, Width = 175, Height = 26,
            VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0),
            Background = DS.ControlWell, BorderBrush = DS.Accent, BorderThickness = new Thickness(1)
        };
        void Commit(bool save)
        {
            if (save && doc != null && !string.IsNullOrWhiteSpace(box.Text))
            {
                string trimmed = box.Text.Trim();
                if (trimmed != doc.DisplayTitle) { doc.Title = trimmed; doc.Save(); Title = doc.DisplayTitle + " · FoxRec"; }
            }
            RefreshTitleBarWidgets();
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { Commit(false); e.Handled = true; }
        };
        box.LostFocus += (_, _) => Commit(true);
        titleHost.Content = box;
        box.Focus(); box.SelectAll();
    }

    // Lightweight in-place toolbar update (NO full HUD/window tree rebuild during normal edits!)
    void UpdateChromeState(bool rebuildHud = true)
    {
        if (rebuildHud)
        {
            RefreshTitleBarWidgets();
            RefreshTransport();
        }
        else if (doc != null && hudRatioText != null)
        {
            hudRatioText.Text = doc.Ratio == "Source" ? Text("原始", "Auto") : doc.Ratio;
        }
        UpdateToolbarButtonStates(workspaceRoot);
    }

    void UpdateToolbarButtonStates(DependencyObject root)
    {
        if (root is Button b)
        {
            string id = AutomationProperties.GetAutomationId(b);
            if (id is "撤销" or "重做" or "导出" or "editor.project.delete")
                b.IsEnabled = ToolbarEnabled(id);
            return;
        }
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++) UpdateToolbarButtonStates(VisualTreeHelper.GetChild(root, i));
    }

    void Chrome()
    {
        foreach (var host in slotHosts) host.Child = null;
        slotHosts.Clear(); workspaceRoot.Children.Clear();
        RefreshTitleBarWidgets();
        FrameworkElement Slot(ViewNode node)
        {
            FrameworkElement element = node.Value switch
            {
                "stage" => stageHost,
                "inspector" => inspectorHost,
                "timeline" => filmHost,
                "title" => titleHost,
                "projects" => FolderMenuButton(),
                "presets" => presetHost,
                "appearance" => Tool(darkStage ? "moon" : "sun", Text("预览区明暗", "Preview stage appearance"), _ =>
                {
                    darkStage = !darkStage; SettingsStore.DarkStage = darkStage; StageBrush(); Chrome();
                }),
                "saved" => savedBadgeHost,
                _ => throw new InvalidOperationException(node.Value)
            };
            var host = new Border { Child = element }; slotHosts.Add(host);
            if (node.Value == "inspector") { host.Width = node.N("width"); host.Background = DS.PanelSurface; }
            if (node.Value == "timeline") { host.MinHeight = 166; host.Background = DS.PanelSurface; }
            return host;
        }
        var workspace = views.Draw(views.Workspace, new() { Slot = Slot, Invoke = ToolbarCommand, Available = ToolbarEnabled });
        workspaceRoot.Children.Add(workspace);
        RefreshTransport(); EditTools();
    }

    Button FolderMenuButton()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(views.Icon("folder", 15, DS.SecondaryText));
        var chev = views.Icon("chevronDown", 9, DS.TertiaryText); chev.Margin = new Thickness(3, 1, 0, 0);
        row.Children.Add(chev);
        return SwiftViews.Hit(Text("项目", "Project"), "editor.project.menu", new Border { Width = 38, Height = 30, Child = row }, ProjectMenu);
    }

    Button Tool(string icon, string name, Action<Button> run)
    {
        var b = SwiftViews.Hit(name, name, views.Icon(icon, 15.5, DS.SecondaryText), run);
        b.MinWidth = 30; b.Height = 30; return b;
    }

    bool ToolbarEnabled(string id) => id switch { "撤销" => undo.Count > 0, "重做" => redo.Count > 0, "导出" or "editor.project.delete" => doc != null, _ => true };

    void ToolbarCommand(string id, Button b, int step)
    {
        switch (id)
        {
            case "撤销": Undo(); break;
            case "重做": Redo(); break;
            case "导出": ExportDialog(); break;
            case "editor.app-settings":
                OpenSettings(); break;
            case "editor.project.delete":
                if (doc == null) return;
                if (MessageBox.Show(this, Text("将当前项目文件移到回收站？录制的原始素材会保留。", "Move this project file to the Recycle Bin? The recorded media will be kept."),
                    "FoxRec", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                try
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(doc.ProjectFile,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    PausePlayer(); stillTask?.Cancel(); thumbs?.Cancel(); Media.ClearCache();
                    doc = null; selectedClipIndex = -1; undo.Clear(); redo.Clear();
                    primaryTrack.Children.Clear(); clipViews.Clear(); effectLanes.Children.Clear(); effectGutter.Children.Clear(); laneLayouts.Clear(); ruler.Children.Clear();
                    still.Source = null; Title = "FoxRec"; tabStrip.Content = null; seek.Maximum = 0; Empty();
                }
                catch (Exception e) { Error(e); }
                break;
        }
    }

    internal void OpenSettings()
    {
        var sw = new SettingsWindow(IsVisible ? this : null, () =>
        {
            darkStage = SettingsStore.DarkStage;
            snapEnabled = SettingsStore.TimelineSnap;
            island?.RefreshFromSettings();
            StageBrush(); Chrome();
            if (doc == null) Empty(); else { Inspect(preserveScroll: true); QueueStill(immediate: true); }
        }, Record);
        sw.ShowDialog();
    }

    static void Menu(Button anchor, IEnumerable<(string Name, Action Action)> options)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (name, action) in options) { var item = new MenuItem { Header = name }; item.Click += (_, _) => action(); menu.Items.Add(item); }
        menu.IsOpen = true;
    }

    void ProjectMenu(Button anchor)
    {
        var options = new List<(string, Action)> { (Text("打开项目…", "Open project…"), Pick), (Text("新录制", "New recording"), Record) };
        if (doc != null) options.Add((Text("在资源管理器中显示", "Show in Explorer"), () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(doc.Folder) { UseShellExecute = true })));
        Menu(anchor, options);
    }

    void PresetMenu(Button anchor)
    {
        if (doc == null || Index < 0) return;
        Menu(anchor, [(Text("保存场景预设…", "Save scene preset…"), () =>
        {
            var dialog = new SaveFileDialog { Filter = "FoxRec scene|*.foxrecscene;*.dogscscene", FileName = "Scene.foxrecscene" };
            if (dialog.ShowDialog(this) == true) { try { ScenePreset.Save(doc, ActiveEffect?.Scene ?? doc.Clips[Index].Scene, dialog.FileName); ShowToast(Text("场景预设已保存", "Preset saved")); } catch (Exception ex) { Error(ex); } }
        }), (Text("应用场景预设…", "Apply scene preset…"), () =>
        {
            var dialog = new OpenFileDialog { Filter = "FoxRec scene|*.foxrecscene;*.dogscscene" };
            if (dialog.ShowDialog(this) == true) { try { var scene = ScenePreset.Load(doc, dialog.FileName); CommitScene(() => { if (ActiveEffect is { } e) e.Scene = scene; else doc.Clips[Index] = doc.Clips[Index] with { Scene = scene }; }, rebuildInspector: true); ShowToast(Text("已应用场景预设", "Preset applied")); } catch (Exception ex) { Error(ex); } }
        })]);
    }

    void EditTools()
    {
        timelineLeftTools.Children.Clear();
        void Add(string icon, string name, Action run) => timelineLeftTools.Children.Add(Tool(icon, name, _ => run()));
        Add("scissors", Text("分割", "Split"), () => Change(() => doc!.Split(seek.Value)));
        Add("trash", Text("删除", "Delete"), Delete);
        Add("refresh", Text("恢复原片", "Restore"), () => Change(() => { doc!.Clips = [new(0, doc.Duration, 1, new Scene())]; doc.Effects.Clear(); selectedEffect = null; }));
        timelineLeftTools.Children.Add(new Border { Width = 1, Height = 14, Background = DS.Hairline, Margin = new Thickness(4, 0, 4, 0) });
        Add("deleteLeft", Text("设入点", "Trim start"), () => Trim(true));
        Add("deleteRight", Text("设出点", "Trim end"), () => Trim(false));
        Add("arrowLeft", Text("向左移动", "Move left"), () => Move(-1));
        Add("arrowRight", Text("向右移动", "Move right"), () => Move(1));
        timelineLeftTools.Children.Add(Tool("speed", Text("播放速度", "Playback speed"), b =>
        {
            if (doc == null || Index < 0) return;
            Menu(b, new[] { .25, .5, .75, 1, 1.25, 1.5, 2, 3, 4 }.Select(v => (Tools.N(v) + "×", (Action)(() => Change(() => doc.Clips[Index] = doc.Clips[Index] with { Speed = v }, Index)))));
        }));
        Add("layers", Text("复制效果", "Copy effects"), CopyEffects);
        Add("paste", Text("粘贴效果", "Paste effects"), () => PasteEffects(false));

        timelineCenterMode.Content = DS.Segmented(
            [(false, Text("画面", "Frames"), "film"), (true, Text("波形", "Waveform"), "waveform")],
            wave, w => { wave = w; EditTools(); if (doc != null) { RebuildPrimaryTrack(); LoadThumbsIfNeeded(); } });

        timelineRightTools.Children.Clear();
        var snapInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var snapFg = snapEnabled ? DS.OnAccent : DS.SecondaryText;
        snapInner.Children.Add(views.Icon("magnet", 13, snapFg));
        var sTxt = DS.Text(Text("吸附", "Snap"), 11.5, snapFg, snapEnabled ? FontWeights.SemiBold : FontWeights.Medium);
        sTxt.Margin = new Thickness(4, 0, 0, 0); snapInner.Children.Add(sTxt);
        var snapBtn = SwiftViews.Hit(Text("吸附", "Snap"), "timeline.snap",
            new Border { Background = snapEnabled ? DS.Accent : DS.ControlWell, CornerRadius = new CornerRadius(12), Height = 26, Padding = new Thickness(9, 0, 10, 0), Child = snapInner },
            _ => { snapEnabled = !snapEnabled; SettingsStore.TimelineSnap = snapEnabled; EditTools(); });
        snapBtn.Margin = new Thickness(0, 0, 8, 0);
        timelineRightTools.Children.Add(snapBtn);

        var fitBtn = SwiftViews.Hit(Text("全部", "Fit"), "timeline.fit",
            new Border { Padding = new Thickness(6, 0, 6, 0), Height = 26, Child = DS.Text(Text("全部", "Fit"), 11.5, timelineZoom > 1.05 ? DS.SecondaryText : DS.TertiaryText, FontWeights.Medium) },
            _ => { timelineZoom = 1; if (timelineZoomSlider != null) timelineZoomSlider.Value = 1; ResizeFilm(); });
        fitBtn.Margin = new Thickness(0, 0, 4, 0);
        timelineRightTools.Children.Add(fitBtn);

        var minusBtn = SwiftViews.Hit(Text("缩小时间线", "Zoom out"), "timeline.zoom.out", views.Icon("minus", 12, DS.SecondaryText), _ =>
        {
            timelineZoom = Math.Max(1, timelineZoom / 1.4);
            if (timelineZoomSlider != null) timelineZoomSlider.Value = timelineZoom;
            ResizeFilm();
        });
        minusBtn.Width = 22; minusBtn.Height = 24;
        timelineRightTools.Children.Add(minusBtn);

        timelineZoomSlider = new Slider { Minimum = 1, Maximum = 8, Value = timelineZoom, Width = 68, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) };
        timelineZoomSlider.ValueChanged += (_, _) => { timelineZoom = timelineZoomSlider.Value; ResizeFilm(); };
        timelineRightTools.Children.Add(timelineZoomSlider);

        var plusBtn = SwiftViews.Hit(Text("放大时间线", "Zoom in"), "timeline.zoom.in", views.Icon("plus", 12, DS.SecondaryText), _ =>
        {
            timelineZoom = Math.Min(8, timelineZoom * 1.4);
            if (timelineZoomSlider != null) timelineZoomSlider.Value = timelineZoom;
            ResizeFilm();
        });
        plusBtn.Width = 22; plusBtn.Height = 24;
        timelineRightTools.Children.Add(plusBtn);
    }

    void RefreshTabStrip()
    {
        bool Available(string id) => id switch
        {
            "editor.workspace.tool.摄像头" => File.Exists(Path.Combine(doc!.Folder, "camera.mp4")),
            "editor.workspace.tool.声音" => new[] { "mic.wav", "system.wav" }.Any(n => File.Exists(Path.Combine(doc!.Folder, n))),
            "editor.workspace.tool.光标" => pointerAvailable,
            _ => true
        };
        tabStrip.Content = views.Draw(views.Inspector[tabKey], new()
        {
            Available = Available,
            Invoke = (key, _, _) =>
            {
                tabKey = key["editor.workspace.tool.".Length..]; selectedEffect = null; RefreshClipSelectionVisuals(); Inspect(); DrawLanes();
            }
        });
    }
    bool pointerAvailable;
}
