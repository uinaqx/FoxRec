using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

// The raw take and an editable manifest are durable before the card appears.
// Closing this window keeps both. Only an explicit trash action starts the
// short grace period, and closing during the countdown cancels the action.
internal sealed class RecordingCompletion : Window
{
    enum State { Take, Saved, PendingTrash }
    State state;
    readonly Project project;
    readonly Action recycle;
    readonly Border card;
    readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly Stopwatch elapsed = new();
    readonly CancellationTokenSource decode = new();
    readonly Border progress = new() { Height = 2, CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left };
    readonly Border picture;
    string notice;
    bool closed;
    internal bool EditRequested { get; private set; }
    internal bool HasPreview => picture.Background is ImageBrush;
    internal bool PendingTrash => state == State.PendingTrash;

    internal RecordingCompletion(Project take, string message, Action moveToBin)
    {
        project = take;
        notice = message;
        recycle = moveToBin;
        Title = Text("录制完成", "Recording complete");
        AutomationProperties.SetAutomationId(this, "recording.completion.card");
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = true;
        FontFamily = App.InterfaceFont; SizeToContent = SizeToContent.WidthAndHeight;
        picture = new Border { CornerRadius = new CornerRadius(8), Background = DS.ControlWell };
        AutomationProperties.SetName(picture, Text("录制画面预览", "Recording preview"));
        card = new Border
        {
            Background = DS.PanelSurface, CornerRadius = new CornerRadius(14), BorderBrush = DS.Hairline,
            BorderThickness = new Thickness(1), Padding = new Thickness(8), Margin = new Thickness(16),
            Effect = DS.SoftShadow(16, 3, .17)
        };
        Content = card;
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (!e.Handled && e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (PendingTrash) ShowTake();
                else if (state == State.Saved) Close();
                else Strip(State.Saved);
            }
            else if (e.Key == Key.Enter && !PendingTrash) Edit();
            else if (e.Key == Key.Z && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && PendingTrash) ShowTake();
            else return;
            e.Handled = true;
        };
        tick.Tick += (_, _) => Advance();
        Loaded += async (_, _) =>
        {
            if (SystemParameters.ClientAreaAnimation)
                card.BeginAnimation(OpacityProperty, new DoubleAnimation(.2, 1, TimeSpan.FromMilliseconds(160)));
            var token = decode.Token;
            try
            {
                var bitmap = await Task.Run(() =>
                {
                    double scale = Math.Min(608d / Math.Max(1, project.Width), 342d / Math.Max(1, project.Height));
                    using var reader = new Decoder(project.Media, Math.Min(1, project.Duration * .3),
                        Math.Max(2, (int)(scale * project.Width) & ~1), Math.Max(2, (int)(scale * project.Height) & ~1),
                        15, token, single: true);
                    return reader.Next() ? Editor.ToPreviewImage(reader.Frame) : null;
                }, token);
                if (bitmap != null && !closed)
                {
                    picture.Background = new ImageBrush(bitmap) { Stretch = Stretch.Uniform };
                    picture.Child = null;
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { /* The take stays editable without a thumbnail. */ }
        };
        Closed += (_, _) => { closed = true; tick.Stop(); decode.Cancel(); decode.Dispose(); };
        ShowTake();
    }

    void Edit()
    {
        if (PendingTrash || closed) return;
        EditRequested = true;
        Close();
    }

    void ShowTake()
    {
        tick.Stop(); state = State.Take;
        card.Width = 322;
        var stack = new StackPanel();
        if (picture.Parent is Panel parent) parent.Children.Remove(picture);
        picture.Height = 171; picture.Width = 304;
        picture.Margin = new Thickness(0);
        if (!HasPreview) picture.Child = SwiftViews.Shared.Icon("film", 22, DS.TertiaryText);
        stack.Children.Add(picture);
        var meta = new DockPanel { Margin = new Thickness(6, 11, 4, 0) };
        string trashName = Text("移到回收站", "Move to Recycle Bin");
        var trash = SwiftViews.Hit(trashName, "recording.completion.trash",
            SwiftViews.Shared.Icon("trash", 15, DS.SecondaryText), _ => Strip(State.PendingTrash));
        trash.Width = trash.Height = 30;
        DockPanel.SetDock(trash, Dock.Right); meta.Children.Add(trash);
        var info = new StackPanel();
        var label = DS.Text(project.DisplayTitle, 15, DS.PrimaryText, FontWeights.SemiBold);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        info.Children.Add(label);
        info.Children.Add(DS.Text($"{Editor.Timecode(project.Duration)}   ·   {project.Width} × {project.Height}", 12, DS.SecondaryText));
        meta.Children.Add(info); stack.Children.Add(meta);
        if (!string.IsNullOrWhiteSpace(notice))
        {
            var warning = DS.Text(notice, 12, DS.DestructiveInk);
            warning.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(new ScrollViewer { MaxHeight = 65, Content = warning, Margin = new Thickness(6, 6, 6, 0),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }
        var actions = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        var save = DS.PillButton(Text("保存项目", "Save project"), () => Strip(State.Saved), id: "recording.completion.save");
        var edit = DS.PillButton(Text("进入编辑", "Edit"), Edit, "pencil", "primary", "recording.completion.edit");
        save.Margin = new Thickness(0, 0, 4, 0); edit.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(edit, 1);
        actions.Children.Add(save); actions.Children.Add(edit); stack.Children.Add(actions);
        card.Child = stack;
    }

    void Strip(State action)
    {
        if (state != State.Take) return;
        state = action;
        card.Width = 290;
        var stack = new StackPanel();
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        if (picture.Parent is Panel parent) parent.Children.Remove(picture);
        picture.Width = 58; picture.Height = 38; picture.Margin = new Thickness(0, 0, 9, 0);
        row.Children.Add(picture);
        var command = PendingTrash ?
            DS.PillButton(Text("撤销", "Undo"), ShowTake, id: "recording.completion.undo") :
            DS.PillButton(Text("打开", "Open"), Edit, id: "recording.completion.open");
        DockPanel.SetDock(command, Dock.Right); row.Children.Add(command);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(DS.Text(PendingTrash ? Text("即将移入回收站", "Moving to bin") : Text("已保存", "Saved"), 13, DS.PrimaryText, FontWeights.SemiBold));
        var detail = DS.Text(project.DisplayTitle, 11, DS.SecondaryText);
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        labels.Children.Add(detail); row.Children.Add(labels); stack.Children.Add(row);
        if (progress.Parent is Panel prior) prior.Children.Remove(progress);
        progress.Background = PendingTrash ? DS.DestructiveInk : DS.Highlight;
        progress.Width = 272;
        stack.Children.Add(progress);
        card.Child = stack;
        elapsed.Restart(); tick.Start();
    }

    void Advance()
    {
        double left = 1 - elapsed.Elapsed.TotalSeconds / (PendingTrash ? 5 : 3);
        progress.Width = 272 * Math.Max(0, left);
        if (left > 0 || state == State.Take || closed) return;
        tick.Stop();
        if (PendingTrash)
        {
            // Do not allow an Undo button to remain clickable during shell UI.
            card.IsEnabled = false;
            try { recycle(); }
            catch (Exception ex)
            {
                card.IsEnabled = true;
                notice = Text("未能移到回收站。", "Could not move the recording to the Recycle Bin. ") + ex.Message;
                ShowTake();
                return;
            }
        }
        Close();
    }
}

internal sealed partial class Editor
{
    RecordingCompletion? completion;
    sealed record FinishedTake(Project Data, byte[]? BeforePreset, string Notice);

    static FinishedTake PrepareTake(string directory, double? lastClick, string message, string? preset)
    {
        var take = Project.Create(directory, recorded: true, stopClick: lastClick);
        if (string.IsNullOrEmpty(preset)) return new(take, null, message);
        try
        {
            var before = JsonSerializer.SerializeToUtf8Bytes(take, FastUndoJson);
            var next = take.Snapshot();
            using var imports = new Imports(next, CancellationToken.None);
            ScenePreset.Apply(next, ScenePreset.Named(preset), new System.Collections.Generic.HashSet<int> { 0 }, true, imports, CancellationToken.None);
            if (take.Clips[0].PrimaryCamera) next.Clips[0] = CameraProfile.Restore(directory, next.Clips[0]);
            next.Validate();
            next.SaveDocument(default, true);
            imports.Commit();
            return new(next, before, message);
        }
        catch (Exception)
        {
            return new(take, null, (message + "\n" + Text("默认预设不可用，已保留原录制。", "Preset unavailable. Original recording saved.")).Trim());
        }
    }

    static string[] TakeFiles(string folder)
    {
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new IOException("The project folder changed.");
        return new DirectoryInfo(folder).EnumerateFileSystemInfos().Select(entry => entry.Name + "\t" +
            entry.LastWriteTimeUtc.Ticks + "\t" + (entry is FileInfo file ? file.Length : -1)).Order().ToArray();
    }

    void PresentTake(FinishedTake result, Desktop.Source target)
    {
        void OpenTake()
        {
            Show(); Activate();
            try
            {
                Load(result.Data);
                if (doc != result.Data) return;
                if (result.BeforePreset != null) { undo.Push(result.BeforePreset); UpdateChromeState(); }
                if (result.Notice.Length != 0) ShowToast(result.Notice);
            }
            catch (Exception ex) { Error(ex); }
        }
        if (SettingsStore.EditImmediately) { OpenTake(); return; }
        var dir = result.Data.Folder;
        string[] inventory = TakeFiles(dir);
        var window = completion = new RecordingCompletion(result.Data, result.Notice, () =>
        {
            if (!inventory.SequenceEqual(TakeFiles(dir)))
                throw new IOException(Text("目录内容已改变，请在资源管理器中确认。", "The folder changed. Review it in Explorer."));
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(dir, Microsoft.VisualBasic.FileIO.UIOption.AllDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin, Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
        });
        window.Loaded += (_, _) => Desktop.PositionOverlay(window, target, true);
        window.Closed += (_, _) =>
        {
            completion = null;
            if (window.EditRequested) OpenTake();
            else
            {
                if (!window.PendingTrash && interactive) RecentProjects.Local.Remember(result.Data.ProjectFile);
                Composer.ReleasePointer(dir); Record();
            }
        };
        window.Show(); window.Activate();
    }
}
