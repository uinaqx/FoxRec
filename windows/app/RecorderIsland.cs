using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
    readonly Func<Window, bool>? recent;
    readonly Action? importVideo, importDog, sample, practice;
    readonly Action openSettings;
    static readonly string[] modes = [.. views.Modes, "camera", "mirror"];
    string mode;
    Popup? popover;
    internal FrameworkElement? QuickSettings => popover is { IsOpen: true } ? popover.Child as FrameworkElement : null;
    bool openingSettings;
    GuidedTour? guide;
    public RecorderIsland(Func<RecorderIsland, string, int, int, bool> begin, Func<Window, bool> open, Action showLibrary, Action openSettings, Action? importVideo = null, Action? importDog = null, Action? sample = null, Func<Window, bool>? recent = null, Action? practice = null)
    {
        this.recent = recent;
        this.practice = practice;
        this.importVideo = importVideo; this.importDog = importDog; this.sample = sample;
        this.begin = begin; this.open = open; this.showLibrary = showLibrary; this.openSettings = openSettings;
        mode = SettingsStore.ReadPreference(modeFile, views.Modes[0]);
        if (!modes.Contains(mode)) mode = views.Modes[0];
        Configure(this); Title = "FoxRec";
        Loaded += (_, _) => Locate(this);
        // Windows rounds the native window position to physical pixels.
        // Adding a delta to that rounded value on every animation frame
        // gradually walks the bar away from its starting position.
        double center = double.NaN, placedLeft = double.NaN;
        SizeChanged += (_, e) =>
        {
            if (!IsLoaded || e.PreviousSize.Width <= 0 || !e.WidthChanged || !double.IsFinite(Left)) return;
            // Rebase after moving the bar by hand or changing displays.
            if (!double.IsFinite(placedLeft) || Math.Abs(Left - placedLeft) > 1)
                center = Left + e.PreviousSize.Width / 2;
            placedLeft = center - e.NewSize.Width / 2;
            Left = placedLeft;
        };
        Closed += (_, _) => Dismiss();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control) { ShowSettings(); e.Handled = true; }
            else if (e.Key == Key.F1) { Dismiss(); StartGuide(); e.Handled = true; }
            else if (e.Key == Key.Escape)
            {
                if (guide?.Open == true) guide.Stop();
                else if (popover?.IsOpen == true) Dismiss();
                else Close();
                e.Handled = true;
            }
        };
        Render();
    }
    internal void StartGuide(bool remember = true)
    {
        UpdateLayout();
        if (FindButton(this, "recorder.source") is not Button source ||
            FindButton(this, "microphone") is not Button inputs || FindButton(this, "recorder.settings") is not Button save) return;
        (guide ??= new(this)).Start([
            new(source, "film", Text("选择录制范围", "Choose what to capture"),
                Text("单击这里或滚动鼠标，在显示器、窗口、区域、仅摄像头和投屏窗口之间切换。",
                    "Click or scroll here for a display, window, region, camera or mirrored mobile window."), PlacementMode.Top),
            new(inputs, "microphone", Text("选择声音与摄像头", "Choose inputs"),
                Text("每个输入都能单独开启和选设备。录窗口时，系统声音可只选当前应用。",
                    "Choose each device independently. For a window, you can record just its application's audio."), PlacementMode.Top),
            new(save, "folder", Text("设置保存位置", "Set the project folder"),
                Text("点齿轮设置保存位置和帧率。点「…」打开项目或练习拖动和运镜，点红色按钮录制。按 F1 重看引导。",
                    "Use the gear for the project folder and frame rate. Click … to open a project or practice moving and zooming. Click red to record. F1 replays this tour."), PlacementMode.Top)
        ], remember ? () => SettingsStore.FinishTour(true) : null);
    }
    internal GuidedTour? ActiveGuide => guide;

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
    FrameworkElement Toolbar()
    {
        string sourceName = mode == "mirror" ? "投屏窗口" : "仅摄像头";
        ViewNode ExtraSource(ViewNode n)
        {
            if (n.Kind == "frame" && n.Children is [{ Kind: "path" }]) return views.Icons[mode == "mirror" ? "portrait" : "camera"];
            return n with
            {
                Value = n.Value == "显示器" ? sourceName : n.Value,
                Label = n.Label == "显示器" ? sourceName : n.Label,
                Children = n.Children.Select(ExtraSource).ToArray()
            };
        }
        var setup = mode is "camera" or "mirror" ? ExtraSource(views.Setup["display"][mode == "camera" ? Inputs | 4 : Inputs]) : views.Setup[mode][Inputs];
        // Keep the source ellipsis menu and give Settings a separate, permanent hit target.
        ViewNode WithSettings(ViewNode node) => node.Id == "destination"
            ? new ViewNode { Kind = "row", Children = [
                new ViewNode { Kind = "button", Id = "recorder.settings", Label = Text("设置", "Settings"),
                    Numbers = new() { ["width"] = 40, ["height"] = 44 },
                    Children = [new ViewNode { Kind = "ink", Value = "secondary", Children = [views.Icons["settings"]] }] }, node] }
            : node with { Children = node.Children.Select(WithSettings).ToArray() };
        var toolbar = views.Draw(WithSettings(setup), new() { Invoke = Act, Drag = DragMove });
        if (FindButton(toolbar, "recorder.settings") is { } gear)
        {
            AutomationProperties.SetAcceleratorKey(gear, "Ctrl+,");
            gear.ToolTip = Text("设置   Ctrl+,", "Settings   Ctrl+,");
        }
        return toolbar;
    }
    void Render()
    {
        double oldWidth = IsLoaded && Content is Border previous ? previous.ActualWidth : 0;
        var shell = Shell(Toolbar());
        SurfaceMotion.FitIsland(shell, oldWidth);
        Content = shell;
    }
    void Dismiss() { guide?.Stop(); if (popover != null) popover.IsOpen = false; popover = null; }
    void ShowSettings()
    {
        Dismiss();
        if (openingSettings) return;
        // A native popup releases mouse capture and activation after its click returns.
        openingSettings = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, (Action)(() =>
        {
            try { if (IsVisible) openSettings(); }
            finally { openingSettings = false; }
        }));
    }
    void Act(string id, Button anchor, int step)
    {
        Dismiss();
        if (id == "recorder.settings") { ShowSettings(); return; }
        if (id == "recorder.source")
        {
            mode = modes[(Array.IndexOf(modes, mode) + step + modes.Length) % modes.Length];
            SettingsStore.WritePreference(modeFile, mode);
            Render();
            var wheel = FindButton((DependencyObject)Content, "recorder.source"); wheel?.Focus();
            if (wheel?.Content is FrameworkElement title) SurfaceMotion.Reveal(title, step, vertical: true);
            return;
        }
        if (id == "recorder.start")
        {
            if (begin(this, mode, Fps, mode == "camera" ? Inputs | 4 : Inputs)) Close();
            return;
        }
        var viewport = new ScrollViewer
        {
            MaxHeight = Math.Max(150, SystemParameters.WorkArea.Height - Math.Max(80, ActualHeight) - 54),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false
        };
        var shell = SwiftViews.Surface(viewport, 16);
        shell.BorderBrush = SwiftViews.ColorBrush("#1E000000"); shell.BorderThickness = new Thickness(0.75);
        shell.Effect = DS.SoftShadow(16, 4, .14); shell.Margin = new Thickness(10, 8, 10, 10);
        var menu = popover = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Top, VerticalOffset = -2, StaysOpen = false, AllowsTransparency = true, Child = shell };
        shell.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Dismiss(); anchor.Focus(); }
            else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; ShowSettings(); }
        };
        FillOptions(id, anchor, viewport);
        menu.IsOpen = true;
    }
    void FillOptions(string id, Button anchor, ScrollViewer viewport)
    {
        var panel = new StackPanel { Width = 268, Margin = new Thickness(14, 12, 14, 12) };
        void Update(string selected)
        {
            double position = viewport.VerticalOffset;
            bool restoreFocus = viewport.IsKeyboardFocusWithin;
            FillOptions(id, anchor, viewport);
            viewport.UpdateLayout();
            viewport.ScrollToVerticalOffset(position);
            if (restoreFocus && FindButton(viewport, selected) is { } active) active.Focus();
        }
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
                    // Replacing the window content would detach the open popup.
                    var replacement = Toolbar();
                    replacement.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (FindButton(replacement, id) is { } fresh)
                    {
                        var face = fresh.Content; fresh.Content = null;
                        anchor.Content = face;
                    }
                })
            };
            if (bit == 4 && mode == "camera") panel.Children.Add(DS.Text(Text("当前使用摄像头作为主画面", "Camera is the main video source"), 12));
            else panel.Children.Add(card);
            bool windowAudio = bit == 1 && mode is "window" or "mirror";
            if (windowAudio)
            {
                var scope = DS.Segmented([(false, Text("全部系统声音", "All system audio"), (string?)null),
                    (true, Text("所选窗口应用", "Selected app"), null)], SettingsStore.WindowAudioOnly, v =>
                {
                    SettingsStore.WindowAudioOnly = v;
                    Update(v ? Text("所选窗口应用", "Selected app") : Text("全部系统声音", "All system audio"));
                });
                scope.Margin = new Thickness(0, 8, 0, 0);
                panel.Children.Add(scope);
            }
            if (!windowAudio || !SettingsStore.WindowAudioOnly)
            {
                var picker = CaptureDevices.Picker(bit);
                picker.Margin = new Thickness(0, 8, 0, 0);
                panel.Children.Add(picker);
            }
            if (bit == 4)
            {
                var studio = DS.PillButton(Text("取景与画面设置…", "Camera studio…"), () =>
                {
                    Dismiss();
                    new CameraStudio(false, mode == "camera" ? Fps : 30) { Owner = this }.ShowDialog();
                }, "camera", id: "recorder.camera.studio");
                studio.Margin = new Thickness(0, 10, 0, 0);
                panel.Children.Add(studio);
            }
            var hint = DS.Text(id switch
            {
                "microphone" => Text("独立保存为 mic.wav，可在编辑器调节音量", "Saved as mic.wav; adjustable in editor"),
                "camera" => Text("独立保存为 camera.mp4，支持画中画布局", "Saved as camera.mp4 for PiP layout"),
                _ when windowAudio && SettingsStore.WindowAudioOnly => CaptureDevices.ApplicationAudioHint,
                _ => Text("录制所选输出设备播放的所有声音。", "Captures all audio playing on the chosen output.")
            }, 11, DS.TertiaryText);
            hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new Thickness(2, 8, 2, 0);
            if (mode != "camera" || bit != 4) panel.Children.Add(hint);
        }
        else if (id == "destination")
        {
            var fpsSeg = DS.Segmented([(30, "30 FPS", (string?)null), (60, "60 FPS", (string?)null)], Fps, v =>
            {
                Fps = v; Update(v + " FPS");
            });
            fpsSeg.Margin = new Thickness(0, 0, 0, 8);
            panel.Children.Add(fpsSeg);
            if (mode != "camera")
            {
                bool desktop = mode is not ("window" or "mirror") && SettingsStore.CompatibilityCapture;
                var cadence = DS.ToggleRow(desktop ? Text("合并静止帧", "Merge still frames") : Text("跟随源画面", "Source timing"),
                    SettingsStore.SourceTiming, v => SettingsStore.SourceTiming = v);
                cadence.Margin = new Thickness(6, 0, 6, 6);
                cadence.ToolTip = desktop
                    ? Text("按桌面采样时刻合并相同画面。静止时保留少量恢复帧。",
                        "Merges identical desktop samples and keeps occasional recovery frames.")
                    : Text("合并相同帧，按源画面时刻保存。导出时再选择固定帧率。",
                    "Combines identical frames and uses source timing. Choose a fixed rate at export.");
                panel.Children.Add(cadence);
                var half = DS.ToggleRow(Text("录屏宽高减半", "Half-size recording"), SettingsStore.HalfCapture,
                    v => SettingsStore.HalfCapture = v);
                half.ToolTip = Text("保留完整选区，将 3840 × 2160 录为 1920 × 1080。录制后无法还原原始清晰度。",
                    "Keeps the entire area. Records 3840 × 2160 as 1920 × 1080. Original detail cannot be restored later.");
                half.Margin = new Thickness(6, 0, 6, 6);
                panel.Children.Add(half);
            }
            var countdown = DS.ToggleRow(Text("3 秒倒计时", "3-second countdown"), SettingsStore.Countdown, enabled => SettingsStore.Countdown = enabled);
            countdown.Margin = new Thickness(6, 0, 6, 8);
            panel.Children.Add(countdown);
            var motionSeg = DS.Segmented([(false, Text("自动运镜", "Auto motion"), (string?)null), (true, Text("手动模式", "Manual"), (string?)null)], SettingsStore.ManualMotionMode, v =>
            {
                SettingsStore.ManualMotionMode = v; Update(v ? Text("手动模式", "Manual") : Text("自动运镜", "Auto motion"));
            });
            motionSeg.Margin = new Thickness(0, 0, 0, SettingsStore.ManualMotionMode ? 4 : 10);
            if (mode != "camera") panel.Children.Add(motionSeg);
            if (mode != "camera" && SettingsStore.ManualMotionMode)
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
                var b = SwiftViews.Hit(name, icon == "settings" ? "popover.settings" : "popover." + name, new Border { Height = 32, Padding = new Thickness(8, 0, 8, 0), Child = row }, _ => { Dismiss(); action(); });
                b.HorizontalContentAlignment = HorizontalAlignment.Left;
                panel.Children.Add(b);
            }
            AddItem("folder", Text("打开项目…", "Open project…"), () => { if (open(this)) Close(); });
            if (importVideo != null) AddItem("plus", Text("从视频新建项目…", "New from video…"), () => { showLibrary(); Close(); importVideo(); });
            if (importDog != null) AddItem("download", Text("导入 DogSC 工程…", "Import DogSC project…"), () => { showLibrary(); Close(); importDog(); });
            if (practice != null) AddItem("zoom", Text("练习拖动和运镜", "Practice moving and zooming"), () => { showLibrary(); Close(); practice(); });
            if (sample != null) AddItem("play", Text("打开示例副本", "Try a sample project"), () => { showLibrary(); Close(); sample(); });
            AddItem("pencil", Text("准备提词稿…", "Prepare script…"), () =>
            {
                var prompt = new Teleprompter(capture: false) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterScreen };
                prompt.ShowDialog();
            });
            AddItem("film", Text("最近项目", "Recent projects"), () =>
            {
                if (recent == null) { showLibrary(); Close(); }
                else if (recent(this)) Close();
            });
            AddItem("folder", Text("打开录制目录", "Open recordings folder"), () => FileLocations.OpenFolder(SettingsStore.ProjectsFolder));
            AddItem("settings", Text("设置…", "Settings…"), ShowSettings);
            AddItem("info", Text("录制分步引导   F1", "Recorder tour   F1"), () => StartGuide());
            AddItem("globe", English ? "简体中文" : "English", () => { Toggle(); Render(); });
            panel.Children.Add(new Border { Height = 1, Background = DS.Hairline, Margin = new Thickness(4, 4, 4, 4) });
            AddItem("close", Text("关闭", "Close"), Close);
        }
        viewport.Content = panel;
    }
    internal static Button? FindButton(DependencyObject? root, string id)
    {
        if (root == null) return null;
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
        StopAudition();
        if (completion != null) { RevealWindow(); return; }
        if (island != null) { island.Activate(); return; }
        if (!FlushSave()) return;
        FloatingMemo.Current?.Close();
        PausePlayer(); if (IsVisible) { RememberPlacement(); Hide(); }
        island = new RecorderIsland(StartTake, owner =>
        {
            var file = new Microsoft.Win32.OpenFileDialog { Filter = "FoxRec (*.foxrec;*.dogscwin)|*.foxrec;*.dogscwin" };
            if (file.ShowDialog(owner) != true) return false;
            try { if (ReadOrRecover(owner, file.FileName) is not { } p) return false; Show(); Load(p); Activate(); return true; }
            catch (Exception ex) { MessageBox.Show(owner, ex.Message, "FoxRec"); return false; }
        }, () => { Show(); Chrome(); if (doc == null) Empty(); else Refresh(); Activate(); }, OpenSettings, ImportNewVideo, PickDogSC,
            ExamplePath() == null ? null : OpenExample, BrowseRecent, ExamplePath() == null ? null : OpenPractice);
        island.Closed += (_, _) => { island = null; if (!recording && !IsVisible) { if (doc == null) Close(); else { Show(); Activate(); } } };
        var current = island;
        current.Show();
        if (interactive && !SettingsStore.TourSeen(true))
            current.Dispatcher.InvokeAsync(() => { if (current == island && current.IsVisible) current.StartGuide(); },
                System.Windows.Threading.DispatcherPriority.ContextIdle);
    }
    bool StartTake(RecorderIsland owner, string mode, int fps, int mask)
    {
        if (mode == "camera")
        {
            var studio = new CameraStudio(true, fps) { Owner = owner };
            studio.ShowDialog();
            if (!studio.Accepted) return false;
            var camera = new Desktop.Source(Text("仅摄像头", "Camera only"), "camera", IntPtr.Zero, default);
            return CaptureDevices.RoomForTake(owner, camera, null, fps, mask) && CaptureDevices.CountIn(owner, camera) && LaunchRecordingBar(camera, null, fps, mask | 4);
        }
        if (PickSource(owner, mode, fps, mask) is not { } target) return false;
        Desktop.Rect? crop = null;
        if (mode == "area") { crop = new AreaSelection(owner, target, fps, mask).Select(); if (crop == null) return false; }
        return CaptureDevices.RoomForTake(owner, target, crop, fps, mask) && CaptureDevices.CountIn(owner, target) && LaunchRecordingBar(target, crop, fps, mask);
    }

    bool LaunchRecordingBar(Desktop.Source target, Desktop.Rect? crop, int fps, int mask, bool? useDesktop = null)
    {
        var folder = Path.Combine(Root, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff"));
        try
        {
            if (!Desktop.StillAvailable(target))
                throw new IOException(Text("目标窗口或显示器已更改，请重新选择录制来源。", "The source changed or closed. Choose it again."));
            bool compatibility = target.Kind == "monitor" && (useDesktop ?? SettingsStore.CompatibilityCapture);
            var bar = new RecordingBar(folder, target, crop, fps, mask, compatibility);
            bar.Completed += async dir =>
            {
                var log = CaptureMessages.Report(dir);
                var message = string.Join(Environment.NewLine, log.Split('\n').Select(CaptureMessages.Explain));
                if (CaptureMessages.MayOfferDesktopRetry(target.Kind, compatibility, File.Exists(Path.Combine(dir, ".ready")), log))
                {
                    recording = false;
                    Show(); Activate();
                    var prompt = Text("本次用兼容模式重试吗？会录下所选显示器或区域中可见的所有窗口。默认设置保持不变。",
                        "Retry in compatibility mode for this take? All windows visible in the selected display or area will be recorded. Default settings will stay unchanged.");
                    if (MessageBox.Show(this, message + "\n\n" + prompt, "FoxRec", MessageBoxButton.YesNo,
                        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                    {
                        Hide();
                        if (!LaunchRecordingBar(target, crop, fps, mask, true)) Record();
                    }
                    else Record();
                    return;
                }
                try
                {
                    if (!File.Exists(Path.Combine(dir, "screen.mp4")))
                        throw new IOException(Text("没有生成主视频。请确认程序文件完整，Windows N 版本需安装媒体功能包。",
                            "No main video was saved. Check the app files and the Media Feature Pack on Windows N."));
                    var lastClick = bar.LastStopClick;
                    string? preset = SettingsStore.RecordingPreset;
                    var result = await Task.Run(() => PrepareTake(dir, lastClick, message, preset));
                    recording = false;
                    PresentTake(result, target);
                }
                catch (Exception ex)
                {
                    recording = false; completion = null;
                    Show(); Activate();
                    if (doc == null) Empty();
                    Error(new IOException((message.Length > 0 ? message : ex.Message) + Environment.NewLine + dir));
                }
            };
            bar.Discarded += () =>
            {
                recording = false; Record();
            };
            bar.RestartRequested += () =>
            {
                recording = false; if (!LaunchRecordingBar(target, crop, fps, mask, compatibility)) Record();
            };
            bar.Show(); recording = true; return true;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "FoxRec"); return false; }
    }
}
