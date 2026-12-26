using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

public sealed record MarkerLabel(Guid SourceId, double Time, string Name);
internal readonly record struct PresentedMarker(Guid SourceId, double SourceTime, double Time, string Name);

public sealed partial class Project
{
    // Preserve marker times from old projects. Names, like their markers,
    // follow the original take through ripple cuts, copies and speed changes.
    public List<MarkerLabel> MarkerLabels { get; set; } = [];

    internal IEnumerable<PresentedMarker> VisibleMarkers(bool labels = true)
    {
        double start = 0;
        var names = labels && MarkerLabels.Count > 0 ? MarkerLabels.ToLookup(v => (v.SourceId, v.Time)) : null;
        var tables = new Dictionary<Guid, double[]>();
        foreach (var clip in Clips)
        {
            if (!clip.Frozen)
            {
                if (!tables.TryGetValue(clip.SourceId, out var times))
                    tables[clip.SourceId] = times = (Source(clip)?.Markers ?? Markers).Order().ToArray();
                int lo = 0, hi = times.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (times[mid] < clip.Start) lo = mid + 1; else hi = mid;
                }
                for (int i = lo; i < times.Length && times[i] < clip.End; i++)
                {
                    double time = times[i];
                    yield return new(clip.SourceId, time, start + (time - clip.Start) / clip.Speed,
                        names?[(clip.SourceId, time)].LastOrDefault()?.Name ?? "");
                }
            }
            start += clip.Length;
        }
    }

    internal void LabelMarker(Guid source, double at, string? label)
    {
        MarkerLabels.RemoveAll(n => n.SourceId == source && n.Time == at);
        if (!string.IsNullOrWhiteSpace(label))
            MarkerLabels.Add(new(source, at, label.ReplaceLineEndings(" ").Trim()));
    }

    internal void RemoveMarker(PresentedMarker marker)
    {
        var marks = marker.SourceId == Guid.Empty ? Markers : Sources.Find(s => s.Id == marker.SourceId)?.Markers;
        marks?.RemoveAll(t => t == marker.SourceTime);
        LabelMarker(marker.SourceId, marker.SourceTime, null);
    }
}

internal sealed partial class Editor
{
    Popup CardPopup(Button anchor, FrameworkElement content)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(13), Padding = new Thickness(12),
            BorderThickness = new Thickness(1), BorderBrush = DS.Hairline, Background = DS.PanelRaised,
            Effect = DS.SoftShadow(18, 3, .17), Child = content, Margin = new Thickness(14)
        };
        var popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Bottom,
            StaysOpen = false, AllowsTransparency = true, HorizontalOffset = -14,
            VerticalOffset = -10, Child = card, PopupAnimation = SystemParameters.ClientAreaAnimation ? PopupAnimation.Fade : PopupAnimation.None
        };
        card.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; popup.IsOpen = false; } };
        return popup;
    }

    void JumpTo(double t)
    {
        if (doc == null) return;
        PausePlayer(); SetTime(t, true); QueueStill(true);
        double x = TrackWidth() * t / doc.Length;
        if (x < timelineScroll.HorizontalOffset || x > timelineScroll.HorizontalOffset + timelineScroll.ViewportWidth)
            timelineScroll.ScrollToHorizontalOffset(Math.Max(0, x - timelineScroll.ViewportWidth * .35));
    }

    void AddMarker()
    {
        if (doc == null || operation != null) return;
        var d = doc;
        var (index, time) = d.Map(seek.Value);
        var clip = d.Clips[index];
        if (clip.Frozen) { ShowToast(Text("请在非定格片段添加标记", "Choose a moving clip to mark.")); return; }
        time = Math.Min(time, Math.Max(clip.Start, clip.End - .00001));
        var list = d.Source(clip)?.Markers ?? d.Markers;
        if (list.Any(a => Math.Abs(a - time) < .01)) { ShowToast(Text("这里已有标记", "Already marked")); return; }
        double mark = time;
        Change(() => { list.Add(mark); list.Sort(); }, retime: false);
        ShowToast(Text("已添加标记 · ", "Marker added · ") + Timecode(seek.Value));
    }

    void MoveToMarker(int direction)
    {
        if (doc == null) return;
        var times = doc.MarkerTimes().Order().ToList();
        if (times.Count == 0) { ShowToast(Text("按 M 添加标记", "Press M to add a marker")); return; }
        JumpTo(direction > 0 ? times.FirstOrDefault(t => t > seek.Value + .001, times[0]) :
            times.LastOrDefault(t => t < seek.Value - .001, times[^1]));
    }

    void DrawMarkers(double width, double duration, double left, double right)
    {
        if (doc == null) return;
        int n = 0;
        foreach (var point in doc.VisibleMarkers())
        {
            ++n;
            double x = point.Time / duration * width;
            if (x < left - 12 || x > right + 12) continue;
            var shape = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M1,0 L9,0 L9,10 L5,14 L1,10 Z"),
                Fill = DS.Highlight, Stroke = DS.PanelSurface, StrokeThickness = 1
            };
            string title = (point.Name.Length > 0 ? point.Name : Text($"标记 {n}", $"Marker {n}")) + "   " + Timecode(point.Time);
            var pin = SwiftViews.Hit(title, "timeline.marker." + n, shape, _ => JumpTo(point.Time));
            pin.Width = 12; pin.Height = 14;
            pin.PreviewMouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                Menu(pin, [
                    (Text("编辑标记", "Edit marker"), () => NameMarker(point)),
                    (Text("删除标记", "Remove marker"), () => Change(() => doc.RemoveMarker(point), retime: false))
                ]);
            };
            // Keep the marker button independent from scrubbing on the ruler.
            Canvas.SetLeft(pin, Math.Clamp(x - 6, 0, Math.Max(0, width - 12)));
            Canvas.SetTop(pin, 11);
            Panel.SetZIndex(pin, 4);
            ruler.Children.Add(pin);
        }
    }

    void NameMarker(PresentedMarker point)
    {
        if (doc == null) return;
        var panel = new StackPanel { Margin = new Thickness(18) };
        var win = Dialog(this, Text("编辑标记", "Edit marker") + " · " + Timecode(point.Time), panel, 360);
        var edit = Input(point.Name, Text("标记名称", "Marker name"));
        edit.MaxLength = 120;
        var save = DS.PillButton(Text("保存", "Save"), () =>
        {
            Change(() => doc.LabelMarker(point.SourceId, point.SourceTime, edit.Text), retime: false);
            win.DialogResult = true;
        }, "check", "primary");
        save.Margin = new Thickness(0, 10, 0, 0); save.IsDefault = true;
        panel.Children.Add(edit); panel.Children.Add(save);
        win.Loaded += (_, _) => { edit.Focus(); edit.SelectAll(); };
        win.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.ShowDialog();
    }

    internal static string Chapters(Project project)
    {
        var chapters = new SortedDictionary<int, string>();
        int n = 0;
        foreach (var mark in project.VisibleMarkers())
        {
            ++n;
            int at = (int)Math.Floor(mark.Time + .000001);
            string name = mark.Name.Length == 0 ? Text($"标记 {n}", $"Marker {n}") : mark.Name;
            chapters.TryAdd(at, name);
        }
        if (chapters.Count > 0) chapters.TryAdd(0, Text("开场", "Intro"));
        return string.Join(Environment.NewLine, chapters.Select(entry =>
        {
            int t = entry.Key;
            string stamp = t >= 3600 ? $"{t / 3600}:{t / 60 % 60:00}:{t % 60:00}" : $"{t / 60:00}:{t % 60:00}";
            return stamp + " " + entry.Value;
        }));
    }

    void MarkerPanel(Button anchor)
    {
        if (doc == null) return;
        var d = doc;
        var body = new StackPanel { Width = 288 };
        var popup = CardPopup(anchor, body);
        var points = d.VisibleMarkers().ToList();
        var add = Tool("plus", Text("添加标记 · M", "Add marker · M"), _ => { popup.IsOpen = false; AddMarker(); });
        body.Children.Add(Heading(Text($"标记  {points.Count}", $"Markers  {points.Count}"), add));
        var entries = new StackPanel();
        if (points.Count == 0)
            entries.Children.Add(DS.InfoNote("bookmark", Text("按 M 添加标记，用 [ 和 ] 在标记之间跳转。", "Use M to mark a moment and [ or ] to jump between markers.")));
        int number = 0;
        foreach (var point in points)
        {
            ++number;
            var row = new DockPanel { Height = 40 };
            var rename = Tool("pencil", Text("编辑标记", "Edit marker"), _ => { popup.IsOpen = false; NameMarker(point); });
            var remove = Tool("trash", Text("删除标记", "Delete marker"), _ =>
            {
                popup.IsOpen = false; Change(() => d.RemoveMarker(point), retime: false);
            });
            DockPanel.SetDock(remove, Dock.Right); DockPanel.SetDock(rename, Dock.Right);
            row.Children.Add(remove); row.Children.Add(rename);
            var label = new StackPanel { Margin = new Thickness(6, 0, 4, 0) };
            var name = DS.Text(point.Name.Length > 0 ? point.Name : Text($"标记 {number}", $"Marker {number}"), 12, DS.PrimaryText, FontWeights.Medium);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            label.Children.Add(name); label.Children.Add(DS.Text(Timecode(point.Time), 10.5, DS.TertiaryText));
            var jump = SwiftViews.Hit(name.Text, "marker.jump." + number, label, _ => { popup.IsOpen = false; JumpTo(point.Time); });
            jump.HorizontalContentAlignment = HorizontalAlignment.Stretch; row.Children.Add(jump);
            entries.Children.Add(row);
        }
        body.Children.Add(new ScrollViewer { Content = entries, MaxHeight = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        if (points.Count > 0)
        {
            var copy = DS.PillButton(Text("复制章节时间戳", "Copy chapter timestamps"), () =>
            {
                popup.IsOpen = false;
                try { Clipboard.SetText(Chapters(d)); ShowToast(Text("已复制章节时间戳", "Chapter timestamps copied")); }
                catch (System.Runtime.InteropServices.COMException e) { ShowToast(e.Message); }
            }, "paste");
            copy.Margin = new Thickness(0, 8, 0, 0); body.Children.Add(copy);
        }
        popup.IsOpen = true;
    }
}
