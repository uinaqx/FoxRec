using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    bool showOpeningNumbers, showOpeningOrder;
    static string OpeningLabel(string key) => key switch
    {
        "screen" => Text("屏幕", "Screen"), "camera" => Text("摄像头", "Camera"), _ => Text("贴图", "Stickers")
    };

    void OpeningControls(Project project)
    {
        var style = project.OpeningStyle();
        void Set(OpeningSequence value) => CommitScene(() => project.Opening = value.Normalize(), true);
        var enabled = DS.ToggleRow(Text("启用开场", "Enable opening"), style.Enabled, value => Set(style with { Enabled = value }));
        inspector.Children.Add(DS.Section(null, [enabled]));
        if (!style.Enabled)
        {
            inspector.Children.Add(DS.InfoNote("opening", Text("为屏幕、摄像头和首帧贴图安排入场顺序。开场沿用成片时间，不改变剪辑长度。",
                "Sequence the screen, camera and first-frame stickers. The opening uses the existing timeline.")));
            return;
        }
        inspector.Children.Add(DS.Section(Text("方式", "Style"), [
            DS.Segmented([("converge", Text("聚拢", "Gather"), "arrowDownRight"), ("sideSlide", Text("侧滑", "Slide"), "swap"),
                ("light3D", Text("轻 3D", "Light 3D"), "cube")], style.Preset, value => Set(style with { Preset = value }), true)
        ], false));
        inspector.Children.Add(DS.Section(Text("节奏", "Easing"), [
            DS.Segmented([("smooth", Text("平滑", "Smooth"), (string?)null), ("swift", Text("利落", "Swift"), (string?)null),
                ("gentle", Text("轻柔", "Gentle"), (string?)null)], style.Curve, value => Set(style with { Curve = value }), true)
        ], false));
        string[] members = style.Participants(project);
        var graph = new Canvas { Background = DS.CardFill, Height = 27 + 33 * Math.Max(1, members.Length), ClipToBounds = true, Cursor = Cursors.SizeWE };
        AutomationProperties.SetName(graph, Text("拖动条尾调整总时长，拖动后续元素的条头调整间隔", "Drag ends for duration, later starts for stagger"));
        graph.ToolTip = AutomationProperties.GetName(graph);
        double limit = Math.Clamp(Math.Ceiling(style.Duration * 1.3), 2, 8);
        double Scale() => Math.Max(1, graph.ActualWidth - 70) / limit;
        void Paint(OpeningSequence values)
        {
            if (graph.ActualWidth <= 70) return;
            graph.Children.Clear();
            void Add(FrameworkElement e, double x, double y)
            {
                Canvas.SetLeft(e, x); Canvas.SetTop(e, y); e.IsHitTestVisible = false; graph.Children.Add(e);
            }
            for (int tick = 0; tick <= limit; tick += limit > 5 ? 2 : 1)
            {
                double at = 55 + tick * Scale();
                Add(new Border { Width = 1, Height = graph.Height - 24, Background = DS.Hairline }, at, 18);
                Add(DS.Text($"{tick}s", 10, DS.TertiaryText), at - 4, 3);
            }
            if (members.Length == 0) Add(DS.Text(Text("无参与元素", "No active elements"), 11, DS.SecondaryText), 12, 25);
            for (int i = 0; i < members.Length; i++)
            {
                (var a, var b) = values.Window(i, members.Length);
                double top = 23 + 33 * i, width = Math.Max(8, (b - a) * Scale());
                var color = members[i] switch { "screen" => "#256F68", "camera" => "#73509C", _ => "#A05B35" };
                Add(DS.Text(OpeningLabel(members[i]), 11, DS.SecondaryText), 7, top + 5);
                var item = new Border { Background = SwiftViews.ColorBrush(color), Height = 24, Width = width, CornerRadius = new CornerRadius(6) };
                item.Child = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = DS.Text($"{a:0.##}–{b:0.##}s", 10.5, Brushes.White), Margin = new Thickness(6,0,6,0) };
                Add(item, 55 + a * Scale(), top);
            }
        }
        graph.SizeChanged += (_, _) => Paint(project.OpeningStyle());
        int row = -1;
        double down = 0;
        bool start = false, changed = false;
        graph.MouseLeftButtonDown += (_, e) =>
        {
            var point = e.GetPosition(graph);
            int at = (int)Math.Floor((point.Y - 23) / 33);
            if (at < 0 || at >= members.Length || point.X < 49) return;
            var (a,b) = style.Window(at, members.Length);
            row = at; down = point.X; start = row > 0 && point.X < 55 + (a + b) / 2 * Scale();
            changed = false;
            graph.CaptureMouse(); e.Handled = true;
        };
        graph.MouseMove += (_, e) =>
        {
            if (!graph.IsMouseCaptured || row < 0) return;
            double delta = (e.GetPosition(graph).X - down) / Scale();
            var next = (start ? style with { Stagger = Math.Round(style.Stagger + delta / row, 2) }
                : style with { Duration = Math.Round(style.Duration + delta, 2) }).Normalize();
            changed = true;
            PreviewScene(() => project.Opening = next);
            Paint(next);
            ShowToast(start ? $"{Text("间隔", "Gap")}  {next.Stagger:0.##} s" : $"{Text("总时长", "Duration")}  {next.Duration:0.##} s");
        };
        graph.MouseLeftButtonUp += (_, _) => { if (graph.IsMouseCaptured) graph.ReleaseMouseCapture(); };
        graph.LostMouseCapture += (_, _) =>
        {
            row = -1;
            if (changed && pendingUndo != null) CommitScene(() => { }, true);
            changed = false;
        };
        inspector.Children.Add(DS.Section(Text("时序", "Timing"), [graph], false));
        inspector.Children.Add(DS.Disclosure(Text("数值", "Values"), $"{style.Duration:0.##} s  ·  {style.Stagger:0.##} s", () =>
        {
            void Live(OpeningSequence next)
            {
                var normalized = next.Normalize();
                PreviewScene(() => project.Opening = normalized);
                Paint(normalized);
            }
            var items = new List<UIElement>
            {
                DS.BarSlider(Text("总时长", "Duration"), style.Duration, .4, 8, .05, n => $"{n:0.##} s",
                    n => Set(style with { Duration = n }), onPreview: n => Live(style with { Duration = n }))
            };
            if (style.Included.Length > 1)
                items.Add(DS.BarSlider(Text("元素间隔", "Stagger"), style.Stagger, 0, style.MaxGap(style.Included.Length), .01,
                    n => $"{n:0.##} s", n => Set(style with { Stagger = n }), onPreview: n => Live(style with { Stagger = n })));
            return DS.Section(null, [..items], false);
        }, showOpeningNumbers, value => showOpeningNumbers = value));
        inspector.Children.Add(DS.Disclosure(Text("元素与顺序", "Elements and order"), string.Join("  ›  ", members.Select(OpeningLabel)), () =>
        {
            var rows = new StackPanel();
            foreach (string key in style.Order)
            {
                int i = Array.IndexOf(style.Order, key);
                var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                foreach (int delta in new[] { 1, -1 })
                {
                    int at = i + delta;
                    var button = SwiftViews.Hit((delta > 0 ? Text("下移", "Move down") : Text("上移", "Move up")) + " " + OpeningLabel(key),
                        $"opening.order.{key}.{delta}", DS.Text(delta < 0 ? "↑" : "↓", 16, DS.PrimaryText), _ =>
                        {
                            var values = style.Order.ToArray();
                            (values[i], values[at]) = (values[at], values[i]);
                            Set(style with { Order = values });
                        });
                    button.IsEnabled = at >= 0 && at < style.Order.Length;
                    button.Width = 28; button.Height = 28;
                    DockPanel.SetDock(button, Dock.Right); line.Children.Add(button);
                }
                line.Children.Add(DS.ToggleRow(OpeningLabel(key), style.Included.Contains(key), value =>
                    Set(style with { Included = value ? [..style.Included, key] : style.Included.Where(v => v != key).ToArray() })));
                rows.Children.Add(line);
            }
            return rows;
        }, showOpeningOrder, value => showOpeningOrder = value));
        inspector.Children.Add(DS.PillButton(Text("预览开场", "Preview opening"), () =>
        {
            PausePlayer(false); SetTime(0, true); Play();
        }, "play", id: "opening.preview"));
    }
}
