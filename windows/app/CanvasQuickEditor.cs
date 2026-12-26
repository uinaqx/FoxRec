// Inline inspector for the current selection. Placement and 3D presets
// follow DogSC EditorCanvasOverlayQuickControls (MIT).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    readonly Canvas quickHost = new() { ClipToBounds = true, Visibility = Visibility.Hidden };
    readonly Viewbox quickBar = new() { StretchDirection = StretchDirection.DownOnly };
    // Clearing Viewbox.Child can leave a null slot in its ContainerVisual.
    // Keep the viewbox attached and replace only the contents of a decorator.
    readonly Border quickContents = new();
    object? quickTarget;
    (string? Kind, string? Entrance, bool Flag, double A, double B) quickState;
    bool quickSliding;

    static Point QuickLocation(Rect target, Size area, Size bar, IReadOnlyList<Rect>? textBoxes = null)
    {
        double x = Math.Clamp(target.Left, 8, Math.Max(8, area.Width - 8 - bar.Width));
        double top = target.Top - 8 - bar.Height, below = target.Bottom + 8;
        double y = top >= 8 ? top : below + bar.Height <= area.Height - 8 ? below : target.Top + 8;
        var fallback = new Point(x, Math.Clamp(y, 8, Math.Max(8, area.Height - 8 - bar.Height)));
        if (textBoxes is not { Count: > 0 }) return fallback;
        bool Fits(double left, double edge)
        {
            if (left < 8 || left + bar.Width > area.Width - 8 || edge < 8 || edge + bar.Height > area.Height - 8) return false;
            var rect = new Rect(left, edge, bar.Width, bar.Height);
            rect.Inflate(4, 4);
            return !textBoxes.Any(rect.IntersectsWith);
        }
        if (Fits(x, y)) return fallback;
        // A caption or title close to the selection takes precedence over
        // leading-edge alignment. Try the opposite side, then slide along it.
        if (Fits(x, below)) return new Point(x, below);
        foreach (double alternate in textBoxes.SelectMany(r => new[] { r.Left - bar.Width - 6, r.Right + 6 }).OrderBy(left => Math.Abs(left - x)))
        {
            if (Fits(alternate, top)) return new Point(alternate, top);
            if (Fits(alternate, below)) return new Point(alternate, below);
        }
        if (Fits(x, target.Top + 8)) return new Point(x, target.Top + 8);
        return fallback;
    }

    void HideQuickEditor()
    {
        if (quickTarget == null) return;
        quickHost.Visibility = Visibility.Hidden;
        quickTarget = null;
        quickContents.Child = null;
    }

    void ShowQuickEditor(Rect box, Point origin)
    {
        if (doc == null || playing || group.Count != 0 || Range != null || cropSurface != null ||
            selectedCue != null || still.Source == null)
        {
            HideQuickEditor();
            return;
        }
        if (quickSliding) return;
        var layer = ActiveLayer;
        var motion = ActiveEffect;
        if (layer == null && motion is { Kind: EffectKind.Motion, Scene.MotionMode: "screen3D" } &&
            still.Source is BitmapSource image)
        {
            var (index, source) = doc.Map(seek.Value);
            if (motion.Group == doc.Clips[index].Group && source >= motion.Start && source < motion.End)
            {
                using var composition = new Composer(doc);
                var b = composition.ScreenMatrix(seek.Value, image.PixelWidth, image.PixelHeight)
                    .MapRect(SkiaSharp.SKRect.Create(1f, 1f));
                double sx = still.ActualWidth / image.PixelWidth, sy = still.ActualHeight / image.PixelHeight;
                box = new Rect(b.Left * sx, b.Top * sy, b.Width * sx, b.Height * sy);
            }
        }
        object? target = layer ?? (object?)motion;
        var visible = Rect.Intersect(box, new Rect(0, 0, still.ActualWidth, still.ActualHeight));
        var area = new Size(stageHost.ActualWidth, stageHost.RowDefinitions[0].ActualHeight);
        if (target == null || visible.IsEmpty || area.Width < 145 || area.Height < 60)
        {
            HideQuickEditor();
            return;
        }
        visible.Offset(origin.X, origin.Y);
        var state = (layer?.Kind, layer?.Entrance, layer?.HidesScreen == true,
            motion?.Scene.Tilt ?? (layer?.IsMask == true ? MaskAmount(layer) : 0),
            motion?.Scene.TiltY ?? (layer?.Animated == true ? 1d : 0d));
        if (!ReferenceEquals(target, quickTarget) || state != quickState)
        {
            quickTarget = target; quickState = state;
            quickContents.Child = MakeQuickEditor(layer, motion);
        }
        quickBar.MaxWidth = area.Width - 16;
        quickBar.Measure(new Size(quickBar.MaxWidth, area.Height - 16));
        var textBoxes = new List<Rect>();
        void Avoid(Rect region)
        {
            if (region.IsEmpty) return;
            region.Offset(origin.X, origin.Y);
            textBoxes.Add(region);
        }
        if (CaptionRect() is { } caption) Avoid(caption.Bounds);
        foreach (var title in doc.Layers.Where(l => l.Kind == "title" && l != layer && l.Start <= seek.Value && l.End > seek.Value).Take(12))
            Avoid(LayerRect(title));
        var at = QuickLocation(visible, area, quickBar.DesiredSize, textBoxes);
        Canvas.SetLeft(quickBar, at.X);
        Canvas.SetTop(quickBar, at.Y);
        quickHost.Visibility = Visibility.Visible;
    }

    FrameworkElement MakeQuickEditor(Layer? layer, EffectSpan? motion)
    {
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        bool Current() => operation == null && !playing && group.Count == 0 && Range == null &&
            (layer != null ? ReferenceEquals(ActiveLayer, layer) : motion != null && ReferenceEquals(ActiveEffect, motion));
        Button Add(string id, string label, string? icon, Action action, bool on = false, bool compact = false)
        {
            Brush ink = on ? DS.OnAccent : DS.PrimaryText;
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            if (icon != null) line.Children.Add(SwiftViews.Shared.Icon(icon, 14, ink));
            if (!compact)
            {
                var title = DS.Text(label, 11.5, ink, FontWeights.SemiBold);
                title.Margin = new Thickness(icon != null ? 5 : 0, 0, 0, 0);
                title.VerticalAlignment = VerticalAlignment.Center; line.Children.Add(title);
            }
            var shell = new Border { Background = on ? DS.Accent : Brushes.Transparent, Padding = new Thickness(8, 0, 8, 0),
                Height = 28, CornerRadius = new CornerRadius(8), Child = line };
            var b = SwiftViews.Hit(label, "canvas.quick." + id, shell, _ => { if (Current()) action(); });
            controls.Children.Add(b);
            return b;
        }
        void Divider() => controls.Children.Add(new Border { Width = 1, Height = 16, Background = DS.Hairline, Margin = new Thickness(3, 0, 3, 0) });
        if (layer is { IsMask: true })
        {
            void Choose(string kind)
            {
                if (doc == null || layer.Kind == kind) return;
                int index = doc.Layers.IndexOf(layer);
                if (index >= 0) LayerChanged(() => doc.Layers[index] = layer with { Kind = kind });
            }
            Add("blur", Text("柔化", "Blur"), "drop", () => Choose("blur"), layer.Kind == "blur");
            Add("spotlight", Text("突出", "Focus"), "target", () => Choose("spotlight"), layer.Kind == "spotlight");
            Add("pixelate", Text("马赛克", "Pixelate"), "grid", () => Choose("pixelate"), layer.Kind == "pixelate", true);
            Divider();
            controls.Children.Add(QuickIntensity(layer, Current));
        }
        else if (layer is { Kind: "image" or "video" })
        {
            var choices = LayerAnimationModes(layer);
            string current = layer.Animated ? (layer.Entrance ?? "fade") : "none";
            Button enter = null!;
            enter = Add("animation", choices.FirstOrDefault(item => item.Key == current).Label ?? Text("入场", "In"), "chevronDown",
                () => Menu(enter, choices.Select(option => (option.Label, (Action)(() =>
                {
                    if (!Current() || option.Key == current) return;
                    LayerChanged(() => { layer.Animated = option.Key != "none"; layer.Entrance = option.Key; });
                })))));
            enter.ToolTip = Text("选择入场动画", "Choose entrance");
            Divider();
            Add("background", Text("仅背景", "Background only"), null,
                () => LayerChanged(() => layer.HidesScreen = !layer.HidesScreen), layer.HidesScreen);
        }
        else if (layer is { Kind: "title" })
            Add("text", Text("编辑文字", "Edit text"), "pencil", () => EditLayerText(layer));
        else if (layer is { Kind: "html" })
            Add("motion", Text("编辑画面元素", "Edit elements"), "pencil", () => OpenMotionDesigner(layer));
        else if (motion != null)
        {
            // DogSC rotationY maps to the Windows horizontal tilt.
            void Preset(string key, string name, double x, double y) =>
                Add(key, name, null, () => CommitScene(() => { motion.Scene.Tilt = y; motion.Scene.TiltY = x; }, true),
                    Math.Abs(motion.Scene.Tilt - y) < .5 && Math.Abs(motion.Scene.TiltY - x) < .5);
            Preset("left", Text("左倾", "Left"), 0, 16);
            Preset("right", Text("右倾", "Right"), 6, -14);
            Preset("above", Text("俯视", "Above"), 22, 0);
            Preset("front", Text("正面", "Front"), 0, 0);
        }
        Divider();
        if (layer is { IsMask: true } or { Kind: "image" or "title" })
            Add("duplicate", Text("复制", "Duplicate"), "layers", () => DuplicateOnCanvas(layer), compact: true);
        Add("remove", Text("删除", "Delete"), "trash", Delete, compact: true);
        return new Border
        {
            Background = DS.PanelSurface, BorderBrush = DS.Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11), Padding = new Thickness(3), Child = controls,
            Effect = new DropShadowEffect { BlurRadius = 9, ShadowDepth = 2, Opacity = .22 }
        };
    }

    static double MaskAmount(Layer layer) => layer.Kind == "spotlight" ? layer.SpotlightDimming : layer.Intensity;
    FrameworkElement QuickIntensity(Layer layer, Func<bool> current)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        string label = layer.Kind == "spotlight" ? Text("暗度", "Dimming") : Text("强度", "Strength");
        var range = new Slider { Minimum = 0, Maximum = 1, TickFrequency = .01, SmallChange = .01, LargeChange = .1,
            IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Width = 76, Value = MaskAmount(layer),
            Style = (Style)FindResource("TimelineScale"), VerticalAlignment = VerticalAlignment.Center, ToolTip = label };
        AutomationProperties.SetName(range, label);
        AutomationProperties.SetAutomationId(range, "canvas.quick.amount");
        var readout = DS.Text($"{range.Value:P0}", 11, DS.SecondaryText, FontWeights.Medium);
        readout.Width = 39; readout.TextAlignment = TextAlignment.Center; readout.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(range); panel.Children.Add(readout);
        void End()
        {
            if (!quickSliding) return;
            quickSliding = false;
            if (current() && pendingUndo != null) LayerChanged(() => { });
        }
        range.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => { if (current()) quickSliding = true; }), true);
        range.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => End()), true);
        range.Unloaded += (_, _) => End();
        range.ValueChanged += (_, e) =>
        {
            if (!current()) return;
            double amount = e.NewValue;
            quickState.A = amount;
            readout.Text = $"{amount:P0}";
            void Update()
            {
                if (layer.Kind == "spotlight") layer.SpotlightDimming = amount;
                else layer.Intensity = amount;
            }
            if (quickSliding) PreviewScene(Update);
            else LayerChanged(Update);
        };
        return panel;
    }

    void DuplicateOnCanvas(Layer source)
    {
        if (doc == null || !ReferenceEquals(source, ActiveLayer)) return;
        static double Shift(double value, double size) =>
            Math.Clamp(value + .03, Math.Min(.5, size / 2), Math.Max(.5, 1 - size / 2));
        var copy = source.CopyForSnapshot() with
        {
            Id = Guid.NewGuid(), DetachedAudio = null, MainGroup = null, AudioOrigin = null,
            X = Shift(source.X, source.Size), Y = Shift(source.Y, source.Height),
            Keys = source.Keys?.Select(k => k with { X = Shift(k.X, k.Size), Y = Shift(k.Y, k.Height) }).ToArray()
        };
        Change(() => doc.Layers.Add(copy), retime: false);
        if (doc.Layers.Contains(copy)) SelectLayer(copy);
    }
}
