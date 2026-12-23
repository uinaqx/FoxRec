using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    static (string Id, string Name, ColorGrade Value)[] ColorPresets() =>
    [
        ("original", Text("原色", "Original"), ColorGrade.Neutral),
        ("crisp", Text("清晰", "Crisp"), ColorGrade.Crisp),
        ("soft", Text("柔和", "Soft"), ColorGrade.Soft),
        ("warm", Text("暖调", "Warm"), ColorGrade.Warm),
        ("cool", Text("冷调", "Cool"), ColorGrade.Cool),
        ("mono", Text("黑白", "Mono"), ColorGrade.Mono)
    ];

    static string GradeName(ColorGrade? grade)
    {
        if (grade?.Enabled == false) return Text("原色对比", "Original view");
        foreach (var preset in ColorPresets()) if (preset.Value == (grade ?? ColorGrade.Neutral)) return preset.Name;
        return Text("自定义", "Custom");
    }

    FrameworkElement GradePanel(ColorGrade? current, Action<ColorGrade?> assign)
    {
        var value = current ?? ColorGrade.Neutral;
        var panel = new StackPanel();
        void Set(ColorGrade next, bool preview = false)
        {
            void Apply() => assign(next == ColorGrade.Neutral ? null : next);
            if (preview) PreviewScene(Apply); else CommitScene(Apply, rebuildInspector: true);
        }
        var picker = new UniformGrid { Columns = 3, Margin = new Thickness(-2, 0, -2, 0) };
        foreach (var preset in ColorPresets())
        {
            bool chosen = preset.Value == value;
            var badge = new Border { Background = chosen ? DS.Accent : DS.ControlWell, CornerRadius = new CornerRadius(7),
                Padding = new Thickness(4), Height = 30,
                Child = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = DS.Text(preset.Name, 12,
                    chosen ? DS.OnAccent : DS.PrimaryText, FontWeights.Medium) } };
            var b = SwiftViews.Hit(preset.Name, "color." + preset.Id, badge, _ => Set(preset.Value));
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Margin = new Thickness(2);
            picker.Children.Add(b);
        }
        panel.Children.Add(picker);
        if (current != null)
        {
            var compare = DS.PillButton(value.Enabled ? Text("查看原色", "Show original") : Text("恢复调色", "Show adjustments"),
                () => Set(value with { Enabled = !value.Enabled }), "eye", id: "color.compare");
            compare.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(compare);
        }
        FrameworkElement Level(string name, double n, bool ratio, Func<double, ColorGrade> update)
        {
            ColorGrade Next(double x) => update(x) with { Enabled = true };
            return DS.BarSlider(name, n, ratio ? 0 : -1, ratio ? 2 : 1, .01,
                x => ratio ? $"{x * 100:0}%" : $"{x * 100:+0;-0;0}", v => Set(Next(v)), onPreview: v => Set(Next(v), true));
        }
        var controls = DS.Section(null, [
            Level(Text("亮度", "Brightness"), value.Brightness, false, x => value with { Brightness = x }),
            Level(Text("对比度", "Contrast"), value.Contrast, true, x => value with { Contrast = x }),
            Level(Text("饱和度", "Saturation"), value.Saturation, true, x => value with { Saturation = x }),
            Level(Text("色温", "Warmth"), value.Warmth, false, x => value with { Warmth = x }),
            Level(Text("色调", "Tint"), value.Tint, false, x => value with { Tint = x })
        ]);
        controls.Margin = new Thickness(0, 9, 0, 0); panel.Children.Add(controls);
        return panel;
    }
}
