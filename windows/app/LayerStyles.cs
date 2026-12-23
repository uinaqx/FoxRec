using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    void SwitchMaskSpace(Layer layer, bool source)
    {
        if (doc == null || layer.SourceAttached == source || !layer.IsMask) return;
        using var composer = new Composer(doc);
        var (w, h) = doc.Size(1080);
        LayerKey Map(LayerKey key, double t)
        {
            var projection = composer.ScreenMatrix(Math.Clamp(t, 0, doc.Length), w, h);
            float width = (float)key.Size, height = (float)key.Height;
            var rect = SKRect.Create(Math.Clamp((float)key.X - width / 2, 0, Math.Max(0, 1 - width)),
                Math.Clamp((float)key.Y - height / 2, 0, Math.Max(0, 1 - height)), width, height);
            if (source)
            {
                if (!projection.TryInvert(out var inverse)) return key;
                rect = inverse.MapRect(SKRect.Create(rect.Left * w, rect.Top * h, rect.Width * w, rect.Height * h));
            }
            else
            {
                rect = projection.MapRect(rect);
                rect = SKRect.Create(rect.Left / w, rect.Top / h, rect.Width / w, rect.Height / h);
            }
            rect.Intersect(SKRect.Create(1f, 1f));
            if (rect.IsEmpty) return key;
            return key with { X = rect.MidX, Y = rect.MidY, Size = Math.Clamp(rect.Width, .01, 1), Height = Math.Clamp(rect.Height, .01, 1) };
        }
        if (layer.Keys is { Length: > 0 } keys)
            layer.Keys = keys.Select(k => Map(k, layer.Start + (k.Time - layer.Offset) / layer.Speed)).ToArray();
        else layer.SetPose(Map(layer.Pose(seek.Value), seek.Value));
        layer.SourceAttached = source;
        ShowToast(Text("已转换遮挡坐标，请复核边缘和运镜段。", "Mask coordinates converted. Check the edges and camera moves."));
    }

    static List<(string Key, string Label)> LayerAnimationModes(Layer layer)
    {
        var modes = new List<(string Key, string Label)>
        {
            ("none", Text("无", "None")), ("fade", Text("淡化", "Fade"))
        };
        if (!layer.IsMask)
            modes.AddRange([
                ("pop", Text("弹出", "Pop")), ("slideLeft", Text("从左侧", "Left")), ("slideRight", Text("从右侧", "Right")),
                ("slideUp", Text("从上方", "Top")), ("slideDown", Text("从下方", "Bottom")),
                ("slideTopLeft", Text("从左上", "Top left")), ("slideTopRight", Text("从右上", "Top right")),
                ("slideBottomLeft", Text("从左下", "Bottom left")), ("slideBottomRight", Text("从右下", "Bottom right"))
            ]);
        return modes;
    }

    void LayerStyles(Layer layer)
    {
        void Set(Action change, bool rebuild = true) => LayerChanged(change, rebuild);
        FrameworkElement Number(string name, double v, double min, double max, double step, Action<double> update, string unit = " px")
            => DS.BarSlider(name, v, min, max, step, n => unit == "%" ? $"{n:P0}" : $"{n:0.##}{unit}",
                n => Set(() => update(n), false), onPreview: n => PreviewScene(() => update(n)));

        var modes = LayerAnimationModes(layer);
        string ModeLabel(string? name) => modes.Find(m => m.Key == name).Label ?? Text("轻移", "Rise");
        var options = new List<UIElement>
        {
            DS.ToggleRow(Text("入场和退场", "Animate in and out"), layer.Animated, value => Set(() =>
            {
                layer.Animated = value;
                if (value && layer.Entrance is null or "none" && layer.Exit is null or "none")
                {
                    layer.Entrance = layer.IsMask ? "fade" : "pop";
                    layer.Exit = null;
                }
            }))
        };
        if (layer.Animated)
        {
            FrameworkElement MenuForMotion(bool exit)
            {
                var choices = new List<(string Key, string Label)>(modes);
                if (exit) choices.Insert(0, ("", Text("自动反向", "Reverse")));
                string name = exit ? layer.Exit == null ? Text("自动反向", "Reverse") : ModeLabel(layer.Exit) : ModeLabel(layer.Entrance);
                Button menu = null!;
                menu = DS.PillButton((exit ? Text("退场", "Out") : Text("入场", "In")) + "  ·  " + name, () =>
                    Menu(menu, choices.Select(item => (item.Label, (Action)(() => Set(() =>
                    {
                        if (!exit) layer.Entrance = item.Key;
                        else layer.Exit = item.Key == "" ? null : item.Key;
                    }))))), "chevronDown");
                return menu;
            }
            options.Add(MenuForMotion(false));
            options.Add(Number(Text("入场时长", "Entry length"), layer.EnterDuration, 0, 4, .05, v => layer.EnterDuration = v, " s"));
            options.Add(MenuForMotion(true));
            options.Add(Number(Text("退场时长", "Exit length"), layer.ExitDuration, 0, 4, .05, v => layer.ExitDuration = v, " s"));
            options.Add(DS.Segmented([("linear", Text("线性", "Linear"), (string?)null), ("smooth", Text("平滑", "Ease"), (string?)null),
                ("swift", Text("轻快", "Swift"), (string?)null), ("gentle", Text("柔和", "Soft"), (string?)null)],
                layer.AnimationCurve, value => Set(() => { layer.AnimationCurve = value; layer.Entrance ??= "fade"; })));
        }
        inspector.Children.Add(DS.Section(Text("动画", "Animation"), options.ToArray()));
        if (layer.IsMask) return;
        if (layer.Kind != "title")
        {
            inspector.Children.Add(DS.Disclosure(Text("边框和阴影", "Border and shadow"),
                $"{layer.BorderWidth:0.#} px  ·  {layer.ShadowOpacity:P0}", () =>
            {
                var panel = DS.Section(null, [
                    Number(Text("描边", "Stroke"), layer.BorderWidth, 0, 40, .5, v => layer.BorderWidth = v),
                    ColorChoices(Text("边色", "Line"), layer.BorderColor, v => Set(() => layer.BorderColor = v)),
                    Number(Text("阴影浓度", "Shadow opacity"), layer.ShadowOpacity, 0, 1, .01, v => layer.ShadowOpacity = v, "%"),
                    Number(Text("阴影半径", "Shadow radius"), layer.ShadowRadius, 0, 100, 1, v => layer.ShadowRadius = v),
                    Number(Text("水平偏移", "Offset X"), layer.ShadowOffsetX, -80, 80, 1, v => layer.ShadowOffsetX = v),
                    Number(Text("垂直偏移", "Offset Y"), layer.ShadowOffsetY, -80, 80, 1, v => layer.ShadowOffsetY = v)
                ], boxed: false);
                return panel;
            }, layer.ShadowOpacity > 0 || layer.BorderWidth > 0));
        }
        inspector.Children.Add(DS.Disclosure(Text("底图与摄像头", "Backdrop and camera"),
            layer.BackdropBlur > 0 ? $"{layer.BackdropBlur:0} px" : "", () =>
            DS.Section(null, [
                Number(Text("背景模糊", "Backdrop blur"), layer.BackdropBlur, 0, 80, 1, v => layer.BackdropBlur = v),
                DS.ToggleRow(Text("同时柔化摄像头", "Also blur camera"), layer.BackdropBlurIncludesCamera, v => Set(() => layer.BackdropBlurIncludesCamera = v, false)),
                DS.ToggleRow(Text("隐藏录屏", "Hide screen"), layer.HidesScreen, v => Set(() => layer.HidesScreen = v, false)),
                DS.ToggleRow(Text("隐藏摄像头", "Hide camera"), layer.HidesCamera, v => Set(() => layer.HidesCamera = v, false))
            ], boxed: false)));
    }
}
