using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static DogSC.L;

namespace DogSC;

internal sealed partial class AreaSelection
{
    readonly TextBox widthInput = DimensionField("width", Text("录制区域宽度（像素）", "Recording width in pixels"));
    readonly TextBox heightInput = DimensionField("height", Text("录制区域高度（像素）", "Recording height in pixels"));
    readonly Border[] aspectButtons = new Border[5];
    readonly Border linkState = new() { CornerRadius = new CornerRadius(7), Padding = new Thickness(6) };
    int presetIndex;
    bool changingDimensions, pendingDimensions;
    double lockedAspect;

    static TextBox DimensionField(string id, string name)
    {
        var input = new TextBox
        {
            Width = 62, Height = 30, Padding = new Thickness(2), FontSize = 13, FontWeight = FontWeights.SemiBold,
            VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
            Foreground = Brushes.White, CaretBrush = Brushes.White, Cursor = Cursors.IBeam,
            Background = SwiftViews.ColorBrush("#FF424244"), BorderThickness = new Thickness(0),
            MaxLength = 5, ToolTip = name
        };
        AutomationProperties.SetAutomationId(input, "area." + id);
        AutomationProperties.SetName(input, name);
        input.GotKeyboardFocus += (_, _) => input.SelectAll();
        return input;
    }

    Border BuildControls()
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        (string Name, double Ratio)[] presets =
        [
            (Text("自由", "Free"), 0), ("16:9", 16d / 9), ("4:3", 4d / 3), ("1:1", 1), ("9:16", 9d / 16)
        ];
        for (int i = 0; i < presets.Length; ++i)
        {
            int index = i;
            var (name, ratio) = presets[i];
            var glyph = new Rectangle
            {
                Width = Math.Min(20, (ratio > 0 ? ratio : 1.3) * 14), Height = Math.Min(14, 20 / (ratio > 0 ? ratio : 1.3)),
                RadiusX = 2, RadiusY = 2, StrokeThickness = 1.2, Stroke = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            if (i == 0) glyph.StrokeDashArray = new DoubleCollection([2, 2]);
            var stack = new StackPanel();
            stack.Children.Add(new Border { Child = glyph, Height = 16 });
            var title = DS.Text(name, 10.5, Brushes.White);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(title);
            var badge = aspectButtons[i] = new Border { Child = stack, Width = 46, Padding = new Thickness(0, 4, 0, 3), CornerRadius = new CornerRadius(8) };
            header.Children.Add(SwiftViews.Hit(name, "area.preset." + i, badge, _ =>
            {
                lockedAspect = ratio; presetIndex = index;
                if (ratio > 0) box = AreaGeometry.Preset(valid ? box : default, maxW, maxH, ratio);
                surface.Focus(); Draw();
            }));
        }
        header.Children.Add(new Border { Width = 1, Height = 24, Margin = new Thickness(8, 0, 10, 0), Background = SwiftViews.ColorBrush("#50FFFFFF") });
        header.Children.Add(widthInput);
        var toggle = SwiftViews.Hit(Text("锁定宽高比例", "Lock aspect ratio"), "area.lock", linkState, _ =>
        {
            if (lockedAspect > 0) { lockedAspect = 0; presetIndex = 0; }
            else if (Read(widthInput, maxW, out int w) && Read(heightInput, maxH, out int h)) lockedAspect = w / (double)h;
            else { DimensionWarning(); return; }
            UpdateLink();
        });
        toggle.Margin = new Thickness(4, 0, 4, 0);
        header.Children.Add(toggle);
        header.Children.Add(heightInput);
        widthInput.TextChanged += (_, _) => EditDimension(widthInput, heightInput, true);
        heightInput.TextChanged += (_, _) => EditDimension(heightInput, widthInput, false);
        var apply = DS.PillButton(Text("应用", "Apply"), () => { if (ApplyDimensions()) surface.Focus(); }, id: "area.apply");
        apply.Margin = new Thickness(8, 0, 6, 0);
        header.Children.Add(apply);
        header.Children.Add(DS.PillButton(Text("取消", "Cancel"), Close, id: "area.cancel"));
        var record = DS.PillButton(Text("开始录制", "Record"), Confirm, "record", variant: "export", id: "area.confirm");
        record.Margin = new Thickness(6, 0, 0, 0); header.Children.Add(record);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Margin = new Thickness(4, 4, 4, 0);
        var panel = new StackPanel();
        panel.Children.Add(header); panel.Children.Add(label);
        return new Border
        {
            Background = SwiftViews.ColorBrush("#F5232426"), CornerRadius = new CornerRadius(18),
            Child = new Viewbox { Child = panel, StretchDirection = StretchDirection.DownOnly },
            Padding = new Thickness(10, 7, 10, 8), Cursor = Cursors.Arrow
        };
    }

    static bool Read(TextBox field, int max, out int value) =>
        int.TryParse(field.Text, out value) && value >= 16 && value <= max;
    void DimensionWarning()
    {
        label.Text = Text($"请输入 16 × 16 至 {maxW} × {maxH} 之间的像素尺寸",
            $"Enter a size between 16 × 16 and {maxW} × {maxH} pixels");
        label.Foreground = SwiftViews.ColorBrush("#FFFFA682");
    }
    void EditDimension(TextBox source, TextBox paired, bool byWidth)
    {
        if (changingDimensions) return;
        pendingDimensions = true;
        if (lockedAspect > 0 && Read(source, byWidth ? maxW : maxH, out int value))
        {
            changingDimensions = true;
            paired.Text = ((int)Math.Round(byWidth ? value / lockedAspect : value * lockedAspect) & ~1).ToString();
            changingDimensions = false;
        }
        if (!Read(widthInput, maxW, out int w) || !Read(heightInput, maxH, out int h)) { DimensionWarning(); return; }
        Estimate(w & ~1, h & ~1);
    }

    bool ApplyDimensions()
    {
        if (!Read(widthInput, maxW, out int w) || !Read(heightInput, maxH, out int h))
        { DimensionWarning(); return false; }
        box = AreaGeometry.Center(valid ? box : default, w, h, maxW, maxH);
        Draw();
        return true;
    }
    void Estimate(int w, int h)
    {
        label.Text = $"{CaptureDevices.ScreenLabel(w, h)} px   ·   {fps} FPS   ·   ≈ {CaptureDevices.Estimate(w, h, fps, false, inputs)}";
        label.Foreground = SwiftViews.ColorBrush("#FFD8D8DB");
    }
    void ShowDimensions()
    {
        changingDimensions = true;
        if (valid)
        {
            widthInput.Text = width.ToString();
            heightInput.Text = height.ToString();
            Estimate(width, height);
        }
        else
        {
            widthInput.Text = heightInput.Text = "";
            label.Text = Text($"框选或输入像素尺寸  ·  最大 {maxW} × {maxH}", $"Draw or enter pixel dimensions  ·  Up to {maxW} × {maxH}");
            label.Foreground = SwiftViews.ColorBrush("#FFD8D8DB");
        }
        changingDimensions = pendingDimensions = false;
        UpdateLink();
    }
    void UpdateLink()
    {
        var highlight = SwiftViews.ColorBrush("#38FFFFFF");
        for (int i = 0; i < aspectButtons.Length; i++)
        {
            aspectButtons[i].Background = i == presetIndex ? highlight : Brushes.Transparent;
            if (aspectButtons[i].Parent is Button preset)
                AutomationProperties.SetItemStatus(preset, i == presetIndex ? Text("已选择", "Selected") : "");
        }
        linkState.Background = lockedAspect > 0 ? highlight : Brushes.Transparent;
        linkState.Child = SwiftViews.Shared.Icon("link", 15, lockedAspect > 0 ? Brushes.White : SwiftViews.ColorBrush("#FF9B9BA0"));
        if (linkState.Parent is Button toggle)
            AutomationProperties.SetItemStatus(toggle, lockedAspect > 0 ? Text("已锁定", "Locked") : Text("未锁定", "Unlocked"));
    }
}
