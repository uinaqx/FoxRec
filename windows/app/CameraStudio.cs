using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed class CameraStudio : Window
{
    // Starting a preview is always an explicit action. The example has its
    // own command and cannot fall back to opening a camera.
    sealed class Preview
    {
        internal readonly CameraMonitor Monitor;
        internal readonly bool Demo;
        internal readonly Stopwatch Time = Stopwatch.StartNew();
        readonly EventWaitHandle stop;
        readonly Process worker;
        internal bool Exited => worker.HasExited;
        internal Preview(bool demo, CameraProfile profile, string id, int fps)
        {
            Demo = demo;
            Monitor = new CameraMonitor { Profile = profile };
            try
            {
                stop = new EventWaitHandle(false, EventResetMode.ManualReset, Monitor.Name + "-stop");
                try
                {
                    worker = Process.Start(new ProcessStartInfo(CaptureDevices.Helper)
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        ArgumentList = { demo ? "--demo-preview" : "--camera-preview", Monitor.Name, Environment.ProcessId.ToString(),
                            demo ? "example" : id, profile.Height.ToString(), fps.ToString() }
                    }) ?? throw new IOException("Cannot start camera preview");
                }
                catch { stop.Dispose(); throw; }
            }
            catch { Monitor.Dispose(); throw; }
        }
        internal async Task End()
        {
            try
            {
                stop.Set();
                try { await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
                catch (TimeoutException) { await Task.Run(() => Tools.FinishWriter(worker)); }
            }
            finally { stop.Dispose(); worker.Dispose(); Monitor.Dispose(); }
        }
    }

    readonly ComboBox devices = new() { MinHeight = 31, MaxDropDownHeight = 200 };
    readonly ComboBox height = new() { MinHeight = 31 };
    readonly TextBlock status = DS.Text("", 12, DS.SecondaryText);
    readonly Border frame = new() { Background = SwiftViews.ColorBrush("#171919"), CornerRadius = new CornerRadius(12), ClipToBounds = true };
    readonly Button live, example, stop, save, refresh;
    readonly DispatcherTimer monitor = new() { Interval = TimeSpan.FromMilliseconds(350) };
    readonly int fps;
    readonly bool demoOnly, record;
    CameraProfile profile = SettingsStore.Studio;
    string camera = SettingsStore.Device(4);
    Preview? preview;
    bool busy, closed, ready, refreshing;
    string? disconnected;
    bool CanCapture => ready && !demoOnly && !refreshing && !string.Equals(camera, disconnected, StringComparison.OrdinalIgnoreCase);
    internal bool Accepted { get; private set; }
    internal bool IsRehearsing => preview != null;
    internal bool HasFrame => preview?.Monitor.InputWidth > 0;

    internal CameraStudio(bool startRecording, int rate, bool exampleOnly = false)
    {
        fps = rate; demoOnly = exampleOnly; record = startRecording;
        Title = Text("摄像头录制", "Camera studio");
        AutomationProperties.SetAutomationId(this, "studio.window");
        FontFamily = App.InterfaceFont;
        Background = DS.PanelSurface;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(880, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(575, SystemParameters.WorkArea.Height - 24);
        MinHeight = 410; MinWidth = 650; ShowInTaskbar = false;
        var root = new DockPanel { Margin = new Thickness(18, 14, 18, 16) };
        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var prompts = DS.PillButton(Text("准备提词稿", "Prepare script"), () =>
        {
            var notes = new Teleprompter(capture: false) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            notes.ShowDialog();
        }, "pencil", id: "studio.notes");
        prompts.IsEnabled = !demoOnly;
        footer.Children.Add(prompts);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(DS.PillButton(Text("取消", "Cancel"), Close, id: "studio.cancel"));
        save = DS.PillButton(startRecording ? Text("开始录制", "Start recording") : Text("应用设置", "Apply settings"),
            () => { if (busy || demoOnly) return; Accepted = true; Close(); }, startRecording ? "record" : "check", "export", "studio.apply");
        save.Margin = new Thickness(8, 0, 0, 0); buttons.Children.Add(save);
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var sidebar = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var scroller = new ScrollViewer { Content = sidebar, Width = 267, Margin = new Thickness(18, 0, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(scroller, Dock.Right); root.Children.Add(scroller);
        var header = new DockPanel();
        refresh = DS.PillButton(Text("刷新", "Refresh"), () => _ = Refresh(), "refresh", id: "studio.refresh");
        DockPanel.SetDock(refresh, Dock.Right); header.Children.Add(refresh);
        header.Children.Add(DS.Text(Text("摄像头", "Camera"), 16, DS.PrimaryText, FontWeights.SemiBold));
        sidebar.Children.Add(header);
        devices.Margin = new Thickness(0, 8, 0, 10);
        AutomationProperties.SetAutomationId(devices, "studio.device");
        AutomationProperties.SetName(devices, Text("摄像头", "Camera"));
        if (demoOnly)
        {
            devices.ItemsSource = new[] { Text("示例视频", "Sample video") };
            devices.SelectedIndex = 0;
        }
        devices.SelectionChanged += (_, _) =>
        {
            if (devices.SelectedItem is not CaptureDevices.Device d) return;
            camera = d.Id;
            if (!refreshing && preview == null && !busy) Idle();
        };
        sidebar.Children.Add(devices);
        string resolution = Text("首选采集分辨率", "Preferred resolution");
        sidebar.Children.Add(DS.Text(resolution, 12, DS.SecondaryText));
        int[] sizes = [0, 480, 720, 1080, 2160];
        height.ItemsSource = new[] { Text("自动", "Automatic"), "480p", "720p", "1080p", "4K · 2160p" };
        height.SelectedIndex = Array.IndexOf(sizes, profile.Height);
        AutomationProperties.SetAutomationId(height, "studio.resolution");
        AutomationProperties.SetName(height, resolution);
        height.SelectionChanged += (_, _) =>
        {
            if (height.SelectedIndex >= 0) Change(profile with { Height = sizes[height.SelectedIndex] });
        };
        sidebar.Children.Add(height);
        var hint = DS.Text(Text("以设备实际提供的格式为准。预览不保存声音或画面。",
            "The driver determines the final format. Preview saves no audio or video."), 11, DS.SecondaryText);
        hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new Thickness(1, 0, 1, 15);
        sidebar.Children.Add(hint);
        void Mix(double v) => Change(profile with { Smooth = v });
        void Light(double v) => Change(profile with { Light = v });
        sidebar.Children.Add(DS.Section(Text("画面调整", "Appearance"), [
            DS.ToggleRow(Text("镜像", "Mirror"), profile.Mirror, m => Change(profile with { Mirror = m })),
            DS.BarSlider(Text("柔肤", "Smooth"), profile.Smooth, 0, 1, .01, v => $"{v:P0}", Mix, onPreview: Mix),
            DS.BarSlider(Text("提亮", "Brighten"), profile.Light, 0, 1, .01, v => $"{v:P0}", Light, onPreview: Light)
        ]));
        var tip = DS.Text(Text("录制后仍可在摄像头面板中调整，原始画面保持不变。",
            "Adjust later in the Camera panel. The original video stays unchanged."), 11, DS.SecondaryText);
        tip.TextWrapping = TextWrapping.Wrap; sidebar.Children.Add(tip);

        var left = new DockPanel();
        var top = DS.InspectorHeader(Text("取景预览", "Camera preview"), $"{rate} FPS");
        DockPanel.SetDock(top, Dock.Top); left.Children.Add(top);
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 9, 0, 0) };
        live = DS.PillButton(Text("开启摄像头预览", "Preview camera"), () => Begin(false), "camera", "primary", "studio.live");
        example = DS.PillButton(Text("用示例试调", "Try sample video"), () => Begin(true), "film", id: "studio.example");
        stop = DS.PillButton(Text("结束预览", "Stop preview"), () => _ = End(), "close", id: "studio.stop");
        example.Margin = new Thickness(7, 0, 0, 0);
        row.Children.Add(live); row.Children.Add(example); row.Children.Add(stop);
        DockPanel.SetDock(row, Dock.Bottom); left.Children.Add(row);
        status.TextWrapping = TextWrapping.Wrap; status.Margin = new Thickness(2, 10, 2, 0);
        AutomationProperties.SetAutomationId(status, "studio.status");
        DockPanel.SetDock(status, Dock.Bottom); left.Children.Add(status);
        left.Children.Add(frame);
        root.Children.Add(left);
        Content = root;
        Idle();
        monitor.Tick += (_, _) =>
        {
            if (preview is not { } current) return;
            if (current.Exited || !HasFrame && current.Time.Elapsed.TotalSeconds > 14)
            {
                _ = End(HasFrame && current.Demo ? Text("示例播放完毕", "Sample finished") :
                    current.Demo ? Text("示例无法播放", "Sample unavailable") :
                    Text("摄像头未返回画面，请检查设备或摄像头权限。", "No video. Check the camera and Windows camera permissions."));
            }
        };
        Loaded += async (_, _) => { if (!demoOnly) await Refresh(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closing += async (_, e) =>
        {
            if (busy) { e.Cancel = true; return; }
            if (preview == null) return;
            e.Cancel = true;
            await End();
            _ = Dispatcher.BeginInvoke((Action)Close);
        };
        Closed += (_, _) =>
        {
            closed = true;
            monitor.Stop();
            if (!Accepted) return;
            SettingsStore.SetDevice(4, camera);
            SettingsStore.Studio = profile;
        };
    }

    void Change(CameraProfile value)
    {
        profile = value;
        if (preview != null) preview.Monitor.Profile = profile;
    }
    void Controls()
    {
        bool idle = !busy && preview == null;
        live.IsEnabled = idle && CanCapture;
        devices.IsEnabled = idle && !demoOnly && !refreshing && ready;
        refresh.IsEnabled = idle && !demoOnly && !refreshing;
        height.IsEnabled = idle;
        live.Visibility = example.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        stop.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        stop.IsEnabled = !busy;
        save.IsEnabled = !busy && !demoOnly && !refreshing && (!record || CanCapture);
    }
    void Idle()
    {
        frame.Child = SwiftViews.Shared.Icon("camera", 45, Brushes.Gray);
        status.Text = ready && !CanCapture
            ? Text("上次选择的摄像头未连接。请选择其他设备或重新连接后刷新。", "Previous camera offline. Choose another device or reconnect and refresh.")
            : Text("摄像头尚未开启。可先用示例试调。", "Camera off. You can try the sample first.");
        Controls();
    }
    async Task Refresh()
    {
        if (refreshing || demoOnly) return;
        ready = false; refreshing = true;
        Controls();
        status.Text = Text("正在查找摄像头…", "Finding cameras…");
        try
        {
            var choices = (await CaptureDevices.Enumerate()).Where(d => d.Bit == 4).ToList();
            if (closed) return;
            ready = choices.Count != 0;
            choices.Insert(0, new(4, "", Text("自动选择摄像头", "Automatic camera")));
            disconnected = choices.Any(d => string.Equals(d.Id, camera, StringComparison.OrdinalIgnoreCase)) ? null : camera;
            if (disconnected != null) choices.Add(new(4, disconnected, Text("上次选择的设备未连接", "Previous device offline")));
            devices.ItemsSource = choices;
            devices.SelectedItem = choices.First(d => string.Equals(d.Id, camera, StringComparison.OrdinalIgnoreCase));
            refreshing = false;
            if (preview == null && !busy)
            {
                Idle();
                if (!ready) status.Text = Text("未找到摄像头，可连接后刷新或使用示例。", "No camera. Connect one and refresh, or use the sample.");
            }
        }
        catch (Exception) { if (!closed && preview == null) status.Text = Text("无法查询设备，请刷新重试。", "Cannot read devices. Try refreshing."); }
        finally { refreshing = false; if (!closed) Controls(); }
    }
    internal void PlayExample() => Begin(true);
    void Begin(bool demo)
    {
        if (preview != null || busy || closed || !demo && !CanCapture) return;
        try
        {
            var current = preview = new Preview(demo, profile, camera, fps);
            status.Text = Text("正在连接预览…", "Starting preview…");
            frame.Child = current.Monitor.Inline();
            current.Monitor.Frame += () =>
            {
                if (preview != current) return;
                string label = current.Demo ? Text("示例视频", "Sample video") : Text("实时预览", "Live camera");
                status.Text = $"{label}   ·   {current.Monitor.InputWidth} × {current.Monitor.InputHeight}";
            };
            Controls(); monitor.Start();
        }
        catch (Exception e) { status.Text = e.Message; }
    }
    async Task End(string? message = null)
    {
        if (preview == null || busy) return;
        var current = preview;
        preview = null; busy = true;
        monitor.Stop(); Controls();
        try { await current.End(); }
        catch (Exception e) { message = e.Message; Accepted = false; }
        finally
        {
            busy = false;
            Idle();
            if (message != null) status.Text = message;
        }
    }
}
