using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed partial class AppSettingsData
{
    public string? ProjectsFolder { get; set; }
    public string? LibraryFolder { get; set; }
    public string? ExportFolder { get; set; }
    public string Appearance { get; set; } = "system";
    public bool MediaList { get; set; }
    public double? LibraryWidth { get; set; }
    public double? InspectorWidth { get; set; }
    public double? TimelineHeight { get; set; }
    public bool? LibraryVisible { get; set; }
    public string? RecordingPreset { get; set; }
    public bool RecorderTourSeen { get; set; }
    public bool EditorTourSeen { get; set; }
    public int MediaSize { get; set; } = 108;
    public bool DarkStage { get; set; }
    public bool FloatingTransport { get; set; }
    public int PreviewHeight { get; set; } = Environment.ProcessorCount >= 4 && GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >= 6L * 1024 * 1024 * 1024 ? -1 : 360;
    public int PreviewFps { get; set; }
    public bool PauseOnSwitch { get; set; } = true;
    public bool TimelineSnap { get; set; }
    public bool TimelineSkimming { get; set; }
    public bool ShowSoundLanes { get; set; }
    public bool WaveformClips { get; set; }
    public CameraProfile? Studio { get; set; }
    public bool ShowCameraPreview { get; set; } = true;
    public string CameraShape { get; set; } = "circle";
    public bool HideDesktopIcons { get; set; }
    public bool HideTaskbar { get; set; }
    public bool WindowAudioOnly { get; set; }
    public bool Countdown { get; set; }
    public bool EditImmediately { get; set; }
    public bool CaptureHevc { get; set; }
    public bool CompactWindow { get; set; }
    public bool CompatibilityCapture { get; set; }
    public bool SourceTiming { get; set; } = true;
    public bool HalfCapture { get; set; }
    public bool GpuCaptureColor { get; set; } = true;
    public string RenderDevice { get; set; } = "";
    public string MicDevice { get; set; } = "";
    public string CameraDevice { get; set; } = "";
    public bool HardwareExport { get; set; } = true;
    public bool ExportHevc { get; set; }
    public int ExportQuality { get; set; } = 1;
    public int ExportHeight { get; set; }
    public int ExportFps { get; set; } = 60;
    public bool ExportVariable { get; set; }
    public bool ExportSound { get; set; } = true;
    public bool NormalizeRecordings { get; set; } = true;
    public int DefaultFps { get; set; } = 60;
    public bool DefaultSystemAudio { get; set; } = true;
    public bool DefaultMicrophone { get; set; }
    public bool DefaultCamera { get; set; }
    public bool ManualMotionMode { get; set; }
    public string ManualFocusHotkey { get; set; } = "Up";
    public double ManualFocusZoom { get; set; } = 1.6;
}

internal static partial class SettingsStore
{
    static readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "settings.json");
    static readonly string legacyFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DogSC", "settings.json");
    internal static string ReadPreference(string path, string fallback)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : fallback; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return fallback; }
    }
    internal static void WritePreference(string path, string value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Project.SaveJson(path, value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.LogCrash("Preferences", e); }
    }
    static AppSettingsData data = Load();
    // The WPF checks exercise the same controls without writing a user's preferences.
    internal static bool TestProfile { get; set; }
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
        if (TestProfile) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            Project.SaveJson(file, JsonSerializer.Serialize(data, Project.Json));
        }
        catch { }
    }
    internal static (double? Library, double? Inspector, double? Timeline, bool? Visible) Workspace =>
        (data.LibraryWidth, data.InspectorWidth, data.TimelineHeight, data.LibraryVisible);

    internal static void SaveWorkspace(double? library, double? inspector, double? timeline, bool? visible)
    {
        if (Workspace == (library, inspector, timeline, visible)) return;
        data.LibraryWidth = library;
        data.InspectorWidth = inspector;
        data.TimelineHeight = timeline;
        data.LibraryVisible = visible;
        Save();
    }

    internal static bool TourSeen(bool recorder) => recorder ? data.RecorderTourSeen : data.EditorTourSeen;
    internal static void FinishTour(bool recorder)
    {
        if (TourSeen(recorder)) return;
        if (recorder) data.RecorderTourSeen = true; else data.EditorTourSeen = true;
        Save();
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
    public static string LibraryFolder
    {
        get => !string.IsNullOrWhiteSpace(data.LibraryFolder) ? data.LibraryFolder! :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "Library");
        set { data.LibraryFolder = value; Save(); }
    }
    public static VideoOutput DefaultVideo
    {
        get => new VideoOutput(data.ExportHeight, data.ExportFps, data.ExportHevc, data.ExportQuality, data.ExportVariable).Valid();
        set
        {
            var choice = value.Valid();
            data.ExportVariable = choice.Variable;
            (data.ExportHeight, data.ExportFps, data.ExportHevc, data.ExportQuality) =
                (choice.Height, choice.Fps, choice.Hevc, choice.Quality);
            Save();
        }
    }
    public static bool NormalizeRecordings { get => data.NormalizeRecordings; set { data.NormalizeRecordings = value; Save(); } }
    public static bool ExportSound { get => data.ExportSound; set { data.ExportSound = value; Save(); } }
    internal static void PlayCompletionSound()
    {
        if (!ExportSound) return;
        try { System.Media.SystemSounds.Asterisk.Play(); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
    public static string Appearance { get => data.Appearance is "dark" or "light" ? data.Appearance : "system"; set { data.Appearance = value; Save(); } }
    public static bool MediaList { get => data.MediaList; set { if (data.MediaList != value) { data.MediaList = value; Save(); } } }
    public static int MediaSize { get => Math.Clamp(data.MediaSize, 70, 160); set { if (data.MediaSize != value) { data.MediaSize = Math.Clamp(value, 70, 160); Save(); } } }
    public static bool DarkStage { get => data.DarkStage; set { data.DarkStage = value; Save(); } }
    public static bool FloatingTransport { get => data.FloatingTransport; set { data.FloatingTransport = value; Save(); } }
    public static int PreviewHeight { get => data.PreviewHeight is -1 or 0 or 360 or 720 ? data.PreviewHeight : 360; set { data.PreviewHeight = value; Save(); } }
    public static int PreviewFps { get => data.PreviewFps is 30 or 60 ? data.PreviewFps : 0; set { data.PreviewFps = value; Save(); } }
    public static bool PauseOnSwitch { get => data.PauseOnSwitch; set { data.PauseOnSwitch = value; Save(); } }
    public static bool TimelineSnap { get => data.TimelineSnap; set { data.TimelineSnap = value; Save(); } }
    public static bool TimelineSkimming { get => data.TimelineSkimming; set { data.TimelineSkimming = value; Save(); } }
    public static bool ShowSoundLanes { get => data.ShowSoundLanes; set { data.ShowSoundLanes = value; Save(); } }
    public static bool WaveformClips { get => data.WaveformClips; set { data.WaveformClips = value; Save(); } }
    public static CameraProfile Studio { get => data.Studio?.Valid() ?? new(); set { data.Studio = value.Valid(); Save(); } }
    public static bool ShowCameraPreview { get => data.ShowCameraPreview; set { data.ShowCameraPreview = value; Save(); } }
    public static string CameraShape { get => data.CameraShape is "roundedSquare" or "sourceAspect" ? data.CameraShape : "circle"; set { data.CameraShape = value; Save(); } }
    public static bool HideDesktopIcons { get => data.HideDesktopIcons; set { data.HideDesktopIcons = value; Save(); } }
    public static bool HideTaskbar { get => data.HideTaskbar; set { data.HideTaskbar = value; Save(); } }
    public static bool WindowAudioOnly { get => data.WindowAudioOnly; set { data.WindowAudioOnly = value; Save(); } }
    public static bool EditImmediately { get => data.EditImmediately; set { data.EditImmediately = value; Save(); } }
    public static bool Countdown { get => data.Countdown; set { data.Countdown = value; Save(); } }
    public static bool CaptureHevc { get => data.CaptureHevc; set { data.CaptureHevc = value; Save(); } }
    public static bool CompatibilityCapture { get => data.CompatibilityCapture; set { data.CompatibilityCapture = value; Save(); } }
    public static bool SourceTiming { get => data.SourceTiming; set { data.SourceTiming = value; Save(); } }
    public static bool HalfCapture { get => data.HalfCapture; set { data.HalfCapture = value; Save(); } }
    public static bool GpuCaptureColor { get => data.GpuCaptureColor; set { data.GpuCaptureColor = value; Save(); } }
    public static bool CompactWindow { get => data.CompactWindow; set { data.CompactWindow = value; Save(); } }
    internal static string? RecordingPreset { get => data.RecordingPreset; set { data.RecordingPreset = value; Save(); } }
    public static bool HardwareExport { get => data.HardwareExport; set { data.HardwareExport = value; Save(); } }
    public static string Device(int bit) => (bit switch { 1 => data.RenderDevice, 2 => data.MicDevice, _ => data.CameraDevice }) ?? "";
    public static void SetDevice(int bit, string id)
    {
        if (bit == 1) data.RenderDevice = id;
        else if (bit == 2) data.MicDevice = id;
        else data.CameraDevice = id;
        Save();
    }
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

internal sealed partial class SettingsWindow : Window
{
    readonly Action onChanged;
    readonly Action onNewRecording;
    readonly StackPanel navBar = new() { Margin = new Thickness(10, 32, 10, 12) };
    readonly Border pageCard = new() { Padding = new Thickness(34, 28, 34, 30) };
    readonly DockPanel rail = new() { Background = Appearance.Ground };
    readonly Action? resetWorkspace;
    readonly ScrollViewer railScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly ScrollViewer viewport = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly System.Collections.Generic.Dictionary<string, double> offsets = new();
    string section = "general";
    Border? selection;

    public SettingsWindow(Window? owner, Action onChanged, Action onNewRecording, Action? resetWorkspace = null)
    {
        this.onChanged = onChanged; this.onNewRecording = onNewRecording;
        Title = Text("设置", "Settings") + " · FoxRec";
        Owner = owner;
        // The recorder sits at the bottom of the screen. Center on its monitor,
        // not over that strip, and keep Settings reachable through Alt+Tab.
        bool fromRecorder = owner is RecorderIsland;
        WindowStartupLocation = owner == null || fromRecorder ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        this.resetWorkspace = resetWorkspace;
        // DogSC uses a 820 × 560 content area and a 200-point navigation rail.
        // Leave room for the native Windows title bar and per-monitor scaling.
        var work = SystemParameters.WorkArea;
        Width = Math.Min(836, Math.Max(540, work.Width - 16));
        Height = Math.Min(600, Math.Max(320, work.Height - 16));
        MinWidth = Math.Min(660, Width); MinHeight = Math.Min(395, Height);
        ShowInTaskbar = fromRecorder || owner == null; Background = DS.PanelSurface; FontFamily = App.InterfaceFont;
        Icon = owner?.Icon ?? System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Icon.png"));
        var outer = new DockPanel();
        railScroll.Content = navBar;
        rail.Width = Width >= 760 ? 200 : 164;
        DockPanel.SetDock(rail, Dock.Left);
        outer.Children.Add(rail);
        var divider = new Border { Width = 1, Background = DS.Hairline };
        DockPanel.SetDock(divider, Dock.Left);
        outer.Children.Add(divider);
        viewport.Content = pageCard;
        outer.Children.Add(viewport);
        Content = outer;
        SizeChanged += (_, _) =>
        {
            rail.Width = ActualWidth >= 760 ? 200 : 164;
            pageCard.Padding = ActualWidth >= 760 ? new Thickness(34, 28, 34, 30) : new Thickness(16, 18, 16, 22);
        };
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };
        Render();
    }

    void Render()
    {
        rail.Children.Clear(); navBar.Children.Clear();
        (string Key, string Label, string Icon, string Lead)[] tabs =
        [
            ("general", Text("通用", "General"), "settings", Text("语言、外观和文件位置", "Language, appearance and file locations")),
            ("editor", Text("编辑与导出", "Editing & export"), "layout", Text("预览、时间线和新工程的导出设置", "Preview, timeline and export defaults for new projects")),
            ("recording", Text("录制", "Recording"), "record", Text("新录制默认使用的画面、声音和设备", "Capture, audio and device defaults for your next take")),
            ("ai", "AI", "sparkle", Text("本机剪辑助手与外部程序", "Local editing and external assistants")),
            ("shortcuts", Text("快捷键", "Shortcuts"), "list", Text("查找录制和编辑操作", "Find recording and editing commands")),
            ("permissions", Text("权限", "Permissions"), "shield", Text("管理 Windows 对设备和录制的访问权限", "Manage Windows device and capture access")),
            ("about", Text("关于 FoxRec", "About FoxRec"), "info", "")
        ];
        var page = new StackPanel();
        foreach (var t in tabs)
        {
            bool active = section == t.Key;
            var fg = active ? DS.PrimaryText : DS.SecondaryText;
            var inner = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var icon = SwiftViews.Shared.Icon(t.Icon, 16, active ? DS.Highlight : fg);
            DockPanel.SetDock(icon, Dock.Left); inner.Children.Add(icon);
            var text = DS.Text(t.Label, 13, fg, active ? FontWeights.SemiBold : FontWeights.Medium);
            text.Margin = new Thickness(10, 0, 0, 0); text.TextTrimming = TextTrimming.CharacterEllipsis;
            inner.Children.Add(text);
            var row = new Border { Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(9), Height = 38, Padding = new Thickness(12, 0, 8, 0), Child = inner };
            var surface = new Grid();
            if (active)
            {
                selection = new Border { Background = DS.ControlWell, CornerRadius = new CornerRadius(9), IsHitTestVisible = false };
                surface.Children.Add(selection);
            }
            surface.Children.Add(row);
            var btn = SwiftViews.Hit(t.Label, "settings.section." + t.Key, surface, _ =>
            {
                if (section == t.Key) return;
                double? previous = selection is { IsLoaded: true } selected ? selected.TranslatePoint(default, rail).Y : null;
                int direction = Array.FindIndex(tabs, x => x.Key == t.Key) - Array.FindIndex(tabs, x => x.Key == section);
                offsets[section] = viewport.VerticalOffset;
                section = t.Key;
                Render();
                viewport.ScrollToVerticalOffset(offsets.TryGetValue(section, out double y) ? y : 0);
                rail.UpdateLayout();
                if (selection != null)
                {
                    if (previous is double old) SurfaceMotion.Indicator(selection, old - selection.TranslatePoint(default, rail).Y);
                    if (selection.Parent is Grid { Parent: Button button }) button.Focus();
                }
                if (pageCard.Child is FrameworkElement content) SurfaceMotion.Reveal(content, direction);
            });
            btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            btn.Margin = new Thickness(0, 0, 0, 2);
            if (!active)
            {
                btn.MouseEnter += (_, _) => row.Background = DS.HoverWash;
                btn.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            }
            if (t.Key == "about")
            {
                DockPanel.SetDock(btn, Dock.Bottom);
                btn.Margin = new Thickness(10, 0, 10, 12);
                rail.Children.Add(btn);
            }
            else navBar.Children.Add(btn);
            if (!active || t.Lead.Length == 0) continue;
            page.Children.Add(DS.Text(t.Label, 22, DS.PrimaryText, FontWeights.SemiBold));
            var lead = DS.Text(t.Lead, 13, DS.SecondaryText);
            lead.TextWrapping = TextWrapping.Wrap; lead.Margin = new Thickness(0, 4, 0, 22);
            page.Children.Add(lead);
        }
        rail.Children.Add(railScroll);
        if (section == "general")
        {
            page.Children.Add(DS.Section(Text("语言", "Language"), [
                DS.Segmented([(false, "简体中文", (string?)null), (true, "English", (string?)null)],
                    English, en => { if (en != English) { Toggle(); onChanged(); Title = Text("设置", "Settings") + " · FoxRec"; Render(); } }, insideTile: true)
            ]));
            page.Children.Add(DS.Section(Text("外观", "Appearance"), [
                DS.Segmented([("system", Text("跟随系统", "System"), (string?)null), ("light", Text("浅色", "Light"), (string?)null), ("dark", Text("深色", "Dark"), (string?)null)],
                    SettingsStore.Appearance, mode => { SettingsStore.Appearance = mode; Appearance.Apply(mode); onChanged(); Render(); }, insideTile: true)
            ]));
            page.Children.Add(DS.Section(Text("文件位置", "Folders"), [
                FolderRow(Text("项目目录", "Projects folder"), SettingsStore.ProjectsFolder, p => { SettingsStore.ProjectsFolder = p; Render(); }),
                FolderRow(Text("素材库", "Media library"), SettingsStore.LibraryFolder, p => { SettingsStore.LibraryFolder = p; onChanged(); Render(); }),
                DS.Text(Text("更换目录不会移动已有文件。", "Changing a folder leaves existing files in place."), 11.5, DS.TertiaryText)
            ]));
            page.Children.Add(DS.PillButton(Text("新录制", "New recording"), () => { Close(); onNewRecording(); }, icon: "record"));
        }
        else if (section == "editor")
        {
            page.Children.Add(DS.Section(Text("工作区外观", "Stage appearance"), [
                DS.Segmented([(false, Text("浅色画布", "Light stage"), "sun"), (true, Text("深色画布", "Dark stage"), "moon")],
                    SettingsStore.DarkStage, v => { SettingsStore.DarkStage = v; onChanged(); Render(); }, insideTile: true),
                DS.Segmented([(true, Text("悬浮播放栏", "Floating bar"), "box"), (false, Text("宽播放栏", "Wide bar"), "layout")],
                    SettingsStore.FloatingTransport, v => { SettingsStore.FloatingTransport = v; onChanged(); Render(); }, insideTile: true)
            ]));
            page.Children.Add(DS.Section(Text("预览画质", "Preview quality"), [
                DS.Segmented([(-1, Text("适屏", "Fit view"), (string?)null), (360, "360p", null), (720, "720p", null),
                    (0, Text("原画", "Full"), null)],
                    SettingsStore.PreviewHeight, v => { SettingsStore.PreviewHeight = v; onChanged(); Render(); }, insideTile: true),
                DS.Segmented([(0, Text("自动帧率", "Auto FPS"), (string?)null), (30, "30 FPS", (string?)null), (60, "60 FPS", (string?)null)],
                    SettingsStore.PreviewFps, v => { SettingsStore.PreviewFps = v; onChanged(); Render(); }, insideTile: true),
                DS.ToggleRow(Text("切到其他应用时暂停预览", "Pause preview when switching apps"),
                    SettingsStore.PauseOnSwitch, v => SettingsStore.PauseOnSwitch = v),
                DS.InfoNote("info", Text("适屏模式按窗口大小和屏幕缩放比例播放，暂停后恢复原画。自动帧率会在四核及以上设备上用 60 FPS 预览高帧率素材。导出设置独立。", "Fit view adapts playback to the window and DPI, returning to full resolution on pause. Auto uses 60 FPS for high-rate media on four or more logical processors. Exports are independent."))
            ]));
            page.Children.Add(DS.Section(Text("时间线", "Timeline"), [
                DS.ToggleRow(Text("主轨波形包含独立音轨", "Include audio lanes in primary waveform"),
                    SettingsStore.ShowSoundLanes, v => { SettingsStore.ShowSoundLanes = v; onChanged(); }),
                DS.ToggleRow(Text("默认开启磁吸对齐", "Enable timeline snapping"), SettingsStore.TimelineSnap, v => { SettingsStore.TimelineSnap = v; onChanged(); })
            ]));
            AddExportSettings(page);
        }
        else if (section == "ai") AssistantSettings(page);
        else if (section == "shortcuts") ShortcutSettings(page);
        else if (section == "permissions") PermissionSettings(page);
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
                    SettingsStore.DefaultFps, v => { SettingsStore.DefaultFps = v; onChanged(); Render(); }, insideTile: true),
                DS.Segmented([(true, Text("跟随源画面", "Source timing"), (string?)null), (false, Text("固定采样", "Fixed sampling"), (string?)null)],
                    SettingsStore.SourceTiming, v => { SettingsStore.SourceTiming = v; Render(); }, insideTile: true),
                DS.InfoNote("info", SettingsStore.SourceTiming
                    ? Text("标准录屏按源时间戳、兼容模式按桌面采样时间合并相同画面。静止时保留少量恢复帧。光标独立采样，导出帧率可另选。仅摄像头和旧系统编码器保持原有时序。",
                        "Merges identical pictures using source timestamps or desktop sample times in compatibility mode. Keeps recovery frames and tracks the pointer separately. Camera-only and legacy system encoders retain their timing.")
                    : Text("按所选帧率采样。画面未更新时沿用上一帧，方便使用只接受固定采样的工作流。",
                        "Samples at the selected rate and reuses the previous picture when there is no update."))
            ]));
            page.Children.Add(DS.Section(Text("录制选项", "Recording options"), [
                DS.Segmented([(false, Text("原尺寸", "Original size"), (string?)null), (true, Text("宽高减半", "Half size"), null)],
                    SettingsStore.HalfCapture, v => SettingsStore.HalfCapture = v, insideTile: true),
                DS.InfoNote("display", Text("半尺寸保留整个选区，宽高各减半并取偶数。4K 屏幕可录为 1080p，减少编码负担。摄像头原始尺寸不变。",
                    "Half size keeps the entire selection, halves each dimension and rounds down to even pixels. Capture 4K as 1080p to reduce encoder load. Camera tracks keep their resolution.")),
                DS.ToggleRow(Text("使用 GPU 转换录制画面颜色", "GPU color conversion for capture"), SettingsStore.GpuCaptureColor,
                    v => SettingsStore.GpuCaptureColor = v),
                DS.InfoNote("info", Text("标准录屏可用 GPU 同时缩放和转换颜色。开录前核对颜色并按实际尺寸测速。GPU 更快且留足编码时间时才启用，持续变慢会切回 CPU。结果见录制详情。",
                    "Standard recording can scale and convert colors on the GPU. FoxRec checks color accuracy and times both paths at recording size. Sustained stalls switch to CPU. See recording details.")),
                DS.ToggleRow(Text("悬浮摄像头预览", "Floating camera preview"), SettingsStore.ShowCameraPreview, v => SettingsStore.ShowCameraPreview = v),
                DS.Segmented(CameraMonitor.Shapes(), SettingsStore.CameraShape, v =>
                { SettingsStore.CameraShape = v; Render(); }, insideTile: true),
                DS.Text(Text("拖动预览可移动，滚轮可缩放。原始摄像头画面保持完整。",
                    "Drag to move or scroll to resize. The full camera source is preserved."), 11.5, DS.SecondaryText),
                DS.ToggleRow(Text("录完直接进入编辑器", "Go straight to editing"), SettingsStore.EditImmediately, v => SettingsStore.EditImmediately = v),
                DS.ToggleRow(Text("开始前倒计时 3 秒", "3-second countdown"), SettingsStore.Countdown, v => SettingsStore.Countdown = v),
                DS.Segmented([(false, "H.264", (string?)null), (true, "HEVC", (string?)null)],
                    SettingsStore.CaptureHevc, v => { SettingsStore.CaptureHevc = v; Render(); }, insideTile: true),
                SettingsStore.CaptureHevc
                    ? DS.ToggleRow(Text("窗口录制节省空间", "Smaller window recordings"), SettingsStore.CompactWindow, v => SettingsStore.CompactWindow = v)
                    : DS.Text(Text("H.264 兼容性更好。HEVC 不可用时会尝试 H.264。", "Falls back to H.264 if HEVC setup fails."), 11, DS.SecondaryText)
            ]));
            page.Children.Add(DS.Section(Text("桌面整理", "Clean desktop"), [
                DS.ToggleRow(Text("录制时隐藏桌面图标", "Hide desktop icons while recording"), SettingsStore.HideDesktopIcons, v => SettingsStore.HideDesktopIcons = v),
                DS.ToggleRow(Text("录制时隐藏任务栏", "Hide taskbars while recording"), SettingsStore.HideTaskbar, v => SettingsStore.HideTaskbar = v),
                DS.InfoNote("display", Text("录制显示器或区域时临时隐藏所有显示器上的相应项目，录制结束后恢复。窗口和纯摄像头录制不受影响。",
                    "Monitor and area recording hide these items on all displays until the recording ends. Window and camera-only capture leave them visible."))
            ]));
            page.Children.Add(DS.Section(Text("显示器和区域采集", "Monitor and region capture"), [
                DS.Segmented([(false, Text("标准", "Standard"), (string?)null), (true, Text("兼容模式", "Compatibility"), (string?)null)],
                    SettingsStore.CompatibilityCapture, v => { SettingsStore.CompatibilityCapture = v; Render(); }, insideTile: true),
                DS.InfoNote("info", SettingsStore.CompatibilityCapture
                    ? Text("用 GDI 录制选定范围的可见桌面并用 CPU 编码。建议使用 30 FPS。窗口模式仍只采集指定窗口。",
                           "Copies the visible desktop in the selected area via GDI. CPU encoding works best at 30 FPS. Single-window capture stays isolated.")
                    : Text("默认使用 Windows Graphics Capture。远程桌面或显卡驱动不支持时，可手动选择兼容模式。",
                           "Uses Windows Graphics Capture. Choose Compatibility for remote desktops or graphics drivers without support."))
            ]));
            page.Children.Add(DS.Section(Text("默认采集输入", "Default capture inputs"), [
                DS.ToggleRow(Text("录制系统声音", "System audio"), (mask & 1) != 0, v => SetBit(1, v)),
                DS.ToggleRow(Text("录窗口或投屏时仅录所选应用的声音", "Window or mirror capture · selected app audio only"),
                    SettingsStore.WindowAudioOnly, v => { SettingsStore.WindowAudioOnly = v; onChanged(); }),
                DS.InfoNote("speaker", CaptureDevices.ApplicationAudioHint),
                DS.ToggleRow(Text("录制麦克风", "Microphone"), (mask & 2) != 0, v => SetBit(2, v)),
                DS.ToggleRow(Text("录制摄像头", "Camera"), (mask & 4) != 0, v => SetBit(4, v))
            ]));
            page.Children.Add(CaptureDevices.Settings());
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
            hero.Children.Add(new Image { Source = Icon, Width = 58, Height = 58, Margin = new Thickness(0, 0, 0, 10) });
            var name = DS.Text("FoxRec", 17, DS.PrimaryText, FontWeights.SemiBold); name.HorizontalAlignment = HorizontalAlignment.Center;
            string arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString();
            var ver = DS.Text($"{typeof(App).Assembly.GetName().Version?.ToString(3)}  ·  Windows 11 {arch}", 11.5, DS.SecondaryText); ver.HorizontalAlignment = HorizontalAlignment.Center; ver.Margin = new Thickness(0, 3, 0, 0);
            hero.Children.Add(name); hero.Children.Add(ver);
            page.Children.Add(hero);
            ReleaseControls(page);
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
        var reveal = DS.PillButton(Text("打开", "Open"), () => FileLocations.OpenFolder(current), icon: "folder");
        DockPanel.SetDock(reveal, Dock.Right);
        reveal.Margin = new Thickness(0, 0, 6, 0);
        row.Children.Add(reveal);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 10, 0) };
        var t = DS.Text(title, 12.5, DS.PrimaryText, FontWeights.Medium); t.HorizontalAlignment = HorizontalAlignment.Left;
        info.Children.Add(t);
        var p = DS.Text(current, 11, DS.TertiaryText); p.HorizontalAlignment = HorizontalAlignment.Left; p.TextTrimming = TextTrimming.CharacterEllipsis; p.MaxWidth = 210; p.ToolTip = current;
        info.Children.Add(p);
        row.Children.Add(info);
        return row;
    }
}
