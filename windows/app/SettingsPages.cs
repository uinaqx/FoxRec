using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static DogSC.L;

namespace DogSC;

internal sealed partial class SettingsWindow
{
    internal static TextBox Field(string label, string id, string initial = "")
    {
        var box = new TextBox { Text = initial, Padding = new Thickness(10, 7, 10, 7), Background = DS.PanelRaised,
            Foreground = DS.PrimaryText, CaretBrush = DS.PrimaryText, BorderBrush = DS.Hairline,
            BorderThickness = new Thickness(1), FontSize = 13, MaxLength = 128 };
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, label);
        return box;
    }

    void AddExportSettings(StackPanel page)
    {
        var reset = DS.PillButton(Text("重置编辑窗口、面板和当前时间线布局", "Reset window, panels and current timeline layout"), () =>
        {
            SettingsStore.SaveWorkspace(null, null, null, null);
            SettingsStore.Placement = null;
            resetWorkspace?.Invoke();
        }, "refresh", id: "settings.workspace.reset");
        var clearStyle = DS.PillButton(Text("重置贴图、叠加视频和运镜的创建偏好", "Reset new sticker, video and motion styles"),
            () => SettingsStore.Creation = new(), "refresh", id: "settings.creation.reset");
        page.Children.Add(DS.Section(Text("编辑偏好", "Editing preferences"), [reset, clearStyle]));
        var defaults = SettingsStore.DefaultVideo;
        void Save(VideoOutput choice) { SettingsStore.DefaultVideo = choice; Render(); }
        var sound = DS.PillButton(Text("试听提示音", "Preview completion sound"), SettingsStore.PlayCompletionSound,
            "play", id: "settings.export.preview");
        sound.IsEnabled = SettingsStore.ExportSound;
        page.Children.Add(DS.Section(Text("导出", "Export"), [
            FolderRow(Text("导出到", "Export to"), SettingsStore.ExportFolder, p => { SettingsStore.ExportFolder = p; Render(); }),
            DS.Text(Text("默认分辨率", "Default resolution"), 12, DS.SecondaryText),
            DS.Segmented([(0, Text("原始", "Source"), (string?)null), (720, "720p", null), (1080, "1080p", null),
                (1440, "1440p", null), (2160, "4K", null)], defaults.Height, v => Save(defaults with { Height = v }), true),
            DS.Segmented([(30, "30 FPS", (string?)null), (60, "60 FPS", null)], defaults.Fps,
                v => Save(defaults with { Fps = v }), true),
            DS.ToggleRow(Text("MP4 合并相同帧（VFR）", "Merge identical MP4 frames (VFR)"), defaults.Variable,
                v => Save(defaults with { Variable = v })),
            DS.Segmented([(false, "H.264", (string?)null), (true, "HEVC", null)], defaults.Hevc,
                v => Save(defaults with { Hevc = v }), true),
            DS.Segmented([(0, Text("体积优先", "Compact"), (string?)null), (1, Text("高质量", "High"), null),
                (2, Text("极致", "Maximum"), null)], defaults.Quality, v => Save(defaults with { Quality = v }), true),
            DS.ToggleRow(Text("优先使用硬件编码", "Prefer hardware encoding"), SettingsStore.HardwareExport,
                v => SettingsStore.HardwareExport = v),
            DS.ToggleRow(Text("新录制的麦克风响度自适应", "Normalize new microphone recordings"),
                SettingsStore.NormalizeRecordings, v => SettingsStore.NormalizeRecordings = v),
            DS.ToggleRow(Text("导出完成时播放提示音", "Play sound when export finishes"), SettingsStore.ExportSound,
                v => { SettingsStore.ExportSound = v; sound.IsEnabled = v; }),
            sound
        ]));
        page.Children.Add(DS.InfoNote("info", Text("新项目使用这里的默认值。导出面板中的分辨率、帧率、编码和画质随各自的项目保存。",
            "New projects use these defaults. Resolution, frame rate, codec and quality in the export panel are saved with each project.")));
    }

    void ShortcutSettings(StackPanel page)
    {
        var keys = new ContentControl { Content = Editor.ShortcutList(), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        string hint = Text("按操作名称或组合键搜索", "Search by action or key combination");
        var search = Field(hint, "settings.shortcut.filter");
        search.TextChanged += (_, _) => keys.Content = Editor.ShortcutList(search.Text.Trim());
        page.Children.Add(DS.Section(hint, [search, keys]));
    }

    void PermissionSettings(StackPanel page)
    {
        void Open(string item)
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:" + item) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                MessageBox.Show(this, Text("无法打开 Windows 设置，请从开始菜单打开。", "Open Windows Settings from the Start menu."),
                    "FoxRec", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        page.Children.Add(DS.Section(Text("麦克风与摄像头", "Microphone & camera"), [
            DS.InfoNote("shield", Text("开启设备访问权限，并允许桌面应用访问。你可以在录制栏中单独打开或关闭每一路。",
                "Enable device access and allow desktop apps to use the device. Each input can be switched on or off in the recorder.")),
            DS.PillButton(Text("麦克风隐私设置", "Microphone privacy"), () => Open("privacy-microphone"), "microphone", id: "settings.privacy.mic"),
            DS.PillButton(Text("摄像头隐私设置", "Camera privacy"), () => Open("privacy-webcam"), "camera", id: "settings.privacy.camera"),
            DS.PillButton(Text("系统声音与输入设备", "Sound and input devices"), () => Open("sound"), "speaker", id: "settings.privacy.sound")
        ]));
        page.Children.Add(DS.Section(Text("屏幕录制", "Screen recording"), [
            DS.InfoNote("display", Text("窗口模式只录制所选窗口。显示器和区域模式会包含范围内的通知及其他可见窗口。受保护的内容可能显示为黑色。",
                "Window capture is limited to the chosen window. Monitor and area capture include notifications and other visible windows in the recorded area. Protected content may appear black.")),
            DS.PillButton(Text("打开显示设置", "Display settings"), () => Open("display"), "display", id: "settings.privacy.display")
        ]));
    }
}
