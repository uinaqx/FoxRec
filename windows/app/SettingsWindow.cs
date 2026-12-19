using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed class AppSettingsData
{
    public string? ProjectsFolder { get; set; }
    public string? ExportFolder { get; set; }
    public bool DarkStage { get; set; }
    public int PreviewHeight { get; set; } = 360;
    public bool TimelineSnap { get; set; } = true;
    public int DefaultFps { get; set; } = 30;
    public bool DefaultSystemAudio { get; set; } = true;
    public bool DefaultMicrophone { get; set; }
    public bool DefaultCamera { get; set; }
    public bool ManualMotionMode { get; set; }
    public string ManualFocusHotkey { get; set; } = "Up";
    public double ManualFocusZoom { get; set; } = 1.6;
}

internal static class SettingsStore
{
    static readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "settings.json");
    static readonly string legacyFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DogSC", "settings.json");
    static AppSettingsData data = Load();
    static AppSettingsData Load()
    {
        try
        {
            string src = File.Exists(file) ? file : legacyFile;
            if (File.Exists(src))
                return JsonSerializer.Deserialize<AppSettingsData>(File.ReadAllText(src)) ?? new();
        }
        catch { }
        return new();
    }
    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
    public static string ProjectsFolder
    {
        get => !string.IsNullOrWhiteSpace(data.ProjectsFolder) ? data.ProjectsFolder! : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "FoxRec");
        set { data.ProjectsFolder = value; Save(); }
    }
    public static string ExportFolder
    {
        get => !string.IsNullOrWhiteSpace(data.ExportFolder) ? data.ExportFolder! : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        set { data.ExportFolder = value; Save(); }
    }
    public static bool DarkStage { get => data.DarkStage; set { data.DarkStage = value; Save(); } }
    public static int PreviewHeight { get => data.PreviewHeight is 360 or 720 ? data.PreviewHeight : 360; set { data.PreviewHeight = value; Save(); } }
    public static bool TimelineSnap { get => data.TimelineSnap; set { data.TimelineSnap = value; Save(); } }
    public static int DefaultFps { get => data.DefaultFps == 60 ? 60 : 30; set { data.DefaultFps = value; Save(); } }
    public static int DefaultInputMask
    {
        get => (data.DefaultSystemAudio ? 1 : 0) | (data.DefaultMicrophone ? 2 : 0) | (data.DefaultCamera ? 4 : 0);
        set { data.DefaultSystemAudio = (value & 1) != 0; data.DefaultMicrophone = (value & 2) != 0; data.DefaultCamera = (value & 4) != 0; Save(); }
    }
    public static bool ManualMotionMode { get => data.ManualMotionMode; set { data.ManualMotionMode = value; Save(); } }
    public static string ManualFocusHotkey
    {
        get => string.IsNullOrWhiteSpace(data.ManualFocusHotkey) ? "Up" : data.ManualFocusHotkey;
        set { data.ManualFocusHotkey = value; Save(); }
    }
    public static double ManualFocusZoom
    {
        get => Math.Clamp(data.ManualFocusZoom is >= 1.15 and <= 4.0 ? data.ManualFocusZoom : 1.6, 1.15, 4.0);
        set { data.ManualFocusZoom = Math.Clamp(value, 1.15, 4.0); Save(); }
    }
    public static (uint Mod, uint Vk, string Label) ManualFocusHotkeySpec() => ManualFocusHotkey switch
    {
        "F8" => (0u, 0x77u, "F8"),
        "F9" => (0u, 0x78u, "F9"),
        "Alt+Up" => (1u, 0x26u, "Alt+↑"),
        "Ctrl+Alt+Z" => (3u, 0x5Au, "Ctrl+Alt+Z"),
        _ => (0u, 0x26u, "↑")
    };
}

internal sealed class SettingsWindow : Window
{
    readonly Action onChanged;
    readonly Action onNewRecording;
    readonly StackPanel navBar = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Border pageCard = new()
    {
        Background = DS.PanelSurface, CornerRadius = new CornerRadius(20),
        BorderBrush = DS.Hairline, BorderThickness = new Thickness(0.75),
        Padding = new Thickness(18, 16, 18, 16), Effect = DS.SoftShadow(16, 4, .08)
    };
    string section = "general";

    public SettingsWindow(Window? owner, Action onChanged, Action onNewRecording)
    {
        this.onChanged = onChanged; this.onNewRecording = onNewRecording;
        Title = Text("设置", "Settings") + " · FoxRec";
        Owner = owner; WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        Width = 540; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        Background = SwiftViews.ColorBrush("#ECEDEF"); FontFamily = App.InterfaceFont;

        var outer = new StackPanel { Margin = new Thickness(24, 20, 24, 24) };
        var navShell = new Border
        {
            Background = DS.PanelSurface, CornerRadius = new CornerRadius(26),
            Padding = new Thickness(5), HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 16), BorderBrush = DS.Hairline, BorderThickness = new Thickness(0.75),
            Effect = DS.SoftShadow(12, 3, .08), Child = navBar
        };
        outer.Children.Add(navShell);
        outer.Children.Add(pageCard);
        Content = outer;
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        Render();
    }

    void Render()
    {
        navBar.Children.Clear();
        (string Key, string Label, string Icon)[] tabs =
        [
            ("general", Text("通用", "General"), "settings"),
            ("editor", Text("编辑器", "Editor"), "sliders"),
            ("recording", Text("录制", "Recording"), "record"),
            ("about", Text("关于", "About"), "info")
        ];
        foreach (var t in tabs)
        {
            bool active = section == t.Key;
            var fg = active ? DS.OnAccent : DS.SecondaryText;
            var inner = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            inner.Children.Add(SwiftViews.Shared.Icon(t.Icon, 16, fg));
            if (active)
            {
                var lbl = DS.Text(t.Label, 13, fg, FontWeights.SemiBold);
                lbl.Margin = new Thickness(7, 0, 0, 0);
                inner.Children.Add(lbl);
            }
            var pill = new Border
            {
                Background = active ? DS.Accent : Brushes.Transparent,
                CornerRadius = new CornerRadius(20), Height = 40, MinWidth = 40,
                Padding = active ? new Thickness(14, 0, 16, 0) : new Thickness(0), Child = inner
            };
            var btn = SwiftViews.Hit(t.Label, "settings.section." + t.Key, pill, _ => { section = t.Key; Render(); });
            btn.Margin = new Thickness(1, 0, 1, 0);
            navBar.Children.Add(btn);
        }

        var page = new StackPanel();
        if (section == "general")
        {
            page.Children.Add(DS.Section(Text("语言", "Language"), [
                DS.Segmented([(false, "简体中文", (string?)null), (true, "English", (string?)null)],
                    English, en => { if (en != English) { Toggle(); onChanged(); Title = Text("设置", "Settings") + " · FoxRec"; Render(); } }, insideTile: true)
            ]));
            page.Children.Add(DS.Section(Text("文件位置", "Folders"), [
                FolderRow(Text("项目目录", "Projects folder"), SettingsStore.ProjectsFolder, p => { SettingsStore.ProjectsFolder = p; Render(); }),
                FolderRow(Text("默认导出目录", "Export folder"), SettingsStore.ExportFolder, p => { SettingsStore.ExportFolder = p; Render(); })
            ]));
            page.Children.Add(DS.PillButton(Text("新录制", "New recording"), () => { Close(); onNewRecording(); }, icon: "record"));
        }
        else if (section == "editor")
        {
            page.Children.Add(DS.Section(Text("工作区外观", "Stage appearance"), [
                DS.Segmented([(false, Text("浅色画布", "Light stage"), "sun"), (true, Text("深色画布", "Dark stage"), "moon")],
                    SettingsStore.DarkStage, v => { SettingsStore.DarkStage = v; onChanged(); Render(); }, insideTile: true)
            ]));
            page.Children.Add(DS.Section(Text("预览画质", "Preview quality"), [
                DS.Segmented([(360, Text("流畅 (360p)", "Fast (360p)"), (string?)null), (720, Text("高清 (720p)", "Sharp (720p)"), (string?)null)],
                    SettingsStore.PreviewHeight, v => { SettingsStore.PreviewHeight = v; onChanged(); Render(); }, insideTile: true)
            ]));
            page.Children.Add(DS.Section(Text("时间线", "Timeline"), [
                DS.ToggleRow(Text("默认开启磁吸对齐", "Enable timeline snapping"), SettingsStore.TimelineSnap, v => { SettingsStore.TimelineSnap = v; onChanged(); })
            ]));
        }
        else if (section == "recording")
        {
            int mask = SettingsStore.DefaultInputMask;
            void SetBit(int bit, bool on)
            {
                int cur = SettingsStore.DefaultInputMask;
                SettingsStore.DefaultInputMask = on ? cur | bit : cur & ~bit;
                onChanged();
            }
            page.Children.Add(DS.Section(Text("默认帧率", "Default frame rate"), [
                DS.Segmented([(30, "30 FPS", (string?)null), (60, "60 FPS", (string?)null)],
                    SettingsStore.DefaultFps, v => { SettingsStore.DefaultFps = v; onChanged(); Render(); }, insideTile: true)
            ]));
            page.Children.Add(DS.Section(Text("默认采集输入", "Default capture inputs"), [
                DS.ToggleRow(Text("录制系统声音", "System audio"), (mask & 1) != 0, v => SetBit(1, v)),
                DS.ToggleRow(Text("录制麦克风", "Microphone"), (mask & 2) != 0, v => SetBit(2, v)),
                DS.ToggleRow(Text("录制摄像头", "Camera"), (mask & 4) != 0, v => SetBit(4, v))
            ]));
            var motionItems = new System.Collections.Generic.List<UIElement>
            {
                DS.Segmented([(false, Text("自动运镜", "Auto"), (string?)null), (true, Text("手动模式", "Manual"), (string?)null)],
                    SettingsStore.ManualMotionMode, v => { SettingsStore.ManualMotionMode = v; onChanged(); Render(); }, insideTile: true)
            };
            if (SettingsStore.ManualMotionMode)
            {
                var spec = SettingsStore.ManualFocusHotkeySpec();
                motionItems.Add(DS.Segmented<string>(
                    [("Up", "↑", null), ("F8", "F8", null), ("F9", "F9", null), ("Alt+Up", "Alt+↑", null), ("Ctrl+Alt+Z", "Ctrl+Alt+Z", null)],
                    SettingsStore.ManualFocusHotkey, v => { SettingsStore.ManualFocusHotkey = v; onChanged(); Render(); }, insideTile: true));
                motionItems.Add(DS.BarSlider(Text("默认聚焦倍率", "Default focus zoom"), SettingsStore.ManualFocusZoom, 1.2, 3.0, 0.05,
                    v => v.ToString("0.##") + "×", v => SettingsStore.ManualFocusZoom = v));
                motionItems.Add(DS.InfoNote("target", Text($"手动模式下不自动缩放；录制时按 {spec.Label} 开启聚焦跟踪鼠标，再按一次取消聚焦。",
                    $"No auto-zoom in manual mode; press {spec.Label} during recording to toggle cursor-follow focus.")));
            }
            page.Children.Add(DS.Section(Text("运镜录制模式", "Motion capture mode"), motionItems.ToArray()));
            page.Children.Add(DS.InfoNote("bookmark", Text("录制期间按 Ctrl+Alt+M 可随时添加时间标记，不会录入画面。", "Press Ctrl+Alt+M during recording to drop a timestamp marker.")));
        }
        else
        {
            var hero = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 12) };
            hero.Children.Add(new Image { Source = Owner?.Icon, Width = 58, Height = 58, Margin = new Thickness(0, 0, 0, 10) });
            var name = DS.Text("FoxRec", 17, DS.PrimaryText, FontWeights.SemiBold); name.HorizontalAlignment = HorizontalAlignment.Center;
            var ver = DS.Text(Text("Windows 11 x64 录屏与运镜剪辑 · 改造自 DogSC", "Windows 11 x64 Screen Recorder & Motion Editor · Adapted from DogSC"), 11.5, DS.SecondaryText); ver.HorizontalAlignment = HorizontalAlignment.Center; ver.Margin = new Thickness(0, 3, 0, 0);
            hero.Children.Add(name); hero.Children.Add(ver);
            page.Children.Add(hero);
            page.Children.Add(DS.InfoNote("info", Text("桌面采集采用 Windows Graphics Capture / D3D11 与 WASAPI，合成渲染与导出由 SkiaSharp 与 FFmpeg 驱动。", "Captured via Windows Graphics Capture / D3D11 & WASAPI; compositing and export powered by SkiaSharp & FFmpeg.")));
            page.Children.Add(DS.InfoNote("sparkle", Text("基于 神烦老狗 原作 DogSC (laogou717/dogsc, MIT) 进行 Windows 11 深度适配与增强 · 仓库：github.com/uinaqx/FoxRec", "Adapted and enhanced for Windows 11 from DogSC by laogou717 (MIT License) · Repository: github.com/uinaqx/FoxRec")));
        }
        pageCard.Child = page;
    }

    FrameworkElement FolderRow(string title, string current, Action<string> pick)
    {
        var row = new DockPanel();
        var btn = DS.PillButton(Text("更改…", "Change…"), () =>
        {
            var dlg = new OpenFolderDialog { InitialDirectory = Directory.Exists(current) ? current : null };
            if (dlg.ShowDialog(this) == true) pick(dlg.FolderName);
        });
        DockPanel.SetDock(btn, Dock.Right);
        row.Children.Add(btn);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 10, 0) };
        var t = DS.Text(title, 12.5, DS.PrimaryText, FontWeights.Medium); t.HorizontalAlignment = HorizontalAlignment.Left;
        info.Children.Add(t);
        var p = DS.Text(current, 11, DS.TertiaryText); p.HorizontalAlignment = HorizontalAlignment.Left; p.TextTrimming = TextTrimming.CharacterEllipsis; p.MaxWidth = 310;
        info.Children.Add(p);
        row.Children.Add(info);
        return row;
    }
}
