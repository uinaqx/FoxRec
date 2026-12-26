using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

// Use the actual Windows controls as anchors. A non-modal card keeps those
// controls accessible to UI Automation and avoids taking a desktop screenshot.
internal sealed class GuidedTour(Window owner)
{
    internal sealed record Step(FrameworkElement Target, string Icon, string Heading, string Body, PlacementMode Edge);
    sealed class Highlight(FrameworkElement target) : Adorner(target)
    {
        protected override void OnRender(DrawingContext dc)
        {
            var area = new Rect(new Point(1,1), new Size(Math.Max(0,ActualWidth-2), Math.Max(0,ActualHeight-2)));
            dc.DrawRoundedRectangle(null, new Pen(DS.Highlight, 2), area, 7, 7);
        }
    }
    readonly Popup card = new() { AllowsTransparency = true, StaysOpen = true, PopupAnimation = SystemParameters.ClientAreaAnimation ? PopupAnimation.Fade : PopupAnimation.None };
    Step[]? steps;
    Action? done;
    int index;
    Highlight? highlight;
    AdornerLayer? layer;
    internal bool Open => card.IsOpen;
    internal FrameworkElement? Surface => card.Child as FrameworkElement;

    internal void Start(Step[] tour, Action? finish = null)
    {
        Stop();
        if (!owner.IsVisible || tour.Length == 0) return;
        steps = tour;
        done = finish;
        owner.LocationChanged += Moved;
        owner.SizeChanged += Resized;
        owner.PreviewMouseDown += OtherAction;
        owner.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(Invoked), true);
        owner.PreviewKeyDown += Key;
        owner.Closed += Moved;
        owner.IsVisibleChanged += Visibility;
        owner.Deactivated += Moved;
        Show(0);
    }

    void Clear()
    {
        card.IsOpen = false;
        card.Child = null;
        card.PlacementTarget = null;
        if (highlight != null) layer?.Remove(highlight);
        highlight = null; layer = null;
    }

    void Show(int next)
    {
        Clear();
        if (steps == null) return;
        if (next >= steps.Length) { Stop(); return; }
        index = next;
        var step = steps[index];
        if (!step.Target.IsVisible) { Show(index + 1); return; }
        var body = new StackPanel { Width = 284 };
        var header = new DockPanel();
        var counter = DS.Text($"{index + 1} / {steps.Length}", 11.5, DS.SecondaryText, FontWeights.Medium);
        DockPanel.SetDock(counter, Dock.Right);
        header.Children.Add(counter);
        var glyph = SwiftViews.Shared.Icon(step.Icon, 17, DS.Highlight);
        glyph.Margin = new Thickness(0, 0, 9, 0);
        header.Children.Add(glyph);
        var heading = DS.Text(step.Heading, 15.5, DS.PrimaryText, FontWeights.SemiBold);
        heading.TextWrapping = TextWrapping.Wrap;
        header.Children.Add(heading); body.Children.Add(header);
        var description = DS.Text(step.Body, 13, DS.SecondaryText);
        description.TextWrapping = TextWrapping.Wrap;
        description.LineHeight = 20;
        description.Margin = new Thickness(0, 10, 0, 16);
        body.Children.Add(description);
        var actions = new DockPanel { LastChildFill = false };
        var skip = SwiftViews.Hit(Text("跳过引导", "Skip tour"), "tour.skip", DS.Text(Text("跳过引导", "Skip tour"), 12, DS.SecondaryText), _ => Stop());
        skip.Margin = new Thickness(2,0,8,0); actions.Children.Add(skip);
        string label = index == steps.Length - 1 ? Text("完成", "Done") : Text("下一步", "Next");
        var forward = DS.PillButton(label, () => Show(index + 1), variant: "primary", id: "tour.next");
        forward.MinWidth = 76; DockPanel.SetDock(forward, Dock.Right); actions.Children.Add(forward);
        if (index > 0)
        {
            var back = DS.PillButton(Text("上一步", "Back"), () => Show(index - 1), id: "tour.back");
            back.Margin = new Thickness(0,0,6,0); back.MinWidth = 70;
            DockPanel.SetDock(back, Dock.Right); actions.Children.Add(back);
        }
        body.Children.Add(actions);
        var content = new Border { Background = DS.PanelRaised, BorderBrush = DS.Hairline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), Padding = new Thickness(17,15,17,14), Margin = new Thickness(12),
            Effect = DS.SoftShadow(14, 3, .18), Child = body };
        layer = AdornerLayer.GetAdornerLayer(step.Target);
        if (layer != null)
        {
            highlight = new(step.Target) { IsHitTestVisible = false };
            layer.Add(highlight);
        }
        card.PlacementTarget = step.Target;
        card.Placement = step.Edge;
        card.Child = content;
        card.IsOpen = true;
    }

    void Key(object sender, KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape) { Stop(); e.Handled = true; }
        else if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Right)
        { Show(index + 1); e.Handled = true; }
        else if (e.Key == System.Windows.Input.Key.Left) { Show(Math.Max(0, index - 1)); e.Handled = true; }
        else Stop();
    }
    void Invoked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is ButtonBase button && Window.GetWindow(button) == owner) Stop();
    }
    void OtherAction(object sender, MouseButtonEventArgs e) => Stop();
    void Moved(object? sender, EventArgs e) => Stop();
    void Resized(object sender, SizeChangedEventArgs e) => Stop();
    void Visibility(object sender, DependencyPropertyChangedEventArgs e) => Stop();
    internal void Stop()
    {
        if (steps == null) return;
        steps = null;
        Clear();
        owner.LocationChanged -= Moved;
        owner.SizeChanged -= Resized;
        owner.PreviewMouseDown -= OtherAction;
        owner.RemoveHandler(ButtonBase.ClickEvent, new RoutedEventHandler(Invoked));
        owner.PreviewKeyDown -= Key;
        owner.Closed -= Moved;
        owner.IsVisibleChanged -= Visibility;
        owner.Deactivated -= Moved;
        var callback = done; done = null; callback?.Invoke();
    }
}

internal sealed partial class Editor
{
    GuidedTour? guide;
    void GuideEditor()
    {
        if (!IsVisible || doc == null || operation != null) return;
        PausePlayer();
        var steps = new List<GuidedTour.Step>();
        var library = sidePanel.IsVisible ? (FrameworkElement)sidePanel :
            RecorderIsland.FindButton(workspaceRoot, Text("素材、字幕与 AI", "Media, captions and AI"));
        if (library != null) steps.Add(new(library, "grid", Text("素材、字幕与 AI", "Media, captions and AI"),
            Text("这里能导入素材、校对字幕和打开剪辑助手。小窗口可用左上角的侧栏按钮展开。",
                "Import media, review captions or ask the assistant. In small windows, open the sidebar from the top left."), PlacementMode.Right));
        steps.Add(new(inspectorHost, "sliders", Text("全片和片段设置", "Scene and clip settings"),
            Text("单击一项调整画面。选中时间线片段后，这里会切换到对应的运镜、声音或字幕设置。",
                "Choose a setting for the scene. Select an item on the timeline to adjust motion, audio or captions."), PlacementMode.Left));
        steps.Add(new(hudControls, "zoom", Text("指向哪里，放大哪里", "Zoom at the pointer"),
            Text("在画面上向上滚动就能添加缩放。拖动画面调整焦点，拖动缩放条两端调整时长。按空格播放，按 Ctrl+Z 撤销。",
                "Scroll up on the picture to add a zoom. Drag the picture to reframe or drag the ends of the zoom to change its duration. Space plays, Ctrl+Z undoes."), PlacementMode.Top));
        steps.Add(new(filmHost, "film", Text("在时间线上剪辑", "Edit on the timeline"),
            Text("拖动片段中间可自由移动，拖边缘修剪，按 S 分割。按住中键平移时间线。双击片段间的空白就能合拢。",
                "Drag the middle of a clip to move it, its edges to trim. Press S to split. Middle-drag to pan. Double-click a gap to close it."), PlacementMode.Top));
        if (RecorderIsland.FindButton(workspaceRoot, "导出") is { } export)
            steps.Add(new(export, "download", Text("完成后导出", "Export your work"),
                Text("按 Ctrl+E 选择视频、音频、GIF 或单帧图片。工程自动保存，随时可回来修改。按 F1 重看引导。",
                    "Press Ctrl+E to export video, audio, GIF or a frame. Your project is saved automatically. F1 replays this tour."), PlacementMode.Bottom));
        (guide ??= new(this)).Start([..steps], interactive ? () => SettingsStore.FinishTour(false) : null);
    }
}
