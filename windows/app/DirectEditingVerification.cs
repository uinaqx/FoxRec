using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace DogSC;

internal sealed partial class Editor
{
    void VerifyDirectZoom(Project d, string output)
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("Direct zoom " + label);
        }
        var saved = d.Snapshot();
        var view = TrackState("test");
        int selected = Index;
        double time = seek.Value;
        try
        {
            var trimmed = new Clip(3, 17, 2, new Scene());
            var bounded = new Project { Clips = [trimmed], Effects = [
                new() { Kind = EffectKind.Motion, Start = 4, End = 6 },
                new() { Kind = EffectKind.Motion, Start = 9, End = 12 },
                new() { Kind = EffectKind.Motion, Start = 3, End = 15, Scene = new() { ZoomOverlay = true } }] };
            var inserted = NewDirectZoom(bounded, trimmed, 7.5)!;
            Check(inserted.Start == 6 && inserted.End == 9 && NewDirectZoom(bounded, trimmed, 5) == null, "adjacent and overlapping effects");
            var sped = NewDirectZoom(bounded, trimmed, 16.99)!;
            Check(sped.Start == 12 && sped.End == 17 && sped.Scene.ExitDuration == 0, "2.5 seconds at 2x near the end");
            d.Opening = null; d.Layers.Clear(); d.Captions.Clear(); d.Effects.Clear();
            d.Clips = [new Clip(0, d.Duration, 1, new Scene { AutoZoom = false, CameraHidden = true, CropLeft = .16,
                CropRight = .1, CropTop = .05, Padding = .12, MockupStyle = "window" })];
            ClearSecondarySelection(); overview = true;
            Refresh(0);
            UpdateLayout();
            selectedClipIndex = -1;
            hiddenRows.Add("Motion");
            Point pt;
            using (var frame = new Composer(d))
            {
                var matrix = frame.ScreenMatrix(0, (float)still.ActualWidth, (float)still.ActualHeight);
                var point = matrix.MapPoint(.16f + .74f * .68f, .05f + .95f * .34f);
                pt = new Point(point.X, point.Y);
            }
            int count = undo.Count;
            Check(ZoomScreen(pt, -120) && undo.Count == count && d.Effects.Count == 0, "down on original must be inert");
            Check(ZoomScreen(pt, 120), "first wheel notch");
            var span = d.Effects.Single();
            Check(span.DirectZoom && !span.Scene.AutoZoom && !span.Scene.FollowCursor && d.Clips.Count == 1 &&
                Math.Abs(span.Scene.FocusX - .68) < .001 && Math.Abs(span.Scene.FocusY - .34) < .001,
                "cropped, framed focus with no selection");
            using (var frame = new Composer(d))
                Check(Math.Abs(frame.InspectCamera(0).Span - 1 / 1.2) < .001, "first frame not visibly enlarged");
            Check(ZoomScreen(pt, 120) && ZoomScreen(pt, 120) && undo.Count == count + 1 &&
                d.Effects.Count == 1 && Math.Abs(span.Scene.Zoom - 1.728) < .001 &&
                !hiddenRows.Contains("Motion") && selectedEffect == span.Id && !overview && tabKey == "运镜" && directZoomLabel?.Text == SpanTitle(span) &&
                effectLanes.Children.OfType<Canvas>().Any(c => AutomationProperties.GetAutomationId(c) == "effect.track.Motion"),
                "one edit per wheel burst and visible zoom lane");
            Check(FlushSave(true) && Project.Open(d.ProjectFile).Effects.Single() is { DirectZoom: true }, "save and reopen");
            RenderPreviewFast();
            CaptureUi((FrameworkElement)Content, Path.Combine(output, "wheel-zoom.png"));
            Undo();
            Check(d.Effects.Count == 0 && !d.Clips[0].Scene.AutoZoom && d.Clips.Count == 1, "one-step undo");
            Redo();
            Check(ZoomScreen(pt, -360) && d.Effects.Count == 0 && d.Clips.Count == 1, "wheel removal");
            Undo();
            Check(d.Effects.Count == 1, "undo removal");
            d.Effects.Clear();
            var first = new Clip(0, d.Duration * .5, 1, new Scene());
            var second = new Clip(d.Duration * .5, d.Duration, .75, new Scene()) { Group = Guid.NewGuid() };
            d.Clips = [first, second];
            var other = new EffectSpan { Kind = EffectKind.Motion, Start = 0, End = first.End, Scene = new Scene { Zoom = 2 } };
            var threeD = new EffectSpan { Kind = EffectKind.Motion, Start = second.Start, End = second.End,
                Group = second.Group, Scene = new Scene { MotionMode = "screen3D", MovesCard = true, Tilt = 9, Zoom = 1.1 } };
            d.Effects.AddRange([other, threeD]);
            Refresh(0);
            selectedEffect = other.Id; selectedClipIndex = 0;
            SetTime(d.Length);
            var input = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            still.RaiseEvent(input);
            Check(input.Handled && d.Clips.Count == 2 && selectedClipIndex == 1 && d.Effects.Count == 3 &&
                ActiveEffect is { DirectZoom: true } active && active.Group == second.Group &&
                active.End <= second.End && active.Start >= second.Start && other.Scene.Zoom == 2 && threeD.Scene.Tilt == 9,
                "wheel at end must ignore a stale selection and preserve 3D");
        }
        finally
        {
            zoomSettle.Stop(); wheelSpan = null; zoomUndo = null;
            d.Restore(saved); undo.Clear(); redo.Clear();
            ApplyTrackPresentation(view);
            ClearSecondarySelection(); overview = true; Refresh(selected); SetTime(time, true); FlushSave(true);
        }
    }
}
