using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static DogSC.L;

namespace DogSC;

// A boundary uses the index of the clip to its right. Zero and Count
// represent the head and tail, including a timeline with a single take.
internal readonly record struct Junction(int Boundary, Guid? Previous, Guid? Next, double From, double To)
{
    internal bool Merge => From == To;
}

public sealed partial class Project
{
    internal Junction? AtJunction(int boundary)
    {
        if (Clips.Count == 0 || boundary < 0 || boundary > Clips.Count) return null;
        var previous = boundary > 0 ? Clips[boundary - 1] : null;
        var next = boundary < Clips.Count ? Clips[boundary] : null;
        var source = previous ?? next!;
        if (source.SourceId != Guid.Empty && Source(source) == null) return null;
        double from = previous?.End ?? 0;
        double to = next?.Start ?? Limit(source);
        if (previous != null && next != null)
        {
            if (previous.SourceId != next.SourceId || previous.PrimaryCamera != next.PrimaryCamera) return null;
            if (Math.Abs(from - to) <= .000001)
            {
                // Removing a seam must not discard either side's styling,
                // separated audio, source-time effects or playback rate.
                if (previous.Group != next.Group || previous.Speed != next.Speed || previous.Scene != next.Scene ||
                    previous.FreezeFrame != next.FreezeFrame || previous.OverlayOrigin != next.OverlayOrigin)
                    return null;
                return new(boundary, previous.Lineage, next.Lineage, from, from);
            }
        }
        if (previous?.Frozen == true || next?.Frozen == true || previous?.OverlayOrigin != null ||
            next?.OverlayOrigin != null || to - from < .001 || from < 0 || to > Limit(source) + .000001)
            return null;
        return new(boundary, previous?.Lineage, next?.Lineage, from, to);
    }

    internal int RepairJunction(Junction point)
    {
        int index = point.Boundary;
        if (AtJunction(index) != point) throw new InvalidOperationException(Text("剪切点已改变。", "The cut has changed."));
        if (point.Merge)
        {
            // Keep the position and identity of all secondary items. The
            // two clips have distinct lineages despite sharing one source.
            Clips[index - 1] = Clips[index - 1] with { End = Clips[index].End };
            Clips.RemoveAt(index);
            return index - 1;
        }
        var before = Snapshot();
        var basis = Clips[Math.Max(0, index - 1)];
        Clips.Insert(index, basis with
        {
            Start = point.From, End = point.To, Speed = 1, Lineage = Guid.NewGuid(), Scene = basis.Scene with { }
        });
        ReconcileTiming(before);
        return index;
    }
}

internal sealed partial class Editor
{
    Button? cutRepair;

    string JunctionLabel(Junction point) => point.Merge
        ? Text("合并相邻主片段", "Join adjacent clips")
        : (point.Boundary == 0 ? Text("还原片头", "Restore opening") :
            point.Boundary == doc?.Clips.Count ? Text("还原片尾", "Restore ending") :
            Text("还原这一处剪切", "Restore this cut")) + "  ·  " + Timecode(point.To - point.From);

    void RepairCut(Junction point)
    {
        if (doc == null || operation != null || isTimelineDragging || doc.AtJunction(point.Boundary) != point) return;
        double position = doc.Begin(point.Boundary);
        ClearSecondarySelection();
        Change(() => doc.RepairJunction(point), retime: false);
        SetTime(position, true);
        QueueStill(true);
    }

    void HideJunction()
    {
        if (cutRepair != null) primaryTrack.Children.Remove(cutRepair);
        cutRepair = null;
    }

    void ShowJunction(double x)
    {
        if (doc == null || playing || isTimelineDragging || operation != null || rangeTool || blade ||
            Keyboard.Modifiers != ModifierKeys.None || clipViews.Count == 0 || clipViews.Count != doc.Clips.Count)
        { HideJunction(); return; }
        // Only create the button at the closest cut. Binary search existing
        // card positions instead of laying out a button for every seam.
        double width = TrackWidth();
        double At(int i) => i == clipViews.Count ? width : Canvas.GetLeft(clipViews[i].Card) - 1;
        int lo = 0, hi = clipViews.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (At(mid) < x) lo = mid + 1; else hi = mid;
        }
        if (lo > 0 && Math.Abs(At(lo - 1) - x) < Math.Abs(At(lo) - x)) --lo;
        double anchor = At(lo);
        if (Math.Abs(x - anchor) > (lo == 0 || lo == clipViews.Count ? 23 : 12) || doc.AtJunction(lo) is not { } repair)
        { HideJunction(); return; }
        if (cutRepair?.Tag is Junction existing && existing == repair) return;
        HideJunction();
        var symbol = new Border { Width = 20, Height = 20, Background = DS.PanelSurface, BorderBrush = DS.Hairline,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Effect = DS.SoftShadow(4, 1, .25),
            Child = views.Icon(repair.Merge ? "link" : "undo", 11, DS.PrimaryText) };
        cutRepair = SwiftViews.Hit(JunctionLabel(repair), "timeline.repair", symbol, _ => RepairCut(repair));
        cutRepair.Tag = repair;
        cutRepair.Width = cutRepair.Height = 22;
        Canvas.SetLeft(cutRepair, Math.Clamp(anchor - 11, 0, Math.Max(0, width - 22)));
        Canvas.SetTop(cutRepair, 1);
        Panel.SetZIndex(cutRepair, 150);
        primaryTrack.Children.Add(cutRepair);
    }
}
