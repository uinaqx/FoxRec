using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    DispatcherTimer? keyInspector;
    void RefreshPoseInspector()
    {
        keyInspector?.Stop();
        if (playing || ActiveLayer is not { Kind: not "audio" }) return;
        keyInspector ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        keyInspector.Tick -= AfterSeek;
        keyInspector.Tick += AfterSeek;
        keyInspector.Start();
        void AfterSeek(object? sender, EventArgs e)
        {
            keyInspector?.Stop();
            if (!playing && !inspector.IsKeyboardFocusWithin && pendingUndo == null && IsVisible && ActiveLayer?.Keys != null)
                Inspect(preserveScroll: true);
        }
    }

    void LayerChanged(Action change, bool rebuild = true)
    {
        CommitScene(change, rebuild); DrawLanes(); QueueStill(true);
    }
    void ToggleKey(Layer l)
    {
        if (l.Frozen || l.Kind == "audio" || seek.Value < l.Start || seek.Value >= l.End) return;
        LayerChanged(() => l.ToggleKey(seek.Value));
    }
    void KeyControls(Layer l)
    {
        if (l.Kind == "audio" || l.Frozen) return;
        double t = seek.Value;
        var times = l.VisibleKeys().ToArray();
        var bar = new DockPanel();
        void Jump(double at)
        {
            JumpTo(Math.Clamp(at, l.Start, Math.Max(l.Start, l.End - .00001)));
            Inspect(preserveScroll: true);
        }
        var prev = Tool("previousFrame", Text("上一个关键帧", "Previous keyframe"), _ => Jump(times.LastOrDefault(a => a < seek.Value - .0001, l.Start)));
        var next = Tool("nextFrame", Text("下一个关键帧", "Next keyframe"), _ => Jump(times.FirstOrDefault(a => a > seek.Value + .0001, l.End - .001)));
        AutomationProperties.SetAutomationId(prev, "layer.key.previous");
        AutomationProperties.SetAutomationId(next, "layer.key.next");
        prev.IsEnabled = times.Any(a => a < t - .0001);
        next.IsEnabled = times.Any(a => a > t + .0001);
        DockPanel.SetDock(next, Dock.Right); bar.Children.Add(next); bar.Children.Add(prev);
        bool keyed = l.IsKey(t);
        var action = DS.PillButton(keyed ? Text("◆ 移除关键帧", "◆ Remove key") : Text("◇ 添加关键帧", "◇ Add key"),
            () => ToggleKey(l), variant: keyed ? "primary" : "quiet", id: "layer.key.toggle");
        action.ToolTip = Text("在播放头位置添加或移除关键帧", "Add or remove a keyframe at the playhead") + " · K";
        action.IsEnabled = t >= l.Start && t < l.End;
        bar.Children.Add(action);
        var controls = new List<UIElement> { bar };
        if (l.Keys is { Length: > 0 })
        {
            controls.Add(DS.Segmented([("linear", Text("线性", "Linear"), (string?)null), ("smooth", Text("平滑", "Ease"), (string?)null),
                ("hold", Text("保持", "Hold"), (string?)null)], l.Interpolation, v => LayerChanged(() => l.Interpolation = v)));
            controls.Add(DS.PillButton(Text($"清除关键帧 · {times.Length}", $"Clear keys · {times.Length}"),
                () => LayerChanged(() => l.ClearKeys(seek.Value)), "refresh", id: "layer.key.clear"));
        }
        inspector.Children.Add(DS.Section(null, controls.ToArray(), false));
    }

    FrameworkElement PositionGrid(Layer layer)
    {
        var value = layer.Pose(seek.Value);
        var dock = new DockPanel();
        var grid = new UniformGrid { Rows = 3, Columns = 3, Width = 66, Height = 66 };
        foreach (var y in new[] { .1, .5, .9 })
        foreach (var x in new[] { .1, .5, .9 })
        {
            bool selected = Math.Abs(x - value.X) < .002 && Math.Abs(y - value.Y) < .002;
            var dot = new Border { Width = selected ? 8 : 5, Height = selected ? 8 : 5, CornerRadius = new CornerRadius(5),
                Background = selected ? DS.PrimaryText : DS.TertiaryText };
            var button = SwiftViews.Hit($"{x:P0} × {y:P0}", $"layer.position.{(int)(x * 10)}.{(int)(y * 10)}",
                new Border { Width = 21, Height = 21, Background = Brushes.Transparent, Child = dot },
                _ => LayerChanged(() => layer.SetPose(layer.Pose(seek.Value) with { X = x, Y = y })));
            grid.Children.Add(button);
        }
        dock.Children.Add(new Border { Child = grid, CornerRadius = new CornerRadius(9), Background = DS.ControlWell });
        var fields = new StackPanel { Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (bool horizontal in new[] { true, false })
        {
            string title = horizontal ? "X" : "Y";
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var label = DS.Text(title, 11, DS.SecondaryText);
            label.Width = 18; row.Children.Add(label);
            var suffix = DS.Text("%", 11, DS.SecondaryText); suffix.Margin = new Thickness(4, 0, 0, 0);
            DockPanel.SetDock(suffix, Dock.Right); row.Children.Add(suffix);
            var box = Input(((horizontal ? value.X : value.Y) * 100).ToString("0.##"), title);
            box.MaxLength = 8; box.TextAlignment = TextAlignment.Right;
            AutomationProperties.SetAutomationId(box, "layer.position." + title);
            void Accept()
            {
                if (ActiveLayer != layer || !box.IsLoaded || !double.TryParse(box.Text, out var n) || !double.IsFinite(n)) return;
                double coord = Math.Clamp(n / 100, 0, 1);
                var now = layer.Pose(seek.Value);
                if (Math.Abs((horizontal ? now.X : now.Y) - coord) < .00005) return;
                LayerChanged(() => layer.SetPose(horizontal ? now with { X = coord } : now with { Y = coord }), false);
            }
            box.LostKeyboardFocus += (_, _) => Accept();
            box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Accept(); Focus(); }
            };
            row.Children.Add(box); fields.Children.Add(row);
        }
        dock.Children.Add(fields);
        return dock;
    }
}
