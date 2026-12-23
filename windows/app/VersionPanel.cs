using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    static Project? ReadOrRecover(Window owner, string file)
    {
        try { return Project.Open(file); }
        catch (Exception original) when (original is IOException or InvalidDataException or JsonException)
        {
            if (Project.Versions(file).Count == 0) throw;
            return ChooseVersion(owner, file, true);
        }
    }

    static Project? ChooseVersion(Window owner, string manifest, bool recover)
    {
        var versions = Project.Versions(manifest);
        if (versions.Count == 0)
        {
            MessageBox.Show(owner, Text("暂无旧版本。保存新的编辑后会在项目目录保留上一版。",
                "No prior versions yet. Saving an edit keeps the previous version in the project folder."), "FoxRec");
            return null;
        }
        var panel = new DockPanel { Background = DS.PanelSurface, Margin = new Thickness(18, 16, 18, 18) };
        var win = Dialog(owner, Text("项目历史版本", "Project versions"), new Border { Child = panel, Background = DS.PanelSurface },
            Math.Min(570, SystemParameters.WorkArea.Width - 20));
        win.SizeToContent = SizeToContent.Manual;
        win.Height = Math.Min(SystemParameters.WorkArea.Height - 32, 500);
        var info = new StackPanel();
        info.Children.Add(DS.InspectorHeader(Text("项目历史版本", "Project versions"), versions.Count.ToString()));
        var note = DS.Text(recover ? Text("当前工程无法读取。请选择一个恢复点，在原目录另存一份工程，原文件会保留。",
            "This project could not be read. Recover a version as a separate project in the same folder. The original is kept.") :
            Text("恢复后可按 Ctrl + Z 撤销。旧版和当前工程使用同一份媒体文件。",
                 "Restoring is undoable with Ctrl + Z. All versions share the project’s media."), 12, DS.SecondaryText);
        note.TextWrapping = TextWrapping.Wrap; note.Margin = new Thickness(2, 0, 2, 10);
        info.Children.Add(note); DockPanel.SetDock(info, Dock.Top); panel.Children.Add(info);
        var cancel = DS.PillButton(Text("取消", "Cancel"), () => win.Close());
        cancel.IsCancel = true; cancel.HorizontalAlignment = HorizontalAlignment.Right;
        cancel.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(cancel, Dock.Bottom); panel.Children.Add(cancel);
        var list = new StackPanel();
        Project? result = null;
        foreach (var (item, index) in versions.Select((v, i) => (v, i)))
        {
            var row = new DockPanel();
            var restore = DS.PillButton(recover ? Text("另存恢复版", "Recover a copy") : Text("恢复", "Restore"), () =>
            {
                try
                {
                    result = recover ? Project.RecoverVersion(manifest, item) : Project.ReadVersion(manifest, item);
                    win.DialogResult = true;
                }
                catch (Exception ex) { MessageBox.Show(win, ex.Message, "FoxRec", MessageBoxButton.OK, MessageBoxImage.Warning); }
            }, "refresh", id: "version.restore." + index);
            DockPanel.SetDock(restore, Dock.Right); row.Children.Add(restore);
            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            meta.Children.Add(DS.Text($"{item.SavedAt.ToLocalTime():yyyy-MM-dd   HH:mm:ss}", 13, DS.PrimaryText, FontWeights.SemiBold));
            meta.Children.Add(DS.Text(Text("替换时间", "Replaced at") + $"   ·   {item.Size / 1024d:0.#} KB", 10.5, DS.SecondaryText));
            row.Children.Add(meta);
            list.Children.Add(DS.Section(null, [row]));
        }
        panel.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        win.ShowDialog(); return result;
    }

    void RestoreVersion()
    {
        if (doc is not { } current || operation != null) return;
        PausePlayer();
        try
        {
            if (!FlushSave()) return;
            if (ChooseVersion(this, current.ProjectFile, false) is not { } version) return;
            if (version.Width != current.Width || version.Height != current.Height || Math.Abs(version.Duration - current.Duration) > .001)
                throw new InvalidDataException(Text("主录屏与旧版本不一致。", "The recording differs from the selected version."));
            ClearSecondarySelection();
            Change(() => current.Restore(version), retime: false);
            Title = current.DisplayTitle + " · FoxRec";
            ShowToast(Text("已恢复旧版，可按 Ctrl + Z 撤销", "Version restored. Ctrl + Z to undo."));
        }
        catch (Exception ex) { Error(ex); }
    }
}
