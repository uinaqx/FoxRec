using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal readonly record struct CadenceSpan(int Begin, int End, int Samples, int Updates,
    int Submitted, int Identical, int Checkpoints, int Missed, int Dropped)
{
    internal int Loss => Missed + Dropped;
    internal const string Header = "ticks,samples,updated,submitted,identical,checkpoints,missed,writerDropped";

    // A broken or incomplete optional trace cannot invalidate the recording.
    // Only numeric deltas from a consistent stream are admitted to the UI.
    internal static CadenceSpan[] Load(string folder, int fps, int expected, int accepted, int lost)
    {
        if (fps is not (30 or 60) || expected <= 0 || accepted <= 0 || lost < 0) return [];
        try
        {
            var file = new FileInfo(Path.Combine(folder, "capture-cadence.csv"));
            if (!file.Exists || file.Length > 16 * 1024 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return [];
            using var reader = file.OpenText();
            if (reader.ReadLine() != Header) return [];
            var spans = new List<CadenceSpan>();
            var before = new int[8];
            var after = new int[8];
            int Delta(int i) => after[i] - before[i];
            while (reader.ReadLine() is string line)
            {
                if (line.Length > 96 || spans.Count >= 200000) return [];
                var fields = line.Split(',');
                if (fields.Length != 8) return [];
                for (int i = 0; i < 8; i++)
                    if (!int.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out after[i]) ||
                        after[i] < before[i]) return [];
                if (after[0] <= before[0] || after[1] <= before[1] || after[1] != after[0] - after[6] ||
                    Delta(2) > Delta(1) || Delta(3) > Delta(1) - Delta(7) ||
                    Delta(4) > Delta(2) || Delta(5) > Delta(3)) return [];
                spans.Add(new(before[0], after[0], Delta(1), Delta(2), Delta(3), Delta(4), Delta(5), Delta(6), Delta(7)));
                (before, after) = (after, before);
            }
            if (before[1] != expected || before[3] != accepted || (long)before[6] + before[7] != lost) return [];
            return spans.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    internal double? EditTime(Project project, Guid id, int fps) =>
        SourceToEdit(project, id, Begin / (double)fps, End / (double)fps);

    internal static double? SourceToEdit(Project project, Guid id, double begin, double end)
    {
        double position = 0;
        foreach (var clip in project.Clips)
        {
            if (clip.SourceId == id && !clip.Frozen)
            {
                double at = Math.Max(clip.Start, begin);
                if (at < Math.Min(clip.End, end)) return position + (at - clip.Start) / clip.Speed;
            }
            position += clip.Length;
        }
        return null;
    }
}

internal sealed class CadenceChart : FrameworkElement
{
    readonly CadenceSpan[] spans;
    readonly int fps;
    readonly Action<CadenceSpan> jump;
    readonly int worst;
    int hovered = -1;
    internal CadenceChart(CadenceSpan[] samples, int target, Action<CadenceSpan> seek)
    {
        spans = samples; fps = target; jump = seek;
        int peak = spans.Max(v => v.Loss);
        worst = Array.FindIndex(spans, s => s.Loss == peak);
        Height = 78; Cursor = Cursors.Hand;
        AutomationProperties.SetAutomationId(this, "details.cadence");
        AutomationProperties.SetName(this, Text("录制帧率曲线", "Capture cadence"));
    }

    internal FrameworkElement Panel()
    {
        var hover = DS.Text("", 11.5, DS.PrimaryText, FontWeights.Medium);
        hover.TextWrapping = TextWrapping.Wrap;
        void Display(int index)
        {
            var s = spans[index];
            double rate = fps / (double)(s.End - s.Begin);
            string when = $"{Editor.Timecode(s.Begin / (double)fps)} – {Editor.Timecode(s.End / (double)fps)}";
            hover.Text = when + "   " + Text($"更新 {s.Updates * rate:0.#} · 写入 {s.Submitted * rate:0.#} FPS · 漏采 {s.Missed} · 丢弃 {s.Dropped}",
                $"Updates {s.Updates * rate:0.#} · Sent {s.Submitted * rate:0.#} FPS · Missed {s.Missed} · Dropped {s.Dropped}");
        }
        int IndexAt(double x)
        {
            double tick = x / Math.Max(1, ActualWidth) * spans[^1].End;
            int a = 0, b = spans.Length - 1;
            while (a < b)
            {
                int m = (a + b) / 2;
                if (spans[m].End <= tick) a = m + 1; else b = m;
            }
            return a;
        }
        MouseMove += (_, e) =>
        {
            int next = IndexAt(e.GetPosition(this).X);
            if (next == hovered) return;
            hovered = next; Display(next); InvalidateVisual();
        };
        MouseLeave += (_, _) => { hovered = -1; Display(worst); InvalidateVisual(); };
        MouseLeftButtonUp += (_, e) => { e.Handled = true; jump(spans[IndexAt(e.GetPosition(this).X)]); };
        var legend = new WrapPanel();
        foreach (var (label, ink) in new[] { (Text("画面更新", "Updates"), DS.TealBorder),
                     (Text("提交编码", "Submitted"), DS.AmberBorder), (Text("漏采或丢弃", "Missed or dropped"), DS.DestructiveInk) })
        {
            legend.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(3),
                Background = ink, Margin = new Thickness(0, 0, 5, 0) });
            var text = DS.Text(label, 11, DS.SecondaryText);
            text.Margin = new Thickness(0, 0, 14, 0); legend.Children.Add(text);
        }
        Display(worst);
        var caption = DS.Text(Text("点击图表可定位到时间线。静止画面的低更新率属于正常现象。",
            "Click to locate a range on the timeline. Low update rates are normal for still content."), 11, DS.SecondaryText);
        caption.TextWrapping = TextWrapping.Wrap;
        List<UIElement> content = [legend, this, hover, caption];
        if (spans[worst].Loss > 0)
            content.Add(DS.PillButton(Text("跳到漏采或丢弃最多的时段", "Jump to highest loss"),
                () => jump(spans[worst]), "target", id: "details.worst"));
        return DS.Section(Text($"逐秒帧率 · 目标 {fps} FPS", $"Capture cadence · {fps} FPS target"), content.ToArray());
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;
        drawing.DrawRoundedRectangle(DS.ControlWell, null, new Rect(0, 0, w, h), 5, 5);
        double xScale = w / spans[^1].End;
        var updates = new StreamGeometry(); var sent = new StreamGeometry();
        using (var a = updates.Open())
        using (var b = sent.Open())
        {
            a.BeginFigure(new(0, h - 5), false, false); b.BeginFigure(new(0, h - 5), false, false);
            int ticks = 0, changes = 0, accepted = 0, losses = 0;
            double left = 0;
            for (int i = 0; i < spans.Length; ++i)
            {
                var s = spans[i];
                ticks += s.End - s.Begin; changes += s.Updates; accepted += s.Submitted; losses += s.Loss;
                double x = s.End * xScale;
                if (x < left + 1 && i < spans.Length - 1) continue;
                double Y(int count) => h - 5 - count * (h - 10) / ticks;
                a.LineTo(new(left, Y(changes)), true, false); a.LineTo(new(x, Y(changes)), true, false);
                b.LineTo(new(left, Y(accepted)), true, false); b.LineTo(new(x, Y(accepted)), true, false);
                if (losses > 0) drawing.DrawRectangle(DS.DestructiveInk, null, new Rect(left, h - 4, Math.Max(x - left, 1), 3));
                ticks = changes = accepted = losses = 0; left = x;
            }
        }
        drawing.DrawGeometry(null, new Pen(DS.TealBorder, 2.8), updates);
        drawing.DrawGeometry(null, new Pen(DS.AmberBorder, 1.4), sent);
        if (hovered >= 0)
            drawing.DrawRectangle(DS.PrimaryText, null, new Rect(spans[hovered].Begin * xScale, 0, 1, h));
    }
}
