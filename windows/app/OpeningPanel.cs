using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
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
        void Finish(OpeningSequence values, string? focus)
        {
            if (doc != project || operation != null) return;
            Set(values);
            if (focus == null) return;
            inspector.UpdateLayout();
            RecorderIsland.FindButton(inspector, focus)?.Focus();
        }
        var graph = new OpeningTimeline(style, members, OpeningLabel,
            next => PreviewScene(() => project.Opening = next), Finish, ShowToast);
        inspector.Children.Add(DS.Section(Text("时序", "Timing"), [graph], false));
        inspector.Children.Add(DS.Disclosure(Text("数值", "Values"), $"{style.Duration:0.##} s  ·  {style.Stagger:0.##} s", () =>
        {
            void Live(OpeningSequence next)
            {
                var normalized = next.Normalize();
                PreviewScene(() => project.Opening = normalized);
                graph.Paint(normalized);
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
