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
    enum Part { Clip, Caption, Layer, Effect }
    readonly record struct Target(Part Track, Guid Id);
    readonly record struct Hit(Target Item, Rect Bounds);
    readonly HashSet<Target> group = [];
    readonly Canvas groupArt = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly Border marquee = new()
    {
        Background = SwiftViews.ColorBrush("#23C4633F"), BorderThickness = new Thickness(1), BorderBrush = DS.Highlight,
        Visibility = Visibility.Collapsed, IsHitTestVisible = false, CornerRadius = new CornerRadius(3)
    };
    Project? copiedGroup;
    HashSet<Target>? copiedItems;

    bool Selected(Part kind, Guid id) => group.Contains(new(kind, id));
    void SelectClipRange(int to)
    {
        if (doc == null || Index < 0 || to < 0 || to >= doc.Clips.Count) return;
        PausePlayer();
        ClearSecondarySelection();
        for (int i = Math.Min(Index, to); i <= Math.Max(Index, to); ++i)
            group.Add(new(Part.Clip, doc.Clips[i].Lineage));
        DrawGroup();
        RefreshClipSelectionVisuals();
        Inspect();
    }
    void ClearGroup()
    {
        group.Clear();
        groupArt.Children.Clear();
    }

    List<Hit> GroupBounds()
    {
        var result = new List<Hit>();
        void Add(Border card)
        {
            if (card.Tag is not Target target || card.ActualWidth < 1 || !card.IsVisible) return;
            var point = card.TranslatePoint(new Point(), filmTracks);
            result.Add(new(target, new Rect(point, card.RenderSize)));
        }
        foreach (var clip in clipViews) Add(clip.Card);
        foreach (var lane in laneLayouts)
            if (lane.Lane is BufferedLane { Buffered: true } buffered) buffered.AddBounds(filmTracks, result);
            else foreach (var bar in lane.Bars) Add(bar.Pill);
        return result;
    }

    void DrawGroup(List<Hit>? hits = null)
    {
        groupArt.Children.Clear();
        if (group.Count == 0) return;
        foreach (var hit in hits ?? GroupBounds())
        {
            if (!group.Contains(hit.Item)) continue;
            var outline = new Border
            {
                Width = hit.Bounds.Width, Height = hit.Bounds.Height,
                CornerRadius = new CornerRadius(5), BorderBrush = DS.Highlight,
                BorderThickness = new Thickness(1.5), Background = SwiftViews.ColorBrush("#1EC4633F")
            };
            Canvas.SetLeft(outline, hit.Bounds.Left);
            Canvas.SetTop(outline, hit.Bounds.Top);
            groupArt.Children.Add(outline);
        }
    }

    void ConnectGroupSelection()
    {
        timelineOverlay.Children.Insert(0, groupArt);
        timelineOverlay.Children.Add(marquee);
        filmTracks.SizeChanged += (_, _) =>
        {
            groupArt.Width = filmTracks.ActualWidth; groupArt.Height = filmTracks.ActualHeight;
            DrawGroup(); DrawRange();
        };
        List<Hit>? hits = null;
        var initial = new HashSet<Target>();
        Point from = new();
        bool moving = false, dragged = false;
        double delta = 0;
        ExportInterval limits = default;
        double[]? snapEdges = null;
        var translation = new TranslateTransform();
        void EndMove()
        {
            snapEdges = null;
            groupArt.RenderTransform = Transform.Identity;
            translation.X = 0;
        }
        void UpdateMove(Point at)
        {
            if (doc == null || hits == null) return;
            if (!dragged && Math.Abs(at.X - from.X) < 2.5) return;
            if (!dragged)
            {
                limits = GroupExtent(doc, group);
                DrawGroup(hits);
                groupArt.RenderTransform = translation;
                dragged = true;
            }
            double pixels = TrackWidth() / seek.Maximum;
            double position = limits.Start + (at.X - from.X) / pixels;
            double length = limits.End - limits.Start;
            HideSnapGuide();
            if (ShouldSnap)
            {
                snapEdges ??= doc.CutTimes().Concat(doc.MarkerTimes()).Append(seek.Value).Order().ToArray();
                position = PrimaryPlacement.SnapEdges(snapEdges, position, length, MainSnapRadius(pixels), out var guide);
                if (guide.HasValue) ShowSnapGuide(guide.Value * pixels);
            }
            delta = Math.Clamp(position - limits.Start, -limits.Start, Math.Max(0, 1e7 - limits.End));
            translation.X = delta * pixels;
            ShowDragHud(at.X, 2, $"{Timecode(limits.Start + delta)} – {Timecode(limits.End + delta)}");
        }
        void ContinueMove() => UpdateMove(Mouse.GetPosition(filmTracks));
        filmTracks.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (doc == null || operation != null || isTimelineDragging || rangeTool || blade) return;
            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            Target? clicked = null;
            bool background = false;
            for (var node = e.OriginalSource as DependencyObject; node != null && node != filmTracks; node = node is FrameworkContentElement text ? text.Parent : VisualTreeHelper.GetParent(node))
            {
                if (node is Button) return;
                if (node is FrameworkElement { Tag: Target key }) { clicked = key; break; }
                if (node is BufferedLane { Buffered: true } track && track.At(e.GetPosition(track)) is { } target)
                {
                    clicked = target;
                    break;
                }
                if (node is Canvas { Tag: "marquee" }) background = true;
            }
            if (clicked is Target part && ctrl)
            {
                if (part.Track == Part.Clip && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    int i = doc.Clips.FindIndex(c => c.Lineage == part.Id);
                    if (i >= 0 && i < clipViews.Count && !doc.Clips[i].Frozen)
                    {
                        var body = clipViews[i].Card;
                        if (e.GetPosition(body).X >= body.ActualWidth - Math.Min(9, body.ActualWidth * .25)) return;
                    }
                }
                e.Handled = true; PausePlayer();
                if (group.Count == 0)
                {
                    Target? active = selectedCue.HasValue ? new(Part.Caption, selectedCue.Value) :
                        selectedLayer.HasValue ? new(Part.Layer, selectedLayer.Value) :
                        selectedEffect.HasValue ? new(Part.Effect, selectedEffect.Value) : null;
                    ClearSecondarySelection();
                    if (active.HasValue && active != part) group.Add(active.Value);
                }
                if (!group.Add(part)) group.Remove(part);
                DrawGroup(); RefreshClipSelectionVisuals(); Inspect();
                return;
            }
            if (clicked is { Track: Part.Clip } primary && group.Contains(primary) && SelectedPrimary() != null) return;
            moving = clicked.HasValue && group.Contains(clicked.Value) && CanMoveGroup();
            if (!moving && clicked != null)
            {
                if (group.Count > 0) { ClearGroup(); RefreshClipSelectionVisuals(); }
                return;
            }
            if (!moving && !(background || ctrl && ruler.IsMouseOver)) return;
            PausePlayer();
            from = e.GetPosition(filmTracks);
            var previous = new HashSet<Target>(group);
            hits = GroupBounds(); initial.Clear();
            if (!moving)
            {
                if (ctrl) initial.UnionWith(group);
                ClearSecondarySelection();
                group.UnionWith(initial);
            }
            delta = 0; dragged = false;
            isTimelineDragging = BeginTimelineDrag(filmTracks, () =>
            {
                hits = null;
                EndMove();
                group.Clear(); group.UnionWith(previous);
                marquee.Visibility = Visibility.Collapsed;
            });
            e.Handled = true;
        };
        filmTracks.PreviewMouseMove += (_, e) =>
        {
            if (!filmTracks.IsMouseCaptured || hits == null || doc == null) return;
            var at = e.GetPosition(filmTracks);
            if (moving)
            {
                UpdateMove(at);
                if (dragged) FollowDrag(ContinueMove);
            }
            else
            {
                if (!dragged && (at - from).Length < 4) return;
                dragged = true;
                var box = new Rect(from, at);
                marquee.Width = Math.Max(1, box.Width); marquee.Height = Math.Max(1, box.Height);
                Canvas.SetLeft(marquee, box.Left); Canvas.SetTop(marquee, box.Top);
                marquee.Visibility = Visibility.Visible;
                var next = new HashSet<Target>(initial);
                foreach (var hit in hits) if (box.IntersectsWith(hit.Bounds)) next.Add(hit.Item);
                if (!group.SetEquals(next))
                {
                    group.Clear(); group.UnionWith(next);
                    DrawGroup(hits);
                }
            }
            e.Handled = true;
        };
        filmTracks.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (hits == null || !filmTracks.IsMouseCaptured || doc == null) return;
            if (moving) { UpdateMove(e.GetPosition(filmTracks)); EndMove(); }
            hits = null; ReleaseTimelineDrag(filmTracks);
            isTimelineDragging = false; marquee.Visibility = Visibility.Collapsed; HideDragHud();
            if (moving && dragged) MoveGroup(delta);
            else if (!moving && !dragged)
            {
                JumpTo(Math.Clamp(from.X / TrackWidth(), 0, 1) * doc.Length);
            }
            DrawGroup(); RefreshClipSelectionVisuals(); Inspect(); e.Handled = true;
        };
    }

    bool CanMoveGroup() => group.Count > 0 && (group.All(t => t.Track is Part.Caption or Part.Layer) || SelectedPrimary() != null);
    static ExportInterval GroupExtent(Project p, HashSet<Target> selected)
    {
        double lo = p.Length, hi = 0;
        void Include(double from, double to) { lo = Math.Min(lo, from); hi = Math.Max(hi, to); }
        double head = 0;
        foreach (var clip in p.Clips)
        {
            if (selected.Contains(new(Part.Clip, clip.Lineage))) Include(head, head + clip.Length);
            foreach (var effect in p.Effects.Where(e => e.Group == clip.Group && selected.Contains(new(Part.Effect, e.Id))))
            {
                double a = Math.Max(clip.Start, effect.Start), b = Math.Min(clip.End, effect.End);
                if (b > a) Include(head + (a - clip.Start) / clip.Speed, head + (b - clip.Start) / clip.Speed);
            }
            head += clip.Length;
        }
        foreach (var cue in p.Captions) if (selected.Contains(new(Part.Caption, cue.Id))) Include(cue.Start, cue.End);
        foreach (var layer in p.Layers) if (selected.Contains(new(Part.Layer, layer.Id))) Include(layer.Start, layer.End);
        return lo < hi ? new(lo, hi) : new(0, p.Length);
    }

    void MoveGroup(double seconds)
    {
        if (doc is not { } p || !CanMoveGroup()) return;
        if (SelectedPrimary() is { } primary)
        {
            var move = new PrimaryPlacement(p, primary.First, primary.Last, CursorTime);
            move.Move(move.Start + seconds);
            ApplyPlacement(move);
            return;
        }
        var limits = GroupExtent(p, group);
        double shift = Math.Clamp(seconds, -limits.Start, Math.Max(0, 1e7 - limits.End));
        if (Math.Abs(shift) < .000001) return;
        double previousLength = p.Length;
        Change(() =>
        {
            p.ExtendTo(limits.End + shift);
            p.Captions = p.Captions.Select(c => Selected(Part.Caption, c.Id) ?
                c with { Start = Math.Max(0, c.Start + shift), End = c.End + shift, Edited = true } : c).OrderBy(c => c.Start).ToList();
            foreach (var layer in p.Layers.Where(l => Selected(Part.Layer, l.Id)))
            { layer.Start = Math.Max(0, layer.Start + shift); layer.End += shift; }
        }, retime: false);
        KeepTimeScale(previousLength);
    }

    void DeleteGroup()
    {
        if (doc is not { } d || group.Count == 0) return;
        if (d.Clips.All(c => c.IsGap || Selected(Part.Clip, c.Lineage)))
        { ShowToast(Text("请至少保留一段主轨素材", "Keep at least one main clip.")); return; }
        Change(() =>
        {
            d.Captions.RemoveAll(c => Selected(Part.Caption, c.Id));
            d.Layers.RemoveAll(l => Selected(Part.Layer, l.Id));
            foreach (var layer in d.Layers)
                if (layer.DetachedAudio is Guid audio && Selected(Part.Layer, audio)) layer.DetachedAudio = null;
            d.Effects.RemoveAll(e => Selected(Part.Effect, e.Id));
            var before = d.Snapshot();
            d.Clips.RemoveAll(c => Selected(Part.Clip, c.Lineage));
            d.ReconcileTiming(before); ClearSecondarySelection();
        }, retime: false);
    }

    void CopyGroup()
    {
        if (doc == null) return;
        MarkTimelineCopy();
        copiedGroup = doc.Snapshot(); copiedItems = new(group);
        copiedClip = null; copiedCue = null; copiedLayer = null; copiedEffect = null; copied = null;
        ShowToast(Text($"已复制 {group.Count} 项", $"Copied {group.Count} items"));
    }

    void PasteGroup()
    {
        if (doc is not { } d || copiedGroup is not { } old || copiedItems == null || copiedItems.Count == 0) return;
        var selected = copiedItems;
        if (old.Layers.Any(l => selected.Contains(new(Part.Layer, l.Id)) && l.AssetId != Guid.Empty && d.AssetById(l.AssetId) == null) ||
            old.Clips.Any(c => selected.Contains(new(Part.Clip, c.Lineage)) && c.SourceId != Guid.Empty && d.Source(c) == null))
        { ShowToast(Text("已找不到原素材，请重新复制", "Source missing. Copy the selection again.")); return; }
        double at = CursorTime;
        var bounds = GroupExtent(old, selected);
        double offset = at - bounds.Start;
        double oldLength = d.Length;
        ClearSecondarySelection();
        Change(() =>
        {
            var before = d.Snapshot();
            double position = at;
            var copiedTakes = new HashSet<Guid>();
            var bindings = new Dictionary<Guid, Guid>();
            var companions = new List<(int Index, Layer[] Children)>();
            foreach (var clip in old.Clips.Where(c => selected.Contains(new(Part.Clip, c.Lineage))))
            {
                int index = d.PasteClip(position, clip, old.Effects);
                if (clip.SoundBinding is { } binding && d.Clips[index].SoundBinding is { } replacement)
                {
                    if (!bindings.TryAdd(binding.Group, replacement.Group))
                        d.Clips[index] = d.Clips[index] with { SoundBinding = replacement with { Group = bindings[binding.Group] } };
                }
                group.Add(new(Part.Clip, d.Clips[index].Lineage));
                if (clip.OverlayOrigin != null)
                    companions.Add((index, old.VisualCompanions(clip, old.Begin(old.Clips.IndexOf(clip)))));
                position += clip.Length; copiedTakes.Add(clip.Group);
            }
            d.ReconcileTiming(before);
            foreach (var (slot, children) in companions) d.PasteCompanions(slot, children);
            if (!selected.Any(s => s.Track == Part.Clip) && selected.Any(s => s.Track is Part.Layer or Part.Caption))
                d.ExtendTo(at + bounds.End - bounds.Start);
            var owned = companions.SelectMany(x => x.Children).Select(l => l.Id).ToHashSet();
            foreach (var cue in old.Captions.Where(c => selected.Contains(new(Part.Caption, c.Id))))
            {
                double start = Math.Max(0, cue.Start + offset);
                double end = Math.Min(d.Length, cue.End + offset);
                if (end - start <= .001) continue;
                var copy = cue with { Id = Guid.NewGuid(), Start = start, End = end };
                d.Captions.Add(copy); group.Add(new(Part.Caption, copy.Id));
            }
            d.Captions.Sort((x,y) => x.Start.CompareTo(y.Start));
            var layers = old.Layers.Where(l => !owned.Contains(l.Id) && selected.Contains(new(Part.Layer, l.Id)) && l.Start + offset < d.Length - .001).ToArray();
            var ids = layers.ToDictionary(l => l.Id, _ => Guid.NewGuid());
            foreach (var layer in layers)
            {
                var copy = layer with { Id = ids[layer.Id], MainGroup = null, Start = Math.Max(0, layer.Start + offset),
                    AudioOrigin = layer.AudioOrigin is { } origin && bindings.TryGetValue(origin.Group, out var nextBinding)
                        ? origin with { Group = nextBinding } : null,
                    End = Math.Min(d.Length, layer.End + offset), DetachedAudio = layer.DetachedAudio is Guid linked &&
                        ids.TryGetValue(linked, out var partner) ? partner : null };
                d.Layers.Add(copy); group.Add(new(Part.Layer, copy.Id));
            }
            var copiedLinks = new Dictionary<Guid, Guid>();
            foreach (var effect in old.Effects.Where(e => selected.Contains(new(Part.Effect, e.Id)) && !copiedTakes.Contains(e.Group)))
            {
                var span = GroupExtent(old, [new(Part.Effect, effect.Id)]);
                double t = span.Start + offset;
                if (t < 0 || t >= d.Length - .001) continue;
                var (index, source) = d.Map(t);
                var target = d.Clips[index];
                var copy = effect with { Id = Guid.NewGuid(), Group = target.Group, Start = source,
                    End = Math.Min(target.End, source + span.Duration * target.Speed), Scene = effect.Scene with { } };
                if (effect.LayoutLink is Guid pair)
                {
                    if (!copiedLinks.TryGetValue(pair, out var next)) copiedLinks[pair] = next = Guid.NewGuid();
                    copy.LayoutLink = next;
                }
                d.Effects.Add(copy); group.Add(new(Part.Effect, copy.Id));
            }
        }, retime: false);
        if (at >= oldLength) { KeepTimeScale(oldLength); JumpTo(at); }
    }

    void GroupInspector()
    {
        if (doc is not { } d) return;
        tabStrip.Content = null;
        var span = GroupExtent(d, group);
        inspector.Children.Add(DS.InspectorHeader(Text("多项选择", "Selection"), Text($"{group.Count} 项", $"{group.Count} items")));
        inspector.Children.Add(DS.Text($"{Timecode(span.Start)} – {Timecode(span.End)}", 12, DS.SecondaryText));
        inspector.Children.Add(DS.Section(Text("剪辑", "Edit"), [
            DS.PillButton(Text("复制选中内容", "Copy selection"), CopyGroup, "paste", id: "group.copy"),
            DS.PillButton(Text("将选中范围设为导出区间", "Mark selection for export"), () =>
            {
                ClearSecondarySelection(); rangeStart = span.Start; rangeEnd = span.End; DrawRange(); GoBackToRange();
            }, "fit"),
            DS.PillButton(Text("删除所选", "Delete selected"), DeleteGroup, "trash", id: "group.delete"),
            DS.PillButton(Text("取消选择", "Deselect"), GoBack, "close")
        ]));
        if (CanMoveGroup()) inspector.Children.Add(DS.InfoNote("move", Text("拖动任意选中项可以整体平移。按 Alt + ← 或 → 微调。", "Drag selected items together. Use Alt + left or right to nudge.")));
        void GoBackToRange() { overview = true; RefreshClipSelectionVisuals(); Inspect(); DrawLanes(); }
    }
}
