using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using static DogSC.L;

namespace DogSC;

// A tray button is available while FoxRec is running. Closing the last
// window still exits normally. No service or logon task is installed.
internal sealed class WindowsTray : IDisposable
{
    internal sealed record Command(string Name, string Label, Action Run, bool Enabled = true, string? Shortcut = null);

    readonly Drawing.Icon icon;
    readonly Forms.NotifyIcon tray;
    readonly Forms.ContextMenuStrip menu = new();

    internal WindowsTray(Editor editor)
    {
        icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
        tray = new Forms.NotifyIcon { Text = "FoxRec", Icon = icon, ContextMenuStrip = menu };
        try
        {
            tray.MouseClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) editor.Dispatcher.BeginInvoke((Action)editor.RevealWindow);
            };
            menu.Opening += (_, e) =>
            {
                while (menu.Items.Count != 0)
                {
                    var first = menu.Items[0];
                    menu.Items.RemoveAt(0);
                    first.Dispose();
                }
                foreach (var command in editor.TrayCommands())
                {
                    var item = new Forms.ToolStripMenuItem(command.Label)
                    {
                        Name = command.Name,
                        Enabled = command.Enabled,
                        ShortcutKeyDisplayString = command.Shortcut ?? "",
                        AutoToolTip = false
                    };
                    item.Click += (_, _) => editor.Dispatcher.BeginInvoke(command.Run);
                    menu.Items.Add(item);
                }
                e.Cancel = menu.Items.Count == 0;
            };
            tray.Visible = true;
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        tray.Visible = false;
        tray.Dispose();
        menu.Dispose();
        icon.Dispose();
    }

    internal static IEnumerable<Command> WhileRecording(RecordingBar bar)
    {
        bool ready = bar.ReadyForCommands;
        yield return new("pause", bar.IsPaused ? Text("继续录制", "Resume recording") : Text("暂停录制", "Pause recording"),
            bar.TrayPause, ready, "Ctrl+Alt+P");
        yield return new("mark", Text("标记", "Mark"), bar.TrayMark, ready && !bar.IsPaused, "Ctrl+Alt+M");
        yield return new("stop", Text("结束录制", "Stop recording"), bar.TrayStop, !bar.Saving, "Ctrl+Alt+S");
    }
}

internal sealed partial class Editor
{
    WindowsTray? systemTray;
    internal void AttachTray()
    {
        if (systemTray != null) return;
        try
        {
            systemTray = new WindowsTray(this);
            Closed += (_, _) => { systemTray?.Dispose(); systemTray = null; };
        }
        catch (Exception e) { App.LogCrash("Notification area", e); }
    }

    static RecordingBar? VisibleBar => Application.Current.Windows.OfType<RecordingBar>().FirstOrDefault(w => w.IsVisible);
    Window? VisibleDialog => Application.Current.Windows.OfType<Window>().LastOrDefault(w =>
        w.IsVisible && w != this && w != island && (w.Owner != null || w is SettingsWindow or RecordingCompletion));
    internal void RevealWindow()
    {
        Window target = VisibleDialog ?? (Window?)VisibleBar ?? (Window?)island ?? this;
        if (!target.IsVisible) target.Show();
        if (target.WindowState == WindowState.Minimized) target.WindowState = WindowState.Normal;
        target.Activate();
    }

    internal IEnumerable<WindowsTray.Command> TrayCommands()
    {
        var bar = VisibleBar;
        yield return new("show", completion != null ? Text("显示录制结果", "Show completed recording") : bar != null || island != null ? Text("显示录制条", "Show recording bar") :
            Text("显示编辑器", "Show editor"), RevealWindow);
        bool ready = !recording && operation == null && VisibleDialog == null;
        if (bar != null)
        {
            foreach (var action in WindowsTray.WhileRecording(bar)) yield return action;
        }
        else
        {
            if (island == null) yield return new("record", Text("新建录制", "New recording"), Record, ready);
            else yield return new("editor", Text("打开编辑器", "Open editor"), () =>
            {
                if (recording || operation != null || VisibleDialog != null) return;
                Show();
                island?.Close();
                if (doc == null) Empty();
                RevealWindow();
            }, ready);
            yield return new("settings", Text("设置…", "Settings…"), () =>
            {
                if (!recording && operation == null && VisibleDialog == null) OpenSettings();
            }, ready);
            if (ReleaseNotice.Available is { } update)
                yield return new("update", Text($"发现新版 FoxRec {update.Version}…", $"FoxRec {update.Version} is available…"), () =>
                {
                    if (recording || operation != null || VisibleDialog != null) return;
                    SettingsWindow.ReleaseSheet((Window?)island ?? this, update).ShowDialog();
                }, ready);
        }
        yield return new("projects", Text("打开录制目录", "Open recordings folder"),
            () => FileLocations.OpenFolder(SettingsStore.ProjectsFolder));
        yield return new("exports", Text("打开导出目录", "Open export folder"),
            () => FileLocations.OpenFolder(SettingsStore.ExportFolder));
        if (bar == null)
            yield return new("exit", Text("退出 FoxRec", "Exit FoxRec"), () =>
            {
                if (recording || operation != null || VisibleDialog != null) return;
                if (island != null) { Show(); island.Close(); }
                Close();
            }, ready);
    }
}
