using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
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
    readonly StackPanel stageReadout = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Grid hudControls = new() { Height = 42 };
    readonly Viewbox playTools = new() { StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Viewbox statusTools = new() { StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Right };
    FrameworkElement? previewOptions, previewMenu, cropLabel, timeTotal;
    readonly Border hudSurface = new() { Margin = new Thickness(12, 0, 12, 8), Padding = new Thickness(9, 0, 9, 0) };
    readonly Grid positionBar = new() { Background = Brushes.Transparent, Height = 15, Margin = new Thickness(24, 0, 24, 0), Cursor = Cursors.Hand };
    readonly Border elapsedBar = new() { Background = DS.Highlight, Height = 3, CornerRadius = new CornerRadius(2) };
    readonly RectangleGeometry elapsedClip = new(new Rect(0, 0, 0, 3), 1.5, 1.5);
    readonly EditHistory redo = new();
    readonly List<Border> slotHosts = [];
    readonly Grid workspaceRoot = new();
    readonly Canvas ruler = new() { Height = 24, ClipToBounds = true, Background = Brushes.Transparent, Cursor = Cursors.Hand };
    readonly Grid filmTracks = new() { ClipToBounds = true };
    readonly StackPanel effectGutter = new();
    readonly ScrollViewer timelineScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly Canvas timelineScrollbarTrack = new() { Height = 12, ClipToBounds = true, Background = Brushes.Transparent, Cursor = Cursors.Hand };
    readonly Border timelineScrollbarThumb = new()
    {
        Height = 6, CornerRadius = new CornerRadius(3), Background = Appearance.Thumb,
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
    readonly Border snapGuide = new() { Width = 1.6, Background = DS.Highlight, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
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
        if (!SystemParameters.ClientAreaAnimation && target is DependencyObject control)
        {
            target.BeginAnimation(prop, null);
            if (target is ScaleTransform) to = 1;
            if (target is TranslateTransform && prop == TranslateTransform.YProperty) to = 0;
            control.SetCurrentValue(prop, to);
            return;
        }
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
        Canvas.SetLeft(snapGuide, Math.Clamp(x - 0.8, 0, Math.Max(0, TimelineWidth() - 2)));
        Canvas.SetTop(snapGuide, 0);
        snapGuide.Visibility = Visibility.Visible;
    }

    void HideSnapGuide() => snapGuide.Visibility = Visibility.Collapsed;

    void ShowDragHud(double x, double y, string text)
    {
        dragHudText.Text = text;
        dragHudPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double pillW = dragHudPill.DesiredSize.Width;
        double left = timelineScroll.HorizontalOffset + 4;
        double maxLeft = Math.Max(left, Math.Min(TimelineWidth(), timelineScroll.HorizontalOffset + timelineScroll.ViewportWidth) - pillW - 4);
        Canvas.SetLeft(dragHudPill, Math.Clamp(x - pillW / 2, left, maxLeft));
        Canvas.SetTop(dragHudPill, Math.Max(2, y));
        dragHudPill.Visibility = Visibility.Visible;
    }

    void HideDragHud() => dragHudPill.Visibility = Visibility.Collapsed;
    bool darkStage = SettingsStore.DarkStage;
    bool snapEnabled = SettingsStore.TimelineSnap;
    double timelineZoom = 1.0;
    // A shorter edit can occupy less than the viewport. Keep the grab point
    // fixed until the user explicitly fits or zooms the timeline again.
    double shortEditScale = 1;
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
    Button? timelineMinus, timelinePlus, timelineFit, timelineUndo;
    bool timelineIconsOnly, compactTimeline;

    double TrackWidth()
    {
        double vp = timelineScroll.ViewportWidth > 40 ? timelineScroll.ViewportWidth - 4 : Math.Max(480, ActualWidth - 64);
        return Math.Round(Math.Max(12, Math.Max(160, vp) * Math.Clamp(timelineZoom, 1, MaxZoom) * shortEditScale));
    }

    void ShowToast(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => ShowToast(message)); return; }
        HideInspectorValue();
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
        MinWidth = Math.Min(840, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(600, SystemParameters.WorkArea.Height);
        UseLayoutRounding = true;
        SizeChanged += (_, _) => ArrangeWorkspace();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke((Action)(() => { UpdateScreenBudget(); ArrangeWorkspace(); }));
        LocationChanged += (_, _) =>
        {
            if (IsVisible && timelineZoomSlider != null && UpdateScreenBudget()) ArrangeWorkspace();
        };
        EnableDrop();
        FontFamily = App.InterfaceFont;
        Content = workspaceRoot;
        toastBorder.Child = toastText;
        toastBorder.RenderTransform = toastShift;
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); toastBorder.Visibility = Visibility.Collapsed; };
        dragHudPill.Child = dragHudText;

        stageHost = new Grid();
        stageHost.RowDefinitions.Add(new());
        stageHost.RowDefinitions.Add(new() { Height = GridLength.Auto });
        stage.Children.Add(BuildMonitor());
        stage.Children.Add(toastBorder);
        stageHost.Children.Add(stage);
        ConnectCanvas();

        var hud = new StackPanel();
        AutomationProperties.SetName(positionBar, Text("预览进度", "Preview position"));
        positionBar.Children.Add(new Border { Height = 3, CornerRadius = new CornerRadius(2), Background = DS.Hairline });
        elapsedBar.Clip = elapsedClip;
        positionBar.Children.Add(elapsedBar);
        positionBar.SizeChanged += (_, _) => PositionHead();
        still.SizeChanged += (_, _) => positionBar.MaxWidth = Math.Max(160, still.ActualWidth);
        void SeekPreview(MouseEventArgs e, bool force)
        {
            if (doc == null || positionBar.ActualWidth <= 0) return;
            double ratio = Math.Clamp(e.GetPosition(positionBar).X / positionBar.ActualWidth, 0, 1);
            SetTime(doc.Length * ratio, true);
            RenderScrubPreview(force);
        }
        positionBar.MouseLeftButtonDown += (_, e) =>
        {
            if (doc == null || operation != null) return;
            PausePlayer(); positionBar.CaptureMouse(); SeekPreview(e, true); e.Handled = true;
        };
        positionBar.MouseMove += (_, e) => { if (positionBar.IsMouseCaptured) SeekPreview(e, false); };
        positionBar.MouseLeftButtonUp += (_, e) =>
        {
            if (positionBar.IsMouseCaptured) { SeekPreview(e, true); positionBar.ReleaseMouseCapture(); }
        };
        positionBar.LostMouseCapture += (_, _) => QueueStill(true);
        hud.Children.Add(positionBar);
        hudControls.ColumnDefinitions.Add(new());
        hudControls.ColumnDefinitions.Add(new() { Width = new GridLength(100) });
        hudControls.ColumnDefinitions.Add(new());
        hudControls.RowDefinitions.Add(new() { Height = new GridLength(42) });
        hudControls.RowDefinitions.Add(new());
        static Viewbox Fit(FrameworkElement child, HorizontalAlignment align) =>
            new() { Child = child, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = align };
        hudControls.Children.Add(Fit(stageHudRow, HorizontalAlignment.Left));
        playTools.Child = transport; hudControls.Children.Add(playTools);
        statusTools.Child = stageReadout; hudControls.Children.Add(statusTools);
        hudControls.SizeChanged += (_, e) => { if (e.WidthChanged) FitTransport(); };
        hudSurface.Child = hudControls;
        hud.Children.Add(hudSurface);
        Grid.SetRow(hud, 1); stageHost.Children.Add(hud);
        StageBrush();

        inspectorScroll.Content = inspector;
        inspectorHost = new DockPanel { LastChildFill = true, Background = DS.PanelSurface };
        DockPanel.SetDock(tabStrip, Dock.Top);
        inspectorHost.Children.Add(tabStrip);
        inspectorHost.Children.Add(inspectorScroll);

        // Accessible RangeValuePattern playhead synced transparently inside ruler
        AutomationProperties.SetAutomationId(seek, "editor.playhead");
        AutomationProperties.SetName(seek, Text("播放头（秒）", "Playhead in seconds"));
        seek.Height = 24; seek.Opacity = 0.001; seek.Margin = new Thickness(0); seek.IsHitTestVisible = false;

        var headCap = new Border { Width = 6, Height = 12, CornerRadius = new CornerRadius(3), Background = DS.Highlight, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        var headLine = new Border { Width = 1.6, Background = DS.Highlight, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        playheadOverlay.Children.Add(headLine);
        playheadOverlay.Children.Add(headCap);

        var rulerLayer = new Grid();
        primaryTrack.HorizontalAlignment = attachedTracks.HorizontalAlignment = effectLanes.HorizontalAlignment =
            lowerTracks.HorizontalAlignment = seek.HorizontalAlignment = HorizontalAlignment.Left;
        rulerLayer.Children.Add(ruler);
        rulerLayer.Children.Add(seek);
        var rows = new StackPanel();
        rows.Children.Add(rulerLayer);
        rows.Children.Add(attachedTracks);
        rows.Children.Add(primaryTrack);
        rows.Children.Add(effectLanes);
        rows.Children.Add(lowerTracks);
        playheadOverlay.RenderTransform = playheadShift;
        hoverGuide.RenderTransform = hoverGuideShift;
        Canvas.SetLeft(hoverGuide, 0);
        Canvas.SetTop(hoverGuide, 18);
        ConnectGroupSelection();
        ConnectDragCancellation();
        timelineOverlay.Children.Add(hoverGuide);
        timelineOverlay.Children.Add(snapGuide);
        InstallSplitFeedback();
        timelineOverlay.Children.Add(dragHudPill);
        Panel.SetZIndex(playheadOverlay, 190);
        Panel.SetZIndex(timelineOverlay, 200);

        filmTracks.Children.Add(openTime);
        filmTracks.Children.Add(rows);
        filmTracks.Children.Add(playheadOverlay);
        filmTracks.Children.Add(timelineOverlay);
        timelineScroll.Content = filmTracks;
        ConnectTimelineNavigation();
        scaleTimer.Tick += (_, _) => FlushZoom();
        Closed += (_, _) => { scaleTimer.Stop(); targetZoom = null; };

        filmTracks.MouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released)
                HoverTimeline(e.GetPosition(filmTracks).X);
        };
        filmTracks.MouseLeave += (_, _) => HoverTimeline(-1);
        primaryTrack.MouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Released) ShowJunction(e.GetPosition(primaryTrack).X);
        };
        primaryTrack.MouseLeave += (_, _) => HideJunction();

        // Use the gesture centre in viewport coordinates, as for Ctrl+wheel.
        // Leave vertical scrolling and single-pointer editing to the lane.
        timelineScroll.IsManipulationEnabled = true;
        timelineScroll.ManipulationStarting += (_, e) =>
        {
            e.ManipulationContainer = timelineScroll;
            e.Mode = ManipulationModes.Scale | ManipulationModes.TranslateX;
            e.IsSingleTouchEnabled = false;
            e.Handled = true;
        };
        timelineScroll.ManipulationDelta += (_, e) =>
        {
            if (doc == null || operation != null || timelineDrag != null) { e.Complete(); return; }
            var scale = e.DeltaManipulation.Scale;
            double change = Math.Sqrt(Math.Abs(scale.X * scale.Y));
            double dx = e.DeltaManipulation.Translation.X;
            if (double.IsFinite(change) && change > .01 && Math.Abs(change - 1) > .0001 &&
                (Math.Abs(dx) < .1 || Math.Abs(change - 1) * timelineScroll.ViewportWidth > Math.Abs(dx)))
                RequestZoom(change, Math.Clamp(e.ManipulationOrigin.X, 0, timelineScroll.ViewportWidth), relative: true);
            else if (Math.Abs(dx) > 0) ScrollTimelineBy(-dx);
            e.Handled = true;
        };
        timelineScroll.PreviewMouseWheel += (_, e) =>
        {
            if (timelineDrag != null) { e.Handled = true; return; }
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                ScrollTimelineBy(-e.Delta * .7);
                e.Handled = true;
            }
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || timelineScroll.ScrollableHeight < 1)
            {
                double factor = Math.Pow(1.24, Math.Clamp(e.Delta / 120d, -12, 12));
                RequestZoom(factor, RulerPosition(e), relative: true);
                e.Handled = true;
            }
        };

        var gutterView = labelsViewport;
        gutterView.Content = trackGutter;
        Gutter();
        timelineScroll.ScrollChanged += (_, e) =>
        {
            // SizeChanged can run before WPF reserves the vertical scrollbar.
            // Always use the settled viewport, including after adding a lane.
            if (doc != null && e.ViewportWidthChange != 0 && timelineScroll.ViewportWidth > 40 &&
                Math.Abs(primaryTrack.Width - TrackWidth()) > .5)
            {
                ResizeFilm();
                if (timelineZoom <= 1 && timelineScroll.HorizontalOffset < 1) timelineScroll.ScrollToHorizontalOffset(0);
            }
            if (skimTarget.HasValue && filmTracks.IsMouseOver && (e.HorizontalChange != 0 || e.ExtentWidthChange != 0))
                HoverTimeline(Mouse.GetPosition(filmTracks).X);
            if (doc != null && Math.Abs(timelineScroll.HorizontalOffset - rulerOrigin) > Math.Max(48, timelineScroll.ViewportWidth * .4))
                RebuildRuler();
            if (doc != null && (e.HorizontalChange != 0 || e.ViewportWidthChange != 0))
                RefreshBufferedLanes();
        };
        timelineScroll.ScrollChanged += (_, _) => gutterView.ScrollToVerticalOffset(timelineScroll.VerticalOffset);
        gutterView.PreviewMouseWheel += (_, e) => { timelineScroll.ScrollToVerticalOffset(timelineScroll.VerticalOffset - e.Delta * .55); e.Handled = true; };

        var trackArea = new DockPanel { Margin = new Thickness(4, 0, 10, 4) };
        DockPanel.SetDock(gutterView, Dock.Left);
        trackArea.Children.Add(gutterView);

        // Permanent slim rounded horizontal scrollbar always visible below the timeline tracks
        var scrollRail = new Border
        {
            Height = 6, CornerRadius = new CornerRadius(3), Background = Appearance.Rail,
            IsHitTestVisible = false
        };
        Canvas.SetTop(scrollRail, 3);
        Canvas.SetTop(timelineScrollbarThumb, 3);
        timelineScrollbarTrack.Children.Add(scrollRail);
        timelineScrollbarTrack.Children.Add(timelineScrollbarThumb);
        timelineScrollbarTrack.SizeChanged += (_, _) => { scrollRail.Width = Math.Max(0, timelineScrollbarTrack.ActualWidth); UpdateTimelineScrollbar(); };
        timelineScroll.ScrollChanged += (_, e) =>
        {
            UpdateTimelineScrollbar();
            UpdateZoomButtons();
            if (e.HorizontalChange != 0 || e.ViewportWidthChange != 0) RefreshVisibleStrips();
        };

        timelineScrollbarThumb.MouseEnter += (_, _) => { if (!draggingScrollbar) timelineScrollbarThumb.Background = Appearance.ThumbHover; };
        timelineScrollbarThumb.MouseLeave += (_, _) => { if (!draggingScrollbar) timelineScrollbarThumb.Background = Appearance.Thumb; };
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
            timelineScrollbarThumb.Background = Appearance.ThumbHover;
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
            timelineScrollbarThumb.Background = timelineScrollbarThumb.IsMouseOver ? Appearance.ThumbHover : Appearance.Thumb;
        };

        var scrollHost = new DockPanel();
        var scrollBarWrap = new Border { Margin = new Thickness(0, 4, 0, 2), Child = timelineScrollbarTrack };
        DockPanel.SetDock(scrollBarWrap, Dock.Bottom);
        scrollHost.Children.Add(scrollBarWrap);
        scrollHost.Children.Add(timelineScroll);
        trackArea.Children.Add(scrollHost);

        timelineLeftTools.HorizontalAlignment = HorizontalAlignment.Left;
        timelineCenterMode.Margin = new Thickness(8, 0, 7, 0);
        timelineTopBar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        timelineTopBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        timelineTopBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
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
            if (doc != null && (rangeTool || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
            {
                BeginRange(e); e.Handled = true; return;
            }
            PausePlayer();
            if (!BeginTimelineDrag(ruler, ClearFuture)) return;
            isTimelineDragging = true; hoverGuide.Visibility = Visibility.Collapsed;
            Scrub(e, true); e.Handled = true;
        };
        ruler.MouseMove += (_, e) => { if (selectingRange) UpdateRange(e); else if (ruler.IsMouseCaptured) Scrub(e, false); };
        ruler.MouseLeftButtonUp += (_, _) =>
        {
            if (ruler.IsMouseCaptured)
            {
                selectingRange = false; ReleaseTimelineDrag(ruler);
                HideDragHud(); HideSnapGuide();
                if (future == null) { SnapPlayhead(); QueueStill(immediate: true); }
            }
        };
        void Scrub(MouseEventArgs e, bool forcePreview)
        {
            if (doc != null && ruler.ActualWidth > 0)
            {
                double x = Math.Clamp(e.GetPosition(ruler).X, 0, ruler.ActualWidth);
                double t = OutputAt(x);
                SeekTimeline(t, forcePreview);
                ShowDragHud(x, 2, Timecode(t));
                if (forcePreview) return;
                FollowDrag(() =>
                {
                    double at = Math.Clamp(Mouse.GetPosition(ruler).X, 0, ruler.ActualWidth);
                    SeekTimeline(OutputAt(at), false); ShowDragHud(at, 2, Timecode(OutputAt(at)));
                });
            }
        }
    }

    void SnapPlayhead()
    {
        if (doc == null || !ShouldSnap) return;
        double t = seek.Value;
        var edges = doc.SnapTimes().Concat(MarkerTimes());
        var near = edges.MinBy(v => Math.Abs(t - v));
        if (Math.Abs(near - t) < MainSnapRadius(TrackWidth() / doc.Length)) seek.Value = near;
    }

    void StageBrush() => LayoutMonitor(SettingsStore.FloatingTransport);

    void LayoutMonitor(bool floating)
    {
        Brush ground = darkStage ? SwiftViews.ColorBrush("#20201F") : Appearance.Ground;
        if (floating)
        {
            // One tiled drawing, so the number of controls stays constant at
            // high DPI. This brush is outside the composited output bitmap.
            var tile = new DrawingGroup();
            tile.Children.Add(new GeometryDrawing(ground, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
            tile.Children.Add(new GeometryDrawing(darkStage ? SwiftViews.ColorBrush("#26FFFFFF") : DS.Hairline,
                null, new EllipseGeometry(new Point(8.5, 8.5), .72, .72)));
            stageHost.Background = new DrawingBrush(tile)
            {
                Viewport = new Rect(0, 0, 16, 16), ViewportUnits = BrushMappingMode.Absolute, TileMode = TileMode.Tile
            };
        }
        else stageHost.Background = ground;
        hudSurface.MaxWidth = floating ? 566 : double.PositiveInfinity;
        hudSurface.CornerRadius = new CornerRadius(floating ? 21 : 0);
        hudSurface.Background = floating || darkStage ? DS.PanelSurface : Brushes.Transparent;
        hudSurface.BorderThickness = new Thickness(floating ? 1 : 0);
        hudSurface.BorderBrush = DS.Hairline;
        hudSurface.Effect = floating ? DS.SoftShadow(8, 2, .11) : null;
    }

    void ResizeFilm()
    {
        HideJunction();
        if (doc == null) return;
        SetTimelineWidth();
        LayoutPrimaryTrack();
        LayoutEffectLanes();
        PositionSplitFeedback();

        RebuildRuler();
        DrawRange();
        if (group.Count != 0) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => DrawGroup()));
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
            timelineScrollbarTrack.Visibility = Visibility.Hidden;
        }
        else
        {
            double thumbW = Math.Clamp(tw * (vp / extent), Math.Min(36, tw), tw);
            double maxScroll = Math.Max(1, extent - vp);
            double ratio = Math.Clamp(timelineScroll.HorizontalOffset / maxScroll, 0, 1);
            timelineScrollbarThumb.Width = thumbW;
            Canvas.SetLeft(timelineScrollbarThumb, ratio * (tw - thumbW));
            timelineScrollbarTrack.Visibility = Visibility.Visible;
        }
    }

    void PositionHead()
    {
        double w = TrackWidth();
        // seek.Maximum follows the edited duration. Don't sum the entire
        // timeline on each preview tick or mouse movement.
        double fraction = doc == null || seek.Maximum <= 0 ? 0 : Math.Clamp(seek.Value / seek.Maximum, 0, 1);
        double x = future is double tail && seek.Maximum > 0 ? tail / seek.Maximum * w : Math.Max(0, (w - 2) * fraction);
        playheadShift.X = Math.Max(0, x - 5);
        if (playing && timelineScroll.ViewportWidth > 0)
        {
            double left = timelineScroll.HorizontalOffset;
            if (x < left || x > left + timelineScroll.ViewportWidth - 8)
                timelineScroll.ScrollToHorizontalOffset(Math.Max(0, x - timelineScroll.ViewportWidth * .14));
        }
        // Keep WPF measure and arrange independent of the playback clock.
        elapsedClip.Rect = new Rect(0, 0, positionBar.ActualWidth * fraction, 3);
    }

    string DurationText => Timecode(doc?.Length ?? 0);

    // Keep labels legible when both sidebars are open. Reflow the existing
    // controls in place so a resize never restarts playback or steals focus.
    void FitTransport()
    {
        double width = hudControls.ActualWidth;
        bool stacked = width is > 0 and < 446;
        bool compact = !stacked && width < 644 || stacked && width < 312;
        hudControls.Height = stacked ? 77 : 42;
        hudControls.ColumnDefinitions[1].Width = new GridLength(stacked ? 0 : 100);
        hudControls.ColumnDefinitions[2].Width = stacked ? new GridLength(100) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(playTools, stacked ? 2 : 1);
        Grid.SetRow(statusTools, stacked ? 1 : 0);
        Grid.SetColumn(statusTools, stacked ? 0 : 2);
        Grid.SetColumnSpan(statusTools, stacked ? 3 : 1);
        statusTools.HorizontalAlignment = stacked ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        if (timeTotal != null)
            timeTotal.Visibility = width < 520 && !stacked ? Visibility.Collapsed : Visibility.Visible;
        if (previewOptions != null) previewOptions.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (previewMenu != null) previewMenu.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        if (cropLabel != null)
            cropLabel.Visibility = (stacked ? width < 345 : width < 570) ? Visibility.Collapsed : Visibility.Visible;
    }

    void RefreshTransport()
    {
        stageHudRow.Children.Clear();
        stageReadout.Children.Clear();
        previewOptions = previewMenu = cropLabel = null;
        positionBar.Visibility = doc == null ? Visibility.Hidden : Visibility.Visible;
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
                b => Menu(b, new[] { ("Source", Text("原始比例", "Auto")), ("16:9", "16:9"), ("9:16", "9:16"), ("1:1", "1:1"), ("4:3", "4:3"), ("3:4", "3:4"), ("4:5", "4:5"), ("21:9", "21:9"), ("2.39:1", "2.39:1"), ("1:2.39", "1:2.39") }
                    .Select(r => (r.Item2, (Action)(() => CommitScene(() => doc.Ratio = r.Item1, rebuildInspector: true))))));
            stageHudRow.Children.Add(ratioBtn);

            var cropInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            cropInner.Children.Add(views.Icon("crop", 13.5, DS.SecondaryText));
            var cLbl = DS.Text(Text("裁切", "Crop"), 12, DS.SecondaryText, FontWeights.Medium);
            cropLabel = cLbl;
            cLbl.Margin = new Thickness(5, 0, 0, 0); cropInner.Children.Add(cLbl);
            var cropBtn = SwiftViews.Hit(Text("裁切", "Crop"), "hud.crop",
                new Border { Padding = new Thickness(8, 0, 8, 0), Height = 30, Child = cropInner },
                _ => OpenCrop());
            stageHudRow.Children.Add(cropBtn);

            var addBtn = Tool("plus", Text("添加到画面", "Add to canvas"), b => Menu(b, [
                (Text("缩放片段", "Zoom clip"), () => AddEffect(EffectKind.Motion)),
                (Text("屏幕 3D 片段", "Screen 3D"), () => AddEffect(EffectKind.Motion, threeD: true)),
                (Text("添加画面效果片段", "Add canvas effect"), () => AddEffect(EffectKind.Canvas)),
                (Text("导入素材…", "Import media…"), () => PickAssets()),
                (Text("粘贴图片    Ctrl+V", "Paste image    Ctrl+V"), () => PasteCommand(true)),
                (Text("插入色卡…", "Insert colour card…"), SolidDialog),
                (Text("添加字幕", "Add caption"), NewCaption),
                (Text("添加文字", "Add text"), () => NewLayer("title")),
                (Text("动效模板…", "Motion templates…"), MotionGallery),
                (Text("制作音效…", "Create sound…"), () => SoundDialog()),
                (Text("文字配音…", "Narration…"), () => SoundDialog(true)),
                (Text("局部模糊", "Blur region"), () => NewLayer("blur")),
                (Text("马赛克", "Pixelate"), () => NewLayer("pixelate")),
                (Text("聚光", "Spotlight"), () => NewLayer("spotlight")),
                (Text("定格帧", "Freeze frame"), FreezeSelection)
            ]));
            stageHudRow.Children.Add(addBtn);
            var loop = Tool("refresh", Text("循环播放选区或当前片段", "Loop range or current clip") + " · Ctrl+L", _ => ToggleLoop());
            AutomationProperties.SetAutomationId(loop, "preview.loop");
            if (reviewLoop is { } interval)
            {
                loop.Content = views.Icon("refresh", 16, DS.Highlight);
                loop.ToolTip = Text("停止循环", "Stop loop") + $"  {Timecode(interval.Start)} – {Timecode(interval.End)}";
            }
            stageHudRow.Children.Add(loop);
            var full = Tool("expand", Text("全屏预览", "Full-screen preview") + " · F11", _ => FullScreenReview());
            AutomationProperties.SetAutomationId(full, "preview.full");
            stageHudRow.Children.Add(full);

        }

        time = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = DS.PrimaryText, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
        var layout = views.Transport[playing ? 1 : 0];
        transport.Content = views.Draw(layout with { Children = layout.Children.Take(3).ToArray() }, new()
        {
            Clock = time, Duration = DurationText, Available = _ => doc != null,
            Invoke = (id, _, _) =>
            {
                if (doc == null) return;
                if (id == "上一帧" || id == "下一帧")
                {
                    StepFrame(id == "下一帧" ? 1 : -1);
                }
                else Play();
            }
        });
        stageReadout.Children.Add(time);
        var total = DS.Text(" / " + DurationText, 12, DS.TertiaryText);
        timeTotal = total;
        time.ToolTip = Text("总时长 ", "Duration ") + DurationText;
        total.Margin = new Thickness(2, 0, 8, 0); stageReadout.Children.Add(total);
        if (doc != null)
        {
            (int Value, string Label, string? Icon)[] choices = [
                (-1, Text("适屏", "Fit"), null), (360, Text("流畅", "Fast"), null),
                (720, Text("高清", "HD"), null), (0, Text("原画", "Full"), null)];
            void Choose(int v)
            {
                if (v == SettingsStore.PreviewHeight) return;
                bool resume = playing;
                var loop = reviewLoop;
                PausePlayer(false);
                SettingsStore.PreviewHeight = v;
                RefreshTransport();
                if (resume) PlayAt(SettingsStore.PreviewFps, loop); else QueueStill(true);
            }
            var quality = previewOptions = DS.Segmented(choices, SettingsStore.PreviewHeight, Choose);
            var (w, h) = doc.Size(0);
            quality.ToolTip = Text($"适屏按窗口播放、暂停恢复原画 · 流畅 360p · 高清 720p · 原画 {w} × {h}。导出分辨率另设。",
                $"Fit plays at display size and restores full detail on pause · Fast 360p · HD 720p · Full {w} × {h}. Exports are independent.");
            quality.Width = 156; stageReadout.Children.Add(quality);
            var value = choices.FirstOrDefault(c => c.Value == SettingsStore.PreviewHeight).Label ?? choices[0].Label;
            var face = new StackPanel { Orientation = Orientation.Horizontal };
            face.Children.Add(DS.Text(value, 12, DS.PrimaryText, FontWeights.Medium));
            var arrow = views.Icon("chevronDown", 9, DS.SecondaryText); arrow.Margin = new Thickness(5, 0, 0, 0);
            face.Children.Add(arrow);
            previewMenu = SwiftViews.Hit(Text("预览画质", "Preview quality") + " · " + value, "preview.quality",
                new Border { Child = face, Padding = new Thickness(9, 6, 9, 6), Background = DS.PanelRaised, CornerRadius = new CornerRadius(9) },
                button => Menu(button, choices.Select(choice =>
                    ((SettingsStore.PreviewHeight == choice.Value ? "✓  " : "     ") + choice.Label +
                        (choice.Value > 0 ? $" · {choice.Value}p" : ""), (Action)(() => Choose(choice.Value))))));
            previewMenu.ToolTip = quality.ToolTip;
            stageReadout.Children.Add(previewMenu);
        }
        FitTransport();
        Clock();
    }

    double sourceFps = 30;
    readonly Dictionary<Guid, double> secondaryRates = new();

    double EditRate(Clip clip)
    {
        if (clip.SourceId == Guid.Empty || doc == null) return sourceFps;
        if (secondaryRates.TryGetValue(clip.SourceId, out double rate)) return rate;
        var path = doc.Track(clip, "screen.mp4");
        return secondaryRates[clip.SourceId] = PreviewTiming.EditRate(path, Tools.Probe(path).Fps);
    }

    double SourceFrame(Clip clip)
    {
        var rate = EditRate(clip);
        if (!double.IsFinite(rate) || rate < 1) rate = 30;
        return (clip.Frozen ? clip.Speed : 1) / rate;
    }

    void StepFrame(int direction)
    {
        if (doc == null || operation != null) return;
        PausePlayer();
        double t = seek.Value;
        int count = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 5 : 1;
        for (int n = 0; n < count; ++n)
        {
            int index = doc.Map(Math.Max(0, direction > 0 ? t : t - .0000001)).Index;
            var clip = doc.Clips[index];
            double start = doc.Begin(index);
            double step = SourceFrame(clip) / clip.Speed;
            t = Math.Clamp(t + direction * step, start, start + clip.Length);
        }
        SetTime(t, select: true);
        RevealTimelinePosition(t);
        QueueStill(immediate: true, step: count == 1 ? direction : 0);
    }

    void RefreshTitleBarWidgets()
    {
        string titleTxt = doc?.DisplayTitle ?? "FoxRec";
        var titleInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var tb = DS.Text(titleTxt, 13, DS.PrimaryText, FontWeights.SemiBold);
        tb.MaxWidth = ActualWidth > 1080 ? 190 : 112; tb.TextTrimming = TextTrimming.CharacterEllipsis;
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
        saveState = DS.Text("", 11.5, DS.SecondaryText, FontWeights.Medium);
        savedInner.Children.Add(saveState);
        var savedPill = new Border
        {
            Background = DS.ControlWell, CornerRadius = new CornerRadius(12), Height = 24,
            Padding = new Thickness(9, 0, 10, 0), Child = savedInner
        };
        savedBadgeHost.Content = SwiftViews.Hit(Text("保存", "Save"), "editor.save", savedPill, _ =>
        {
            if (doc != null && FlushSave(true)) { ShowToast(Text("项目已保存", "Project saved")); }
        });

        SaveStatus();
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
        bool committed = false;
        void Commit(bool save)
        {
            if (committed) return;
            committed = true;
            if (save && doc != null && !string.IsNullOrWhiteSpace(box.Text))
            {
                string trimmed = box.Text.Trim();
                if (trimmed != doc.DisplayTitle) { CommitScene(() => doc.Title = trimmed); Title = doc.DisplayTitle + " · FoxRec"; }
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
        UpdateToolbarButtonStates(toolbarRoot);
        if (timelineUndo != null) timelineUndo.IsEnabled = undo.Count > 0;
    }

    FrameworkElement? toolbarRoot;
    void UpdateToolbarButtonStates(DependencyObject? root)
    {
        if (root == null) return;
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
                "title" => titleHost,
                "projects" => ProjectButtons(),
                "presets" => presetHost,
                "appearance" => Tool(darkStage ? "moon" : "sun", Text("预览区明暗", "Preview stage appearance"), _ =>
                {
                    darkStage = !darkStage; SettingsStore.DarkStage = darkStage; StageBrush(); Chrome();
                }),
                "saved" => savedBadgeHost,
                _ => throw new InvalidOperationException(node.Value)
            };
            var host = new Border { Child = element }; slotHosts.Add(host);
            return host;
        }
        var title = views.Draw(views.Workspace.Children[0].Children[0], new() { Slot = Slot, Invoke = ToolbarCommand, Available = ToolbarEnabled });
        toolbarRoot = title;
        MountWorkspace(title);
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
                if (doc == null || operation != null) return;
                if (MessageBox.Show(this, Text("将当前项目文件移到回收站？录制的原始素材会保留。", "Move this project file to the Recycle Bin? The recorded media will be kept."),
                    "FoxRec", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                try
                {
                    if (!FlushSave()) return;
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(doc.ProjectFile,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    PausePlayer(); stillTask?.Cancel(); thumbs?.Cancel(); Media.ClearCache();
                    InvalidateMix(); FlushTracks(); trackIdentity = null; doc = null; selectedClipIndex = -1; undo.Clear(); redo.Clear();
                    primaryTrack.Children.Clear(); clipViews.Clear(); effectLanes.Children.Clear(); effectGutter.Children.Clear(); laneLayouts.Clear(); ruler.Children.Clear();
                    still.Source = null; Title = "FoxRec"; tabStrip.Content = null; seek.Maximum = 0; attachedTracks.Children.Clear(); attachedLabels.Children.Clear(); lowerTracks.Children.Clear(); lowerLabels.Children.Clear(); ResetSidePanel(); RenderSidePanel(); Empty();
                }
                catch (Exception e) { Error(e); }
                break;
        }
    }

    SettingsWindow? openPreferences;
    internal void OpenSettings()
    {
        if (openPreferences is { } shown)
        {
            if (shown.WindowState == WindowState.Minimized) shown.WindowState = WindowState.Normal;
            shown.Activate();
            return;
        }
        Window? owner = island is { IsVisible: true } ? island : IsVisible ? this : null;
        try { ShowSettingsFor(owner); }
        catch (Exception ex) when (interactive && ex is not (OutOfMemoryException or AccessViolationException))
        {
            App.LogCrash("Settings", ex);
            if (owner is { IsVisible: true }) MessageBox.Show(owner, ex.Message, Text("设置", "Settings"), MessageBoxButton.OK, MessageBoxImage.Warning);
            else Error(ex);
        }
        finally
        {
            openPreferences = null;
            if (owner is RecorderIsland { IsVisible: true } recorder) recorder.Activate();
        }
    }
    void ShowSettingsFor(Window? owner)
    {
        var previousProvider = SettingsStore.AssistantProvider;
        var sw = openPreferences = new SettingsWindow(owner, () =>
        {
            darkStage = SettingsStore.DarkStage;
            snapEnabled = SettingsStore.TimelineSnap;
            includeSoundLanes = SettingsStore.ShowSoundLanes;
            island?.RefreshFromSettings();
            if (!IsVisible) return;
            RefreshVisibleStrips();
            StageBrush(); Chrome();
            if (doc == null) Empty(); else { Inspect(preserveScroll: true); QueueStill(immediate: true); }
        }, Record, () =>
        {
            ResetPanes();
            if (!IsVisible) { placementApplied = false; return; }
            var work = SystemParameters.WorkArea;
            WindowState = WindowState.Normal;
            Width = Math.Min(1260, work.Width - 24);
            Height = Math.Min(800, work.Height - 24);
            Left = work.X + (work.Width - Width) / 2;
            Top = work.Y + (work.Height - Height) / 2;
        });
        sw.ShowDialog();
        if (sw.ReplayGuide)
        {
            if (island == null && doc != null) GuideEditor();
            else
            {
                if (island == null) Record();
                island?.StartGuide();
            }
        }
        if (previousProvider != SettingsStore.AssistantProvider) provider = SettingsStore.AssistantProvider;
        if (doc != null && IsVisible) RenderSidePanel();
    }

    static void Menu(Button anchor, IEnumerable<(string Name, Action Action)> options)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (name, action) in options) { var item = new MenuItem { Header = name }; item.Click += (_, _) => action(); menu.Items.Add(item); }
        menu.IsOpen = true;
    }

    void ProjectMenu(Button anchor)
    {
        var options = new List<(string, Action)> {
            (Text("搜索命令、标记和字幕    Ctrl+P", "Find commands, markers and captions    Ctrl+P"), FindCommand),
            (Text("打开项目…", "Open project…"), Pick),
            (Text("最近项目   Ctrl+Shift+O", "Recent projects   Ctrl+Shift+O"), () => BrowseRecent(this)),
            (Text("新录制", "New recording"), Record),
            (Text("从视频新建项目…", "New project from video…"), ImportNewVideo),
            (Text("导入 DogSC 工程…", "Import DogSC package…"), PickDogSC) };
        if (doc != null)
        {
            options.Add((Text("项目历史版本…", "Project versions…"), RestoreVersion));
            options.Add((Text("预览统计   Ctrl+Shift+F", "Preview stats   Ctrl+Shift+F"), TogglePreviewStats));
            options.Add((Text("编辑器分步引导   F1", "Editor tour   F1"), GuideEditor));
            options.Add((Text("恢复默认工作区", "Reset workspace layout"), ResetPanes));
            options.Add((Text("悬浮备忘录", "Floating memo"), () => FloatingMemo.Open(this, () =>
            {
                if (doc == null || operation != null || doc.Clips[doc.Map(seek.Value).Index].Frozen) return null;
                AddMarker();
                return seek.Value;
            }, false, ShowToast)));
            options.Add((Text("合并录屏或视频…", "Append recording or video…"), AppendRecording));
            options.Add((Text("导入素材…", "Import media…"), () => PickAssets()));
            options.Add((Text("导入字幕…", "Import captions…"), ImportSrt));
            options.Add((Text("打开导出目录", "Open export folder"), () => FileLocations.OpenFolder(SettingsStore.ExportFolder)));
        }
        if (ExamplePath() != null)
        {
            options.Add((Text("练习拖动和运镜", "Practice moving and zooming"), OpenPractice));
            options.Add((Text("打开示例副本", "Try a sample project"), OpenExample));
        }
        options.Add((Text("快捷键速查   Ctrl+/", "Shortcuts   Ctrl+/"), Shortcuts));
        if (doc != null) options.Add((Text("在资源管理器中显示", "Show in Explorer"), () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(doc.Folder) { UseShellExecute = true })));
        Menu(anchor, options);
    }

    void EditTools()
    {
        timelineLeftTools.Children.Clear();
        var modes = DS.Segmented<string>([
            ("select", Text("选择", "Select"), "cursor"), ("cut", Text("切割", "Blade"), "scissors")
        ], blade ? "cut" : rangeTool ? "range" : "select", ChooseTimelineTool, timelineIcons: timelineIconsOnly);
        modes.Margin = new Thickness(0, 0, 5, 0);
        timelineLeftTools.Children.Add(modes);
        timelineUndo = Tool("undo", Text("撤销 · Ctrl+Z", "Undo · Ctrl+Z"), _ => Undo());
        AutomationProperties.SetAutomationId(timelineUndo, "timeline.undo");
        timelineUndo.IsEnabled = undo.Count > 0;
        timelineLeftTools.Children.Add(timelineUndo);
        var rangeBtn = Tool("fit", Text("范围选择 · Shift 拖动标尺", "Range selection · Shift-drag ruler"), _ =>
            ChooseTimelineTool(rangeTool ? "select" : "range"));
        rangeBtn.Background = rangeTool ? DS.ControlWell : Brushes.Transparent;
        AutomationProperties.SetAutomationId(rangeBtn, "timeline.range");
        timelineLeftTools.Children.Add(rangeBtn);
        var split = SwiftViews.Hit(Text("分割", "Split"), Text("分割", "Split"), new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M6,3 L1,3 L1,13 L6,13 M10,3 L15,3 L15,13 L10,13 M8,0 L8,16"),
            StrokeThickness = 1.3, Stroke = DS.SecondaryText, StrokeLineJoin = PenLineJoin.Round
        }, _ => SplitSelection());
        split.Width = split.Height = 30; split.ToolTip = Text("在播放头处分割 · S", "Split at playhead · S");
        timelineLeftTools.Children.Add(split);
        timelineLeftTools.Children.Add(Tool("pause", Text("定格帧", "Freeze frame"), _ => FreezeSelection()));
        timelineLeftTools.Children.Add(Tool("trash", Text("删除", "Delete"), _ => Delete()));
        timelineLeftTools.Children.Add(new Border { Width = 1, Height = 14, Background = DS.Hairline, Margin = new Thickness(4, 0, 4, 0) });
        var marks = Tool("bookmark", Text("录制标记 · M", "Recording markers · M"), MarkerPanel);
        AutomationProperties.SetAutomationId(marks, "timeline.markers");
        timelineLeftTools.Children.Add(marks);
        timelineLeftTools.Children.Add(Tool("speed", Text("播放速度", "Playback speed"), OpenSpeedMenu));
        timelineLeftTools.Children.Add(Tool("sliders", Text("剪辑操作", "Edit actions"), TimelineActions));
        timelineCenterMode.Content = DS.Segmented(
            [(false, Text("画面", "Frames"), "film"), (true, Text("波形", "Waveform"), "waveform")],
            wave, SetWaveformMode, timelineIcons: timelineIconsOnly);
        timelineCenterMode.ToolTip = Text("右键选择波形中包含的音轨", "Right-click to choose which audio lanes to show");
        var scope = new MenuItem { IsCheckable = true, Header = Text("主轨波形包含独立音轨", "Include audio lanes in primary waveform") };
        AutomationProperties.SetAutomationId(scope, "timeline.waveform.includeAudio");
        scope.Click += (_, _) => ShowSoundLanes(scope.IsChecked);
        var audioMenu = new ContextMenu();
        audioMenu.Items.Add(scope);
        audioMenu.Opened += (_, _) => scope.IsChecked = includeSoundLanes;
        timelineCenterMode.ContextMenu = audioMenu;

        timelineRightTools.Children.Clear();
        timelineRightTools.Children.Add(TimelineToggle("timeline.snap", Text("吸附", "Snap"), "magnet", snapEnabled, () =>
        {
            snapEnabled = !snapEnabled;
            if (interactive) SettingsStore.TimelineSnap = snapEnabled;
            EditTools();
        }));
        var skimButton = TimelineToggle("timeline.skim", Text("扫视", "Skim"), "eye", skimEnabled, ToggleSkim);
        skimButton.ToolTip = Text("暂停时悬停预览。S 分割，Q 修剪左侧，W 修剪右侧。",
            "Hover to preview when paused. S splits, Q trims left and W trims right at the pointer.");
        timelineRightTools.Children.Add(skimButton);

        var fitBtn = timelineFit = TimelineToggle("timeline.fit", Text("适应", "Fit"), "fit", false, () => ZoomAt(1));
        fitBtn.ToolTip = Text("显示完整时间线 · Ctrl+0", "Fit timeline · Ctrl+0");
        fitBtn.Margin = new Thickness(0, 0, 4, 0);
        timelineRightTools.Children.Add(fitBtn);

        var minusBtn = timelineMinus = SwiftViews.Hit(Text("缩小时间线", "Zoom out"), "timeline.zoom.out", views.Icon("minus", 14, DS.SecondaryText), _ =>
        {
            ZoomAt(timelineZoom / 1.5);
        });
        minusBtn.Width = minusBtn.Height = 28;
        timelineRightTools.Children.Add(minusBtn);

        timelineZoomSlider = new Slider { Style = (Style)Application.Current.FindResource("TimelineScale"), Minimum = 0, Maximum = Math.Log2(MaxZoom), Value = Math.Log2(timelineZoom), Width = compactTimeline ? 64 : 96, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) };
        AutomationProperties.SetName(timelineZoomSlider, Text("时间线缩放", "Timeline zoom"));
        timelineZoomSlider.ValueChanged += (_, _) =>
        {
            var zoom = Math.Pow(2, timelineZoomSlider.Value);
            if (Math.Abs(zoom - timelineZoom) > .00001 || targetZoom.HasValue) RequestZoom(zoom);
        };
        timelineRightTools.Children.Add(timelineZoomSlider);

        var plusBtn = timelinePlus = SwiftViews.Hit(Text("放大时间线", "Zoom in"), "timeline.zoom.in", views.Icon("plus", 14, DS.SecondaryText), _ =>
        {
            ZoomAt(timelineZoom * 1.5);
        });
        plusBtn.Width = plusBtn.Height = 28;
        timelineRightTools.Children.Add(plusBtn);
        UpdateZoomButtons();
    }

    void UpdateZoomButtons()
    {
        if (timelineFit != null) timelineFit.IsEnabled = timelineZoom > 1.01 || shortEditScale < .999 || timelineScroll.HorizontalOffset > .5 || future != null;
        if (timelineMinus != null) timelineMinus.IsEnabled = timelineZoom > 1;
        if (timelinePlus != null) timelinePlus.IsEnabled = timelineZoom < MaxZoom;
        if (timelineZoomSlider != null) timelineZoomSlider.ToolTip = Text($"时间线 {timelineZoom:0.##}× · Shift+Z 逐帧",
            $"Timeline {timelineZoom:0.##}× · Shift+Z for frame view");
    }

    void RefreshTabStrip()
    {
        bool Available(string id) => id switch
        {
            "editor.workspace.tool.摄像头" => doc != null && Index >= 0 && (doc.Clips[Index].PrimaryCamera || File.Exists(doc.Track(doc.Clips[Index], "camera.mp4"))),
            "editor.workspace.tool.声音" => doc != null && Index >= 0 && new[] { "mic.wav", "system.wav" }.Any(n => File.Exists(doc.Track(doc.Clips[Index], n))),
            "editor.workspace.tool.光标" => doc != null && Index >= 0 && (doc.Clips[Index].SourceId == Guid.Empty ? pointerAvailable : File.Exists(doc.Track(doc.Clips[Index], "pointer.csv"))),
            _ => true
        };
        tabStrip.Content = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = views.Draw(views.Inspector[tabKey], new()
        {
            Available = Available,
            Invoke = (key, _, _) =>
            {
                tabKey = key["editor.workspace.tool.".Length..]; overview = false; ClearSecondarySelection(); RefreshClipSelectionVisuals(); Inspect(); DrawLanes();
            }
        }) };
    }
    bool pointerAvailable;
}
