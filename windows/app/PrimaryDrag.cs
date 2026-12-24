using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    static readonly double[] CommonRates = [.25, .5, .75, .8, 1, 1.25, 1.5, 2, 3, 4, 8, 12, 16, 20, 32, 50, 64, 100];
    static double StretchedRate(Clip clip, double change)
    {
        double source = clip.End - clip.Start;
        return Math.Clamp(source / Math.Max(source / 100, clip.Length + change), .25, 100);
    }
    static double? SamePicture(Project current, Project restored, double time)
    {
        // SourceId alone is ambiguous when the same recording appears twice.
        var (i, source) = current.Map(time);
        var before = current.Clips[i];
        if (before.IsGap || before.Lineage == Guid.Empty) return null;
        int index = restored.Clips.FindIndex(c => c.Lineage == before.Lineage && c.SourceId == before.SourceId &&
            !c.IsGap && c.Start <= source && c.End >= source && c.FreezeFrame == before.FreezeFrame);
        if (index < 0) return null;
        var after = restored.Clips[index];
        double result = restored.Begin(index) + (source - after.Start) / after.Speed;
        return Math.Abs(result - time) > .000001 ? result : null;
    }
    void ApplyRate(int index, double rate)
    {
        if (doc == null || index < 0 || index >= doc.Clips.Count || doc.Clips[index].IsGap) return;
        rate = Math.Clamp(rate, .25, 100);
        if (Math.Abs(doc.Clips[index].Speed - rate) < .000001) { LayoutPrimaryTrack(); ResetPlacement(); return; }
        double oldLength = doc.Length;
        var (at, source) = doc.Map(seek.Value);
        double? anchor = at == index ? doc.Begin(index) + (source - doc.Clips[index].Start) / rate : null;
        ClearSecondarySelection();
        Change(() => doc.Clips[index] = doc.Clips[index] with { Speed = rate }, index, playhead: anchor);
        KeepTimeScale(oldLength);
        RevealTimelinePosition(seek.Value);
    }
    static void SpeedItems(ItemsControl menu, double current, Action<double> set, bool primary)
    {
        foreach (var v in CommonRates.Append(current).Distinct().Order())
        {
            var entry = new MenuItem { Header = Tools.N(v) + "×", IsCheckable = true, IsChecked = Math.Abs(v - current) < 1e-8 };
            entry.Click += (_, _) => set(v);
            menu.Items.Add(entry);
        }
        if (!primary) return;
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = Text("按住 Ctrl 拖动右边缘自由变速", "Ctrl-drag the right edge for a custom speed"), IsEnabled = false });
    }
    void OpenSpeedMenu(Button button)
    {
        if (doc == null || Index < 0) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (ActiveLayer is { Kind: "video" or "audio" or "html", Frozen: false } layer)
            SpeedItems(menu, layer.Speed, speed => LayerSpeed(layer, speed), false);
        else if (ActiveLayer == null && ActiveCue == null && !doc.Clips[Index].IsGap)
        {
            int index = Index;
            SpeedItems(menu, doc.Clips[index].Speed, speed => ApplyRate(index, speed), true);
        }
        else { ShowToast(Text("请选择主轨视频、叠加视频或音频", "Select a main clip, video overlay or audio clip")); return; }
        menu.IsOpen = true;
    }
    sealed class TimelineCard : Border
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new CardPeer(this);
        sealed class CardPeer(TimelineCard owner) : FrameworkElementAutomationPeer(owner)
        {
            protected override string GetClassNameCore() => nameof(TimelineCard);
            protected override bool IsControlElementCore() => true;
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        }
    }
    (int First, int Last)? SelectedPrimary()
    {
        if (doc == null || group.Count < 2 || group.Any(t => t.Track != Part.Clip)) return null;
        int from = doc.Clips.FindIndex(c => !c.IsGap && Selected(Part.Clip, c.Lineage));
        int to = doc.Clips.FindLastIndex(c => !c.IsGap && Selected(Part.Clip, c.Lineage));
        if (from < 0 || from >= to) return null;
        for (int i = from; i <= to; ++i)
            if (!doc.Clips[i].IsGap && !Selected(Part.Clip, doc.Clips[i].Lineage)) return null;
        return (from, to);
    }
    PrimaryPlacement DragPlacement(int index)
    {
        if (SelectedPrimary() is { } block && index >= block.First && index <= block.Last)
            return new PrimaryPlacement(doc!, block.First, block.Last, seek.Value);
        return new PrimaryPlacement(doc!, index, index, seek.Value);
    }
    // A move translates the full card by the pointer delta. Source trims
    // and the grab offset do not affect the destination on the output axis.
    void PreviewPlacement(PrimaryPlacement move, double distance, double pixels, double mouse, Border line, bool overlay)
    {
        if (doc == null || clipViews.Count != doc.Clips.Count) return;
        double requested = move.Start + distance / pixels;
        move.Move(requested, MainSnapRadius(pixels));
        if (group.Count > 0) groupArt.RenderTransform = new TranslateTransform((move.Destination - move.Start) * pixels, 0);
        for (int i = 0; i < clipViews.Count; ++i)
        {
            var view = clipViews[i];
            bool picked = move.Picked(i);
            double position = (overlay && !picked ? 0 : move.Shift(i)) * pixels;
            if (view.Shift.X != position) view.Shift.X = position;
            if (doc.Clips[i].IsGap && !picked && view.Card.Opacity != .08) view.Card.Opacity = .08;
            if (picked && view.Shift.Y != -3) { view.Shift.Y = -3; view.Card.Opacity = .87; Panel.SetZIndex(view.Card, 100); }
        }
        if (!overlay && move.Guide is double snap) ShowSnapGuide(snap * pixels);
        else HideSnapGuide();
        line.Visibility = overlay ? Visibility.Collapsed : Visibility.Visible;
        Canvas.SetLeft(line, Math.Max(0, move.Destination * pixels - 1.5));
        string label = Timecode(move.Destination) + " – " + Timecode(move.Destination + move.Length);
        if (overlay) label = Text("移至叠加轨", "Move to overlay");
        else if (move.Guide.HasValue) label += Text("  ·  已吸附，按住 Ctrl 解除", "  ·  Snapped, hold Ctrl to release");
        else if (move.Pushed) label += Text("  ·  推开后续片段", "  ·  Shift later clips");
        ShowDragHud(mouse, 2, label);
    }
    // Fit view can put minutes of video into a few pixels. Limit the
    // magnet in time as well as distance so it cannot pull a long edit back.
    double MainSnapRadius(double pixels) => ShouldSnap ? Math.Min(.08, 4 / pixels) : 0;

    void ResetPlacement()
    {
        groupArt.RenderTransform = Transform.Identity;
        foreach (var view in clipViews)
        {
            view.Shift.X = view.Shift.Y = 0;
            view.Card.Opacity = 1;
            view.Card.Effect = null;
            Panel.SetZIndex(view.Card, 0);
        }
        RefreshClipSelectionVisuals();
    }

    void ApplyPlacement(PrimaryPlacement move, double? grab = null)
    {
        ResetPlacement();
        if (doc == null || !move.Moved || !move.Fits(doc)) return;
        var (order, index) = move.Build();
        double oldLength = doc.Length;
        var block = SelectedPrimary() != null ? group.ToArray() : [];
        // Keep the picture at the grab point. Arrow-key nudges have no
        // pointer, so carry the frame the user was looking at instead.
        double offsetInBlock = grab ?? (seek.Value >= move.Start && seek.Value < move.Start + move.Length
            ? seek.Value - move.Start : 0);
        double t = move.Destination + Math.Clamp(offsetInBlock, 0, Math.Max(0, move.Length - .00001));
        ClearSecondarySelection();
        group.UnionWith(block);
        Change(() => doc.Clips = order, index, keepBlankTime: true, playhead: t);
        if (doc.Clips != order) return;
        KeepTimeScale(oldLength);
        double x = t / doc.Length * TrackWidth();
        double offset = timelineScroll.HorizontalOffset;
        if (x < offset || x > offset + timelineScroll.ViewportWidth)
            PanTimeline(x - timelineScroll.ViewportWidth / 2);
    }

    void PositionClip(int index, double seconds, bool follow = false)
    {
        if (doc == null || index < 0 || index >= doc.Clips.Count || doc.Clips[index].IsGap) return;
        var proposed = new PrimaryPlacement(doc, index, index, CursorTime);
        proposed.Move(seconds);
        ApplyPlacement(proposed, follow ? null : 0);
    }
    void MoveToDialog(int index)
    {
        if (doc == null || operation != null || index < 0 || index >= doc.Clips.Count || doc.Clips[index].IsGap) return;
        PausePlayer();
        var move = new PrimaryPlacement(doc, index, index, CursorTime);
        var panel = new StackPanel { Margin = new Thickness(20) };
        var dialog = Dialog(this, Text("移动片段", "Move clip"), panel, 380);
        panel.Children.Add(DS.Text(Text("新的开始时间", "New start time"), 14, DS.PrimaryText, FontWeights.SemiBold));
        var field = Input(Tools.N(move.Start), Text("秒或 时:分:秒", "Seconds or hh:mm:ss"));
        AutomationProperties.SetAutomationId(field, "timeline.move.time");
        field.Margin = new Thickness(0, 8, 0, 8); panel.Children.Add(field);
        var note = DS.Text("", 12, DS.SecondaryText); note.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(note);
        var ok = DS.PillButton(Text("移动", "Move"), () => dialog.DialogResult = true, "move", "primary", id: "timeline.move.apply");
        ok.IsDefault = true; ok.Margin = new Thickness(0, 12, 0, 0); panel.Children.Add(ok);
        void Check()
        {
            ok.IsEnabled = Subtitles.TryTime(field.Text.Replace('：', ':'), out double seconds) && seconds <= 1e7 - doc.Length;
            if (!ok.IsEnabled) { note.Text = Text("请输入秒数或时间码，如 12.5 或 00:12.50", "Enter seconds or a timecode, e.g. 12.5 or 00:12.50"); return; }
            move.Move(seconds);
            note.Text = $"{Timecode(seconds)} – {Timecode(seconds + move.Length)}" +
                (move.Pushed ? Text("  ·  推开后续片段", "  ·  Shift later clips") :
                    Text("  ·  保留其他片段位置", "  ·  Keep other clips in place"));
        }
        field.TextChanged += (_, _) => Check();
        dialog.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) dialog.Close(); };
        Check();
        if (dialog.ShowDialog() == true) ApplyPlacement(move, 0);
    }
    void CloseSpaces(bool all)
    {
        if (doc == null || Index < 0) return;
        double oldLength = doc.Length;
        int index = Index;
        if (all)
        {
            if (!doc.Clips.Any(c => c.IsGap) || doc.Clips.All(c => c.IsGap)) return;
            index = doc.Clips.Take(index).Count(c => !c.IsGap);
        }
        else if (!doc.Clips[index].IsGap || !doc.CanRemove(index)) return;
        ClearSecondarySelection();
        Change(() =>
        {
            if (all) doc.Clips.RemoveAll(c => c.IsGap); else doc.Clips.RemoveAt(index);
        }, index);
        KeepTimeScale(oldLength);
    }

    void InspectSpace(Clip c)
    {
        tabStrip.Content = null;
        inspector.Children.Add(DS.InspectorHeader(Text("空白", "Gap"), Timecode(c.Length)));
        inspector.Children.Add(DS.InfoNote("clock", Text("拖动右边缘调整时长。空白处默认黑底、静音，可放置文字、画面和声音。",
            "Drag the right edge to resize. Empty time is black and silent. Add text, pictures or audio on other tracks.")));
        inspector.Children.Add(DS.PillButton(Text("合拢这段空白", "Close this gap"), () => CloseSpaces(false),
            "deleteLeft", "primary", id: "timeline.gap.close"));
        if (doc!.Clips.Count(item => item.IsGap) > 1)
            inspector.Children.Add(DS.PillButton(Text("合拢全部空白", "Close all gaps"), () => CloseSpaces(true),
                "fit", id: "timeline.gap.closeAll"));
    }
    static void NameClip(Border card, Clip c, int index)
    {
        AutomationProperties.SetAutomationId(card, (c.IsGap ? "timeline.gap." : "timeline.clip.") + index);
        if (c.IsGap)
        {
            card.Background = DS.ControlWell;
            card.ToolTip = Text($"空白 {Timecode(c.Length)} · 双击合拢，拖动右边缘调整时长",
                $"Gap {Timecode(c.Length)} · Double-click to close, drag right edge to resize");
        }
        else if (!c.Frozen)
            card.ToolTip += Text("\n拖动中间移动，拖动边缘修剪，Ctrl 拖右边缘变速", "\nDrag to move, drag edges to trim, Ctrl-drag the right edge to change speed");
        AutomationProperties.SetName(card, card.ToolTip.ToString());
    }
}
