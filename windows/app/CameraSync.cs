using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static DogSC.L;

namespace DogSC;

public sealed record SyncAnchor(Guid SourceId, double Time, double Offset);

public sealed partial class Project
{
    public List<SyncAnchor> CameraAnchors { get; set; } = [];
    public List<SyncAnchor> MicrophoneAnchors { get; set; } = [];

    // Points live on the original recording clock, so cuts and speed changes
    // cannot move or erase an adjustment. The slope controls decoder cadence.
    public (double Shift, double Rate) CameraCorrection(Guid sourceId, double sourceTime) =>
        Correction(CameraAnchors, sourceId, sourceTime);

    public (double Shift, double Rate) MicCorrection(Guid sourceId, double sourceTime) =>
        Correction(MicrophoneAnchors, sourceId, sourceTime);

    static (double Shift, double Rate) Correction(List<SyncAnchor> points, Guid sourceId, double sourceTime)
    {
        double time = 0, shift = 0;
        foreach (var anchor in points)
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

    internal void SetAnchor(Guid sourceId, double time, double offset, bool microphone = false)
    {
        var points = microphone ? MicrophoneAnchors : CameraAnchors;
        time = Math.Max(0, time);
        points.RemoveAll(a => a.SourceId == sourceId && Math.Abs(a.Time - time) < .001);
        points.Add(new(sourceId, time, Math.Clamp(offset, -10, 10)));
        points.Sort((a, b) => a.Time.CompareTo(b.Time));
    }
}

internal sealed partial class Editor
{
    void TrackSyncSettings(Clip clip, bool microphone = false)
    {
        if (doc == null || clip.Frozen || ActiveEffect != null) return;
        var d = doc;
        var points = microphone ? d.MicrophoneAnchors : d.CameraAnchors;
        var anchors = points.Where(a => a.SourceId == clip.SourceId).ToList();
        string title = microphone ? Text("麦克风多点校准", "Microphone sync points") : Text("多点音画校准", "Camera sync points");
        bool open = syncTarget == (clip.SourceId, microphone);
        var lane = DS.PillButton(open ? Text("关闭同步轨", "Close sync lane") :
            microphone ? Text("编辑麦克风同步轨", "Edit mic sync lane") : Text("编辑摄像头同步轨", "Edit camera sync lane"),
            () => ToggleSyncLane(clip, microphone), "waveform", id: microphone ? "sync.microphone" : "sync.camera");
        lane.Margin = new Thickness(0, 0, 0, 8);
        inspector.Children.Add(lane);
        inspector.Children.Add(DS.Disclosure(title, Text($"{anchors.Count} 个", $"{anchors.Count} points"), () =>
        {
            var items = new StackPanel();
            items.Children.Add(DS.InfoNote("target", microphone ?
                Text("为当前录音添加校准点。正值让麦克风声音提前，系统声音保持不变。", "Positive values advance this microphone take without moving system audio.") :
                Text("在不同位置添加校准点，修正摄像头逐渐偏移的问题。正值让摄像头提前。", "Add points along the recording to correct gradual drift. Positive values advance the camera.")));
            var add = DS.PillButton(Text("在播放头处添加", "Add at playhead"), () =>
            {
                var (index, at) = d.Map(seek.Value);
                var current = d.Clips[index];
                if (current.Frozen || current.SourceId != clip.SourceId) return;
                CommitScene(() => d.SetAnchor(clip.SourceId, at, (microphone ? d.MicCorrection(clip.SourceId, at) : d.CameraCorrection(clip.SourceId, at)).Shift, microphone), true);
            }, "plus");
            add.Margin = new Thickness(0, 7, 0, 10);
            items.Children.Add(add);
            foreach (var anchor in anchors)
            {
                var row = new DockPanel();
                var remove = Tool("trash", Text("移除校准点", "Remove point"), _ => CommitScene(() => points.Remove(anchor), true));
                DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove);
                row.Children.Add(DS.BarSlider(Timecode(anchor.Time), anchor.Offset, Math.Min(-2, anchor.Offset), Math.Max(2, anchor.Offset), .005,
                    v => $"{v * 1000:+0;-0;0} ms", v =>
                    {
                        if (operation != null || doc != d || Math.Abs(v - anchor.Offset) < .000001) return;
                        int index = d.Clips.FindIndex(c => ReferenceEquals(c, clip));
                        CommitScene(() => d.SetAnchor(anchor.SourceId, anchor.Time, v, microphone), true);
                        if (index >= 0 && anchor.Time >= clip.Start && anchor.Time < clip.End)
                            AuditionSync(d.Begin(index) + (anchor.Time - clip.Start) / clip.Speed);
                    }));
                items.Children.Add(row);
            }
            return items;
        }));
    }
}
