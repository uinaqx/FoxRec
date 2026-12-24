// Timing and input behavior adapted from DogSC EditorOpeningTiming /
// EditorOpeningTimeline (MIT). All elements share one opening schedule.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed class OpeningTimeline : Canvas
{
    const double Start = 81, RowHeight = 40, Inset = 3;
    readonly string[] members;
    readonly Action<OpeningSequence> preview;
    readonly Action<OpeningSequence, string?> commit;
    readonly Action<string> hint;
    readonly Canvas ticks = new() { IsHitTestVisible = false };
    readonly List<(Border Track, Button Bar, TextBlock Time, Border Grip)> rows = [];
    OpeningSequence value;
    int active = -1;
    bool adjustGap, changed;
    double previousX, secondsPerPoint, initialDomain;
    double Domain => Math.Max(1, Math.Max(initialDomain, value.Duration));
    double Travel => Math.Max(1, ActualWidth - Start - Inset);

    internal OpeningTimeline(OpeningSequence initial, string[] keys, Func<string,string> label,
        Action<OpeningSequence> live, Action<OpeningSequence, string?> apply, Action<string> showHint)
    {
        value = initial; members = keys; preview = live; commit = apply; hint = showHint;
        Height = 20 + RowHeight * Math.Max(1, keys.Length);
        ClipToBounds = true;
        AutomationProperties.SetAutomationId(this, "opening.timing");
        Children.Add(ticks);
        if (keys.Length == 0)
            Put(DS.Text(Text("无参与元素", "No active elements"), 11, DS.SecondaryText), 4, 22);
        for (int i = 0; i < keys.Length; ++i) AddRow(i, label(keys[i]));
        SizeChanged += (_, _) => Paint(value);
    }

    void Put(FrameworkElement element, double x, double y)
    {
        SetLeft(element, x); SetTop(element, y); Children.Add(element);
    }

    void AddRow(int index, string label)
    {
        double y = 20 + index * RowHeight;
        var icon = members[index] switch { "screen" => "display", "camera" => "camera", _ => "layers" };
        Put(SwiftViews.Shared.Icon(icon, 14, DS.SecondaryText), 0, y + 10);
        var title = DS.Text(label, 12, DS.SecondaryText);
        Put(new Viewbox { Width = 51, Height = 18, Child = title, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left }, 18, y + 8);
        var track = new Border { Background = DS.ControlWell, CornerRadius = new CornerRadius(15), Height = 30 };
        Put(track, Start - Inset, y + 2);
        var time = DS.Text("", 11, DS.OnAccent, FontWeights.SemiBold);
        var grip = new Border { Width = 2.5, Height = 10, CornerRadius = new CornerRadius(2),
            Background = DS.OnAccent, Opacity = .7, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 7, 0) };
        var face = new Grid();
        face.Children.Add(new Viewbox { Child = time, Margin = new Thickness(10, 0, 20, 0),
            StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left });
        face.Children.Add(grip);
        var capsule = new Border { Background = DS.Accent, CornerRadius = new CornerRadius(12),
            Child = face, Height = 24, Opacity = .92 };
        string help = index == 0
            ? Text("拖动调整总时长", "Drag to change duration")
            : Text("拖动调整间隔，拖动右端调整总时长", "Drag to change stagger or drag the right edge for duration");
        help += Text("。← → 微调，按住 Shift 加大步长。", ". Use ← → to adjust. Hold Shift for larger steps.");
        var bar = SwiftViews.Hit(label, "opening.timing." + members[index], capsule, _ => Step(index, 1, false));
        bar.Height = 24; bar.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        bar.Cursor = index == 0 ? Cursors.SizeWE : Cursors.Hand;
        AutomationProperties.SetHelpText(bar, help);
        bar.GotKeyboardFocus += (_, _) => { capsule.BorderBrush = DS.Highlight; capsule.BorderThickness = new Thickness(2); };
        bar.LostKeyboardFocus += (_, _) => capsule.BorderThickness = new Thickness(0);
        bar.MouseEnter += (_, _) => capsule.Opacity = 1;
        bar.MouseLeave += (_, _) => capsule.Opacity = .92;
        bar.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (active >= 0) return;
            e.Handled = true;
            bar.Focus();
            if (!bar.CaptureMouse()) return;
            active = index;
            previousX = e.GetPosition(this).X;
            adjustGap = AdjustsGap(index, e.GetPosition(bar).X, bar.ActualWidth);
            initialDomain = Domain;
            secondsPerPoint = initialDomain / Travel;
            changed = false;
        };
        bar.MouseMove += (_, e) =>
        {
            if (active == index && bar.IsMouseCaptured) Drag(e.GetPosition(this).X);
            else if (active < 0) bar.Cursor = AdjustsGap(index, e.GetPosition(bar).X, bar.ActualWidth) ? Cursors.Hand : Cursors.SizeWE;
        };
        bar.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (active != index || !bar.IsMouseCaptured) return;
            e.Handled = true;
            Drag(e.GetPosition(this).X);
            bar.ReleaseMouseCapture();
        };
        bar.LostMouseCapture += (_, _) =>
        {
            if (active != index) return;
            active = -1;
            initialDomain = 0;
            if (changed) commit(value, null);
            changed = false;
        };
        bar.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right)) return;
            e.Handled = true;
            Step(index, e.Key == Key.Left ? -1 : 1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        };
        Put(bar, Start, y + 5);
        rows.Add((track, bar, time, grip));
    }

    internal static bool AdjustsGap(int row, double x, double width) => row > 0 && x < width - 16;

    internal static OpeningSequence Adjust(OpeningSequence style, int row, bool gap, double delta)
    {
        if (!double.IsFinite(delta)) return style;
        return (gap ? style with { Stagger = style.Stagger + delta / Math.Max(row, 1) }
            : style with { Duration = style.Duration + delta }).Normalize();
    }

    internal static OpeningSequence Nudge(OpeningSequence style, int index, int direction, bool coarse)
    {
        double step = index == 0 ? (coarse ? .5 : .1) : (coarse ? .2 : .05);
        return Adjust(style, 1, index != 0, direction * step);
    }

    void Step(int index, int direction, bool coarse)
    {
        if (active >= 0) return;
        var next = Nudge(value, index, direction, coarse);
        if (next.Duration != value.Duration || next.Stagger != value.Stagger)
            commit(next, "opening.timing." + members[index]);
    }

    void Drag(double x)
    {
        if (active < 0 || !double.IsFinite(x) || x == previousX) return;
        // Keep the input scale fixed while the display range grows. Using
        // incremental deltas also allows instant reversal at either limit.
        var next = Adjust(value, active, adjustGap, (x - previousX) * secondsPerPoint);
        previousX = x;
        if (next.Duration == value.Duration && next.Stagger == value.Stagger) return;
        changed = true;
        preview(next);
        Paint(next);
        hint(adjustGap ? $"{Text("间隔", "Stagger")}  {next.Stagger:0.##} s" :
            $"{Text("总时长", "Duration")}  {next.Duration:0.##} s");
    }

    public void Paint(OpeningSequence style)
    {
        value = style;
        if (ActualWidth <= Start) return;
        double scale = Travel / Domain;
        ticks.Children.Clear();
        for (int tick = 0; tick <= Domain + .001; tick += Domain > 4 ? 2 : 1)
        {
            var title = DS.Text($"{tick}s", 10, DS.TertiaryText);
            SetLeft(title, Math.Min(ActualWidth - 13, Start + tick * scale - 5));
            ticks.Children.Add(title);
        }
        for (int i = 0; i < rows.Count; ++i)
        {
            var (track, bar, time, grip) = rows[i];
            var (a, b) = value.Window(i, rows.Count);
            track.Width = Travel + Inset * 2;
            SetLeft(bar, Start + a * scale);
            bar.Width = Math.Max(1, (b - a) * scale);
            time.Text = $"{a:0.##}–{b:0.##}s";
            time.Visibility = bar.Width > 84 ? Visibility.Visible : Visibility.Collapsed;
            grip.Visibility = bar.Width >= 18 ? Visibility.Visible : Visibility.Collapsed;
            bar.ToolTip = $"{time.Text}   {AutomationProperties.GetHelpText(bar)}";
            AutomationProperties.SetItemStatus(bar, time.Text);
        }
    }
}
