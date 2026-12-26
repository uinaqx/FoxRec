using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

public sealed partial class Project
{
    // Isolated full-take mix. A linked recording may have a different source
    // directory, length and audio clock from the primary recording.
    internal Project OriginalTake(Guid id, bool system, bool mic, CancellationToken ct)
    {
        if (id != Guid.Empty && !Sources.Any(s => s.Id == id)) throw new InvalidDataException("Unknown recording");
        string folder = SourceFolder(id);
        var info = Tools.Probe(Path.Combine(folder, "screen.mp4"), ct);
        if (!double.IsFinite(info.Seconds) || info.Seconds <= 0) throw new InvalidDataException("Missing duration");
        if (system && !File.Exists(Path.Combine(folder, "system.wav")) || mic && !File.Exists(Path.Combine(folder, "mic.wav")))
            throw new FileNotFoundException(Text("选中的音轨不存在。", "A selected audio track is missing."));
        return new Project
        {
            Width = info.W, Height = info.H, Duration = info.Seconds, Folder = folder,
            AudioLead = id == Guid.Empty ? AudioLead : Sources.First(s => s.Id == id).AudioLead,
            Clips = [new(0, info.Seconds, 1, new() { MicMuted = !mic, SystemMuted = !system, SystemVolume = 1, MicVolume = 1 })]
        };
    }
}

internal static partial class Media
{
    // Explicit action on a source card, never an implicit shortcut for edited
    // delivery. Copy only the video stream. Audio comes from selected WAVs.
    internal static void SaveOriginal(Project project, Guid recording, string destination,
        bool system, bool mic, CancellationToken ct, Action<double> progress)
    {
        ct.ThrowIfCancellationRequested();
        if (ProtectedFile(project, destination))
            throw new IOException(Text("不能覆盖工程素材。", "Cannot replace project media."));
        var take = project.OriginalTake(recording, system, mic, ct);
        string temp = TempFor(destination, ".mp4");
        var work = Directory.CreateTempSubdirectory("FoxRec-original-");
        try
        {
            var args = new List<string> { "-nostdin", "-v", "error", "-xerror", "-nostats",
                "-progress", "pipe:1", "-protocol_whitelist", "file", "-f", "mov", "-i", take.Media };
            if (system || mic) args.AddRange(AudioMix.ForVideo(take, work.FullName, take.Duration, ct, 0));
            else args.AddRange(["-map", "0:v:0", "-an"]);
            args.AddRange(["-c:v", "copy", "-map_metadata", "-1", "-map_chapters", "-1", "-movflags", "+faststart", temp]);
            using (var process = Tools.Start("ffmpeg", args, output: true))
            using (ct.Register(() => Tools.Kill(process)))
            using (var activity = new ExportActivity(process, temp))
            {
                var errors = process.StandardError.ReadToEndAsync();
                try
                {
                    long through = 0;
                    while (process.StandardOutput.ReadLine() is { } line)
                    {
                        if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                            long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us > through)
                        {
                            through = us;
                            activity.Pulse();
                            progress(Math.Clamp(us / (take.Duration * 1e6), 0, .98));
                        }
                    }
                    process.WaitForExit();
                    activity.ThrowIfExpired(ct);
                    if (process.ExitCode != 0) throw new IOException(errors.GetAwaiter().GetResult());
                }
                finally { if (!process.HasExited) Tools.FinishWriter(process); }
            }
            var output = Imports.Inspect(temp, ct);
            if (output.Width != take.Width || output.Height != take.Height || output.Audio != (system || mic) ||
                Math.Abs(output.Duration - take.Duration) > .1)
                throw new IOException(Text("原片校验失败，目标文件已保留。", "Original check failed. The destination was preserved."));
            ct.ThrowIfCancellationRequested();
            File.Move(temp, destination, true);
            progress(1);
        }
        finally
        {
            try { RemoveStagedFile(temp); } catch (IOException) { }
            try { work.Delete(true); } catch (IOException) { }
        }
    }
}

internal sealed partial class Editor
{
    Window OriginalDialog(RecordingSource source)
    {
        var p = doc!;
        var body = new StackPanel { Margin = new Thickness(20), Background = DS.PanelSurface };
        string title = Text("原片快速导出", "Quick original MP4");
        var win = Dialog(this, title, body, Math.Min(448, SystemParameters.WorkArea.Width - 20));
        var name = DS.Text(source.Name, 16, DS.PrimaryText, FontWeights.SemiBold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.Margin = new Thickness(0, 0, 0, 6);
        body.Children.Add(name);
        var meta = DS.Text($"{source.Width} × {source.Height}   ·   {Timecode(source.Duration)}   ·   MP4", 12, DS.SecondaryText);
        meta.Margin = new Thickness(0, 0, 0, 14);
        body.Children.Add(meta);
        var warning = DS.Text(Text("导出整段未经剪辑的原始视频，不重新编码。被剪掉或打码的内容也会显示。不会叠加独立摄像头、光标、字幕或其他效果。",
            "Copies the entire unedited video without re-encoding. Cut and redacted content will be visible. Separate camera, cursor, captions and overlays are excluded."), 13, DS.AmberInk);
        warning.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(new Border { Background = DS.AmberFill, Child = warning, Padding = new Thickness(13),
            Margin = new Thickness(0, 0, 0, 13), CornerRadius = new CornerRadius(10) });
        bool system = false, mic = false;
        var choices = new List<UIElement>();
        if (File.Exists(Path.Combine(p.SourceFolder(source.Id), "system.wav")))
            choices.Add(DS.ToggleRow(Text("包含原始系统音轨", "Include original system audio"), false, value => system = value));
        if (File.Exists(Path.Combine(p.SourceFolder(source.Id), "mic.wav")))
            choices.Add(DS.ToggleRow(Text("包含原始麦克风音轨", "Include original microphone"), false, value => mic = value));
        var audio = DS.Section(Text("音轨", "Audio"), [..choices]);
        if (choices.Count > 0) body.Children.Add(audio);
        var status = DS.Text(Text("默认仅保存画面", "Video only by default"), 12, DS.SecondaryText);
        status.Margin = new Thickness(3, 0, 0, 12);
        status.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(status);
        var controls = new DockPanel();
        body.Children.Add(controls);
        CancellationTokenSource? running = null;
        var cancel = DS.PillButton(Text("取消", "Cancel"), () => win.Close(), id: "original.cancel");
        cancel.Width = 92; cancel.Margin = new Thickness(0, 0, 8, 0);
        controls.Children.Add(cancel);
        bool closing = false;
        Button save = null!;
        save = DS.PillButton(Text("另存完整原片…", "Save full original…"), () => _ = Save(), "download", "export", "original.save");
        controls.Children.Add(save);
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.Closing += (_, e) =>
        {
            if (running == null) return;
            closing = true; e.Cancel = true;
            status.Text = Text("正在取消…", "Cancelling…");
            running.Cancel();
        };
        async Task Save()
        {
            if (doc != p || operation != null || running != null) return;
            var chooser = new SaveFileDialog { Filter = "MP4|*.mp4", DefaultExt = ".mp4",
                InitialDirectory = SettingsStore.ExportFolder, FileName = SanitizeFileName(source.Name) + "-original.mp4" };
            if (chooser.ShowDialog(win) != true) return;
            var target = chooser.FileName;
            using var stop = running = operation = new CancellationTokenSource();
            save.IsEnabled = audio.IsEnabled = false;
            var progress = new Progress<double>(n => { if (running == stop && !closing) status.Text = $"{n:P0}"; });
            try
            {
                var snap = p.Snapshot();
                status.Text = Text("正在封装原片…", "Copying video…");
                await Task.Run(() => Media.SaveOriginal(snap, source.Id, target, system, mic, stop.Token,
                    ((IProgress<double>)progress).Report), stop.Token);
                closing = true;
                ShowToast(Text("原片已保存 · ", "Original saved · ") + Path.GetFileName(target));
                SettingsStore.PlayCompletionSound();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { closing = true; }
            catch (Exception ex) { status.Text = ex.Message; }
            finally
            {
                if (operation == stop) operation = null;
                running = null;
                if (closing) win.Close();
                else save.IsEnabled = audio.IsEnabled = true;
            }
        }
        return win;
    }

    void SaveTake(RecordingSource source)
    {
        if (operation != null || doc == null || recording) return;
        PausePlayer();
        OriginalDialog(source).ShowDialog();
    }
}
