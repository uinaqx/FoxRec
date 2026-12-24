using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace DogSC;

internal sealed partial class Editor
{
    async Task VerifyLongTimeline(Project d, string output)
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("Timeline navigation " + label);
        }
        var saved = d.Snapshot();
        var view = TrackState("test");
        double time = seek.Value, rate = sourceFps;
        try
        {
            var material = new Clip(1, 13, 1.5, new Scene());
            Check(EdgeStep(890, 924, 915) == 0 && EdgeStep(27, 924, 8) == 0 &&
                EdgeStep(916, 924, 830) > 0 && EdgeStep(8, 924, 110) < 0, "edge pan against trim direction");
            Check(StretchedRate(material, -4) == 3 && StretchedRate(material, 4) == 1 &&
                StretchedRate(material, -10) == 100 && StretchedRate(material, 100) == .25, "stretch rate bounds");
            Check(new[] { .8, 12, 20, 50, 100 }.All(CommonRates.Contains), "additional playback rate choices");
            d.Clips = [new Clip(0, 3600, 1, new Scene { AutoZoom = false }) { FreezeFrame = .43 }];
            d.Effects.Clear(); d.Layers.Clear(); d.Captions.Clear(); d.Markers.Clear();
            sourceFps = 60;
            Refresh(0); ZoomAt(1); UpdateLayout();
            void Wheel(Point point, int delta, bool expected)
            {
                var screen = timelineScroll.PointToScreen(point);
                int xy = ((int)Math.Round(screen.X) & 0xffff) | ((int)Math.Round(screen.Y) << 16);
                bool handled = false;
                HorizontalWheel(IntPtr.Zero, 0x20e, (IntPtr)(delta << 16), (IntPtr)xy, ref handled);
                Check(handled == expected, "horizontal wheel hit test");
            }
            Wheel(new Point(-15, 24), 120, false);
            for (int n = 0; n < 40; ++n) Wheel(new Point(30, 24), 3, true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(Math.Abs(timelineScroll.HorizontalOffset - 84) <= 1 && d.Length == 3600 && timelineZoom == 1,
                "forty precision horizontal deltas");
            Wheel(new Point(30, 24), -120, true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(timelineScroll.HorizontalOffset < .51, "reverse wheel");
            double pivot = timelineScroll.ViewportWidth * .32;
            double old = OutputAt(pivot);
            RequestZoom(1.24, pivot, true);
            RequestZoom(1.24, pivot, true);
            RequestZoom(1.24, pivot, true);
            Check(timelineZoom == 1 && targetZoom.HasValue, "wheel updates published before the frame");
            FlushZoom(); UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(Math.Abs(timelineZoom - Math.Pow(1.24, 3)) < .00001 &&
                Math.Abs(OutputAt(pivot + timelineScroll.HorizontalOffset) - old) < d.Length / TrackWidth() * 1.1,
                "coalesced wheel pivot drift");
            SetTime(1800);
            FrameView(); UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(Math.Abs(TrackWidth() / (d.Length * sourceFps) - 14) < .1 &&
                Math.Abs(playheadShift.X + 5 - timelineScroll.HorizontalOffset - timelineScroll.ViewportWidth * .45) < 5,
                "frame detail and centering");
            ZoomAt(4096); UpdateLayout();
            JumpTo(3599.95);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            UpdateLayout(); RefreshVisibleStrips();
            double x = TrackWidth() * seek.Value / d.Length;
            // A 1024-pixel desktop has 924 usable pixels, while a wide
            // monitor has more. Assert the scale and the last visible frames.
            double viewport = timelineScroll.ViewportWidth;
            double full = Math.Round((viewport - 4) * 4096);
            Check(timelineZoom == 4096 && TrackWidth() == full && timelineScroll.HorizontalOffset >= full - viewport &&
                x >= timelineScroll.HorizontalOffset && x <= timelineScroll.HorizontalOffset + viewport,
                $"one-hour filmstrip end at {x}, {timelineScroll.HorizontalOffset} of {TrackWidth()}");
            Check(ruler.Children.Count < 650 && ruler.Children.OfType<TextBlock>().Any(t => t.Text.StartsWith("00:59:", StringComparison.Ordinal) ||
                t.Text.StartsWith("59:", StringComparison.Ordinal)) &&
                clipViews[0].Thumb.Tag is StripPart strip && Math.Abs(strip.Full - full) <= 4 &&
                strip.Offset + strip.Width == strip.Full && strip.Width > 0 && strip.Width <= viewport + 642 &&
                clipViews[0].Thumb.Source is System.Windows.Media.Imaging.BitmapSource bmp && bmp.PixelWidth <= viewport + 642,
                $"bounded visible tiles and ticks at 4096x ({ruler.Children.Count}, {clipViews[0].Thumb.Tag})");
            CaptureUi((FrameworkElement)Content, Path.Combine(output, "hour-end.png"));
            ZoomAt(1); UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(timelineScroll.HorizontalOffset < .51 && timelineZoom == 1 && d.Length == 3600, "back to fit");
            d.Clips = [new Clip(0, d.Duration, 1, new Scene())];
            Refresh(0); UpdateLayout();
            double previousWidth = TrackWidth();
            SetTime(d.Duration * .75);
            ApplyRate(0, 2);
            UpdateLayout();
            Check(Math.Abs(TrackWidth() - previousWidth / 2) <= 1 && timelineFit?.IsEnabled == true &&
                d.Clips[0].End == d.Duration && d.Length == d.Duration / 2 &&
                Math.Abs(seek.Value - d.Duration * .375) < .00001, "stretch follows pointer below fit and preserves source frame");
            Undo(); UpdateLayout();
            Check(Math.Abs(TrackWidth() - previousWidth) <= 1 && d.Clips[0].Speed == 1 &&
                Math.Abs(seek.Value - d.Duration * .75) < .00001, "stretch undo");
            foreach (double fps in new[] { 60d, 60000d / 1001, 30d })
            {
                sourceFps = fps;
                double frame = 1 / fps;
                SplitAtTime(frame / 2);
                Check(d.Clips.Count == 1, "accidental subframe split");
                SplitAtTime(frame);
                SplitAtTime(d.Duration - frame);
                Check(d.Clips.Count == 3 && Math.Abs(d.Clips[0].Length - frame) < .000001 &&
                    Math.Abs(d.Clips[2].Length - frame) < .000001, $"first and last frame at {fps}");
                Undo(); Undo();
                SetTime(frame, true); Trim(true);
                Check(Math.Abs(d.Clips[0].Start - frame) < .000001, "trim a single source frame");
                Undo();
                SetTime(d.Duration - frame, true); TimelineEdit(Key.W);
                Check(Math.Abs(d.Clips[0].End - d.Duration + frame) < .000001, "trim last source frame");
                Undo();
            }
            sourceFps = 60;
            ApplyRate(0, 2);
            SetTime(0, true); StepFrame(1); SplitAtTime(seek.Value);
            Check(d.Clips.Count == 2 && Math.Abs(d.Clips[0].End - 1d / 60) < .000001 &&
                Math.Abs(d.Clips[0].Length - 1d / 120) < .000001, "single source frame at 2x");
        }
        finally
        {
            sourceFps = rate; d.Restore(saved);
            undo.Clear(); redo.Clear();
            ApplyTrackPresentation(view);
            ClearSecondarySelection(); overview = true; Refresh(0); SetTime(time, true); FlushSave(true);
        }
    }

    void VerifyFreePlacement(Project d, string output)
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("Free placement " + label);
        }
        var saved = d.Snapshot();
        var view = TrackState("test");
        var selected = Index;
        double time = seek.Value;
        try
        {
            Clip Take(double length) => new(0, length, 1, new Scene { AutoZoom = false }) { Group = Guid.NewGuid() };
            if (File.Exists(Path.Combine(d.Folder, "system.wav")))
            {
                d.Layers.Clear(); d.Clips = [Take(d.Duration)];
                Refresh(0); ShowInspector("声音");
                ClickUi(this, "audio.detach");
                Check(ActiveLayer is { Kind: "audio", AudioOrigin: not null } && d.Clips[0].SoundBinding != null, "selected detached sound");
                ClickUi(this, "audio.reattach");
                Check(d.Layers.Count == 0 && d.Clips[0].SoundBinding == null, "restore both native stems");
                Undo(); Check(d.Layers.Count > 0, "undo reattach");
                Undo(); Check(d.Layers.Count == 0, "undo detach");
            }
            var a = Take(4); var b = Take(2); var c = Take(1);
            var crop = new Project { Width = 1600, Height = 900, Ratio = "Source",
                Clips = [a with { Scene = new Scene { CropLeft = .25, CropRight = .25 } }] };
            var export = crop.Size(1080);
            var preview = crop.Size(0);
            crop.Clips.Insert(0, Project.Gap(2)); crop.ExtendTo(9);
            Check(preview.W < preview.H && crop.Size(0) == preview && crop.Size(1080) == export, "letterbox after a gap");
            Check(PrimaryPlacement.SnapEdges([0, 1, 3.01], .96, 2.05, .05, out var guide) == .96 &&
                guide == 3.01, "nearest edge must win");
            var edges = Enumerable.Range(0, 100_000).Select(i => i * .5).ToArray();
            for (int i = 1; i < edges.Length; i += 7)
                Check(PrimaryPlacement.SnapEdges(edges, i * .5 + .01, 0, .08, out var snap) == i * .5 &&
                    snap == i * .5 && PrimaryPlacement.SnapEdges(edges, i * .5 + .1, 0, .08, out _) == i * .5 + .1,
                    "long lane snap radius and immediate release");
            var space = new Project { Clips = [a, b, Project.Gap(2), c] };
            var first = new PrimaryPlacement(space, 0, 0, 0);
            first.Move(.02);
            Check(Math.Abs(first.Destination - .02) < 1e-8 && first.Guide == null, "snap off");
            first.Move(.03, .04);
            Check(!first.Moved && first.Guide == 0, "nearby snap");
            first.Move(.041, .04);
            Check(first.Moved && first.Guide == null, "released magnet");
            first.Move(1);
            var shifted = first.Build();
            Check(shifted.Index == 1 && Math.Abs(first.Shift(1) - 1) < 1e-8 && first.Shift(3) == 0 &&
                shifted.Clips is [{ IsGap: true }, _, _, { IsGap: true }, _] &&
                shifted.Clips[1] == a && shifted.Clips[2] == b && shifted.Clips[4] == c, "push without overwrite and consume room");
            first.Move(6.001, .01);
            var after = first.Build();
            Check(first.Destination == 6 && after.Clips[1] == b && after.Clips[2] == a && after.Clips[3] == c, "swap order by position");
            var pair = new PrimaryPlacement(space, 0, 1, 3);
            pair.Move(12);
            Check(pair.Build().Clips is [{ IsGap: true }, _, { IsGap: true }, _, _] && pair.Shift(0) == 12 && pair.Shift(1) == 12, "selected block");
            var rng = new Random(91);
            for (int n = 0; n < 400; ++n)
            {
                int index = new[] { 0, 1, 3 }[rng.Next(3)];
                var m = new PrimaryPlacement(space, index, index, 0);
                double at = rng.NextDouble() * 20;
                m.Move(at);
                var (order, slot) = m.Build();
                Check(order[slot].Lineage == space.Clips[index].Lineage && Math.Abs(order.Take(slot).Sum(x => x.Length) - at) < .00001 &&
                    order.All(x => x.Length > 0) && order.Where(x => !x.IsGap).Select(x => x.Lineage).ToHashSet().SetEquals(new[] { a.Lineage, b.Lineage, c.Lineage }) &&
                    Math.Abs(order.Where(x => !x.IsGap).Sum(x => x.Length) - 7) < .000001, "duration and exact grab position");
            }

            d.Opening = null; d.Layers.Clear(); d.Captions.Clear(); d.Effects.Clear();
            var clip = Take(d.Duration);
            d.Clips = [clip];
            d.Captions.Add(new(.25, .75, "follows the recording"));
            d.Layers.Add(new() { Kind = "title", Start = .1, End = .6, Text = "Attached" });
            d.Effects.Add(new() { Kind = EffectKind.Motion, Group = clip.Group, Start = .1, End = 1,
                Scene = new Scene { Zoom = 2, AutoZoom = false } });
            ClearSecondarySelection(); overview = true;
            Refresh(0); ZoomAt(1); UpdateLayout();
            double oldPixels = TrackWidth() / d.Length, oldLength = d.Length;
            int history = undo.Count;
            PanTimeline(timelineScroll.ViewportWidth * .35); UpdateLayout();
            Check(timelineScroll.HorizontalOffset > 20, "horizontal travel at fit");
            SeekTimeline(d.Length + .7, false);
            Check(future == d.Length + .7 && emptyMonitor.IsVisible && playheadShift.X > TrackWidth() &&
                d.Length == oldLength && undo.Count == history, "travel past end must not affect export");
            CommitEmptyTime(); UpdateLayout();
            Check(d.Clips is [_, { IsGap: true }] && Math.Abs(d.Length - oldLength - .7) < 1e-6 && future == null, "explicit extension");
            Undo(); UpdateLayout();
            ClickUi(this, "timeline.fit"); UpdateLayout();
            Check(d.Length == oldLength && d.Clips.Count == 1 && timelineScroll.HorizontalOffset < .51 &&
                Math.Abs(TrackWidth() / d.Length - oldPixels) < .3, "extension undo and fit");
            var placement = new PrimaryPlacement(d, 0, 0, 0);
            placement.Move(1.25);
            ApplyPlacement(placement, .3);
            UpdateLayout();
            Check(d.Clips is [{ IsGap: true }, { IsGap: false }] && Index == 1 &&
                d.Clips[1].Lineage == clip.Lineage && Math.Abs(d.Begin(1) - 1.25) < .00001 &&
                Math.Abs(d.Length - oldLength - 1.25) < .00001 && Math.Abs(TrackWidth() / d.Length - oldPixels) < .3 &&
                Math.Abs(seek.Value - 1.55) < 1e-6 && !d.CanRemove(1), "single clip, offset and stable scale");
            Check(clipViews[0].Thumb.Source == null && d.Captions.Single().Start == 1.5 &&
                Math.Abs(d.Layers.Single().Start - 1.35) < .00001 && d.Effects.Single().Start == .1 &&
                d.EffectAt(EffectKind.Motion, d.Map(1.6).Source, clip.Group) != null, "secondary timing");
            CaptureUi((FrameworkElement)Content, Path.Combine(output, "free-placement.png"));
            Check(FlushSave(true) && Project.Open(d.ProjectFile).Clips[0] is { IsGap: true }, "save and reopen");
            var hostile = d.Snapshot();
            hostile.Clips[0] = hostile.Clips[0] with { Scene = new Scene { Background = "#FF0000", CameraHidden = false } };
            hostile.Effects.Add(new() { Kind = EffectKind.Canvas, Group = hostile.Clips[0].Group, Start = 0, End = 1, Scene = new() });
            using (var black = Media.RenderStillBitmap(hostile, .4, 180, default))
            {
                var pixel = black.GetPixel(black.Width / 2, black.Height / 2);
                Check(pixel.Red + pixel.Green + pixel.Blue <= 2, "gap revealed a source after style change");
            }
            Undo(); Check(d.Clips.Count == 1 && d.Length == oldLength && d.Captions.Single().Start == .25 &&
                Math.Abs(seek.Value - .3) < .000001, "move undo keeps grabbed picture");
            Redo(); Check(d.Clips.Count == 2 && d.Begin(1) == 1.25 && Index == 1 &&
                Math.Abs(seek.Value - 1.55) < .000001, "move redo keeps grabbed picture");
            PositionClip(Index, 1.25 + 1d / 60, follow: true);
            Check(Math.Abs(seek.Value - 1.55 - 1d / 60) < .000001 && Math.Abs(d.Map(seek.Value).Source - .3) < .000001,
                "one-frame nudge with focus");
            Undo();
            SetTime(.3, true);
            ClickUi(this, "timeline.gap.close");
            Check(d.Clips.Count == 1 && d.Clips[0].Lineage == clip.Lineage && d.Length == oldLength, "close gap");
            d.Split(d.Length * .5);
            d.CompleteEdit(); Refresh(0);
            SelectClipRange(1);
            MoveGroup(1.75);
            Check(d.Clips is [{ IsGap: true }, _, _] && group.Count == 2 && d.Begin(1) == 1.75 &&
                Math.Abs(d.Begin(2) - 1.75 - oldLength / 2) < 1e-6, "group move with no cuts");
            ClearSecondarySelection();
            d.Captions.Add(new(.3, .48, "Keep opening"));
            var before = d.Snapshot();
            int inserted = d.InsertAt(.25, Take(.5)); d.ReconcileTiming(before); d.CompleteEdit();
            Check(inserted == 1 && d.Clips[0].IsGap && d.Clips[2].IsGap && d.Begin(3) == 1.75 &&
                d.Captions.Any(cue => cue.Text == "Keep opening" && cue.Start == .3 && cue.End == .48),
                "dropping in blank space should not push later material");
            Refresh(1); SeekTimeline(d.Length + .5, false);
            var destination = CursorTime;
            NewLayer("blur");
            Check(ActiveLayer is { Kind: "blur" } overlay && overlay.Start == destination && overlay.End == destination + 3 &&
                Math.Abs(overlay.End - d.Length) < 1e-6, "create overlay beyond the end");
            group.Add(new(Part.Layer, ActiveLayer!.Id));
            MoveGroup(.75);
            Check(ActiveLayer.Start == destination + .75 && Math.Abs(d.Length - (destination + 3.75)) < .000001,
                "move layer past end without clipping");
        }
        finally
        {
            d.Restore(saved); undo.Clear(); redo.Clear();
            ApplyTrackPresentation(view);
            ClearSecondarySelection(); overview = true; Refresh(selected); SetTime(time, true); FlushSave(true);
        }
    }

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
            bounded.Effects.Add(inserted);
            var shortened = NewDirectZoom(bounded, trimmed, 7.5, 1, inserted)!;
            Check(Math.Abs(shortened.End - shortened.Start - 2) < .000001 && shortened.Start < 7.5 && shortened.End > 7.5,
                "manual duration on a 2x clip");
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
                zoomReadout?.Text == ZoomReading(span, d.Clips[0]) &&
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
            selectedEffect = d.Effects[0].Id; tabKey = "运镜"; overview = false;
            Inspect(); ClickUi(this, "2×"); ClickUi(this, "1 s");
            Check(ActiveEffect?.Scene.Zoom == 2 && ActiveEffect.Start == 0 && ActiveEffect.End == 1, "one-click magnification and duration");
            ClickUi(this, "motion.remove");
            Check(d.Effects.Count == 0 && d.Clips.Count == 1, "remove only the zoom");
            // Real cuts of one recording retain its group and source times.
            var id = Guid.NewGuid();
            var run = new Clip(0, 4, 1, new Scene { AutoZoom = false }) { Group = id };
            var fast = new Clip(1, 7, 2, new Scene { AutoZoom = false }) { Group = Guid.NewGuid() };
            d.Clips = [run]; d.Split(2); d.CompleteEdit();
            d.Clips.Add(Project.Gap(.5)); d.Clips.Add(fast);
            var lens = NewDirectZoom(d, d.Clips[0], .7, 1.5)!;
            lens.Scene.Zoom = 1.7; lens.Scene.FocusX = .66;
            var blocker = new EffectSpan { Kind = EffectKind.Motion, Group = fast.Group, Start = 5, End = 5.4 };
            d.Effects = [lens, blocker];
            var takes = ZoomTake.Index(d);
            var drag = new ZoomPlacement(d, takes, 0, lens, 1);
            var overCut = drag.Move(1.35 - drag.Start, 2.1, .01)!.Value;
            Check(overCut.Effect.Start == 1.35 && Math.Abs(overCut.Effect.End - 2.85) < .000001 &&
                overCut.Effect.Group == id && !overCut.Shortened, "moving a visible zoom across a cut");
            Check(drag.Move(4, 4.2, .04) == null && drag.Move(6, 6.6, .04) == null && d.Effects[0] == lens,
                "gap and existing zoom must be protected");
            var retimed = drag.Move(4.7 - drag.Start, 5.2, .01)!.Value;
            Check(Math.Abs(retimed.Effect.Start - 1.4) < .000001 && Math.Abs(retimed.Effect.End - 4.4) < .000001 &&
                retimed.Effect.Group == fast.Group && retimed.Effect.Id == lens.Id && retimed.Effect.Scene.FocusX == .66 &&
                Math.Abs(retimed.End - retimed.Begin - 1.5) < .000001, "retimed take changed duration or focus");
            var shortRoom = drag.Move(6.7 - drag.Start, 7.1, 0)!.Value;
            Check(shortRoom.Shortened && Math.Abs(shortRoom.Effect.Start - blocker.End) < .000001 &&
                shortRoom.Effect.End == fast.End, "short room without overwriting neighbors");
            d.Effects[0] = overCut.Effect;
            Refresh(1); SetTime(2.1);
            SelectZoomAt(overCut.Effect, 1, 2.1); UpdateLayout();
            var bars = laneLayouts.SelectMany(row => row.Bars).Where(bar => bar.Pill.Tag is Target item && item.Id == lens.Id).ToArray();
            Check(bars.Length == 1 && Math.Abs(bars[0].End - bars[0].Begin - 1.5) < .000001 &&
                zoomReadout?.Text == ZoomReading(overCut.Effect, d.Clips[1]), "green bar fragmented at cut");
            Check(FlushSave(true) && Project.Open(d.ProjectFile).Effects.Single(e => e.Id == lens.Id).Group == id,
                "moved zoom failed to reopen");
            ResizeDirectZoom(overCut.Effect, takes[1].Clip, 1);
            Check(Math.Abs(overCut.Effect.End - overCut.Effect.Start - 1) < .000001 &&
                Math.Abs(seek.Value - 2.1) < .000001, "resize inside second half of joined take");
            Undo();
            Check(d.Effects.Count == 2 && Math.Abs(d.Effects[0].End - 2.85) < .000001 &&
                d.Effects[1].End == blocker.End, "undo resize without changing neighbor");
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
