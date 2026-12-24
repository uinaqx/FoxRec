using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    // Keep media scale independent from the empty area to its right.
    // Browsing or scrubbing past the end must never lengthen an export.
    readonly Border openTime = new() { Background = Brushes.Transparent, Cursor = Cursors.Hand };
    readonly Border emptyMonitor = new() { Background = SwiftViews.ColorBrush("#F01B1C1E"), Visibility = Visibility.Collapsed };
    readonly TextBlock emptyTime = DS.Text("", 13, Brushes.White, FontWeights.Medium);
    double? future;
    double extraPixels;
    double CursorTime => future ?? seek.Value;
    double TimelineWidth()
    {
        double viewport = Math.Max(160, timelineScroll.ViewportWidth);
        double width = TrackWidth();
        double head = future.HasValue && seek.Maximum > .000001 ? (future.Value / seek.Maximum - 1) * width : 0;
        return Math.Max(viewport, width + Math.Max(Math.Ceiling(viewport * .58), Math.Max(extraPixels, head + 24)));
    }
    void SetTimelineWidth()
    {
        var width = TrackWidth();
        filmTracks.Width = TimelineWidth();
        openTime.Margin = new Thickness(width, 0, 0, 0);
        primaryTrack.Width = attachedTracks.Width = effectLanes.Width = lowerTracks.Width = seek.Width = width;
    }
    double OutputAt(double pixels) => Math.Clamp(pixels / Math.Max(1, TrackWidth()) * seek.Maximum, 0, 1e7);
    bool OnMainRow(Point p) => p.Y >= 0 && p.Y < primaryTrack.ActualHeight && p.X >= 0 && p.X <= TimelineWidth();
    void ClearFuture()
    {
        if (!future.HasValue) return;
        future = null; emptyMonitor.Visibility = Visibility.Collapsed;
        Clock();
    }
    void SeekTimeline(double at, bool immediate)
    {
        if (doc == null) return;
        if (at <= seek.Maximum + .000001)
        {
            SetTime(at, true);
            RenderScrubPreview(immediate);
            return;
        }
        if (future == null)
        {
            ClearSecondarySelection();
            SetTime(seek.Maximum);
            stillTask?.Cancel();
            RefreshClipSelectionVisuals();
            emptyMonitor.Visibility = Visibility.Visible;
        }
        future = at;
        emptyTime.Text = Text($"片尾之后   +{Timecode(at - seek.Maximum)}", $"Beyond the end   +{Timecode(at - seek.Maximum)}");
        Clock();
    }
    void CommitEmptyTime()
    {
        if (doc == null || future is not double head || operation != null) return;
        double old = doc.Length;
        ClearFuture(); ClearSecondarySelection();
        Change(() => doc.ExtendTo(head), retime: false);
        KeepTimeScale(old);
        SetTime(Math.Max(0, head - .00001), true);
        QueueStill(true);
    }
    void KeepTimeScale(double oldLength)
    {
        if (doc == null || oldLength <= .000001 || Math.Abs(doc.Length - oldLength) < .000001) return;
        double offset = timelineScroll.HorizontalOffset;
        double units = Math.Max(1, timelineZoom) * shortEditScale / oldLength;
        extraPixels = 0;
        shortEditScale = Math.Clamp(units * doc.Length, .000001, 1);
        timelineZoom = Math.Clamp(units * doc.Length, 1, MaxZoom);
        if (timelineZoomSlider != null) timelineZoomSlider.Value = Math.Log2(timelineZoom);
        UpdateZoomButtons(); RememberTracks();
        ResizeFilm();
        timelineScroll.ScrollToHorizontalOffset(Math.Max(0, offset));
    }
    void PanTimeline(double offset)
    {
        if (doc == null || !double.IsFinite(offset)) return;
        double viewport = Math.Max(160, timelineScroll.ViewportWidth);
        double width = TrackWidth();
        offset = Math.Clamp(offset, 0, Math.Max(0, Math.Min(Math.Max(8000000, width + viewport * 8),
            1e7 / Math.Max(.001, seek.Maximum) * width) - viewport));
        if (offset + viewport > TimelineWidth() - 8)
        {
            extraPixels = Math.Ceiling(offset + viewport * 1.55 - width);
            SetTimelineWidth(); RebuildRuler();
        }
        timelineScroll.ScrollToHorizontalOffset(offset);
    }

    void RevealTimelinePosition(double time)
    {
        if (seek.Maximum <= 0 || timelineScroll.ViewportWidth <= 0) return;
        double x = time / seek.Maximum * TrackWidth();
        double offset = timelineScroll.HorizontalOffset, width = timelineScroll.ViewportWidth;
        if (x < offset + 5) PanTimeline(x - width * .15);
        else if (x > offset + width - 5) PanTimeline(x - width * .85);
    }

    readonly DispatcherTimer edgePan = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    Action? repeatDrag;
    bool allowTail;
    static double EdgeStep(double x, double width, double start)
    {
        const double edge = 36;
        if (width < edge * 3) return 0;
        double distance = x < edge ? x - edge : x > width - edge ? x - width + edge : 0;
        // A right-hand trim normally starts inside the scroll zone. Do not
        // pull the timeline to the right as the user drags the handle left.
        if (distance > 0 && x <= start || distance < 0 && x >= start) return 0;
        return Math.Clamp(distance * .45, -24, 24);
    }
    void FollowDrag(Action update, bool intoEmptyTime = true)
    {
        allowTail = intoEmptyTime;
        repeatDrag = update;
        if (!edgePan.IsEnabled) edgePan.Start();
    }
    void StopEdgePan() { edgePan.Stop(); repeatDrag = null; }

    // ScrollViewer applies a requested offset in a later layout pass. Add up
    // all high-resolution input arriving in between, including subpixel steps.
    double horizontalDelta;
    bool panQueued;
    void ScrollTimelineBy(double distance)
    {
        if (doc == null || operation != null || timelineDrag != null || !double.IsFinite(distance)) return;
        horizontalDelta += distance;
        if (panQueued) return;
        panQueued = true;
        var current = doc;
        Dispatcher.InvokeAsync(() =>
        {
            panQueued = false;
            double delta = horizontalDelta;
            horizontalDelta = 0;
            if (doc != current || timelineDrag != null || operation != null || !timelineScroll.IsVisible || delta == 0) return;
            FlushZoom();
            PanTimeline(timelineScroll.HorizontalOffset + delta);
        }, DispatcherPriority.Render);
    }
    IntPtr HorizontalWheel(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEHWHEEL = 0x020E;
        if (message != WM_MOUSEHWHEEL || doc == null || !timelineScroll.IsVisible || !IsEnabled ||
            operation != null || timelineDrag != null || Mouse.Captured != null || sourcePreview != null || cropSurface != null)
            return IntPtr.Zero;
        // The signed coordinates are physical screen pixels even on a
        // secondary display to the left of the primary one.
        long pos = lParam.ToInt64();
        var local = timelineScroll.PointFromScreen(new Point(unchecked((short)pos), unchecked((short)(pos >> 16))));
        if (!new Rect(timelineScroll.RenderSize).Contains(local)) return IntPtr.Zero;
        ScrollTimelineBy(unchecked((short)(wParam.ToInt64() >> 16)) * .7);
        handled = true;
        return IntPtr.Zero;
    }

    void ConnectTimelineNavigation()
    {
        SourceInitialized += (_, _) => (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(HorizontalWheel);
        AutomationProperties.SetAutomationId(timelineScroll, "timeline.surface");
        AutomationProperties.SetAutomationId(openTime, "timeline.empty");
        AutomationProperties.SetAutomationId(ruler, "timeline.ruler");
        var actions = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        emptyTime.HorizontalAlignment = HorizontalAlignment.Center;
        actions.Children.Add(emptyTime);
        var extend = DS.PillButton(Text("补空白到播放头", "Extend to playhead"), CommitEmptyTime, "plus", "primary", id: "timeline.extend");
        extend.Margin = new Thickness(0, 10, 0, 8);
        actions.Children.Add(extend);
        var hint = DS.Text(Text("拖入素材，或按 Esc 返回片尾", "Drop media here or press Esc to return"), 11, Brushes.White);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        actions.Children.Add(hint);
        emptyMonitor.Child = actions;
        emptyMonitor.Margin = still.Margin;
        openTime.ToolTip = Text("单击定位，双击补空白。按住中键拖动时间线。", "Click to position, double-click to extend. Middle-drag to pan.");

        bool pan = false;
        double mouse = 0, offset = 0;
        timelineScroll.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || doc == null || timelineDrag != null || operation != null) return;
            mouse = e.GetPosition(timelineScroll).X;
            offset = timelineScroll.HorizontalOffset;
            pan = BeginTimelineDrag(timelineScroll, () => { pan = false; timelineScroll.Cursor = null; });
            if (pan) { timelineScroll.Cursor = Cursors.ScrollWE; isTimelineDragging = true; }
            e.Handled = true;
        };
        timelineScroll.PreviewMouseMove += (_, e) =>
        {
            if (!pan) return;
            PanTimeline(offset + mouse - e.GetPosition(timelineScroll).X); e.Handled = true;
        };
        timelineScroll.PreviewMouseUp += (_, e) =>
        {
            if (!pan || e.ChangedButton != MouseButton.Middle) return;
            pan = false; timelineScroll.Cursor = null;
            ReleaseTimelineDrag(timelineScroll); e.Handled = true;
        };
        openTime.MouseLeftButtonDown += (_, e) =>
        {
            if (doc == null || operation != null || timelineDrag != null) return;
            e.Handled = true; PausePlayer();
            SeekTimeline(OutputAt(e.GetPosition(filmTracks).X), true);
            if (e.ClickCount == 2) { CommitEmptyTime(); return; }
            isTimelineDragging = BeginTimelineDrag(openTime, ClearFuture);
        };
        openTime.MouseMove += (_, e) =>
        {
            if (!openTime.IsMouseCaptured) return;
            void Update() => SeekTimeline(OutputAt(Mouse.GetPosition(filmTracks).X), false);
            Update(); FollowDrag(Update);
        };
        openTime.MouseLeftButtonUp += (_, e) =>
        {
            if (!openTime.IsMouseCaptured) return;
            ReleaseTimelineDrag(openTime);
            if (future == null) QueueStill(true);
            e.Handled = true;
        };
        edgePan.Tick += (_, _) =>
        {
            if (timelineDrag == null || Mouse.LeftButton != MouseButtonState.Pressed || !isTimelineDragging ||
                doc == null || repeatDrag == null) { StopEdgePan(); return; }
            double step = EdgeStep(Mouse.GetPosition(timelineScroll).X, timelineScroll.ViewportWidth, timelineDrag.StartX);
            if (Math.Abs(step) < .2 || step < 0 && timelineScroll.HorizontalOffset <= 0) return;
            double next = timelineScroll.HorizontalOffset + step;
            if (!allowTail && step > 0) next = Math.Min(next, Math.Max(timelineScroll.HorizontalOffset, TrackWidth() - timelineScroll.ViewportWidth));
            if (Math.Abs(next - timelineScroll.HorizontalOffset) < .2) return;
            PanTimeline(next);
            repeatDrag?.Invoke();
        };
        Closed += (_, _) => StopEdgePan();
    }
}
