using System;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    // Zoom is an independent edit on the source clock. Place the hold, not the
    // first easing frame, under the playhead, even on a retimed or very short shot.
    internal static EffectSpan? NewDirectZoom(Project project, Clip clip, double source, double seconds = 2.5, EffectSpan? replacing = null)
    {
        double left = clip.Start, right = clip.End;
        foreach (var other in project.Effects)
        {
            if (other.Group != clip.Group || other.Kind != EffectKind.Motion || other.IsIndependentMotion || other.Id == replacing?.Id) continue;
            if (other.End <= source) left = Math.Max(left, other.End);
            else if (other.Start > source) right = Math.Min(right, other.Start);
            else return null;
        }
        if (right - left < .011 || source < left || source >= right) return null;
        double length = Math.Min(seconds * clip.Speed, right - left);
        double start = Math.Clamp(source - .32 * clip.Speed, left, Math.Max(left, right - length));
        double end = Math.Min(right, start + length);
        double enter = Math.Min(.32, (source - start) / clip.Speed);
        double exit = Math.Min(.38, (end - source) / clip.Speed - 1.0 / 30);
        return new EffectSpan
        {
            Group = clip.Group, Kind = EffectKind.Motion, Start = start, End = end, DirectZoom = true,
            Scene = ClearBaseMotion(clip.Scene) with
            {
                AutoZoom = false, ClickFocus = false, ZoomOverlay = false, Intro = false,
                EnterDuration = enter < .04 ? 0 : enter, ExitDuration = exit < .04 ? 0 : exit
            }
        };
    }

    void ResizeDirectZoom(EffectSpan span, Clip clip, double seconds)
    {
        if (doc == null || Index < 0 || ActiveEffect != span || !span.DirectZoom || span.Group != clip.Group) return;
        var (index, source) = doc.Map(seek.Value);
        if (index != Index || source < span.Start || source >= span.End)
            source = span.Start + Math.Min(.32 * clip.Speed, (span.End - span.Start) / 2);
        if (NewDirectZoom(doc, clip, source, seconds, span) is not { } proposal)
        {
            ShowToast(Text("这段时间已有运镜，请拖动缩放条两端微调", "A zoom already covers this point. Drag the ends to adjust."));
            return;
        }
        double length = (proposal.End - proposal.Start) / clip.Speed;
        double time = doc.Begin(Index) + (source - doc.Clips[Index].Start) / clip.Speed;
        selectedClipIndex = doc.Map(time).Index;
        SetTime(time);
        CommitScene(() =>
        {
            span.Start = proposal.Start; span.End = proposal.End;
            span.Scene.EnterDuration = Math.Min(span.Scene.EnterDuration, proposal.Scene.EnterDuration);
            span.Scene.ExitDuration = Math.Min(span.Scene.ExitDuration, proposal.Scene.ExitDuration);
        }, true);
        RevealTimelinePosition(seek.Value);
        if (length < seconds - .001)
            ShowToast(Text($"到相邻运镜或剪口还有 {length:0.##} 秒，已放满这段时间",
                $"Used the {length:0.##} s available between nearby cuts and zooms."));
    }

    TextBlock? zoomReadout;
    string ZoomReading(EffectSpan span, Clip clip)
    {
        if (doc != null && Index >= 0) clip = ZoomTake.At(doc, Index, span).Clip;
        return $"{span.Scene.Zoom:0.##}× · {(Math.Min(clip.End, span.End) - Math.Max(clip.Start, span.Start)) / clip.Speed:0.##} s";
    }

    void QuickZoom(EffectSpan span, Clip clip)
    {
        if (doc != null) clip = ZoomTake.At(doc, Index, span).Clip;
        var s = span.Scene;
        var choices = new StackPanel();
        var strength = DS.Segmented(new[] { 1.25, 1.5, 2, 3 }.Select(value =>
            (value, $"{value:0.##}×", (string?)null)).ToArray(), s.Zoom,
            value => CommitScene(() => s.Zoom = value, true), insideTile: true);
        AutomationProperties.SetName(strength, Text("缩放倍率", "Magnification"));
        choices.Children.Add(strength);
        if (span.Start >= clip.Start && span.End <= clip.End && span.Timing == null)
        {
            double length = (span.End - span.Start) / clip.Speed;
            var timing = DS.Segmented(new[] { 1d, 2.5, 5 }.Select(value =>
                (value, $"{value:0.##} s", (string?)null)).ToArray(), Math.Round(length, 3),
                value => ResizeDirectZoom(span, clip, value), insideTile: true);
            AutomationProperties.SetName(timing, Text("缩放时长", "Zoom duration"));
            timing.Margin = new Thickness(0, 7, 0, 0);
            choices.Children.Add(timing);
        }
        var bar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var remove = DS.PillButton(Text("移除缩放", "Remove zoom"), () =>
        {
            CommitScene(() => { doc!.Effects.Remove(span); selectedEffect = null; }, true);
            RefreshClipSelectionVisuals();
        }, "trash", id: "motion.remove");
        DockPanel.SetDock(remove, Dock.Right); bar.Children.Add(remove);
        zoomReadout = DS.Text(ZoomReading(span, clip), 11, DS.SecondaryText, FontWeights.Medium);
        zoomReadout.VerticalAlignment = VerticalAlignment.Center;
        zoomReadout.TextWrapping = TextWrapping.Wrap;
        bar.Children.Add(zoomReadout);
        choices.Children.Add(bar);
        inspector.Children.Add(DS.Section(Text("快速调整", "Quick adjustments"), [choices]));
    }

    Point LensPosition(Point position, double time)
    {
        if (doc == null || still.ActualWidth < 1 || still.ActualHeight < 1) return new(.5, .5);
        var (i, source) = doc.Map(time);
        using var view = new Composer(doc);
        var screen = view.ScreenMatrix(time, (float)still.ActualWidth, (float)still.ActualHeight);
        if (!screen.TryInvert(out var inverse)) return new(.5, .5);
        // ScreenMatrix maps original normalized pixels. The lens is expressed
        // relative to the cropped recording, independently of the card frame.
        var crop = Composer.SourceCrop(doc.SceneAt(doc.Clips[i], source));
        var pixel = inverse.MapPoint((float)position.X, (float)position.Y);
        return new(Math.Clamp((pixel.X - crop.Left) / crop.Width, 0, 1),
            Math.Clamp((pixel.Y - crop.Top) / crop.Height, 0, 1));
    }

    readonly DispatcherTimer zoomSettle = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(155) };
    long zoomTick;
    long? zoomUndo;
    EffectSpan? wheelSpan;
    TextBlock? directZoomLabel;
    Point wheelAnchor;
    double wheelTime;
    void ConnectDirectZoom()
    {
        still.Focusable = true;
        still.FocusVisualStyle = null;
        AutomationProperties.SetAutomationId(still, "editor.preview");
        AutomationProperties.SetName(still, Text("预览画面", "Canvas preview"));
        AutomationProperties.SetHelpText(still, Text("滚轮直接添加缩放，拖动画面调整焦点", "Scroll to add a zoom, drag to reframe"));
        zoomSettle.Tick += (_, _) =>
        {
            zoomSettle.Stop();
            if (!IsVisible || doc == null || playing || operation != null || undo.Head != zoomUndo ||
                pendingUndo != null || isTimelineDragging || still.IsMouseCaptured || Mouse.Captured != null) return;
            if (ActiveEffect == wheelSpan && tabKey == "运镜" && !overview)
            {
                Inspect(preserveScroll: true);
                DrawLanes();
            }
            QueueStill(true);
        };
        Closed += (_, _) => zoomSettle.Stop();
    }

    void RevealZoom(double time)
    {
        // Show the edit even if the user had hidden the row or scrolled past it.
        if (hiddenRows.Remove("Motion")) { Gutter(); RememberTracks(); }
        DrawLanes();
        var lane = effectLanes.Children.OfType<Canvas>().FirstOrDefault(
            row => AutomationProperties.GetAutomationId(row) == "effect.track.Motion");
        if (lane == null || doc == null) return;
        double left = TrackWidth() * time / Math.Max(.001, doc.Length);
        lane.BringIntoView(new Rect(Math.Max(0, left - 2), 0, 4, lane.Height));
    }

    void SelectZoomAt(EffectSpan? span, int index, double time)
    {
        ClearSecondarySelection();
        selectedClipIndex = index;
        selectedEffect = span?.Id;
        overview = false; tabKey = "运镜"; framing = false;
        still.Focus();
        RefreshClipSelectionVisuals();
        UpdateChromeState(rebuildHud: false);
        RevealZoom(time);
        Inspect();
    }

    bool ZoomScreen(Point position, int delta)
    {
        if (doc == null || future.HasValue || doc.Clips.Count == 0 || operation != null || pendingUndo != null ||
            isTimelineDragging || still.IsMouseCaptured || delta == 0) return false;
        double time = seek.Value;
        if (time >= doc.Length) time = Math.Max(0, doc.Length - Math.Min(1d / 60, doc.Clips[^1].Length / 2));
        var (index, source) = doc.Map(time);
        var clip = doc.Clips[index];
        if (doc.SceneAt(clip, source).ScreenHidden)
        {
            if (delta > 0) ShowToast(clip.IsGap
                ? Text("这里是空白，请把播放头移到视频上", "This is a gap. Move the playhead to a clip.")
                : Text("这里隐藏了主画面，请在主画面可见处放大", "The main picture is hidden here. Zoom where it is visible."));
            return true;
        }
        var existing = doc.EffectAt(EffectKind.Motion, source, clip.Group);
        if (existing != null && existing.Scene.MotionMode != "zoom") return false;
        if (existing == null && delta < 0) return true;
        var span = existing ?? NewDirectZoom(doc, clip, source);
        if (span == null) return false;

        var scene = span.Scene;
        bool sameBurst = existing != null && ReferenceEquals(wheelSpan, existing) && selectedEffect == existing.Id &&
            wheelTime == time && undo.Head == zoomUndo && Environment.TickCount64 - zoomTick < 500;
        bool manual = !scene.FollowCursor && !scene.AutoZoom && !scene.PushIn;
        double previous = Math.Clamp(scene.Zoom, 1, 6);
        double turns = Math.Clamp(delta / 120.0, -10, 10);
        double next = Math.Clamp(previous * Math.Pow(1.2, turns), 1, 6);
        if (existing == null) next = Math.Max(1.04, next);
        bool remove = existing is { DirectZoom: true } && manual && delta < 0 && next < 1.001;
        if (!remove && next == previous && manual) return true;
        PausePlayer();
        if (time != seek.Value) SetTime(time);
        // Keep a fixed point through a wheel burst. Re-inverting the zoomed
        // picture for every detent makes the focus drift to an edge.
        bool retarget = existing == null || !manual || (delta > 0 &&
            (existing != wheelSpan || wheelTime != time || (position - wheelAnchor).Length > 5));
        Point focus = retarget ? LensPosition(position, time) : new(scene.FocusX, scene.FocusY);
        if (retarget) wheelAnchor = position;
        if (!sameBurst)
        {
            undo.Push(JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson));
            redo.Clear();
        }
        if (existing == null) doc.Effects.Add(span);
        if (remove) doc.Effects.Remove(span);
        else
        {
            scene.AutoZoom = scene.FollowCursor = scene.ClickFocus = scene.PushIn = false;
            scene.FocusX = focus.X; scene.FocusY = focus.Y; scene.Zoom = next;
        }
        wheelTime = time;
        wheelSpan = remove ? null : span;
        zoomUndo = undo.Head;
        if (!sameBurst || remove) SelectZoomAt(wheelSpan, index, time);
        ScheduleSave(deferSnapshot: true);
        RenderPreviewFast();
        zoomSettle.Stop(); zoomSettle.Start();
        if (remove) ShowToast(Text("已移除这段缩放 · Ctrl+Z 撤销", "Zoom removed · Ctrl+Z to undo"));
        else
        {
            if (directZoomLabel != null) directZoomLabel.Text = SpanTitle(span);
            if (zoomReadout != null && span.DirectZoom) zoomReadout.Text = ZoomReading(span, clip);
            string hint = Text($"缩放 {next:0.##}×   ·   拖动画面调整焦点   ·   Ctrl+Z 撤销",
                $"Zoom {next:0.##}×   ·   Drag to reframe   ·   Ctrl+Z to undo");
            if (!sameBurst || !toastBorder.IsVisible) ShowToast(hint);
            else { toastText.Text = hint; toastTimer.Stop(); toastTimer.Start(); }
        }
        zoomTick = Environment.TickCount64;
        return true;
    }
}
