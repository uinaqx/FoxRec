using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;

namespace DogSC;

internal sealed partial class Editor
{
    void VerifyFinder(Project project, string output)
    {
        static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
        Assert(FindTime("1:02:03.456", 0, 4000) == 3723.456 && FindTime("−2", 3, 5) == 1 &&
            FindTime("1：31,5", 0, 100) == 91.5 && FindTime("-1:03.5", 64, 100) == .5 &&
            FindTime("+0.5", 1, 5) == 1.5 && FindTime("2:60", 1, 400) == null &&
            FindTime("1:02.0:01", 0, 4000) == null && FindTime("+100", 3, 5) == null &&
            FindTime("NaN", 3, 5) == null && FindTime("-4", 3, 5) == null, "command timecode grammar");
        var key = project.Clips[0].SourceId;
        double t = project.Clips[0].Start + .387;
        var text = new Caption(.4, .75, "命令查找测试\nJumpToCue");
        var label = new MarkerLabel(key, t, "FindMarker");
        var marks = project.Source(project.Clips[0])?.Markers ?? project.Markers;
        marks.Add(t); project.MarkerLabels.Add(label); project.Captions.Add(text);
        try
        {
            var commands = FinderCommands();
            Assert(FindCommands(commands, "JumpToCue").Single().Id == "cue" &&
                FindCommands(commands, "查找测试").Single().Id == "cue" &&
                FindCommands(commands, "findmarker").Any(i => i.Id == "mark") &&
                FindCommands(commands, "Ctrl+Shift+C")[0].Id == "frame" &&
                FindCommands(commands, "3D 运镜")[0].Id == "3d", "command search index");
        }
        finally { marks.RemoveAt(marks.Count - 1); project.Captions.Remove(text); project.MarkerLabels.Remove(label); }
        var finder = new Finder(this);
        finder.Window.Show(); finder.Filter.Text = "导出";
        finder.Handle(Key.Down); finder.Window.UpdateLayout();
        Assert(finder.Selected?.Id == "clip", "keyboard selection");
        CaptureUi((FrameworkElement)finder.Window.Content, Path.Combine(output, "command-finder.png"));
        finder.Filter.Text = "dropped";
        Assert(finder.Selected?.Id == "capture", "English alternate name");
        finder.Filter.Text = "0:01.25";
        finder.Handle(Key.Enter);
        Assert(!finder.Window.IsVisible && finder.Chosen?.Id == "jump", "find command keyboard accept");
        double before = seek.Value;
        finder.Chosen!.Run!.Invoke();
        Assert(seek.Value == 1.25, "command time jump");
        JumpTo(before);
    }

    void VerifyPresentation(Project project)
    {
        static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
        var key = TrackPresentation.Identity(project) ?? throw new Exception("missing project identity");
        string saved = File.ReadAllText(project.ProjectFile);
        var active = new TrackPresentation(key, 18.125, ["audio", "Motion", "screen3D"], ["overlays"], true, true);
        var history = TrackPresentation.Update(null, active);
        for (int i = 0; i < 135; i++)
            history = TrackPresentation.Update(history, active with { Key = i.ToString() });
        Assert(history.Count == 128 && history[0].Key == "134" && history[^1].Key == "7", "track history limit");
        history = TrackPresentation.Update(history, active);
        history = TrackPresentation.Update(history, active);
        Assert(history.Count == 128 && history[0].Key == key && history[1].Key == "134", "track history duplicate key");
        var before = new AppSettingsData { Tracks = history, EditorPlacement = new(-1960, -20, -820, 850, true) };
        var restored = JsonSerializer.Deserialize<AppSettingsData>(JsonSerializer.Serialize(before, Project.Json))!;
        Assert(restored.EditorPlacement == before.EditorPlacement && restored.EditorPlacement!.Usable &&
            !(restored.EditorPlacement with { Right = int.MaxValue }).Usable, "workspace bounds");
        ApplyTrackPresentation(restored.Tracks![0]);
        Assert(timelineZoom == 18.125 && showAllLayers && compactLabels && hiddenRows.SetEquals(active.Hidden) &&
            foldedTracks.SetEquals(active.Folded), "restore project visibility");
        ApplyTrackPresentation(new(key, 90, ["Motion", "garbage"], ["audio", "masks"], false, false));
        Assert(timelineZoom == 64 && hiddenRows.SetEquals(["Motion"]) && foldedTracks.SetEquals(["masks"]), "bad layout fields");
        ApplyTrackPresentation(null);
        var minimal = TrackPresentation.Update(restored.Tracks, TrackState(key));
        Assert(timelineZoom == 1 && !compactLabels && !showAllLayers && minimal.Count == 127 &&
            minimal[0].Key == "134" && key == TrackPresentation.Identity(project) && File.ReadAllText(project.ProjectFile) == saved,
            "reset rewrote content or retained old project preferences");

        var probe = new Window { WindowStartupLocation = WindowStartupLocation.CenterScreen, Width = 500, Height = 360,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        try
        {
            Assert(EditorPlacement.Capture(probe) == null && !before.EditorPlacement.Restore(probe), "hidden editor activated");
            probe.Show();
            var rect = EditorPlacement.Capture(probe) ?? throw new Exception("native placement not read");
            Assert(rect.Restore(probe) && EditorPlacement.Capture(probe) == rect, "native restore drift");
        }
        finally { probe.Close(); }
    }

    static void VerifyHeldPreview(Project project)
    {
        var frozen = project.Snapshot();
        var clip = frozen.Clips[0] with { Start = 0, End = 3600, FreezeFrame = .35,
            Speed = 1, Scene = new Scene { AutoZoom = false, Cursor = "Hidden" } };
        frozen.Clips = [clip];
        frozen.Effects.Clear(); frozen.Layers.Clear(); frozen.Captions.Clear(); frozen.Opening = null;
        frozen.CaptionStyle.Visible = true;
        frozen.Captions.Add(new(1200, 1201, "must appear"));
        if (!Media.HoldRange(frozen, clip, 0, 72000, 60) || Media.HoldRange(frozen, clip, 0, 72001, 60))
            throw new Exception("hold ignored timed subtitles");
        frozen.Captions.Clear();
        frozen.Layers.Add(new Layer { Kind = "blur", Start = 1, End = 1.1 });
        if (!Media.HoldRange(frozen, clip, 0, 60, 60) || Media.HoldRange(frozen, clip, .5, 60, 60))
            throw new Exception("hold ignored a timed source mask");
        frozen.Layers.Clear();
        using var stop = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var clock = new PreviewTiming(stop.Token);
        using var pool = new System.Collections.Concurrent.BlockingCollection<SkiaSharp.SKBitmap>();
        using var frame = new SkiaSharp.SKBitmap(160, 90, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque);
        pool.Add(frame);
        var frames = System.Threading.Channels.Channel.CreateUnbounded<PreviewFrame>();
        ProducePreview(frozen, 0, 160, 90, 60, 216000, false, false, frames.Writer, pool, clock, stop.Token);
        if (!frames.Reader.TryRead(out var hold) || hold.Copies != 216000 || hold.Bitmap != frame ||
            !frames.Reader.Completion.IsCompletedSuccessfully || frames.Reader.TryRead(out _))
            throw new Exception("frozen preview generated duplicate uploads");
    }
}
