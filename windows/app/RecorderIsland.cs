using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed class RecorderIsland : Window
{
    static readonly SwiftViews views = SwiftViews.Shared;
    static readonly string modeFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "recorder.mode");
    static int Inputs { get => SettingsStore.DefaultInputMask; set => SettingsStore.DefaultInputMask = value; }
    static int Fps { get => SettingsStore.DefaultFps; set => SettingsStore.DefaultFps = value; }
    public void RefreshFromSettings() => Render();
    readonly Func<RecorderIsland, string, int, int, bool> begin;
    readonly Func<Window, bool> open;
    readonly Action showLibrary;
    readonly Action openSettings;
    string mode;
    Popup? popover;
    public RecorderIsland(Func<RecorderIsland, string, int, int, bool> begin, Func<Window, bool> open, Action showLibrary, Action openSettings)
    {
        this.begin = begin; this.open = open; this.showLibrary = showLibrary; this.openSettings = openSettings;
        mode = File.Exists(modeFile) ? File.ReadAllText(modeFile).Trim() : views.Modes[0];
        if (!views.Modes.Contains(mode)) mode = views.Modes[0];
        Configure(this); Title = "FoxRec";
        Loaded += (_, _) => Locate(this);
        Closed += (_, _) => Dismiss();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { if (popover?.IsOpen == true) Dismiss(); else Close(); e.Handled = true; } };
        Render();
    }
    public static void Configure(Window window)
    {
        window.FontFamily = App.InterfaceFont; window.WindowStyle = WindowStyle.None; window.AllowsTransparency = true; window.Background = Brushes.Transparent;
        window.ResizeMode = ResizeMode.NoResize; window.SizeToContent = SizeToContent.WidthAndHeight; window.Topmost = true;
        window.SourceInitialized += (_, _) => Desktop.SetWindowDisplayAffinity(new WindowInteropHelper(window).Handle, 0x11);
    }
    public static void Locate(Window window)
    {
        var bounds = SystemParameters.WorkArea;
        window.Left = bounds.Left + (bounds.Width - window.ActualWidth) / 2; window.Top = bounds.Bottom - window.ActualHeight - 26;
    }
    public static Border Shell(FrameworkElement root)
    {
        var surface = SwiftViews.Surface(root, 28);
        surface.BorderBrush = SwiftViews.ColorBrush("#1E000000"); surface.BorderThickness = new Thickness(0.75);
        surface.Effect = DS.SoftShadow(16, 4, .14);
        surface.Margin = new Thickness(12, 8, 12, 14);
        surface.SizeChanged += (_, _) => { double r = Math.Min(surface.ActualWidth, surface.ActualHeight) / 2; if (r > 0) surface.CornerRadius = new CornerRadius(r); };
        return surface;
    }
    void Render()
    {
        Content = Shell(views.Draw(views.Setup[mode][Inputs], new() { Invoke = Act, Drag = DragMove }));
    }
    void Dismiss() { if (popover != null) popover.IsOpen = false; popover = null; }
    void Act(string id, Button anchor, int step)
    {
        Dismiss();
        if (id == "recorder.source")
        {
            var modes = views.Modes;
            mode = modes[(Array.IndexOf(modes, mode) + step + modes.Length) % modes.Length];
            Directory.CreateDirectory(Path.GetDirectoryName(modeFile)!); File.WriteAllText(modeFile, mode);
            Render();
            var wheel = FindButton((DependencyObject)Content, "recorder.source"); wheel?.Focus();
            return;
        }
        if (id == "recorder.start")
        {
            if (begin(this, mode, Fps, Inputs)) Close();
            return;
        }
        var panel = new StackPanel { Width = id == "destination" ? 268 : 216, Margin = new Thickness(14, 12, 14, 12) };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 10) };
        string iconName = id switch { "microphone" => "microphone", "camera" => "camera", "system-audio" => "speaker", _ => "settings" };
        var ic = views.Icon(iconName, 15, DS.PrimaryText); ic.Margin = new Thickness(0, 0, 7, 0);
        titleRow.Children.Add(ic);
        titleRow.Children.Add(DS.Text(AutomationProperties.GetName(anchor), 14, DS.PrimaryText, FontWeights.SemiBold));
        panel.Children.Add(titleRow);

        int bit = id switch { "microphone" => 2, "camera" => 4, "system-audio" => 1, _ => 0 };
        if (bit != 0)
        {
            var card = new Border
            {
                Background = DS.CardFill, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 8, 10, 8),
                Child = DS.ToggleRow(Text("录制时启用", "Enable for recording"), (Inputs & bit) != 0, enabled =>
                {
                    int cur = Inputs;
                    Inputs = enabled ? cur | bit : cur & ~bit;
                    Dismiss(); Render();
                })
            };
            panel.Children.Add(card);
            var hint = DS.Text(id switch
            {
                "microphone" => Text("独立保存为 mic.wav，可在编辑器调节音量", "Saved as mic.wav; adjustable in editor"),
                "camera" => Text("独立保存为 camera.mp4，支持画中画布局", "Saved as camera.mp4 for PiP layout"),
                _ => Text("通过 WASAPI 环回录制系统声音", "Captures desktop audio via WASAPI loopback")
            }, 11, DS.TertiaryText);
            hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new Thickness(2, 8, 2, 0);
            panel.Children.Add(hint);
        }
        else if (id == "destination")
        {
            var fpsSeg = DS.Segmented([(30, "30 FPS", (string?)null), (60, "60 FPS", (string?)null)], Fps, v =>
            {
                Fps = v; Dismiss();
            });
            fpsSeg.Margin = new Thickness(0, 0, 0, 8);
            panel.Children.Add(fpsSeg);
            var motionSeg = DS.Segmented([(false, Text("自动运镜", "Auto motion"), (string?)null), (true, Text("手动模式", "Manual"), (string?)null)], SettingsStore.ManualMotionMode, v =>
            {
                SettingsStore.ManualMotionMode = v; Dismiss();
            });
            motionSeg.Margin = new Thickness(0, 0, 0, SettingsStore.ManualMotionMode ? 4 : 10);
            panel.Children.Add(motionSeg);
            if (SettingsStore.ManualMotionMode)
            {
                var hk = DS.Text(Text($"手动聚焦快捷键：{SettingsStore.ManualFocusHotkeySpec().Label}", $"Manual focus hotkey: {SettingsStore.ManualFocusHotkeySpec().Label}"), 11, DS.TertiaryText);
                hk.Margin = new Thickness(2, 0, 2, 8);
                panel.Children.Add(hk);
            }
            void AddItem(string icon, string name, Action action)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var g = views.Icon(icon, 14, DS.SecondaryText); g.Margin = new Thickness(0, 0, 9, 0);
                row.Children.Add(g); row.Children.Add(DS.Text(name, 13, DS.PrimaryText, FontWeights.Medium));
                var b = SwiftViews.Hit(name, "popover." + name, new Border { Height = 32, Padding = new Thickness(8, 0, 8, 0), Child = row }, _ => { Dismiss(); action(); });
                b.HorizontalContentAlignment = HorizontalAlignment.Left;
                panel.Children.Add(b);
            }
            AddItem("folder", Text("打开项目…", "Open project…"), () => { if (open(this)) Close(); });
            AddItem("film", Text("最近项目", "Recent projects"), () => { showLibrary(); Close(); });
            AddItem("settings", Text("设置…", "Settings…"), () => openSettings());
            AddItem("globe", English ? "简体中文" : "English", () => { Toggle(); Render(); });
            panel.Children.Add(new Border { Height = 1, Background = DS.Hairline, Margin = new Thickness(4, 4, 4, 4) });
            AddItem("close", Text("关闭", "Close"), Close);
        }
        var shell = SwiftViews.Surface(panel, 16);
        shell.BorderBrush = SwiftViews.ColorBrush("#1E000000"); shell.BorderThickness = new Thickness(0.75);
        shell.Effect = DS.SoftShadow(16, 4, .14); shell.Margin = new Thickness(10, 8, 10, 10);
        popover = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Top, VerticalOffset = -2, StaysOpen = false, AllowsTransparency = true, Child = shell };
        popover.IsOpen = true;
    }
    static Button? FindButton(DependencyObject root, string id)
    {
        if (root is Button b && AutomationProperties.GetAutomationId(b) == id) return b;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindButton(VisualTreeHelper.GetChild(root, i), id) is { } found) return found;
        return null;
    }
}

internal sealed partial class Editor
{
    RecorderIsland? island;
    internal void Record()
    {
        if (recording || operation != null) return;
        if (island != null) { island.Activate(); return; }
        PausePlayer(); if (IsVisible) Hide();
        island = new RecorderIsland(StartTake, owner =>
        {
            var file = new Microsoft.Win32.OpenFileDialog { Filter = "FoxRec (*.foxrec;*.dogscwin)|*.foxrec;*.dogscwin" };
            if (file.ShowDialog(owner) != true) return false;
            try { var p = Project.Open(file.FileName); Show(); Load(p); Activate(); return true; }
            catch (Exception ex) { MessageBox.Show(owner, ex.Message, "FoxRec"); return false; }
        }, () => { Show(); Chrome(); if (doc == null) Empty(); else Refresh(); Activate(); }, OpenSettings);
        island.Closed += (_, _) => { island = null; if (!recording && !IsVisible) { if (doc == null) Close(); else { Show(); Activate(); } } };
        island.Show();
    }
    bool StartTake(RecorderIsland owner, string mode, int fps, int mask)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 16, 18, 18) };
        var dialog = Dialog(owner, Text("录制来源", "Capture source"), panel, 460);
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var list = new ListBox
        {
            ItemsSource = Desktop.Sources().Where(s => s.Kind == (mode == "window" ? "window" : "monitor")).ToList(),
            MaxHeight = 320, MinHeight = 72, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Margin = new Thickness(0, 6, 0, 12)
        };
        AutomationProperties.SetAutomationId(list, "recorder.targets"); list.SelectedIndex = 0;
        panel.Children.Add(DS.Text(mode switch
        {
            "window" => Text("选择要录制的窗口", "Choose a window"),
            "area" => Text("选择区域所在的显示器", "Choose a display for the region"),
            _ => Text("选择要录制的显示器", "Choose a display")
        }, 17, DS.PrimaryText, FontWeights.SemiBold));
        panel.Children.Add(new Border { Background = DS.CardFill, CornerRadius = new CornerRadius(14), Padding = new Thickness(6), Margin = new Thickness(0, 10, 0, 14), Child = list });
        var confirm = DS.PillButton(Text("开始录制", "Start recording"), () => dialog.DialogResult = true, icon: "record", variant: "primary");
        confirm.IsDefault = true; confirm.IsEnabled = list.SelectedIndex >= 0;
        panel.Children.Add(confirm);
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) dialog.DialogResult = true; };
        if (dialog.ShowDialog() != true || list.SelectedItem is not Desktop.Source target) return false;
        Desktop.Rect? crop = null;
        if (mode == "area") { crop = Desktop.SelectArea(owner, target); if (crop == null) return false; }
        return LaunchRecordingBar(target, crop, fps, mask);
    }

    bool LaunchRecordingBar(Desktop.Source target, Desktop.Rect? crop, int fps, int mask)
    {
        var folder = Path.Combine(Root, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff"));
        try
        {
            var bar = new RecordingBar(folder, target, crop, fps, mask);
            bar.Completed += dir =>
            {
                recording = false; Show(); Activate(); var log = Path.Combine(dir, "capture.log");
                try { Load(Project.Create(dir)); if (File.Exists(log)) ShowToast(File.ReadAllText(log).Trim()); }
                catch (Exception ex) { Error(new IOException((File.Exists(log) ? File.ReadAllText(log) : ex.Message) + Environment.NewLine + dir)); }
            };
            bar.Discarded += () =>
            {
                recording = false; Record();
            };
            bar.RestartRequested += () =>
            {
                recording = false; LaunchRecordingBar(target, crop, fps, mask);
            };
            bar.Show(); recording = true; return true;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "FoxRec"); return false; }
    }
}
