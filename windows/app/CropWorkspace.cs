using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    CropSurface? cropSurface;
    void OpenCrop()
    {
        if (doc is not { } d || operation != null || cropSurface != null) return;
        PausePlayer();
        int index = Index;
        if (index < 0) return;
        var clip = d.Clips[index];
        var source = d.ForSource(clip);
        var effect = ActiveEffect is { Kind: EffectKind.Canvas } current && current.Group == clip.Group ? current : null;
        var target = effect?.Scene ?? clip.Scene;
        var surface = cropSurface = new CropSurface(source.Width, source.Height, target);
        AutomationProperties.SetAutomationId(surface, "crop.surface");
        var sheet = new Grid { Background = DS.PanelSurface };
        sheet.ColumnDefinitions.Add(new());
        sheet.ColumnDefinitions.Add(new() { Width = new GridLength(Math.Clamp(ActualWidth * .21, 242, 310)) });
        sheet.RowDefinitions.Add(new() { Height = new GridLength(54) });
        sheet.RowDefinitions.Add(new());
        sheet.RowDefinitions.Add(new() { Height = new GridLength(56) });
        KeyboardNavigation.SetTabNavigation(sheet, KeyboardNavigationMode.Cycle);
        Panel.SetZIndex(sheet, 1200);
        Grid.SetColumnSpan(sheet, 3); Grid.SetRowSpan(sheet, 4);

        var slider = new Slider { Style = (Style)FindResource("TimelineScale"), Minimum = 0, Maximum = clip.Length,
            Value = Math.Clamp(seek.Value - d.Begin(index), 0, clip.Length), VerticalAlignment = VerticalAlignment.Center, IsEnabled = !clip.Frozen };
        AutomationProperties.SetAutomationId(slider, "crop.scrub");
        var status = DS.Text("", 12, DS.SecondaryText);
        var region = DS.Text("", 12, DS.SecondaryText);
        var warning = DS.Text("", 12, DS.DestructiveInk);
        warning.TextWrapping = TextWrapping.Wrap;
        var options = new StackPanel { Margin = new Thickness(14, 12, 14, 8) };
        var ratioHost = new ContentControl();
        var values = new List<TextBox>();
        CancellationTokenSource? decode = null;
        bool all = false, closing = false, ready = false;
        int ratio = 0;
        var ratios = new[] { 0, source.Width / (double)source.Height, 16d / 9, 9d / 16, 1d, 4d / 3 };
        void Finish(bool apply)
        {
            if (closing || apply && !ready) return;
            closing = true; decode?.Cancel();
            workspaceRoot.Children.Remove(sheet); cropSurface = null;
            Focus();
            if (!apply || doc != d) return;
            CommitScene(() =>
            {
                if (all) foreach (var item in d.Clips) surface.Apply(item.Scene);
                else surface.Apply(target);
            }, true);
            ShowToast(all ? Text("已裁切全部片段", "Crop applied to all clips") : Text("裁切已应用", "Crop applied"));
        }
        var header = new DockPanel { Margin = new Thickness(16, 8, 16, 8) };
        var cancel = DS.PillButton(Text("取消", "Cancel"), () => Finish(false), id: "crop.cancel");
        var apply = DS.PillButton(Text("完成", "Done"), () => Finish(true), "check", "export", id: "crop.apply");
        apply.IsEnabled = false;
        cancel.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(apply, Dock.Right); header.Children.Add(apply);
        DockPanel.SetDock(cancel, Dock.Right); header.Children.Add(cancel);
        var icon = views.Icon("crop", 17, DS.PrimaryText); icon.Margin = new Thickness(0, 0, 8, 0); header.Children.Add(icon);
        var heading = DS.Text(Text("裁切原片", "Crop source"), 16, DS.PrimaryText, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 0, 11, 0); header.Children.Add(heading); header.Children.Add(region);
        Grid.SetColumnSpan(header, 2); sheet.Children.Add(header);
        var stage = new Border { Background = SwiftViews.ColorBrush("#171817"), Child = surface };
        Grid.SetRow(stage, 1); sheet.Children.Add(stage);
        var footer = new DockPanel { Margin = new Thickness(14, 0, 14, 0) };
        status.Margin = new Thickness(9, 0, 0, 0);
        DockPanel.SetDock(status, Dock.Right); footer.Children.Add(status);
        foreach (int direction in new[] { -1, 1 })
        {
            var step = Tool(direction < 0 ? "previousFrame" : "nextFrame", direction < 0 ? Text("上一帧", "Previous frame") :
                Text("下一帧", "Next frame"), _ => slider.Value = Math.Clamp(slider.Value + direction / (clip.Speed * Math.Max(1, Tools.Probe(source.Media).Fps)), 0, clip.Length));
            step.IsEnabled = !clip.Frozen; footer.Children.Add(step);
        }
        footer.Children.Add(slider);
        Grid.SetRow(footer, 2); sheet.Children.Add(footer);
        options.Children.Add(DS.InspectorHeader(Text("裁切", "Crop"), $"{source.Width} × {source.Height}"));
        void MakeRatios()
        {
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
            string[] names = [Text("自由", "Free"), Text("原始", "Original"), "16:9", "9:16", "1:1", "4:3"];
            for (int i = 0; i < names.Length; ++i)
            {
                int selected = i;
                var choice = DS.PillButton(names[i], () =>
                {
                    ratio = selected; surface.SetAspect(ratios[ratio]); MakeRatios();
                }, variant: i == ratio ? "primary" : "quiet", id: "crop.ratio." + i);
                choice.Margin = new Thickness(2);
                grid.Children.Add(choice);
            }
            ratioHost.Content = grid;
        }
        MakeRatios();
        options.Children.Add(DS.Section(Text("比例", "Aspect ratio"), [ratioHost], boxed: false));
        var geometry = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        void UpdateLabels()
        {
            var s = surface.Selection;
            region.Text = $"{s.Width:0} × {s.Height:0}  ·  {s.Width / s.Height:0.###}∶1";
            if (values.Count != 4) return;
            int n = 0;
            foreach (double value in new[] { s.X, s.Y, s.Width, s.Height }) values[n++].Text = ((int)value).ToString();
        }
        foreach (string key in new[] { "X", "Y", Text("宽", "W"), Text("高", "H") })
        {
            var row = new DockPanel { Margin = new Thickness(3) };
            var label = DS.Text(key, 11, DS.SecondaryText); label.Width = 20;
            row.Children.Add(label);
            int number = values.Count;
            var field = Input("", key); field.MaxLength = 6;
            AutomationProperties.SetAutomationId(field, "crop.pixel." + number);
            values.Add(field); row.Children.Add(field); geometry.Children.Add(row);
            void CommitField()
            {
                var r = surface.Selection;
                if (int.TryParse(field.Text, out int n) && n >= 0)
                    surface.SetPixels(number == 0 ? n : r.X, number == 1 ? n : r.Y, number == 2 ? n : r.Width, number == 3 ? n : r.Height, number == 3);
                else UpdateLabels();
            }
            field.LostKeyboardFocus += (_, _) => CommitField();
            field.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { surface.Focus(); e.Handled = true; } };
        }
        surface.Changed += UpdateLabels;
        UpdateLabels();
        options.Children.Add(DS.Section(Text("裁切区域 · 像素", "Region · pixels"), [geometry]));
        if (effect == null && d.Clips.Count > 1)
            options.Children.Add(DS.Section(Text("应用范围", "Scope"), [
                DS.ToggleRow(Text("应用到全部片段", "Apply to all clips"), false, v => all = v)
            ]));
        var reset = DS.PillButton(Text("还原原片", "Reset crop"), () =>
        {
            ratio = 0; surface.Reset(); MakeRatios();
        }, "refresh", id: "crop.reset");
        reset.Margin = new Thickness(0, 0, 0, 10);
        options.Children.Add(reset);
        options.Children.Add(DS.InfoNote("move", Text("拖动边角调整，按住 Shift 保持比例。方向键每次移动 1 像素，Shift 可移动 10 像素。",
            "Drag an edge or corner. Hold Shift to keep the ratio. Arrow keys move by 1 pixel, or 10 with Shift.")));
        options.Children.Add(warning);
        var side = new ScrollViewer { Content = options, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(side, 1); Grid.SetRowSpan(side, 2); Grid.SetColumn(side, 1); sheet.Children.Add(side);

        async void Preview(bool immediate)
        {
            decode?.Cancel();
            using var request = decode = new CancellationTokenSource();
            var token = request.Token;
            double t = Math.Min(clip.End - .00001, clip.Start + slider.Value * clip.Speed);
            double at = Math.Clamp(clip.Sample(t), 0, Math.Max(0, source.Duration - .00001));
            status.Text = Timecode(at);
            if (!immediate)
            {
                using var tile = Analysis.CacheFor(source).CopyNearestFrame(at);
                if (tile != null) surface.Frame = ToPreviewImage(tile);
            }
            try
            {
                if (!immediate) await Task.Delay(75, token);
                var image = await Task.Run(() =>
                {
                    double scale = Math.Min(1, 1920d / Math.Max(source.Width, source.Height));
                    using var decoder = new Decoder(source.Media, at,
                        Math.Max(2, (int)(source.Width * scale)), Math.Max(2, (int)(source.Height * scale)), 30, token, single: true);
                    decoder.Next();
                    return ToPreviewImage(decoder.Frame);
                }, token);
                if (request != decode || token.IsCancellationRequested) return;
                surface.Frame = image; warning.Text = ""; ready = apply.IsEnabled = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) warning.Text = ex.Message; }
            finally { if (decode == request) decode = null; }
        }

        slider.ValueChanged += (_, _) => Preview(false);
        sheet.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter) { e.Handled = true; Finish(e.Key == Key.Enter); }
        };
        sheet.Unloaded += (_, _) =>
        {
            decode?.Cancel();
            if (cropSurface == surface) cropSurface = null;
        };
        workspaceRoot.Children.Add(sheet); surface.Focus(); Preview(true);
    }
}
