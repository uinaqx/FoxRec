using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    bool blade, compactLabels;
    readonly HashSet<string> hiddenRows = [];
    readonly StackPanel trackGutter = new() { Margin = new Thickness(4, 0, 4, 0) };
    readonly ScrollViewer labelsViewport = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, 0, 18) };

    void Gutter()
    {
        trackGutter.Children.Clear();
        var row = new DockPanel { Height = 24 };
        var eye = Tool(hiddenRows.Count > 0 ? "eyeOff" : "eye", Text("显示或隐藏轨道", "Show or hide tracks"), TrackMenu);
        AutomationProperties.SetAutomationId(eye, "timeline.visibility");
        eye.Height = 22; eye.Width = 26; eye.MinWidth = 22;
        var fold = Tool(compactLabels ? "chevron" : "chevronLeft", Text("收起或展开轨道名称", "Toggle track labels"), _ =>
        {
            compactLabels = !compactLabels; RememberTracks(); Gutter(); DrawLanes();
        });
        fold.MinWidth = 14; fold.Width = 18; fold.Height = 22;
        AutomationProperties.SetAutomationId(fold, "timeline.labels");
        DockPanel.SetDock(fold, Dock.Right); row.Children.Add(fold);
        row.Children.Add(eye);
        trackGutter.Children.Add(row);
        trackGutter.Children.Add(attachedLabels);
        trackGutter.Children.Add(LaneLabel("display", Text("主轨道", "Main"), 54));
        trackGutter.Children.Add(effectGutter);
        trackGutter.Children.Add(lowerLabels);
        labelsViewport.Width = compactLabels ? 50 : 86;
    }

    void TrackMenu(Button anchor)
    {
        if (doc is not { } d) return;
        var body = new StackPanel { Width = 236 };
        var popup = CardPopup(anchor, body);
        var showAll = Tool("eye", Text("显示全部", "Show all"), _ =>
        {
            hiddenRows.Clear(); foldedTracks.Clear(); showAllLayers = true; RememberTracks(); Gutter(); DrawLanes(); popup.IsOpen = false;
        });
        body.Children.Add(Heading(Text("轨道显示", "Visible tracks"), showAll));
        void Option(string key, string name, int count)
        {
            var opt = DS.ToggleRow($"{name}  ·  {count}", !hiddenRows.Contains(key), enabled =>
            {
                if (enabled) hiddenRows.Remove(key); else hiddenRows.Add(key);
                RememberTracks();
                DrawLanes();
            });
            opt.IsEnabled = count > 0 || hiddenRows.Contains(key);
            opt.Margin = new Thickness(4, 5, 4, 5);
            body.Children.Add(opt);
        }
        Option("captions", Text("字幕", "Captions"), d.Captions.Count);
        Option("overlays", Text("画面叠加", "Overlays"), d.Layers.Count(l => TrackKey(l) == "overlays"));
        Option("masks", Text("柔化与突出", "Focus & blur"), d.Layers.Count(l => l.IsMask));
        Option("audio", Text("音频", "Audio"), d.Layers.Count(l => l.Kind == "audio"));
        foreach (var kind in Enum.GetValues<EffectKind>())
            if (kind == EffectKind.Motion)
            {
                foreach (bool spatial in new[] { false, true })
                    Option(spatial ? "screen3D" : kind.ToString(), spatial ? Text("3D 运镜", "Screen 3D") : Text("缩放", "Zoom"),
                        d.Effects.Count(e => e.Kind == kind && !e.IsVideoZoom && (e.Scene.MotionMode == "screen3D") == spatial) +
                        d.Clips.Count(c => HasClipMotion(c.Scene) && (c.Scene.MotionMode == "screen3D") == spatial));
                Option("videoZoom", Text("叠加视频缩放", "Overlay zoom"), d.Effects.Count(e => e.IsVideoZoom));
            }
            else Option(kind.ToString(), TrackName(kind), d.Effects.Count(e => e.Kind == kind));
        body.Children.Add(DS.InfoNote("info", Text("隐藏轨道只影响时间线显示，预览和导出仍会包含该轨。", "Hidden rows still appear in preview and export.")));
        popup.Closed += (_, _) => Gutter();
        popup.IsOpen = true;
    }

    void ChooseTimelineTool(string tool)
    {
        blade = tool == "cut";
        rangeTool = tool == "range";
        if (!rangeTool) ClearRange();
        hoverGuide.Background = blade ? DS.Highlight : Appearance.Thumb;
        EditTools();
    }

    void TimelineActions(Button anchor)
    {
        if (doc == null) return;
        var options = new List<(string, Action)>
        {
            (Text("在播放头处分割    S", "Split at playhead    S"), SplitSelection),
            (Text("定格帧    F", "Freeze frame    F"), FreezeSelection),
            (Text("复制当前帧    Ctrl+Shift+C", "Copy current frame    Ctrl+Shift+C"), CopyCurrentFrame),
            (Text("在播放头插入黑场", "Insert black at playhead"), () => _ = InsertSolid()),
            (Text("插入色卡…", "Insert colour card…"), SolidDialog),
            (Text("设置入点    I", "Mark in    I"), () => MarkRange(true)),
            (Text("设置出点    O", "Mark out    O"), () => MarkRange(false)),
            (reviewLoop == null ? Text("循环播放选区或片段    Ctrl+L", "Loop range or clip    Ctrl+L") :
                Text("停止循环    Ctrl+L", "Stop loop    Ctrl+L"), ToggleLoop),
            (Text("修剪左侧", "Trim left"), () => Trim(true)),
            (Text("修剪右侧", "Trim right"), () => Trim(false)),
            (Text("复制效果", "Copy effects"), CopyEffects),
            (Text("粘贴效果", "Paste effects"), () => PasteEffects(false)),
            (Text("恢复原片…", "Restore recording…"), () =>
            {
                if (MessageBox.Show(this, Text("恢复第一段完整录制并清除当前时间线的剪辑？可撤销。", "Reset the timeline to the first recording? You can undo this edit."),
                    "FoxRec", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                Change(() =>
                {
                    doc.Clips = [new(0, doc.Duration, 1, new Scene())];
                    doc.Effects.Clear(); doc.Layers.Clear(); doc.Captions.Clear(); ClearSecondarySelection();
                }, 0, retime: false);
            })
        };
        if (Index >= 0 && !doc.Clips[Index].IsGap)
            options.Insert(0, (Text("移动到指定时间…", "Move to time…"), () => MoveToDialog(Index)));
        if (doc.Clips.Any(c => c.IsGap))
            options.Insert(0, (Text("合拢全部空白", "Close all gaps"), () => CloseSpaces(true)));
        Menu(anchor, options);
    }

    void MarkRange(bool start)
    {
        if (doc == null) return;
        var previous = Range;
        ClearSecondarySelection();
        rangeStart = start ? seek.Value : previous?.Start ?? 0;
        rangeEnd = start ? previous?.End ?? doc.Length : seek.Value;
        if (rangeEnd <= rangeStart) { if (start) rangeEnd = doc.Length; else rangeStart = 0; }
        DrawRange();
        if (Range is { } part) ShowToast($"{Timecode(part.Start)} – {Timecode(part.End)}   ·   {Timecode(part.End - part.Start)}");
    }

    void CutAt(double x, Guid? layer = null, Guid? cue = null, Guid? effect = null)
    {
        if (doc == null || operation != null) return;
        PausePlayer(); ClearSecondarySelection();
        selectedCue = cue; selectedLayer = layer; selectedEffect = effect;
        double t = doc.Length * Math.Clamp(x / TrackWidth(), 0, 1);
        SetTime(t, true); SplitSelection(); QueueStill(true);
    }

    // Match DogSC EditorTimelineZoomPolicy. Filmstrip rasters and ticks
    // are always restricted to a small window around the visible interval.
    const double MaxZoom = 4096;
    readonly DispatcherTimer scaleTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
    double? targetZoom, targetPivot;
    void RequestZoom(double value, double? pivot = null, bool relative = false)
    {
        if (doc == null || timelineDrag != null || !double.IsFinite(value)) return;
        targetZoom = Math.Clamp(relative ? (targetZoom ?? timelineZoom) * value : value, 1, MaxZoom);
        targetPivot = pivot;
        if (!scaleTimer.IsEnabled) scaleTimer.Start();
    }
    void FlushZoom()
    {
        scaleTimer.Stop();
        double? scale = targetZoom;
        targetZoom = null;
        if (scale.HasValue && timelineDrag == null && doc != null) ZoomAt(scale.Value, targetPivot);
    }
    void FrameView()
    {
        if (doc == null) return;
        double viewport = Math.Max(160, timelineScroll.ViewportWidth - 4);
        double value = Math.Clamp(14 * sourceFps * doc.Length / viewport, 1, MaxZoom);
        if (timelineZoom >= value - .001 && timelineZoom > 1) { ZoomAt(1); return; }
        ZoomAt(value);
        PanTimeline(CursorTime * TrackWidth() / doc.Length - viewport * .45);
    }
    double RulerPosition(MouseEventArgs e) => Math.Clamp(e.GetPosition(timelineScroll).X, 0, timelineScroll.ViewportWidth);
    void ZoomAt(double scale, double? pivot = null)
    {
        scaleTimer.Stop(); targetZoom = null;
        if (!double.IsFinite(scale)) return;
        scale = Math.Clamp(scale, 1, MaxZoom);
        bool fit = scale == 1 && pivot == null;
        if (fit) { ClearFuture(); extraPixels = 0; horizontalDelta = 0; }
        double viewport = timelineScroll.ViewportWidth;
        double left = timelineScroll.HorizontalOffset;
        double head = doc != null ? CursorTime * TrackWidth() / doc.Length - left : 0;
        double anchor = pivot ?? (head >= 0 && head <= viewport ? head : viewport / 2);
        double ratio = (left + anchor) / TrackWidth();
        shortEditScale = 1;
        timelineZoom = scale;
        UpdateZoomButtons();
        RememberTracks();
        double value = Math.Log2(scale);
        if (timelineZoomSlider != null && Math.Abs(timelineZoomSlider.Value - value) > .00001)
            timelineZoomSlider.Value = value;
        ResizeFilm();
        if (fit) timelineScroll.ScrollToHorizontalOffset(0);
        else PanTimeline(Math.Max(0, ratio * TrackWidth() - anchor));
    }

    double rulerOrigin = double.NaN;
    void RebuildRuler()
    {
        ruler.Children.Clear();
        if (doc == null) return;
        double length = doc.Length;
        double width = TrackWidth();
        double visible = Math.Max(320, timelineScroll.ViewportWidth);
        rulerOrigin = timelineScroll.HorizontalOffset;
        // Only construct ticks near the viewport. Zooming a long take to
        // frame-level detail should not allocate thousands of WPF controls.
        double left = Math.Max(0, rulerOrigin - visible * .55);
        double right = Math.Min(TimelineWidth(), rulerOrigin + visible * 1.55);
        double pixelsPerFrame = width / Math.Max(1, sourceFps * length);
        if (pixelsPerFrame >= 7)
        {
            // Use the original rational rate for tick positions. At 59.94
            // fps, rounding the time step to 1/60 would drift on long takes.
            int stepFrames = (int)Math.Ceiling(96 / pixelsPerFrame);
            int major = stepFrames <= 1 ? 1 : stepFrames <= 2 ? 2 : stepFrames <= 5 ? 5 : stepFrames <= 10 ? 10 : 15;
            for (long frame = (long)Math.Floor(left / pixelsPerFrame); frame * pixelsPerFrame <= right + 1e-6; frame++)
            {
                double x = frame * pixelsPerFrame;
                bool key = frame % major == 0;
                if (key)
                {
                    string label = Subtitles.Timestamp(frame / sourceFps).Replace(',', '.');
                    if (label.StartsWith("00:", StringComparison.Ordinal)) label = label[3..];
                    var text = DS.Text(label, 10, DS.TertiaryText);
                    text.IsHitTestVisible = false;
                    Canvas.SetLeft(text, x + 3); Canvas.SetTop(text, 3); ruler.Children.Add(text);
                }
                var bar = new Border { Width = 1, Height = key ? 7 : 4, Background = key ? DS.SecondaryText : Appearance.Thumb, IsHitTestVisible = false };
                Canvas.SetLeft(bar, x); Canvas.SetTop(bar, key ? 16 : 19); ruler.Children.Add(bar);
            }
            DrawMarkers(width, length, left, right);
            return;
        }
        double raw = length * 78 / width;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, .01))));
        double norm = raw / mag;
        double step = (norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10) * mag;
        double dx = step * .5 / length * width;
        double last = right;
        for (int i = (int)Math.Floor(left / dx); i * dx <= last + 1e-6; i++)
        {
            double x = i * dx;
            bool major = i % 2 == 0;
            if (major)
            {
                double t = i * step / 2;
                var text = step < .1 ? Timecode(t) : RulerTime(t, step < 1);
                var value = DS.Text(text, 10, DS.TertiaryText);
                if (x > width) value.Opacity = .72;
                value.IsHitTestVisible = false;
                Canvas.SetLeft(value, x + 3); Canvas.SetTop(value, 3); ruler.Children.Add(value);
            }
            var tick = new Border { Width = 1, Height = major ? 6 : 3, Background = major ? Appearance.Thumb : Appearance.Rail, IsHitTestVisible = false };
            Canvas.SetLeft(tick, x); Canvas.SetTop(tick, major ? 17 : 20); ruler.Children.Add(tick);
        }
        DrawMarkers(width, length, left, right);
    }
}
