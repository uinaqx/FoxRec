using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    static readonly Dictionary<string, BitmapSource> cursorImages = [];
    internal static string CursorLabel(string key) => key switch
    {
        "Recorded" => Text("录制", "Auto"), "Arrow" => Text("黑箭头", "Arrow"), "winArrow" => Text("白箭头", "Light"),
        "hand" => Text("指向", "Point"), "open" => Text("张手", "Open"), "grab" => Text("抓取", "Grab"),
        "text" => Text("文本", "Text"), "cross" => Text("十字", "Cross"), "no" => Text("禁止", "No"),
        "Dot" => Text("触点", "Touch"), "move" => Text("移动", "Move"), "Hidden" => Text("隐藏", "Hide"), _ => key
    };
    static BitmapSource CursorThumbnail(string key)
    {
        if (cursorImages.TryGetValue(key, out var hit)) return hit;
        using var bitmap = new SKBitmap(88, 68, SKColorType.Bgra8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.Transparent);
        using (var canvas = new SKCanvas(bitmap))
        {
            var (x, y) = key switch { "Arrow" or "winArrow" => (26, 9), "hand" => (38, 11), _ => (44, 34) };
            Composer.DrawCursor(canvas, x, y, 48, key, 0, 0);
        }
        var source = BitmapSource.Create(bitmap.Width, bitmap.Height, 96, 96, PixelFormats.Pbgra32, null,
            bitmap.GetPixels(), bitmap.ByteCount, bitmap.RowBytes);
        source.Freeze(); return cursorImages[key] = source;
    }

    FrameworkElement CursorChoices(Scene s)
    {
        var grid = new UniformGrid { Columns = 4 };
        foreach (string key in new[] { "Recorded", "Arrow", "winArrow", "Dot", "hand", "open", "grab", "move", "text", "cross", "no", "Hidden" })
        {
            bool active = s.Cursor == key;
            string title = CursorLabel(key);
            var column = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            FrameworkElement icon = key is "Recorded" or "Hidden" ? views.Icon(key == "Recorded" ? "cursorMotion" : "eyeOff", 17, DS.PrimaryText) :
                new Image { Source = CursorThumbnail(key), Width = 33, Height = 26, Stretch = Stretch.Uniform };
            column.Children.Add(new Border { Height = 30, Child = icon });
            var label = DS.Text(title, 10.5, active ? DS.PrimaryText : DS.SecondaryText, FontWeights.Medium);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(label);
            var tile = new Border { Child = column, CornerRadius = new CornerRadius(8), Height = 53,
                Background = active ? DS.PanelRaised : DS.ControlWell, BorderThickness = new Thickness(1.2),
                BorderBrush = active ? DS.Highlight : Brushes.Transparent };
            var button = SwiftViews.Hit(title, "pointer." + key, tile, _ => CommitScene(() => s.Cursor = key, true));
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(2);
            grid.Children.Add(button);
        }
        return grid;
    }

    FrameworkElement PointerRhythm(Scene s)
    {
        var controls = new List<UIElement>
        {
            DS.Segmented([("smooth", Text("平滑", "Smooth"), (string?)null), ("medium", Text("适中", "Mid"), (string?)null),
                ("rapid", Text("快速", "Fast"), (string?)null), ("none", Text("无", "Off"), (string?)null)], s.CursorMotion,
                style => CommitScene(() => s.CursorMotion = style, true))
        };
        if (s.CursorMotion != "none")
        {
            controls.Add(DS.BarSlider(Text("摆动强度", "Swing"), s.CursorTilt, 0, 4, .1, n => n < 2 ? Text("关闭", "Off") : $"{n:0.#}×",
                n => CommitScene(() => s.CursorTilt = n < 2 ? 0 : n), onPreview: n => PreviewScene(() => s.CursorTilt = n < 2 ? 0 : n)));
        }
        if (s.CursorMotion == "smooth")
        {
            controls.Add(DS.Disclosure(Text("弹簧参数", "Spring"), "", () => DS.Section(null, [
                DS.BarSlider(Text("质量", "Mass"), s.CursorMass, 1, 8, .1, v => $"{v:0.0}", v => CommitScene(() => s.CursorMass = v)),
                DS.BarSlider(Text("刚度", "Stiffness"), s.CursorStiffness, 75, 1100, 5, v => $"{v:0}", v => CommitScene(() => s.CursorStiffness = v)),
                DS.BarSlider(Text("阻尼", "Damping"), s.CursorDamping, 10, 140, 1, v => $"{v:0}", v => CommitScene(() => s.CursorDamping = v)),
                DS.PillButton(Text("还原参数", "Reset spring"), () => CommitScene(() =>
                { s.CursorMass = 2.8; s.CursorStiffness = 450; s.CursorDamping = 66; s.CursorTilt = 2; }, true), "refresh")
            ], false)));
        }
        return DS.Section(Text("光标运动", "Pointer motion"), controls.ToArray());
    }
}
