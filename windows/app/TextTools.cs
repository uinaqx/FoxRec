using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    static readonly Lazy<string[]> FontFamilies = new(() => Fonts.SystemFontFamilies.Select(f => f.Source)
        .Where(f => !string.IsNullOrWhiteSpace(f) && !f.StartsWith('@')).Distinct().OrderBy(f => f).ToArray());

    FrameworkElement FontButton(string design, string? family, Action<string,string?> apply)
    {
        (string Id, string Title)[] designs = [("bundled", Text("阿里巴巴普惠体", "Alibaba PuHuiTi")), ("system", Text("系统默认", "System")),
            ("rounded", Text("圆体", "Rounded")), ("serif", Text("衬线", "Serif")), ("mono", Text("等宽", "Monospaced"))];
        string current = family ?? designs.FirstOrDefault(d => d.Id == design).Title ?? "Segoe UI";
        return DS.PillButton(current, () =>
        {
            var root = new StackPanel { Margin = new Thickness(18) };
            var picker = Dialog(this, Text("选择字体", "Choose a font"), root, 370);
            var search = Input("", Text("搜索系统字体", "Find installed fonts"));
            var matches = new ListBox { Height = Math.Min(290, SystemParameters.WorkArea.Height * .45),
                Margin = new Thickness(0,10,0,12), DisplayMemberPath = "Title", Foreground = DS.PrimaryText,
                Background = DS.PanelRaised, BorderBrush = DS.Hairline };
            var choices = designs.Select(d => new { d.Title, d.Id, Family = (string?)null })
                .Concat(FontFamilies.Value.Select(f => new { Title = f, Id = "system", Family = (string?)f })).ToList();
            matches.ItemsSource = choices;
            matches.SelectedIndex = choices.FindIndex(c => c.Title == current);
            root.Children.Add(DS.Text(Text("搜索系统字体", "Find installed fonts"), 12, DS.SecondaryText));
            root.Children.Add(search); root.Children.Add(matches);
            root.Children.Add(DS.InfoNote("pencil", Text("缺少中文字符时使用随包字体。", "Missing Chinese glyphs use the bundled font.")));
            void Confirm()
            {
                if (matches.SelectedItem == null) return;
                var item = choices.First(c => ReferenceEquals(c, matches.SelectedItem));
                picker.DialogResult = true;
                apply(item.Id, item.Family);
            }
            root.Children.Add(DS.PillButton(Text("应用字体", "Apply font"), Confirm, "check", "primary"));
            search.TextChanged += (_, _) =>
            {
                matches.ItemsSource = choices.Where(c => c.Title.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();
                matches.SelectedIndex = matches.Items.Count > 0 ? 0 : -1;
            };
            matches.MouseDoubleClick += (_, _) => Confirm();
            picker.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; Confirm(); }
                else if (e.Key == Key.Escape) picker.Close();
            };
            picker.Loaded += (_, _) => { search.Focus(); if (matches.SelectedItem != null) matches.ScrollIntoView(matches.SelectedItem); };
            picker.ShowDialog();
        }, "chevronDown", id: "text.font");
    }

    bool captionStyleOpen;
    FrameworkElement CaptionControls(CaptionAppearance s)
    {
        void Apply(Action change)
        {
            CommitScene(change, true);
            if (sideMode == "captions" && captionStyleOpen) RenderSidePanel();
        }
        FrameworkElement Slider(string name, double value, double min, double max, Action<double> set, double step = .01) =>
            DS.BarSlider(name, value, min, max, step, n => $"{n:P0}", n => Apply(() => set(n)), onPreview: n => PreviewScene(() => set(n)));
        var items = new List<UIElement>
        {
            DS.ToggleRow(Text("显示并导出字幕", "Show and burn in"), s.Visible, on => Apply(() => s.Visible = on)),
            FontButton(s.Font, s.FontFamily, (font, family) => Apply(() => { s.Font = font; s.FontFamily = family; })),
            DS.ToggleRow(Text("粗体", "Bold"), s.Bold, on => Apply(() => s.Bold = on)),
            Slider(Text("大小", "Size"), s.Scale, .3, 2.5, v => s.Scale = v, .05),
            Slider(Text("底色深度", "Backdrop"), s.Backdrop, 0, 1, v => s.Backdrop = v),
            Slider(Text("描边", "Outline"), s.Outline, 0, .18, v => s.Outline = v, .005),
            ColorChoices(Text("文字", "Text"), s.Color, value => Apply(() => s.Color = value)),
            ColorChoices(Text("底色", "Fill"), s.Background, value => Apply(() => s.Background = value), true),
            s.BottomAligned
                ? Slider(Text("离底部", "Bottom margin"), 1 - s.Y, .01, .95, v => s.Y = 1 - v)
                : Slider(Text("垂直位置", "Position"), s.Y, .05, .95, v => s.Y = v),
            DS.Segmented([("none",Text("无","None"),(string?)null), ("fade",Text("淡入","Fade"),(string?)null),
                ("rise",Text("上浮","Rise"),(string?)null), ("pop",Text("弹出","Pop"),(string?)null),
                ("typewriter",Text("打字","Type"),(string?)null)], s.Entrance, value => Apply(() => s.Entrance = value)),
            DS.ToggleRow(Text("每种语言一行", "Fit each language"), s.FitLine, on => Apply(() => s.FitLine = on)),
            DS.ToggleRow(Text("显示第二语言", "Show translation"), s.ShowTranslation, on => Apply(() => s.ShowTranslation = on))
        };
        if (s.ShowTranslation)
        {
            items.Add(Slider(Text("译文大小", "Translation size"), s.TranslationScale, .45, 1.3, v => s.TranslationScale = v, .01));
            items.Add(ColorChoices(Text("译文", "Translation"), s.TranslationColor, value => Apply(() => s.TranslationColor = value)));
        }
        items.Add(DS.PillButton(Text("恢复字幕默认样式", "Reset caption style"), () =>
        {
            if (doc != null) Apply(() => doc.CaptionStyle = CaptionAppearance.Standard() with { Visible = s.Visible });
        }, "refresh"));
        return DS.Section(null, [.. items], false);
    }

    // The text layer and the subtitle track share installed font handling.
    FrameworkElement TitleControls(Layer layer)
    {
        void Apply(Action change) { CommitScene(change, true); DrawLanes(); }
        return DS.Section(null, [
            FontButton(layer.Font, layer.FontFamily, (font,family) => Apply(() => { layer.Font = font; layer.FontFamily = family; })),
            DS.ToggleRow(Text("粗体", "Bold"), layer.Bold, on => Apply(() => layer.Bold = on)),
            DS.Segmented([("left", Text("左对齐", "Left"), (string?)null), ("center", Text("居中", "Center"), (string?)null),
                ("right", Text("右对齐", "Right"), (string?)null)], layer.TextAlign, align => Apply(() => layer.TextAlign = align)),
            DS.BarSlider(Text("描边", "Outline"), layer.Outline, 0, .18, .005, v => $"{v:P1}",
                v => Apply(() => layer.Outline = v), onPreview: v => PreviewScene(() => layer.Outline = v))
        ], false);
    }
}
