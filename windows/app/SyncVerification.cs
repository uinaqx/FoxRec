using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace DogSC;

internal sealed partial class Editor
{
    async Task VerifySyncTrack(string output, Project d)
    {
        static void Check(bool condition, string why) { if (!condition) throw new Exception("Sync: " + why); }
        var take = d.Clips[0];
        var test = d.Snapshot();
        test.Clips = [
            take with { Start = .1, End = 1.1, Speed = 2 }, take with { Start = .1, End = .6, Speed = 1, FreezeFrame = .2 },
            take with { Start = .1, End = 1.1, Speed = 1 }, take with { SourceId = Guid.NewGuid() }
        ];
        test.CameraAnchors = [new(take.SourceId, .5, .08), new(take.SourceId, 1, .1)];
        var curve = new SyncCurve(test, take.SourceId, false);
        var markers = curve.Segments.SelectMany(s => curve.Within(s, 0, 10)).ToArray();
        Check(markers.Length == 4 && markers[0].Time == .2 && Math.Abs(markers[2].Time - 1.4) < .0001 &&
            curve.InsertAt(.6) == null && curve.InsertAt(2.3) == null, "source ownership after retiming or cutting");
        Check(Math.Abs(curve.Shift(.7) - test.CameraCorrection(take.SourceId, .7).Shift) < .00001 &&
            Math.Abs(curve.InsertAt(1.4)!.Value.Anchor.Offset - .08) < .00001, "neutral point on existing curve");
        var moved = markers[0].Move(.3, -13);
        Check(moved.Anchor.Time == .7 && Math.Abs(moved.Anchor.Offset - .21) < .00001 &&
            markers[0].Move(10, 3000).Anchor is { Time: < 1.1, Offset: -10 }, "two-axis adjustment and clamps");

        var camera = d.CameraAnchors.ToArray();
        var mic = d.MicrophoneAnchors.ToArray();
        ToggleSyncLane(take, false);
        var at = 1.2;
        syncLane!.Insert(at);
        Check(syncSelection != null && d.CameraAnchors.Count == camera.Length + 1, "insert camera");
        var selected = syncSelection!.Value;
        syncLane.Nudge(selected, .08);
        Check(syncAudition == at && playing && reviewLoop == null && d.MicrophoneAnchors.SequenceEqual(mic), "start bounded audition");
        for (int i = 0; i < 500 && playing; ++i) await Task.Delay(40);
        Check(!playing && syncAudition == null && Math.Abs(seek.Value - at) < .00001 &&
            syncSelection is { Anchor.Offset: > .07 } && reviewPasses == 1, "audition return");
        UpdateLayout();
        CaptureUi((FrameworkElement)Content, Path.Combine(output, "sync-camera.png"));
        syncLane!.Nudge(syncSelection!.Value, -.005);
        PausePlayer(); SetTime(.3); await Task.Delay(100);
        Check(!playing && Math.Abs(seek.Value - .3) < .00001, "cancelled audition resumed");
        Undo(); Undo(); Undo();
        Check(d.CameraAnchors.SequenceEqual(camera), "undo camera");
        ToggleSyncLane(d.Clips[0], true);
        syncLane!.Insert(.65);
        Check(d.MicrophoneAnchors.Count == mic.Length + 1 && d.CameraAnchors.SequenceEqual(camera), "microphone scope");
        ChangeSync(syncSelection, null, false);
        Check(d.MicrophoneAnchors.SequenceEqual(mic), "remove microphone");
        Undo(); Undo();
        ToggleSyncLane(d.Clips[0], true);
        Check(syncLane == null && d.MicrophoneAnchors.SequenceEqual(mic), "close lane");
        GoBack();
        SetTime(.35, true); QueueStill(true);
    }
}
