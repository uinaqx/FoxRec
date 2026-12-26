using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    readonly HashSet<string> foldedTracks = [];
    bool showAllLayers;

    static string TrackKey(Layer layer) => layer.Kind == "audio" ? "audio" : layer.IsMask ? "masks" : "overlays";

    // A collapsed group still shows where content exists on the edit clock.
    // Merge adjacent intervals once; resizes and zooms only scale those runs.
    sealed class SummaryLane : Canvas
    {
        readonly List<(double Start, double End)> runs = [];
        readonly Brush ink;
        readonly double duration;
        public SummaryLane(IEnumerable<Layer> items, double length, Brush color)
        {
            ink = color;
            duration = Math.Max(.001, length);
            Height = 24; Background = Brushes.Transparent;
            foreach (var item in items.OrderBy(l => l.Start))
            {
                if (runs.Count > 0 && item.Start <= runs[^1].End)
                    runs[^1] = (runs[^1].Start, Math.Max(item.End, runs[^1].End));
                else runs.Add((item.Start, item.End));
            }
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double px = ActualWidth / duration;
            foreach (var (from, to) in runs)
                dc.DrawRoundedRectangle(ink, null, new Rect(from * px, 9, Math.Max(1, (to - from) * px), 6), 3, 3);
        }
    }

    void GroupHeader(string key, Layer[] items, int rows, double duration, StackPanel labels, StackPanel tracks)
    {
        bool visuals = key == "overlays", folded = foldedTracks.Contains(key);
        string text = visuals ? Text("画面叠加", "Overlays") : Text("柔化与突出", "Focus & blur");
        var line = new StackPanel { Height = 24, Orientation = Orientation.Horizontal };
        line.Children.Add(views.Icon(folded ? "chevron" : "chevronDown", 10, DS.SecondaryText));
        string title = compactLabels ? items.Length.ToString() : text;
        var caption = DS.Text(title, 10.5, DS.PrimaryText, FontWeights.SemiBold);
        caption.Margin = new Thickness(4, 0, 0, 0);
        line.Children.Add(caption);
        void Toggle()
        {
            if (!foldedTracks.Add(key)) foldedTracks.Remove(key);
            RememberTracks();
            DrawLanes();
        }
        var button = SwiftViews.Hit(text, "tracks.fold." + key, line, _ => Toggle());
        button.ToolTip = $"{text} · {items.Length}   " + (folded ? Text("展开", "Expand") : Text("折叠", "Collapse"));
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(4, 0, 0, 0);
        var host = new Grid { Height = 24 };
        host.Children.Add(button);
        labels.Children.Add(host);
        var summary = new SummaryLane(items, duration, visuals ? Appearance.Overlay : DS.AmberFill)
        {
            Width = TrackWidth(), ToolTip = button.ToolTip,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        summary.MouseLeftButtonDown += (_, e) => { e.Handled = true; Toggle(); };
        tracks.Children.Add(summary);
        laneLayouts.Add((summary, []));
        var menu = LaneMenu(key, text, () => ClearItems(items.Select(i => i.Id), false));
        if (visuals && rows > 3)
        {
            var expand = new MenuItem { Header = showAllLayers ? Text("仅显示前三层", "Show first three") : Text("显示全部图层", "Show all layers") };
            expand.Click += (_, _) => { showAllLayers = !showAllLayers; foldedTracks.Remove(key); RememberTracks(); DrawLanes(); };
            menu.Items.Insert(0, expand);
        }
        button.ContextMenu = menu;
        summary.ContextMenu = menu;
    }

    void LayerRemainder(int count)
    {
        string label = showAllLayers ? Text("收起", "Less") : Text($"另 {count} 层", $"+{count} more");
        var more = SwiftViews.Hit(label, "tracks.more", new Border { Height = 22, CornerRadius = new CornerRadius(5),
            Background = DS.ControlWell, Child = DS.Text(compactLabels ? (showAllLayers ? "−" : $"+{count}") : label, 11, DS.SecondaryText) },
            _ => { showAllLayers = !showAllLayers; RememberTracks(); DrawLanes(); });
        more.ToolTip = showAllLayers ? Text("仅显示前三层", "Show first three") : Text("显示全部图层", "Show all layers");
        var row = new Grid { Height = 24 };
        row.Children.Add(more);
        attachedLabels.Children.Add(row);
        var strip = new Grid { Height = 24, Background = DS.CardFill, Cursor = System.Windows.Input.Cursors.Hand };
        var note = DS.Text(showAllLayers ? Text("仅显示前三层", "Show first three") : Text($"展开其余 {count} 层", $"Show {count} more layers"), 11, DS.SecondaryText);
        note.Margin = new Thickness(10, 0, 0, 0);
        strip.Children.Add(note);
        strip.MouseLeftButtonDown += (_, e) => { e.Handled = true; showAllLayers = !showAllLayers; RememberTracks(); DrawLanes(); };
        attachedTracks.Children.Add(strip);
    }

    void HideTrack(string key)
    {
        hiddenRows.Add(key); RememberTracks(); Gutter(); DrawLanes();
        ShowToast(Text("轨道已隐藏，点时间线左上角的眼睛可恢复", "Track hidden. Use the eye above the track names to show it again."));
    }
    ContextMenu LaneMenu(string key, string name, Action clear)
    {
        var menu = new ContextMenu();
        var hide = new MenuItem { Header = Text("隐藏轨道", "Hide track") };
        hide.Click += (_, _) => HideTrack(key);
        var remove = new MenuItem { Header = Text("清空轨道…", "Clear track…"), Foreground = DS.DestructiveInk };
        remove.Click += (_, _) =>
        {
            if (MessageBox.Show(this, Text($"清空「{name}」里的片段？可撤销，源文件会保留。",
                $"Clear all items in “{name}”? You can undo this. Source files will be preserved."),
                "FoxRec", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK)
                clear();
        };
        menu.Items.Add(hide); menu.Items.Add(remove);
        return menu;
    }

    void ClearItems(IEnumerable<Guid> ids, bool captions)
    {
        if (doc is not { } d) return;
        var chosen = ids.ToHashSet();
        Change(() =>
        {
            if (captions) d.Captions.RemoveAll(c => chosen.Contains(c.Id));
            else
            {
                d.Layers.RemoveAll(l => chosen.Contains(l.Id));
                foreach (var layer in d.Layers)
                    if (layer.DetachedAudio is Guid child && chosen.Contains(child)) layer.DetachedAudio = null;
            }
            ClearSecondarySelection();
        }, retime: false);
    }

    void ClearTrack(EffectKind kind, bool spatial, bool video = false)
    {
        if (doc is not { } d) return;
        Change(() =>
        {
            d.Effects.RemoveAll(e => e.Kind == kind && e.IsVideoZoom == video && (kind != EffectKind.Motion ||
                (e.Scene.MotionMode == "screen3D") == spatial));
            if (kind == EffectKind.Motion && !video)
                for (int i = 0; i < d.Clips.Count; ++i)
                {
                    var clip = d.Clips[i];
                    if (HasClipMotion(clip.Scene) && (clip.Scene.MotionMode == "screen3D") == spatial)
                        d.Clips[i] = clip with { Scene = ClearBaseMotion(clip.Scene) };
                }
            ClearSecondarySelection();
        }, retime: false);
    }
}
