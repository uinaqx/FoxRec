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
    sealed partial class MotionStudio
    {
        void BuildInspector()
        {
            options.Children.Clear();
            options.Children.Add(DS.InspectorHeader(Text("编辑元素", "Edit element"), $"{elements.Length}"));
            if (Selected is not { } el) return;
            string Label(MotionElement item)
            {
                string name = item.Key == "background" ? Text("背景", "Background") :
                    item.Text is { Length: > 0 } s ? s.ReplaceLineEndings(" ") : item.Name;
                if (name.Length > 22) name = name[..21] + "…";
                return (draft.Get(item.Key).Hidden ? "○  " : "") + name;
            }
            Button menu = null!;
            menu = DS.PillButton(Label(el), () => Menu(menu, elements.Select(a => (Label(a), (Action)(() => Choose(a))))),
                "layers", id: "motion.elements");
            menu.Margin = new Thickness(0, 0, 0, 10); options.Children.Add(menu);
            var current = Current;
            bool background = el.Key == "background";

            FrameworkElement Number(string title, double value, double min, double max, double step, Func<double, string> format,
                Func<MotionEdit, double, MotionEdit> set)
            {
                object? gesture = null;
                return DS.BarSlider(title, value, min, max, step, format,
                    v => { Edit(e => set(e, v), group: gesture); gesture = null; },
                    onPreview: v => Edit(e => set(e, v), group: gesture ??= new object()));
            }

            FrameworkElement Swatches(string title, string? value, Func<MotionEdit, string, MotionEdit> select)
            {
                var row = new StackPanel();
                row.Children.Add(ColorChoices(title, value ?? "", s => Edit(e => select(e, s), true)));
                var input = Input(value ?? "", title + " · #RRGGBB");
                input.Margin = new Thickness(0, 5, 0, 0); input.MaxLength = 9;
                input.TextChanged += (_, _) =>
                {
                    string hex = input.Text.Trim();
                    if (hex.Length is not (7 or 9) || hex[0] != '#' || !hex.Skip(1).All(Uri.IsHexDigit)) return;
                    Edit(e => select(e, hex.ToUpperInvariant()), group: input);
                };
                row.Children.Add(input);
                return row;
            }

            if (el.Text != null)
            {
                var input = Input(current.Text ?? el.Text, Text("文字", "Text"), true);
                input.MinHeight = 50; input.MaxLength = 4000;
                AutomationProperties.SetAutomationId(input, "motion.text");
                input.TextChanged += (_, _) => Edit(e => e with { Text = input.Text }, group: input);
                var fonts = new DockPanel();
                var bold = DS.PillButton("B", ToggleBold, variant: el.Bold ? "primary" : "quiet");
                bold.Margin = new Thickness(5, 0, 0, 0); bold.ToolTip = Text("粗体", "Bold");
                DockPanel.SetDock(bold, Dock.Right); fonts.Children.Add(bold);
                Button font = null!;
                font = DS.PillButton(current.FontFamily ?? Text("模板字体", "Template font"), () => FontMenu(font), "chevronDown");
                fonts.Children.Add(font);
                options.Children.Add(DS.Section(Text("文字", "Text"), [input, fonts,
                    Swatches(Text("字色", "Ink"), current.Color ?? el.Color, (e, color) => e with { Color = color })]));
            }
            var props = new List<UIElement>();
            if (!background)
            {
                props.Add(Number(Text("大小", "Scale"), current.Scale, .05, 5, .01, v => $"{v:P0}", (e, v) => e with { Scale = v }));
                props.Add(Number(Text("旋转", "Rotation"), current.Rotation, -180, 180, 1, v => $"{v:0}°", (e, v) => e with { Rotation = v }));
            }
            props.Add(Number(Text("不透明度", "Opacity"), current.Opacity, 0, 1, .01, v => $"{v:P0}", (e, v) => e with { Opacity = v }));
            props.Add(DS.ToggleRow(Text("隐藏", "Hide"), current.Hidden, value => Edit(e => e with { Hidden = value }, true)));
            options.Children.Add(DS.Section(Text("外观", "Appearance"), props.ToArray()));

            if (!background)
            {
                options.Children.Add(DS.Section(Text("位置偏移", "Position offset"), [
                    Number("X", current.Dx, -1280, 1280, 1, v => $"{v:0} px", (e, v) => e with { Dx = v }),
                    Number("Y", current.Dy, -720, 720, 1, v => $"{v:0} px", (e, v) => e with { Dy = v })
                ]));
            }
            var box = new List<UIElement>
            {
                Swatches(Text("填充", "Fill"), current.Fill ?? el.Fill, (e, color) => e with { Fill = color }),
                DS.PillButton(Text("替换图片…", "Replace image…"), ReplacePicture, "photoAdd")
            };
            if (Current.ImageId != null) box.Add(DS.PillButton(Text("移除替换图片", "Remove replacement"), () => Edit(e => e with { ImageId = null }, true)));
            if (!background)
            {
                box.Add(Number(Text("圆角", "Corners"), current.Radius ?? 0, 0, 360, 1, v => $"{v:0} px", (e, v) => e with { Radius = v }));
                box.Add(Number(Text("描边", "Stroke"), current.StrokeWidth ?? 0, 0, 64, 1, v => $"{v:0} px", (e, v) => e with { StrokeWidth = v }));
                box.Add(Swatches(Text("边色", "Line"), current.StrokeColor, (e, color) => e with { StrokeColor = color }));
            }
            options.Children.Add(DS.Section(Text("图形", "Shape"), box.ToArray()));
            if (multiple) options.Children.Add(DS.Section(Text("应用范围", "Scope"), [
                DS.ToggleRow(Text("同步全部副本", "All uses of this graphic"), applyAll, value => applyAll = value)
            ]));
            options.Children.Add(DS.PillButton(Text("还原此元素", "Reset this element"), () => Edit(_ => new(), true), "refresh", id: "motion.reset"));
            options.Children.Add(DS.PillButton(Text("还原全部元素", "Reset all elements"), () =>
            {
                if (draft.Change(null, new())) { reselect = true; Request(); }
            }, id: "motion.reset.all"));
        }
    }
}
