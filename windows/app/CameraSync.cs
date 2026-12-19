using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static DogSC.L;

namespace DogSC;

public sealed record CameraAnchor(Guid SourceId, double Time, double Offset);

public sealed partial class Project
{
    public List<CameraAnchor> CameraAnchors { get; set; } = [];

    // Points live on the original recording clock, so cuts and speed changes
    // cannot move or erase an adjustment. The slope controls decoder cadence.
    public (double Shift, double Rate) CameraCorrection(Guid sourceId, double sourceTime)
    {
        double time = 0, shift = 0;
        foreach (var anchor in CameraAnchors)
        {
            if (anchor.SourceId != sourceId) continue;
            if (anchor.Time > sourceTime && anchor.Time > time + .000001)
            {
                double delta = (anchor.Offset - shift) / (anchor.Time - time);
                return (shift + (sourceTime - time) * delta, 1 + delta);
            }
            time = anchor.Time;
            shift = anchor.Offset;
        }
        return (shift, 1);
    }

    internal void SetAnchor(Guid sourceId, double time, double offset)
    {
        time = Math.Max(0, time);
        CameraAnchors.RemoveAll(a => a.SourceId == sourceId && Math.Abs(a.Time - time) < .001);
        CameraAnchors.Add(new(sourceId, time, Math.Clamp(offset, -10, 10)));
        CameraAnchors.Sort((a, b) => a.Time.CompareTo(b.Time));
    }
}

internal sealed partial class Editor
{
    void CameraSyncSettings(Clip clip)
    {
        if (doc == null || clip.Frozen || ActiveEffect != null) return;
        var d = doc;
        var anchors = d.CameraAnchors.Where(a => a.SourceId == clip.SourceId).ToList();
        inspector.Children.Add(DS.Disclosure(Text("多点音画校准", "Camera sync points"), Text($"{anchors.Count} 个", $"{anchors.Count} points"), () =>
        {
            var items = new StackPanel();
            items.Children.Add(DS.InfoNote("target", Text("在不同位置添加校准点，修正摄像头逐渐偏移的问题。正值让摄像头提前。", "Add points along the recording to correct gradual drift. Positive values advance the camera.")));
            var add = DS.PillButton(Text("在播放头处添加", "Add at playhead"), () =>
            {
                var (index, at) = d.Map(seek.Value);
                var current = d.Clips[index];
                if (current.Frozen || current.SourceId != clip.SourceId) return;
                CommitScene(() => d.SetAnchor(clip.SourceId, at, d.CameraCorrection(clip.SourceId, at).Shift), true);
            }, "plus");
            add.Margin = new Thickness(0, 7, 0, 10);
            items.Children.Add(add);
            foreach (var anchor in anchors)
            {
                var row = new DockPanel();
                var remove = Tool("trash", Text("移除校准点", "Remove point"), _ => CommitScene(() => d.CameraAnchors.Remove(anchor), true));
                DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove);
                row.Children.Add(DS.BarSlider(Timecode(anchor.Time), anchor.Offset, Math.Min(-2, anchor.Offset), Math.Max(2, anchor.Offset), .005,
                    v => $"{v * 1000:+0;-0;0} ms", v => CommitScene(() => d.SetAnchor(anchor.SourceId, anchor.Time, v), true)));
                items.Children.Add(row);
            }
            return items;
        }));
    }
}
