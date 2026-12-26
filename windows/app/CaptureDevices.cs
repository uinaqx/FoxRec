using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

internal static class FileLocations
{
    public static void OpenFolder(string folder)
    {
        try
        {
            var path = Directory.CreateDirectory(folder).FullName;
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = false, ArgumentList = { path } });
        }
        catch (Exception e) { MessageBox.Show(e.Message, "FoxRec", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}

internal static class CaptureDevices
{
    internal sealed record Device(int Bit, string Id, string Label)
    {
        public override string ToString() => Label;
    }
    internal static string Helper => Path.Combine(AppContext.BaseDirectory, "FoxRec.Capture.exe");

    internal static List<Device> Parse(string lines)
    {
        var result = new List<Device>();
        foreach (string line in lines.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split('\t', 3);
            if (parts.Length != 3 || parts[1].Length == 0) continue;
            int bit = parts[0] switch { "system" => 1, "mic" => 2, "camera" => 4, _ => 0 };
            if (bit != 0 && !result.Any(d => d.Bit == bit && d.Id == parts[1]))
                result.Add(new(bit, parts[1], parts[2]));
        }
        return result;
    }
    internal static async Task<List<Device>> Enumerate()
    {
        using var process = Process.Start(new ProcessStartInfo(Helper, "--devices")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        }) ?? throw new IOException("Capture helper could not start");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var reg = timeout.Token.Register(() => Tools.Kill(process));
        string lines = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException(Text("无法读取设备列表", "Device list unavailable"));
        return Parse(lines);
    }
    internal static string ApplicationAudioHint => Text(
        "所选应用包含窗口所属进程和子进程，可能包括其他标签页。显示器和区域录制仍使用所选输出设备的全部声音。",
        "App audio includes the window process and its children, possibly other tabs. Display and area recordings use the whole output device.");
    internal static uint ApplicationId(Desktop.Source source, int mask, bool onlyApp)
    {
        if (!onlyApp || source.Kind != "window" || (mask & 1) == 0) return 0;
        if (source.ProcessId == 0) throw new InvalidOperationException(Text("请重新选择窗口后录制应用声音。", "Reselect the window to capture app audio."));
        return source.ProcessId;
    }
    public static FrameworkElement Settings() => DS.Section(Text("录制设备", "Recording devices"), [Picker(1, 2, 4)]);
    public static FrameworkElement Picker(params int[] bits)
    {
        var root = new StackPanel();
        var rows = new StackPanel();
        var state = DS.Text("", 11, DS.SecondaryText);
        state.TextWrapping = TextWrapping.Wrap;
        async void Refresh()
        {
            rows.Children.Clear();
            state.Text = Text("正在查找设备…", "Finding devices…");
            List<Device> items = [];
            string? error = null;
            try { items = await Enumerate(); }
            catch (Exception e) { error = e.Message; }
            if (!root.IsLoaded) return;
            rows.Children.Clear();
            foreach (int bit in bits)
            {
                string title = bit switch { 1 => Text("系统声音", "System audio"), 2 => Text("麦克风", "Microphone"), _ => Text("摄像头", "Camera") };
                var choices = items.Where(d => d.Bit == bit).ToList();
                choices.Insert(0, new(bit, "", bit == 4 ? Text("自动选择摄像头", "Automatic camera") : Text("系统默认设备", "System default")));
                string previous = SettingsStore.Device(bit);
                if (!choices.Any(d => d.Id == previous)) choices.Add(new(bit, previous, Text("上次选择的设备未连接", "Previous device offline")));
                var pick = new ComboBox
                {
                    ItemsSource = choices, SelectedItem = choices.First(d => d.Id == previous),
                    FontSize = 12, Padding = new Thickness(7, 5, 7, 5), MaxDropDownHeight = 220
                };
                AutomationProperties.SetName(pick, title);
                AutomationProperties.SetAutomationId(pick, $"recorder.device.{bit}");
                pick.SelectionChanged += (_, _) => { if (pick.SelectedItem is Device d) SettingsStore.SetDevice(bit, d.Id); };
                if (bits.Length > 1) rows.Children.Add(DS.Text(title, 11, DS.SecondaryText));
                rows.Children.Add(pick);
            }
            state.Text = error ?? (bits.Any(bit => items.All(d => d.Bit != bit))
                ? Text("部分设备未连接，请检查设备与系统权限。", "Check disconnected devices and Windows permissions.") : "");
        }
        root.Children.Add(rows);
        var links = new WrapPanel();
        links.Children.Add(DS.PillButton(Text("刷新", "Refresh"), Refresh, "refresh"));
        foreach (int bit in bits.Where(b => b != 1))
        {
            bool mic = bit == 2;
            var permission = DS.PillButton(mic ? Text("麦克风权限", "Mic privacy") : Text("摄像头权限", "Camera privacy"), () =>
            {
                try { Process.Start(new ProcessStartInfo(mic ? "ms-settings:privacy-microphone" : "ms-settings:privacy-webcam") { UseShellExecute = true }); }
                catch (Exception e) { state.Text = e.Message; }
            }, "shield");
            permission.Margin = new Thickness(4, 0, 0, 0);
            links.Children.Add(permission);
        }
        root.Children.Add(links);
        root.Children.Add(state);
        root.Loaded += (_, _) => Refresh();
        return root;
    }

    // Match frame.h and the ceiling in camera_modes.h. A camera recorded
    // alongside the screen uses AVC at up to 30 fps even for a 60 fps take.
    static long VideoBytes(int w, int h, int fps, bool hevc, bool compact) =>
        Math.Clamp((long)w * h * fps / (hevc ? (compact ? 12 : 8) : 5), 1_200_000L, 70_000_000L) * 60 / 8;

    internal static long CameraBytes(int height, int fps, bool hevc)
    {
        int h = height is 480 or 720 or 2160 ? height : 1080;
        return VideoBytes(h == 480 ? 854 : h * 16 / 9, h, fps, hevc, false);
    }

    static long AudioBytes(int inputs) =>
        ((inputs & 1) + ((inputs >> 1) & 1)) * 48000L * 4 * 60;

    internal static (int W, int H) ScreenSize(int w, int h, bool half)
    {
        static int Even(int pixels, bool reduced) => Math.Max(2, pixels / (reduced ? 4 : 2) * 2);
        return (Even(w, half), Even(h, half));
    }
    internal static string ScreenLabel(int w, int h)
    {
        var size = ScreenSize(w, h, SettingsStore.HalfCapture);
        return SettingsStore.HalfCapture ? $"{w}×{h} → {size.W}×{size.H}" : $"{w} × {h}";
    }
    internal static long BytesPerMinute(int w, int h, int fps, bool window, int inputs)
    {
        (w, h) = ScreenSize(w, h, SettingsStore.HalfCapture);
        long bytes = VideoBytes(w, h, fps, SettingsStore.CaptureHevc, window && SettingsStore.CompactWindow) + AudioBytes(inputs);
        if ((inputs & 4) != 0) bytes += CameraBytes(SettingsStore.Studio.Height, 30, false);
        return bytes;
    }
    internal static string Estimate(int w, int h, int fps, bool window, int inputs = 0)
        => $"{BytesPerMinute(w, h, fps, window, inputs) / 1e6:0} MB / " + Text("分钟", "min");

    internal static long? AvailableStorage()
    {
        try
        {
            var path = SettingsStore.ProjectsFolder;
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\") || Path.GetPathRoot(path) is not string root) return null;
            var drive = new DriveInfo(root);
            if (drive.DriveType is DriveType.Fixed or DriveType.Removable && drive.IsReady)
                return drive.AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    internal static string Capacity(long bytes, long? free)
    {
        string usage = Text($"预计 {bytes / 1e6:0} MB/分钟", $"Estimate {bytes / 1e6:0} MB/min");
        if (!free.HasValue || bytes <= 0) return usage;
        double minutes = Math.Floor(Math.Max(0, free.Value - 64L * 1024 * 1024) / (double)bytes);
        string duration = minutes >= 1 ? Text($"约可录 {minutes:0} 分钟", $"about {minutes:0} min left") :
            Text("余量不足 1 分钟", "less than 1 min left");
        return usage + "   ·   " + Text($"可用 {free.Value / 1e9:0.0} GB", $"{free.Value / 1e9:0.0} GB free") + "   ·   " + duration;
    }

    internal static bool RoomForTake(Window owner, Desktop.Source target, Desktop.Rect? crop, int fps, int mask)
    {
        var box = crop ?? target.Bounds;
        bool camera = target.Kind == "camera";
        long rate = camera ? CameraBytes(SettingsStore.Studio.Height, fps, SettingsStore.CaptureHevc) + AudioBytes(mask)
            : BytesPerMinute(box.R - box.L, box.B - box.T, fps, target.Kind == "window", mask);
        if (AvailableStorage() is not long free || free > rate + 64L * 1024 * 1024) return true;
        return MessageBox.Show(owner, Capacity(rate, free) + "\n\n" +
            Text("剩余空间较少，录制可能提前结束。仍要开始吗？", "Low disk space can end the recording early. Start anyway?"),
            "FoxRec", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    public static bool CountIn(Window owner, Desktop.Source target)
    {
        if (!SettingsStore.Countdown) return true;
        var number = DS.Text("3", 60, Brushes.White, FontWeights.SemiBold);
        number.HorizontalAlignment = HorizontalAlignment.Center;
        var panel = new StackPanel { Margin = new Thickness(18, 8, 18, 18) };
        panel.Children.Add(number);
        var win = new Window
        {
            Owner = owner, Title = Text("录制倒计时", "Recording countdown"),
            ShowInTaskbar = false, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new Border { Child = panel, Background = SwiftViews.ColorBrush("#EE212120"), CornerRadius = new CornerRadius(23) }
        };
        var cancel = DS.PillButton(Text("取消   Esc", "Cancel   Esc"), () => win.DialogResult = false, id: "recorder.cancel-countdown");
        cancel.IsCancel = true;
        panel.Children.Add(cancel);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        var clock = new Stopwatch();
        win.SourceInitialized += (_, _) => Desktop.SetWindowDisplayAffinity(new WindowInteropHelper(win).Handle, 0x11);
        win.ContentRendered += (_, _) =>
        {
            if (target.Kind != "camera") Desktop.CenterOn(win, target.Bounds);
            clock.Start(); timer.Start();
        };
        timer.Tick += (_, _) =>
        {
            int remaining = 3 - (int)clock.Elapsed.TotalSeconds;
            if (remaining <= 0) { timer.Stop(); win.DialogResult = true; }
            else number.Text = remaining.ToString();
        };
        win.Closed += (_, _) => timer.Stop();
        return win.ShowDialog() == true;
    }
}
