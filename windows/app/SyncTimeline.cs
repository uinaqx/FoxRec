using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;
using SyncPoint = DogSC.SyncCurve.Point;

namespace DogSC;

internal sealed partial class Editor
{
    (Guid Source, bool Mic)? syncTarget;
    SyncPoint? syncSelection;
    SyncLane? syncLane;

    void ToggleSyncLane(Clip clip, bool mic)
    {
        if (doc == null || operation != null) return;
        PausePlayer();
        ClearSecondarySelection();
        syncTarget = syncTarget == (clip.SourceId, mic) ? null : (clip.SourceId, mic);
        syncSelection = null;
        overview = false;
        tabKey = mic ? "声音" : "摄像头";
        Inspect(preserveScroll: true);
        DrawLanes();
        if (syncLane is { } lane)
        {
            lane.UpdateLayout();
            lane.BringIntoView(new Rect(seek.Value / Math.Max(.001, doc.Length) * lane.Width, 0, 1, 62));
            lane.Focus();
        }
    }

    void AuditionSync(double at)
    {
        if (doc == null || operation != null || doc.Length <= 0) return;
        PausePlayer(false);
        double start = Math.Max(0, at - .35), stop = Math.Min(doc.Length, at + 1.25);
        if (stop - start < .01) return;
        SetTime(start);
        PlayAt(SettingsStore.PreviewFps, new ExportInterval(start, stop), at);
    }

    void ChangeSync(SyncPoint? previous, SyncPoint? next, bool listen)
    {
        if (doc == null || operation != null || syncTarget is not { } target) return;
        var d = doc;
        var points = target.Mic ? d.MicrophoneAnchors : d.CameraAnchors;
        if (previous is { } old && !points.Contains(old.Anchor)) return;
        if (next is { } proposed && points.Any(p => p.SourceId == target.Source && p != previous?.Anchor &&
            Math.Abs(p.Time - proposed.Anchor.Time) < .001))
        {
            ShowToast(Text("这里已有校准点", "There is already a sync point here"));
            return;
        }
        PausePlayer(false);
        if (next is { } selected) SetTime(selected.Time, true);
        syncSelection = next;
        CommitScene(() =>
        {
            if (previous is { } from) points.Remove(from.Anchor);
            if (next is { } to) d.SetAnchor(target.Source, to.Anchor.Time, to.Anchor.Offset, target.Mic);
        }, true);
        syncLane?.Focus();
        if (listen && next is { } point) AuditionSync(point.Time);
    }

    void DrawSyncLane(Project p, double trackWidth)
    {
        syncLane = null;
        if (syncTarget is not { } target) return;
        var curve = new SyncCurve(p, target.Source, target.Mic);
        if (curve.Segments.Count == 0) { syncTarget = null; syncSelection = null; return; }
        if (syncSelection is { } point)
        {
            // Replace references to clip objects restored by undo/redo.
            var restored = curve.Segments.Find(s => s.Index == point.Segment.Index);
            syncSelection = restored.Clip != null && curve.Points.Contains(point.Anchor) &&
                point.Anchor.Time >= restored.Clip.Start && point.Anchor.Time < restored.Clip.End
                ? new SyncPoint(restored, point.Anchor) : null;
        }
        string title = target.Mic ? Text("麦克同步", "Mic sync") : Text("摄像同步", "Cam sync");
        var label = LaneLabel("waveform", title, 62);
        label.ToolTip = Text("单击关闭同步轨", "Click to close sync lane");
        label.Cursor = Cursors.Hand;
        label.MouseLeftButtonDown += (_, e) => { ToggleSyncLane(curve.Segments[0].Clip, target.Mic); e.Handled = true; };
        effectGutter.Children.Add(label);
        var lane = syncLane = new SyncLane(this, curve, p.Length, title) { Width = trackWidth };
        effectLanes.Children.Add(lane);
        laneLayouts.Add((lane, []));
    }

    sealed class SyncLane : Canvas
    {
        readonly Editor editor;
        internal readonly SyncCurve Curve;
        readonly double duration;
        Point origin;
        SyncPoint? drag, draft;
        double Scale => Math.Max(1, Width) / duration;
        double Y(double offset) => 41 - Math.Clamp(offset / Curve.DisplayRange, -1, 1) * 14;
        Point Position(SyncPoint item) => new(item.Time * Scale, Y(item.Anchor.Offset));
        static string Offset(double value) => $"{value * 1000:+0;-0;0} ms";
        readonly Brush ink = Appearance.Pair("#166B71", "#6ED4D8");
        readonly Brush fill = Appearance.Pair("#0D168185", "#182E8A93");
        readonly string hint = Text("双击添加校准点 · 左右移动时刻，上下调整偏移", "Double-click to add a point · Drag horizontally for time, vertically for offset");

        internal SyncLane(Editor owner, SyncCurve curve, double duration, string title)
        {
            editor = owner; Curve = curve; this.duration = Math.Max(.001, duration);
            ClipToBounds = true; Height = 62; Background = Brushes.Transparent;
            Focusable = true; Cursor = Cursors.Cross; ToolTip = hint;
            AutomationProperties.SetAutomationId(this, "timeline.sync");
            AutomationProperties.SetName(this, title);
            AutomationProperties.SetHelpText(this, hint);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double left = editor.timelineScroll.HorizontalOffset;
            double visible = Math.Max(200, editor.timelineScroll.ViewportWidth);
            double from = Math.Max(0, (left - 100) / Scale), to = Math.Min(duration, (left + visible + 100) / Scale);
            var line = new Pen(ink, 1.4);
            var baseline = new Pen(DS.Hairline, 1);
            double labelEnd = left - 120;
            var face = new Typeface(App.InterfaceFont, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
            FormattedText Format(string s, Brush brush) => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                face, 11, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            foreach (var s in Curve.Segments)
            {
                if (s.End < from || s.Start > to) continue;
                double a = Math.Max(s.Start, from), b = Math.Min(s.End, to);
                dc.DrawRoundedRectangle(fill, null, new Rect(a * Scale, 2, Math.Max(1, (b - a) * Scale - 1), 58), 6, 6);
                dc.DrawLine(baseline, new Point(a * Scale, 41), new Point(b * Scale, 41));
                var previous = new Point(a * Scale, Y(Curve.Shift(s.Source(a))));
                foreach (var original in Curve.Within(s, from, to))
                {
                    var point = draft is { } dragging && original == drag ? dragging : original;
                    bool selected = original == editor.syncSelection;
                    var p = Position(point);
                    dc.DrawLine(line, previous, p);
                    previous = p;
                    if (selected) dc.DrawEllipse(DS.Highlight, null, p, 7, 7);
                    dc.DrawEllipse(selected ? DS.Highlight : ink, new Pen(DS.PanelRaised, 1.5), p, 4.8, 4.8);
                    if (selected || p.X > labelEnd + 34)
                    {
                        var text = Format(Offset(point.Anchor.Offset), selected ? DS.Highlight : ink);
                        double x = Math.Clamp(p.X - text.Width / 2, 2, Math.Max(2, Width - text.Width - 2));
                        dc.DrawText(text, new Point(x, 6)); labelEnd = x + text.Width;
                    }
                }
                dc.DrawLine(line, previous, new Point(b * Scale, Y(Curve.Shift(s.Source(b)))));
            }
            if (Curve.Points.Length == 0) dc.DrawText(Format(hint, DS.SecondaryText), new Point(left + 12, 7));
        }

        SyncPoint? Hit(Point position)
        {
            double distance = 12;
            SyncPoint? match = null;
            foreach (var segment in Curve.Segments)
                foreach (var p in Curve.Within(segment, (position.X - 12) / Scale, (position.X + 12) / Scale))
                {
                    double d = (Position(p) - position).Length;
                    if (d < distance) { distance = d; match = p; }
                }
            return match;
        }

        internal void Insert(double time)
        {
            if (Curve.InsertAt(time) is { } point) editor.ChangeSync(null, point, false);
            else editor.ShowToast(Text("请选择当前录制的非定格区间", "Choose a non-frozen part of this recording"));
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (editor.operation != null) return;
            editor.PausePlayer(); Focus();
            origin = e.GetPosition(this);
            editor.syncSelection = Hit(origin);
            InvalidateVisual();
            if (editor.syncSelection is not { } point)
            {
                if (e.ClickCount == 2) Insert(origin.X / Scale);
                return;
            }
            if (e.ClickCount == 2) { editor.AuditionSync(point.Time); return; }
            if (editor.BeginTimelineDrag(this, () => { drag = draft = null; InvalidateVisual(); }))
            { drag = point; editor.isTimelineDragging = true; }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var pos = e.GetPosition(this);
            if (drag is not { } start || !IsMouseCaptured)
            {
                Cursor = Hit(pos) != null ? Cursors.SizeAll : Cursors.Cross;
                return;
            }
            var by = pos - origin;
            draft = by.Length < 2 ? null : start.Move(start.Time + by.X / Scale, by.Y);
            if (draft is { } point)
                editor.ShowDragHud(point.Time * Scale, 4, Timecode(point.Time) + "  ·  " + Offset(point.Anchor.Offset));
            else editor.HideDragHud();
            e.Handled = true; InvalidateVisual();
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (drag is not { } previous) return;
            var next = draft;
            drag = draft = null;
            editor.ReleaseTimelineDrag(this);
            if (next is { } point && point != previous) editor.ChangeSync(previous, point, true);
            else { editor.SetTime(previous.Time, true); editor.QueueStill(true); }
            e.Handled = true;
        }

        internal void Nudge(SyncPoint old, double by) =>
            editor.ChangeSync(old, old with { Anchor = old.Anchor with { Offset = Math.Clamp(old.Anchor.Offset + by, -10, 10) } }, true);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (drag != null || editor.operation != null || editor.syncLane != this) return;
            if (e.Key == Key.Escape)
            {
                if (editor.syncTarget is { } target) editor.ToggleSyncLane(Curve.Segments[0].Clip, target.Mic);
                e.Handled = true;
                return;
            }
            if (editor.syncSelection is not { } point)
            {
                // A blank sync lane must never forward Delete to the main cut.
                if (e.Key is Key.Delete or Key.D) e.Handled = true;
                else if (e.Key == Key.Enter) { Insert(editor.seek.Value); e.Handled = true; }
                return;
            }
            if (e.Key is Key.Delete or Key.D) editor.ChangeSync(point, null, false);
            else if (e.Key == Key.Enter) editor.AuditionSync(point.Time);
            else if (e.Key is Key.Up or Key.Down)
                Nudge(point, (e.Key == Key.Up ? 1 : -1) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? .05 : .005));
            else return;
            e.Handled = true;
        }
        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            if (editor.operation != null) return;
            Focus();
            var menu = new ContextMenu();
            void Item(string name, Action action)
            {
                var item = new MenuItem { Header = name };
                item.Click += (_, _) => { if (editor.syncLane == this) action(); };
                menu.Items.Add(item);
            }
            var pos = e.GetPosition(this);
            if (Hit(pos) is { } point)
            {
                editor.syncSelection = point;
                Item(Text("试听", "Audition"), () => editor.AuditionSync(point.Time));
                Item(Text("提前 5 ms", "Advance 5 ms"), () => Nudge(point, .005));
                Item(Text("延后 5 ms", "Delay 5 ms"), () => Nudge(point, -.005));
                Item(Text("删除校准点", "Delete sync point"), () => editor.ChangeSync(point, null, false));
            }
            else Item(Text("添加校准点", "Add sync point"), () => Insert(pos.X / Scale));
            InvalidateVisual(); menu.IsOpen = true; e.Handled = true;
        }
    }
}
