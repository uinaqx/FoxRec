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
    Clip? copiedClip;
    Caption? copiedCue;
    Layer? copiedLayer;
    EffectSpan[] copiedSpans = [];
    Layer[] copiedCompanions = [];
    bool rangeTool, selectingRange;
    double rangeStart, rangeEnd;
    readonly Border rangeHighlight = new()
    {
        Background = SwiftViews.ColorBrush("#25C4633F"), BorderBrush = DS.Highlight,
        BorderThickness = new Thickness(1, 0, 1, 0), IsHitTestVisible = false
    };
    (double Start, double End)? Range => Math.Abs(rangeStart - rangeEnd) >= .02 ? (Math.Min(rangeStart, rangeEnd), Math.Max(rangeStart, rangeEnd)) : null;
    void DrawRange()
    {
        if (doc == null || Range is not { } range)
        {
            rangeHighlight.Visibility = Visibility.Collapsed; return;
        }
        if (!timelineOverlay.Children.Contains(rangeHighlight)) timelineOverlay.Children.Insert(0, rangeHighlight);
        rangeHighlight.Visibility = Visibility.Visible;
        rangeHighlight.Width = Math.Max(1, (range.End - range.Start) / doc.Length * TrackWidth());
        rangeHighlight.Height = Math.Max(92, filmTracks.ActualHeight);
        Canvas.SetLeft(rangeHighlight, range.Start / doc.Length * TrackWidth());
        Canvas.SetTop(rangeHighlight, 0);
    }
    void ClearRange() { rangeStart = rangeEnd = 0; selectingRange = false; DrawRange(); }
    void BeginRange(MouseEventArgs e)
    {
        if (doc == null) return;
        PausePlayer();
        var original = (rangeStart, rangeEnd);
        if (!BeginTimelineDrag(ruler, () => (rangeStart, rangeEnd) = original)) return;
        ClearSecondarySelection();
        isTimelineDragging = selectingRange = true;
        rangeStart = rangeEnd = Math.Clamp(e.GetPosition(ruler).X / TrackWidth(), 0, 1) * doc.Length;
        SetTime(rangeStart, true); DrawRange(); RenderScrubPreview(true);
    }
    void UpdateRange(MouseEventArgs e)
    {
        if (doc == null || !selectingRange) return;
        rangeEnd = Math.Clamp(e.GetPosition(ruler).X / TrackWidth(), 0, 1) * doc.Length;
        DrawRange();
        ShowDragHud(rangeEnd / doc.Length * TrackWidth(), 0, $"{Math.Abs(rangeStart - rangeEnd):0.00}s");
    }
    void CopySelection()
    {
        if (doc == null || Index < 0) return;
        MarkTimelineCopy();
        if (group.Count != 0) { CopyGroup(); return; }
        copiedGroup = null; copiedItems = null;
        copiedClip = null; copiedCue = null; copiedLayer = null; copiedEffect = null; copied = null;
        if (ActiveCue is { } cue) copiedCue = cue with { };
        else if (ActiveLayer is { } layer) copiedLayer = layer with { };
        else if (ActiveEffect != null) { CopyEffects(); return; }
        else
        {
            var c = doc.Clips[Index];
            copiedClip = c with { Scene = c.Scene with { } };
            copiedCompanions = doc.VisualCompanions(c, doc.Begin(Index));
            copied = c.Scene with { };
            copiedSpans = doc.Effects.Where(e => e.Group == c.Group && e.End > c.Start && e.Start < c.End)
                .Select(e => e with { Scene = e.Scene with { } }).ToArray();
        }
        ShowToast(Text("已复制片段", "Clip copied"));
    }
    void PasteSelection()
    {
        if (doc == null) return;
        if (copiedGroup != null) { PasteGroup(); return; }
        if (copiedEffect != null) { PasteEffects(false); return; }
        double at = CursorTime;
        double previousLength = doc.Length;
        if (copiedClip != null)
        {
            ClearSecondarySelection();
            if (copiedClip.SourceId != Guid.Empty && doc.Source(copiedClip) == null ||
                copiedCompanions.Any(l => doc.AssetById(l.AssetId) == null))
            { ShowToast(Text("原素材已移除，请重新复制。", "Source missing. Copy the clip again.")); return; }
            Change(() =>
            {
                var previous = doc.Snapshot();
                int slot = doc.PasteClip(at, copiedClip, copiedSpans);
                doc.ReconcileTiming(previous);
                doc.PasteCompanions(slot, copiedCompanions);
            }, retime: false);
            if (at > previousLength) { KeepTimeScale(previousLength); JumpTo(at); }
        }
        else if (copiedCue != null || copiedLayer != null)
        {
            ClearSecondarySelection();
            if (copiedCue is { } cue)
            {
                var copy = cue with { Id = Guid.NewGuid(), Start = at, End = at + cue.End - cue.Start };
                selectedCue = copy.Id;
                Change(() => { doc.ExtendTo(copy.End); doc.Captions.Add(copy); doc.Captions.Sort((a, b) => a.Start.CompareTo(b.Start)); }, retime: false);
            }
            else if (copiedLayer is { } l)
            {
                var copy = l with { Id = Guid.NewGuid(), Start = at, End = at + l.End - l.Start, DetachedAudio = null, MainGroup = null, AudioOrigin = null };
                selectedLayer = copy.Id;
                Change(() => { doc.ExtendTo(copy.End); doc.Layers.Add(copy); }, retime: false);
            }
            KeepTimeScale(previousLength);
            if (at > previousLength) JumpTo(at);
        }
        else PasteEffects(false);
    }
    void SplitSelection() => SplitSelection(seek.Value);
    void SplitSelection(double t)
    {
        string previous = revision;
        SplitAtTime(t);
        if (previous != revision && doc != null) ShowSplit(t);
    }
    void SplitAtTime(double t)
    {
        if (doc == null) return;
        if (ActiveLayer is { } layer)
        {
            if (t - layer.Start < .03 || layer.End - t < .03) return;
            Change(() =>
            {
                var right = layer with { Id = Guid.NewGuid(), Offset = layer.Sample(t), Start = t, DetachedAudio = null };
                layer.End = t; doc.Layers.Add(right); selectedLayer = right.Id;
            });
        }
        else if (ActiveCue is { } cue)
        {
            if (t - cue.Start < .03 || cue.End - t < .03) return;
            Change(() =>
            {
                int i = doc.Captions.IndexOf(cue);
                var (left, right) = Subtitles.Divide(cue, t);
                doc.Captions[i] = left;
                doc.Captions.Add(right); doc.Captions.Sort((a, b) => a.Start.CompareTo(b.Start)); selectedCue = right.Id;
            });
        }
        else if (ActiveEffect is { } e)
        {
            var (i, at) = doc.Map(t);
            if (doc.Clips[i].Group != e.Group || at - e.Start < .03 || e.End - at < .03) return;
            Change(() =>
            {
                selectedEffect = doc.SplitEffect(e, at).Id;
            });
        }
        else
        {
            var frame = SourceFrame(doc.Clips[doc.Map(t).Index]);
            Change(() => doc.Split(t, frame));
        }
    }
    void FreezeSelection()
    {
        if (doc == null) return;
        if (future.HasValue) { CommitEmptyTime(); return; }
        if (doc.Clips[doc.Map(seek.Value).Index].IsGap && ActiveLayer == null) return;
        if (ActiveLayer is { Kind: "video", Frozen: false } video)
        {
            if (seek.Value < video.Start || seek.Value > video.End) return;
            Change(() => { doc.FreezeLayer(video, seek.Value, 2); selectedLayer = null; }, retime: false);
        }
        else
        {
            ClearSecondarySelection();
            Change(() => doc.Freeze(seek.Value));
        }
    }
    bool DeleteSecondary()
    {
        if (doc == null) return false;
        if (group.Count != 0) { DeleteGroup(); return true; }
        if (Range is { } range)
        {
            ClearRange();
            Change(() => doc.RemoveRange(range.Start, range.End));
            SetTime(Math.Min(range.Start, doc.Length), true); QueueStill(true);
            return true;
        }
        if (ActiveCue is { } cue)
        {
            Change(() => { doc.Captions.Remove(cue); selectedCue = null; }); return true;
        }
        if (ActiveLayer is { } layer)
        {
            Change(() =>
            {
                doc.Layers.Remove(layer);
                foreach (var other in doc.Layers.Where(l => l.DetachedAudio == layer.Id)) other.DetachedAudio = null;
                selectedLayer = null;
            });
            return true;
        }
        return false;
    }

    void DrawAttachedLanes()
    {
        attachedTracks.Children.Clear(); attachedLabels.Children.Clear(); lowerTracks.Children.Clear(); lowerLabels.Children.Clear();
        if (doc == null) return;
        var d = doc;
        double duration = Math.Max(.001, d.Length);
        if (!hiddenRows.Contains("captions") && d.Captions.Count > 0)
            AddLane("captions", Text("字幕", "Captions"), "list", Appearance.Caption,
                d.Captions.Select(c => ((Caption?)c, (Layer?)null)).ToList());
        foreach (string key in new[] { "overlays", "masks", "audio" })
        {
            if (hiddenRows.Contains(key)) continue;
            bool audio = key == "audio", visual = key == "overlays";
            var members = d.Layers.Where(l => TrackKey(l) == key).ToArray();
            if (members.Length == 0) continue;
            var rows = new List<List<(Caption? Cue, Layer? Item)>>();
            // For equal starts the last composited picture is the front layer.
            foreach (var item in members.Reverse().OrderBy(l => l.Start))
            {
                var row = rows.Find(r => r[^1].Item!.End <= item.Start + .000001);
                if (row == null) { row = []; rows.Add(row); }
                row.Add((null, item));
            }
            if (!audio)
            {
                GroupHeader(key, members, rows.Count, duration, visual ? attachedLabels : lowerLabels,
                    visual ? attachedTracks : lowerTracks);
                if (foldedTracks.Contains(key)) continue;
            }
            int limit = visual && !showAllLayers ? Math.Min(3, rows.Count) : rows.Count;
            for (int i = 0; i < limit; i++)
            {
                string name = visual ? Text("叠加", "Layer") : !audio ? Text("效果", "Focus") :
                    rows[i].All(e => e.Item?.AudioRole == "voice") ? Text("人声", "Voice") :
                    rows[i].All(e => e.Item?.AudioRole == "effect") ? Text("音效", "SFX") : Text("音频", "Audio");
                AddLane(key, rows.Count > 1 ? $"{name} {i + 1}" : name,
                    visual ? "layers" : audio ? "waveform" : "eye",
                    visual ? Appearance.Overlay : audio ? Appearance.Audio : DS.AmberFill, rows[i]);
            }
            if (visual && rows.Count > 3) LayerRemainder(rows.Count - 3);
        }
        void AddLane(string key, string name, string icon, Brush fill, List<(Caption? Cue, Layer? Item)> entries)
        {
            bool captions = key == "captions";
            var lane = new BufferedLane(entries, duration, fill, captions ? selectedCue : selectedLayer);
            bool above = key is "overlays" or "captions";
            var titleCell = LaneLabel(icon, name, 33, key, entries.Count);
            titleCell.ContextMenu = LaneMenu(key, name, () => ClearItems(entries.Select(e => e.Cue?.Id ?? e.Item!.Id), captions));
            titleCell.ToolTip = $"{name} · {entries.Count}  " + Text("右键管理", "Right-click for options");
            (above ? attachedLabels : lowerLabels).Children.Add(titleCell);
            (above ? attachedTracks : lowerTracks).Children.Add(lane);
            laneLayouts.Add((lane, lane.Bars));
            lane.MouseLeftButtonDown += (_, e) =>
            {
                if (e.OriginalSource != lane) return;
                PausePlayer(); ClearSecondarySelection();
                SetTime(Math.Clamp(e.GetPosition(lane).X / TrackWidth(), 0, 1) * duration, true);
                if (e.ClickCount == 2 && icon == "list") NewCaption();
                else { Inspect(); QueueStill(true); }
            };
            Border CreateBar(Caption? cue, Layer? item)
            {
                double start = cue?.Start ?? item!.Start, end = cue?.End ?? item!.End;
                string title = cue?.Text.Split('\n')[0] ?? LayerName(item!);
                bool selected = cue != null ? cue.Id == selectedCue : item!.Id == selectedLayer;
                var label = DS.Text(title, 10.5, DS.SecondaryText, FontWeights.Medium);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 0, 7, 0),
                    Child = item?.Kind == "audio" ? AudioStrip(label, d, item, (int)((end - start) / duration * TrackWidth())) : label,
                    Height = 26, Background = fill, BorderThickness = new Thickness(selected ? 1.6 : 0),
                    BorderBrush = DS.Highlight, Width = SegmentWidth((end - start) / duration * TrackWidth()), ClipToBounds = true,
                    ToolTip = $"{title}\n{Timecode(start)} – {Timecode(end)}", Cursor = Cursors.Hand
                };
                if (item is { Keys.Length: > 0, Frozen: false })
                {
                    var keys = item.VisibleKeys().ToArray();
                    var markerStrip = new Canvas { Height = 7, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
                    var panel = new Grid();
                    pill.Padding = new Thickness(1, 0, 1, 0); pill.Child = null;
                    label.Margin = new Thickness(6, 0, 6, 5);
                    panel.Children.Add(label); panel.Children.Add(markerStrip); pill.Child = panel;
                    markerStrip.SizeChanged += (_, _) =>
                    {
                        markerStrip.Children.Clear();
                        double previous = -20;
                        foreach (double t in keys)
                        {
                            double x = Math.Clamp((t - start) / (end - start) * markerStrip.ActualWidth, 4, Math.Max(4, markerStrip.ActualWidth - 4));
                            if (x - previous < 6) continue;
                            var dot = new Border { Width = 5, Height = 5, Background = selected ? DS.Highlight : DS.SecondaryText,
                                RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(45) };
                            Canvas.SetLeft(dot, x - 2.5); markerStrip.Children.Add(dot);
                            previous = x;
                        }
                    };
                }
                double anchor = 0, a = start, b = end;
                int edge = 0;
                bool moved = false;
                double[]? snapEdges = null;
                bool OverPrimary(Point point) => edge == 0 && item?.CanMoveToMain == true && OnMainRow(point);
                int Edge(double x) => x <= Math.Min(8, pill.ActualWidth / 4) ? -1 : x >= pill.ActualWidth - Math.Min(8, pill.ActualWidth / 4) ? 1 : 0;
                void Select()
                {
                    if (cue != null) SelectCue(cue); else SelectLayer(item!);
                }
                pill.MouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    if (operation != null) return;
                    if (blade) { CutAt(e.GetPosition(lane).X, item?.Id, cue?.Id); return; }
                    if (rangeTool) { BeginRange(e); return; }
                    PausePlayer();
                    if (e.ClickCount == 2)
                    {
                        if (cue != null) EditCaption(cue, false);
                        else if (item?.Kind == "title") EditLayerText(item);
                        else if (item?.Kind == "html") OpenMotionDesigner(item);
                        return;
                    }
                    moved = false;
                    anchor = e.GetPosition(lane).X; edge = Edge(e.GetPosition(pill).X);
                    isTimelineDragging = BeginTimelineDrag(pill, () => { a = start; b = end; moved = false; snapEdges = null; });
                };
                void Drag(double x, bool toMain)
                {
                    if (!moved && Math.Abs(x - anchor) < 2.5 && !toMain) return;
                    moved = true;
                    double delta = (x - anchor) / TrackWidth() * duration;
                    double Snap(double value, double length = 0)
                    {
                        if (!ShouldSnap) return value;
                        // Index the full lane once per drag. Even invisible cues
                        // can be alignment targets after scrolling across them.
                        snapEdges ??= d.CutTimes().Concat(d.MarkerTimes()).Append(seek.Value)
                            .Concat(lane.Edges(cue?.Id ?? item!.Id)).Order().ToArray();
                        double best = PrimaryPlacement.SnapEdges(snapEdges, value, length,
                            MainSnapRadius(TrackWidth() / duration), out var guide);
                        if (guide is double position) ShowSnapGuide(position / duration * TrackWidth());
                        return best;
                    }
                    HideSnapGuide();
                    double min = Math.Min(.05, end - start);
                    if (edge == -1)
                    {
                        double lo = item is { Kind: "video" or "audio" or "html", Frozen: false } ? Math.Max(0, start - item.Offset / item.Speed) : 0;
                        a = Math.Clamp(Snap(start + delta), lo, Math.Max(lo, end - min));
                    }
                    else if (edge == 1)
                    {
                        double hi = 1e7;
                        if (item is { Kind: "video" or "audio" or "html", Frozen: false } && d.AssetById(item.AssetId) is { } asset)
                            hi = Math.Min(hi, start + (asset.Duration - item.Offset) / item.Speed);
                        b = Math.Clamp(Snap(end + delta), start + min, Math.Max(start + min, hi));
                    }
                    else
                    {
                        double left = Snap(start + delta, end - start);
                        a = Math.Clamp(left, 0, Math.Max(0, 1e7 - (end - start))); b = a + end - start;
                    }
                    Canvas.SetLeft(pill, a / duration * TrackWidth());
                    pill.Width = SegmentWidth((b - a) / duration * TrackWidth());
                    pill.BorderThickness = new Thickness(1.6);
                    ShowDragHud(x, 2, toMain ? Text("移至主轨", "Move to main track") : $"{Timecode(a)} – {Timecode(b)}");
                }
                void RefreshDrag() => Drag(Mouse.GetPosition(lane).X, OverPrimary(Mouse.GetPosition(primaryTrack)));
                pill.MouseMove += (_, e) =>
                {
                    if (!pill.IsMouseCaptured) { pill.Cursor = Edge(e.GetPosition(pill).X) == 0 ? Cursors.Hand : Cursors.SizeWE; return; }
                    Drag(e.GetPosition(lane).X, OverPrimary(e.GetPosition(primaryTrack)));
                    if (moved) FollowDrag(RefreshDrag);
                };
                pill.MouseLeftButtonUp += (_, e) =>
                {
                    if (!pill.IsMouseCaptured) return;
                    Drag(e.GetPosition(lane).X, OverPrimary(e.GetPosition(primaryTrack)));
                    snapEdges = null;
                    ReleaseTimelineDrag(pill); e.Handled = true;
                    if (!moved) { Select(); return; }
                    if (item != null && OverPrimary(e.GetPosition(primaryTrack)))
                    {
                        DrawLanes();
                        Promote(item, a);
                        return;
                    }
                    ClearSecondarySelection();
                    Change(() =>
                    {
                        d.ExtendTo(b);
                        if (cue != null)
                        {
                            selectedCue = cue.Id;
                            d.Captions[d.Captions.IndexOf(cue)] = cue with { Start = a, End = b, Edited = true };
                            d.Captions.Sort((x, y) => x.Start.CompareTo(y.Start));
                        }
                        else if (item != null)
                        {
                            selectedLayer = item.Id;
                            if (edge == -1 && !item.Frozen) item.Offset = Math.Max(0, item.Offset + (a - start) * item.Speed);
                            item.Start = a; item.End = b;
                        }
                    }, retime: false);
                    KeepTimeScale(duration);
                    if (a >= duration) JumpTo(a);
                };
                pill.MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (cue != null) SelectCue(cue, false); else SelectLayer(item!);
                    var menu = new ContextMenu();
                    void Add(string label, Action action) { var entry = new MenuItem { Header = label }; entry.Click += (_, _) => action(); menu.Items.Add(entry); }
                    if (cue != null) Add(Text("编辑字幕", "Edit caption"), () => EditCaption(cue, false));
                    if (item?.AudioOrigin is { } origin && d.Clips.Any(c => c.SoundBinding?.Group == origin.Group))
                        Add(Text("重新关联到原视频", "Reattach to video"), () => LinkSound(origin.Group));
                    if (item?.CanMoveToMain == true) Add(Text("移至主轨", "Move to main track"), () => Promote(item));
                    if (item?.Kind == "title") Add(Text("编辑文字", "Edit text"), () => EditLayerText(item));
                    if (item is { Kind: "video", Frozen: false }) Add(Text("定格帧", "Freeze frame"), FreezeSelection);
                    if (item is { Kind: "video" or "audio" or "html", Frozen: false })
                    {
                        var speed = new MenuItem { Header = Text("播放速度", "Playback speed") };
                        SpeedItems(speed, item.Speed, rate => LayerSpeed(item, rate), false);
                        menu.Items.Add(speed);
                    }
                    Add(Text("分割", "Split"), SplitSelection);
                    Add(Text("复制", "Copy"), CopySelection);
                    Add(Text("删除", "Delete"), Delete);
                    menu.IsOpen = true;
                };
                return pill;
            }
            lane.Bind(CreateBar, TrackWidth(), timelineScroll.HorizontalOffset, timelineScroll.ViewportWidth);
        }
    }
}
