using System;
using System.IO.MemoryMappedFiles;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

// The native writer only publishes numeric counters. Reading these
// values never opens another WASAPI session or reads a recording file.
internal sealed class CaptureStatus : IDisposable
{
    internal string Name { get; } = @"Local\FoxRec-status-v2-" + Guid.NewGuid().ToString("N");
    readonly MemoryMappedFile mapping;
    readonly MemoryMappedViewAccessor view;
    internal bool Available => view.ReadInt32(0) == 0x46525831;
    internal int Frames => Available ? Math.Max(0, view.ReadInt32(4)) : 0;
    internal int FreeMiB => Available && view.ReadInt32(28) > 0 ? view.ReadInt32(24) : -1;
    internal int SystemSamples => Available ? view.ReadInt32(16) : 0;
    internal int MicSamples => Available ? view.ReadInt32(20) : 0;
    internal bool IsWgc => view.ReadInt32(32) == 1;
    internal int SourceUpdates => Math.Max(0, view.ReadInt32(36));
    internal int Missed => Math.Max(0, view.ReadInt32(40));
    internal int Dropped => Math.Max(0, view.ReadInt32(44));
    internal bool FollowsSource => IsWgc && view.ReadInt32(60) == 1;
    internal int Accepted => view.ReadInt32(32) != 0 ? Math.Max(0, view.ReadInt32(56)) : Frames;
    int prevFrames, prevUpdates, prevMissed, prevDropped, prevAccepted;
    double previous;
    double? rate, updateRate, sampleRate;
    readonly CaptureHealth health = new();
    readonly Button warning;
    Meter? system, mic;
    internal readonly TextBlock Report = DS.Text("", 11, DS.SecondaryText);
    internal bool Visible
    {
        get => Report.Visibility == Visibility.Visible;
        set => Report.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
    public CaptureStatus()
    {
        mapping = MemoryMappedFile.CreateNew(Name, 64);
        try { view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read); }
        catch { mapping.Dispose(); throw; }
        Report.Margin = new Thickness(18, 0, 18, 9);
        Report.HorizontalAlignment = HorizontalAlignment.Center;
        Report.TextWrapping = TextWrapping.Wrap;
        Report.MaxWidth = 370;
        Report.TextAlignment = TextAlignment.Center;
        Report.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(Report, "recorder.stats");
        warning = SwiftViews.Hit(Text("录屏出现丢帧", "Video frames missed"), "recorder.recording.quality",
            DS.Text("⚠", 16, DS.AmberBorder, FontWeights.SemiBold), ShowWarning);
        warning.Width = 24; warning.Height = 28;
        warning.Visibility = Visibility.Collapsed;
    }
    void ShowWarning(Button sender)
    {
        if (health.Current is not { } issue) return;
        var menu = new ContextMenu { PlacementTarget = sender, Placement = PlacementMode.Top };
        menu.Items.Add(new MenuItem { Header = DS.Text(issue.Title, 13, DS.PrimaryText, FontWeights.SemiBold), Focusable = false });
        foreach (string line in issue.Lines)
        {
            var message = DS.Text(line, 12, DS.SecondaryText);
            message.MaxWidth = 330; message.TextWrapping = TextWrapping.Wrap;
            menu.Items.Add(new MenuItem { Header = message, Focusable = false });
        }
        menu.Opened += (_, _) =>
        {
            if (PresentationSource.FromVisual(menu) is HwndSource window) Desktop.SetWindowDisplayAffinity(window.Handle, 0x11);
        };
        menu.IsOpen = true;
    }
    public void Dispose() { view.Dispose(); mapping.Dispose(); }

    sealed class Meter
    {
        readonly Border fill = new() { Width = 0, Height = 5, Background = DS.TealBorder,
            CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
        readonly StackPanel root = new() { Orientation = Orientation.Horizontal, Height = 16 };
        readonly string title;
        int last;
        double magnitude;
        internal Meter(StackPanel parent, bool input)
        {
            title = input ? Text("麦克风", "Microphone") : Text("系统声音", "System audio");
            AutomationProperties.SetName(root, title);
            var icon = SwiftViews.Shared.Icon(input ? "microphone" : "speaker", 11, DS.SecondaryText);
            icon.Margin = new Thickness(0, 0, 4, 0);
            root.Children.Add(icon);
            root.Children.Add(new Border { Width = 40, Height = 5, Child = fill, CornerRadius = new CornerRadius(3), Background = DS.ControlWell });
            parent.Children.Add(root);
        }
        internal void Update(int serial, int peak, bool paused)
        {
            bool fresh = serial != last && !paused;
            last = serial;
            double db = 20 * Math.Log10(Math.Clamp(peak, 1, 32768) / 32768d);
            double level = fresh ? Math.Clamp((db + 54) / 54, 0, 1) : 0;
            magnitude = paused ? 0 : Math.Max(level, magnitude * .6);
            fill.Width = Math.Round(40 * magnitude, 1);
            fill.Background = magnitude >= .97 ? DS.Recording : magnitude >= .84 ? DS.AmberBorder : DS.TealBorder;
            root.ToolTip = title + " · " + (paused ? Text("暂停", "Paused") :
                fresh && peak > 0 ? $"{db:0.0} dBFS" : "−∞ dBFS");
        }
    }

    internal void Attach(StackPanel controls, int mask)
    {
        controls.Children.Add(warning);
        if ((mask & 3) == 0) return;
        var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 9, 0) };
        if ((mask & 2) != 0) mic = new Meter(rows, true);
        if ((mask & 1) != 0) system = new Meter(rows, false);
        controls.Children.Add(rows);
    }

    internal void Update(double seconds, bool paused, double? until)
    {
        if (!Available) return;
        system?.Update(SystemSamples, view.ReadInt32(8), paused);
        mic?.Update(MicSamples, view.ReadInt32(12), paused);
        if (paused || seconds < previous || seconds - previous >= 1)
        {
            int samples = Frames, updated = SourceUpdates, missed = Missed, dropped = Dropped, accepted = Accepted;
            double duration = seconds - previous;
            if (!paused && duration >= 1 && samples >= prevFrames && missed >= prevMissed && dropped >= prevDropped)
            {
                rate = Math.Max(0, accepted - prevAccepted) / duration;
                sampleRate = (samples - prevFrames) / duration;
                updateRate = IsWgc ? Math.Max(0, updated - prevUpdates) / duration : null;
                // A successful poll with unchanged pixels counts towards
                // capture health even though VFR omits the encoded copy.
                health.Observe(duration, samples - prevFrames,
                    missed - prevMissed, dropped - prevDropped, missed + dropped);
                warning.Visibility = health.Current == null ? Visibility.Collapsed : Visibility.Visible;
                if (health.Current is { } issue)
                {
                    warning.ToolTip = string.Join(Environment.NewLine, issue.Lines);
                    AutomationProperties.SetHelpText(warning, (string)warning.ToolTip);
                }
            }
            else { health.Pause(); rate = updateRate = sampleRate = null; }
            previous = seconds; prevFrames = samples; prevUpdates = updated; prevMissed = missed; prevDropped = dropped;
            prevAccepted = accepted;
        }
        if (!Visible) return;
        int space = FreeMiB;
        string fps = paused ? Text("已暂停", "Paused") : rate is double value ? $"{value:0.0} FPS" : Text("准备中", "Starting");
        if (!paused && FollowsSource && rate is double sent && sampleRate is double sampled)
            fps = Text($"采样 {sampled:0.0} · 写入 {sent:0.0} FPS", $"Sampled {sampled:0.0} · Sent {sent:0.0} FPS");
        string capacity = space < 0 ? "" : space >= 1024 ? Text($"  ·  可用 {space / 1024d:0.0} GB", $"  ·  {space / 1024d:0.0} GB free") :
            Text($"  ·  可用 {space} MB", $"  ·  {space} MB free");
        string left = until is double end ? "  ·  " + Text("剩余 ", "Left ") + Editor.Timecode(Math.Max(0, end - seconds))[..^3] : "";
        string source = updateRate is double fresh ? Text($"  ·  更新 {fresh:0.0}/秒", $"  ·  {fresh:0.0} updates/s") : "";
        int memory = view.ReadInt32(52);
        string load = memory > 0 ? $"  ·  CPU {view.ReadInt32(48) / 10d:0.#}%" : "";
        Report.Text = (FollowsSource ? "VFR  ·  " : "") + fps + source + load + capacity + left;
        Report.ToolTip = Text($"采样 {Frames} 帧，漏采 {Missed} 帧，写入队列丢弃 {Dropped} 帧",
            $"{Frames} sampled, {Missed} missed, {Dropped} dropped in queue") +
            (memory > 0 ? Text($"\n采集进程内存 {memory} MiB", $"\nRecorder memory {memory} MiB") : "") +
            (IsWgc ? Text("\n静止内容的更新率可低于录制帧率。", "\nStatic content can have fewer updates than video frames.") : "");
    }
}
