using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;

namespace DogSC;

internal static class Desktop
{
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; }
    delegate bool WindowCallback(IntPtr hwnd, IntPtr data);
    delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, ref Rect bounds, IntPtr data);
    [DllImport("user32")] static extern bool EnumWindows(WindowCallback fn, IntPtr p);
    [DllImport("user32")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback fn, IntPtr p);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr h, ref MonitorInfo info);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder buffer, int n);
    [DllImport("user32")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32")] static extern IntPtr GetShellWindow();
    [DllImport("user32")] static extern bool EnumChildWindows(IntPtr parent, WindowCallback fn, IntPtr p);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr GetProp(IntPtr hwnd, string name);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr hwnd, string name);
    [DllImport("user32")] static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("dwmapi", EntryPoint = "DwmGetWindowAttribute")] static extern int DwmWindowBounds(IntPtr hwnd, int attr, out Rect bounds, int size);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr hwnd, out Rect r);
    [DllImport("user32")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] public static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32")] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mod, uint key);
    [DllImport("user32")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int vKey);
    public sealed record Source(string Name, string Kind, IntPtr Handle, Rect Bounds, uint ProcessId = 0) { public override string ToString() => Name; }

    // Normally the recorder restores its own windows, including when the
    // editor exits first. Repair an interrupted helper without ever showing
    // an item that was hidden before the user started recording.
    internal static void RestorePresentation(int helperId)
    {
        const string marker = "FoxRec.Presentation.Owner.v1";
        var desktop = GetShellWindow();
        if (desktop == IntPtr.Zero || GetWindowThreadProcessId(desktop, out uint shell) == 0) return;
        bool Restore(IntPtr hwnd, IntPtr arg)
        {
            if (GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == shell &&
                GetProp(hwnd, marker).ToInt64() == helperId && ShowWindowAsync(hwnd, 8))
                RemoveProp(hwnd, marker);
            return true;
        }
        EnumWindows((hwnd, _) =>
        {
            if (GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == shell)
            {
                Restore(hwnd, IntPtr.Zero);
                EnumChildWindows(hwnd, Restore, IntPtr.Zero);
            }
            return true;
        }, IntPtr.Zero);
    }

    // All coordinates are physical pixels. A window may span two displays
    // without falling off screen, or cross a gap in an L-shaped desktop.
    internal static bool FullyOnScreen(Rect window, IReadOnlyList<Rect> displays)
    {
        if (window.R <= window.L || window.B <= window.T) return false;
        var edges = displays.SelectMany(r => new[] { r.L, r.R })
            .Where(x => x > window.L && x < window.R).Append(window.L).Append(window.R)
            .Distinct().Order().ToArray();
        var topDown = displays.OrderBy(r => r.T).ToArray();
        for (int i = 1; i < edges.Length; ++i)
        {
            int covered = window.T;
            foreach (var r in topDown)
            {
                if (r.T > covered) break;
                if (r.L <= edges[i - 1] && r.R >= edges[i]) covered = Math.Max(covered, r.B);
                if (covered >= window.B) break;
            }
            if (covered < window.B) return false;
        }
        return true;
    }
    // After capture has started a hidden or minimized window is still
    // owned by the same application. Only an invalid or reassigned HWND
    // should route the recording bar into the save-and-timeout path.
    internal static bool WindowEnded(Source source) =>
        source.Kind == "window" && (GetWindowThreadProcessId(source.Handle, out var pid) == 0 ||
            source.ProcessId != 0 && pid != source.ProcessId);

    public static bool StillAvailable(Source source)
    {
        if (source.Kind == "camera") return true;
        if (source.Kind == "window")
            return GetWindowThreadProcessId(source.Handle, out uint pid) != 0 && pid == source.ProcessId && IsWindowVisible(source.Handle) && !IsIconic(source.Handle);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(source.Handle, ref info) && info.Monitor.Equals(source.Bounds);
    }
    public static List<Source> Sources()
    {
        var list = new List<Source>();
        bool Monitor(IntPtr h, IntPtr dc, ref Rect r, IntPtr arg)
        {
            var m = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(h, ref m) && r.R > r.L && r.B > r.T)
                list.Add(new($"{m.Name.Replace(@"\\.\", "")}    {r.R - r.L} × {r.B - r.T}", "monitor", h, r));
            return true;
        }
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, Monitor, IntPtr.Zero);
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == Environment.ProcessId || !IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h, out var r) || r.R - r.L < 4 || r.B - r.T < 4) return true;
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            if (DwmWindowBounds(h, 9, out var precise, Marshal.SizeOf<Rect>()) == 0 && precise.R > precise.L && precise.B > precise.T) r = precise;
            var title = new StringBuilder(512); GetWindowText(h, title, 512);
            if (title.Length > 0 && title.ToString() != "Program Manager") list.Add(new(title.ToString(), "window", h, r, pid));
            return true;
        }, IntPtr.Zero); return list;
    }
    public static void PositionOverlay(Window window, Source source, bool upperRight = false, bool topCenter = false)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var monitor = source.Kind == "monitor" ? source.Handle : MonitorFromWindow(source.Kind == "window" ? source.Handle : hwnd, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) { RecorderIsland.Locate(window); return; }
        void Position()
        {
            if (!window.IsLoaded || !GetWindowRect(hwnd, out var rect)) return;
            var area = info.Work;
            int gap = (int)(24 * Math.Max(1, GetDpiForWindow(hwnd) / 96d));
            int w = rect.R - rect.L, h = rect.B - rect.T;
            int x = upperRight ? area.R - w - gap : (area.L + area.R - w) / 2;
            int y = upperRight || topCenter ? area.T + gap : area.B - h - gap;
            SetWindowPos(hwnd, new IntPtr(-1), Math.Max(area.L, x), Math.Max(area.T, y), 0, 0, 0x11);
        }
        Position();
        // The first move can generate WM_DPICHANGED. Re-read physical size.
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)Position);
    }
    public static void Place(Window window, Rect r) =>
        SetWindowPos(new WindowInteropHelper(window).Handle, new IntPtr(-1), r.L, r.T, r.R - r.L, r.B - r.T, 0);
    public static void CenterOn(Window window, Rect bounds)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (GetWindowRect(handle, out var rect))
            SetWindowPos(handle, new IntPtr(-1), (bounds.L + bounds.R - rect.R + rect.L) / 2,
                         (bounds.T + bounds.B - rect.B + rect.T) / 2, 0, 0, 1);
    }

}

internal sealed class RecordingBar : Window
{
    readonly string folder; readonly Process capture;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly TextBlock clock = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = DS.PrimaryText };
    readonly System.Windows.Shapes.Ellipse statusDot = new() { Fill = DS.Recording, Width = 8, Height = 8, Margin = new Thickness(0, 0, 9, 0) };
    readonly StackPanel pausedBars = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 9, 0),
        VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly TextBlock markerBadge = new() { FontSize = 9, FontWeight = FontWeights.Bold, Foreground = DS.PrimaryText, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0), Visibility = Visibility.Collapsed };
    readonly Button pauseBtn;
    readonly bool manualMotion;
    readonly (uint Mod, uint Vk, string Label) focusKey = SettingsStore.ManualFocusHotkeySpec();
    readonly List<(double Start, double End)> manualFocusSpans = [];
    double? manualFocusStart;
    bool focusHotkeyRegistered, focusKeyWasDown;
    DispatcherTimer? focusPollTimer;
    Border? focusPill;
    TextBlock? focusPillText;
    ContentControl? focusIconHost;
    Teleprompter? notes;
    readonly string? micTrack;
    readonly Desktop.Source target;
    readonly CameraMonitor? preview;
    readonly int presentation;
    readonly CaptureStatus? stats;
    internal CaptureStatus? Statistics => finished ? null : stats;
    internal int? CaptureExitCode { get; private set; }
    bool spaceWarned;
    double? stopAt;
    bool finished, isPaused, stopPending, acknowledgedPause, affinityOk;
    readonly CaptureJournal journal = new();
    readonly MicrophoneNotice micNotice = new();
    double acknowledgedSeconds;
    TextBlock? notification;
    readonly long startup = Stopwatch.GetTimestamp();
    string exitAction = "complete"; // "complete" | "discard" | "restart"
    long epoch;
    double pausedSeconds;
    long pauseStartedTicks, stopRequestedTicks;
    int markerCount;
    public Action<string>? Completed;
    public Action? Discarded;
    public Action? RestartRequested;

    public RecordingBar(string dir, Desktop.Source source, Desktop.Rect? crop, int fps, int mask,
        bool? compatibility = null, bool? hevc = null, bool? manual = null, bool? sourceTiming = null, bool? halfSize = null)
    {
        target = source;
        folder = dir; Directory.CreateDirectory(dir);
        if ((mask & 2) != 0) micTrack = Path.Combine(dir, "mic.wav");
        manualMotion = source.Kind != "camera" && (manual ?? SettingsStore.ManualMotionMode);
        if (manualMotion)
        {
            try { File.WriteAllText(Path.Combine(folder, "manual-focus.txt"), "# manual" + Environment.NewLine); } catch { }
        }
        Title = "FoxRec"; RecorderIsland.Configure(this); Loaded += (_, _) => Desktop.PositionOverlay(this, source);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Height = 48, Margin = new Thickness(16, 0, 6, 0) };
        var controls = new StackPanel();
        notification = DS.Text("", 11, DS.DestructiveInk);
        notification.Margin = new Thickness(20, 8, 20, 0);
        notification.TextWrapping = TextWrapping.Wrap;
        notification.MaxWidth = 310;
        notification.Visibility = Visibility.Collapsed;
        controls.Children.Add(notification);
        controls.Children.Add(panel);
        Content = RecorderIsland.Shell(controls);
        panel.Children.Add(statusDot);
        var amber = SwiftViews.ColorBrush("#E59C2E");
        pausedBars.Children.Add(new Border { Background = amber, Width = 3, Height = 10, CornerRadius = new CornerRadius(1) });
        pausedBars.Children.Add(new Border { Background = amber, Width = 3, Height = 10, CornerRadius = new CornerRadius(1), Margin = new Thickness(2, 0, 0, 0) });
        System.Windows.Automation.AutomationProperties.SetName(pausedBars, L.Text("已暂停", "Paused"));
        panel.Children.Add(pausedBars);
        clock.MinWidth = 56; clock.FontSize = 15; clock.Margin = new Thickness(0, 0, 8, 0); panel.Children.Add(clock);
        try { stats = new CaptureStatus(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Warn(e.Message); }
        if (stats != null)
        {
            stats.Attach(panel, mask);
            controls.Children.Add(stats.Report);
            clock.Cursor = Cursors.Hand;
            clock.ToolTip = L.Text("点击查看实际帧率和磁盘余量", "Click for frame rate and free disk space");
            clock.MouseLeftButtonUp += (_, _) => { stats.Visible = !stats.Visible; stats.Update(epoch == 0 ? 0 : Elapsed(), isPaused, stopAt); };
        }

        if (manualMotion)
        {
            focusIconHost = new ContentControl
            {
                Content = SwiftViews.Shared.Icon("target", 13, DS.SecondaryText),
                VerticalAlignment = VerticalAlignment.Center,
                IsTabStop = false
            };
            focusPillText = new TextBlock
            {
                Text = focusKey.Label, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                Foreground = DS.SecondaryText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0)
            };
            var fRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            fRow.Children.Add(focusIconHost);
            fRow.Children.Add(focusPillText);
            focusPill = new Border
            {
                Background = DS.ControlWell, CornerRadius = new CornerRadius(13), Height = 26,
                Padding = new Thickness(9, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center, Child = fRow
            };
            var focusBtn = SwiftViews.Hit(
                L.Text($"手动聚焦跟踪 ({focusKey.Label})", $"Manual focus follow ({focusKey.Label})"),
                "recorder.recording.manual-focus", focusPill, _ => ToggleManualFocus());
            focusBtn.Height = 36; focusBtn.Margin = new Thickness(0, 0, 4, 0);
            panel.Children.Add(focusBtn);
        }

        var markerFace = new Grid { Width = 36, Height = 36 };
        markerFace.Children.Add(SwiftViews.Shared.Icon("bookmark", 15, DS.PrimaryText));
        markerFace.Children.Add(markerBadge);
        var markerBtn = SwiftViews.Hit(L.Text("标记", "Mark"), "recorder.recording.marker", markerFace, _ => Mark());
        markerBtn.Width = markerBtn.Height = 36; panel.Children.Add(markerBtn);

        var notesBtn = SwiftViews.Hit(L.Text("提词器", "Teleprompter"), "recorder.recording.notes", SwiftViews.Shared.Icon("pencil", 15, DS.PrimaryText), _ => Notes());
        notesBtn.Width = notesBtn.Height = 36; panel.Children.Add(notesBtn);

        pauseBtn = SwiftViews.Hit(L.Text("暂停录制", "Pause recording"), "recorder.recording.pause-resume", SwiftViews.Shared.Icon("pause", 15, DS.PrimaryText), _ => TogglePause());
        pauseBtn.Width = pauseBtn.Height = 36; panel.Children.Add(pauseBtn);

        var moreBtn = SwiftViews.Hit(L.Text("更多录制操作", "More recording actions"), "recorder.recording.more", MoreDots(), ShowMoreMenu);
        moreBtn.Width = 32; moreBtn.Height = 36; panel.Children.Add(moreBtn);

        var stopEl = SwiftViews.Shared.Draw(SwiftViews.Shared.Stop, new() { Invoke = (_, _, _) =>
        {
            if (!stopPending && epoch != 0 && !isPaused) LastStopClick = Elapsed();
            Stop("complete");
        } });
        stopEl.Margin = new Thickness(4, 0, 0, 0);
        panel.Children.Add(stopEl);

        var grip = SwiftViews.Shared.Setup["display"][0];
        ViewNode FindGrip(ViewNode node)
        {
            if (node.Id == "recorder.window-drag-grip") return node;
            foreach (var n in node.Children) if (HasGrip(n)) return FindGrip(n);
            throw new InvalidOperationException("Missing recorder grip");
        }
        bool HasGrip(ViewNode n) => n.Id == "recorder.window-drag-grip" || n.Children.Any(HasGrip);
        panel.Children.Add(SwiftViews.Shared.Draw(FindGrip(grip), new() { Drag = DragMove }));

        var r = crop ?? default;
        var psi = new ProcessStartInfo(CaptureDevices.Helper) { UseShellExecute = false, CreateNoWindow = true };
        string backend = source.Kind == "monitor" && (compatibility ?? SettingsStore.CompatibilityCapture) ? "desktop" : source.Kind;
        foreach (var v in new[] { dir, backend, source.Handle.ToInt64().ToString(), r.L.ToString(), r.T.ToString(), (r.R - r.L).ToString(), (r.B - r.T).ToString(), fps.ToString(), mask.ToString(), Environment.ProcessId.ToString(),
            SettingsStore.Device(1), SettingsStore.Device(2), SettingsStore.Device(4),
            (hevc ?? SettingsStore.CaptureHevc) ? "hevc" : "h264", SettingsStore.CompactWindow ? "1" : "0" }) psi.ArgumentList.Add(v);
        uint audioApp = CaptureDevices.ApplicationId(source, mask, SettingsStore.WindowAudioOnly);
        if ((mask & 4) != 0)
        {
            try { SettingsStore.Studio.Save(dir, source.Kind == "camera"); }
            catch (Exception ex) { Warn(ex.Message); }
            try { preview = new CameraMonitor { Profile = SettingsStore.Studio }; }
            catch (Exception ex) { Warn(ex.Message); }
        }
        psi.ArgumentList.Add(preview?.Name ?? "");
        psi.ArgumentList.Add(stats?.Name ?? "");
        psi.ArgumentList.Add((mask & 4) != 0 ? SettingsStore.Studio.Height.ToString() : "0");
        string timing = backend is "monitor" or "window" or "desktop" && (sourceTiming ?? SettingsStore.SourceTiming) ? "source" : "fixed";
        if (!SettingsStore.GpuCaptureColor) timing += "-cpu";
        if (backend != "camera" && (halfSize ?? SettingsStore.HalfCapture)) timing += "-half";
        psi.ArgumentList.Add(timing);
        presentation = source.Kind == "monitor"
            ? (SettingsStore.HideDesktopIcons ? 1 : 0) | (SettingsStore.HideTaskbar ? 2 : 0) : 0;
        psi.ArgumentList.Add(presentation.ToString());
        if (audioApp != 0) psi.ArgumentList.Add(audioApp.ToString(System.Globalization.CultureInfo.InvariantCulture));
        try { capture = Process.Start(psi) ?? throw new IOException("Capture process unavailable"); }
        catch { preview?.Dispose(); stats?.Dispose(); throw; }
        if (preview != null && SettingsStore.ShowCameraPreview)
            Loaded += (_, _) => { if (!preview.Show(source)) Warn(L.Text("摄像头预览无法排除，已隐藏。", "Camera preview hidden. Exclusion unavailable.")); };
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            affinityOk = Desktop.SetWindowDisplayAffinity(h, 0x11);
            if (!affinityOk) Warn(L.Text("无法排除悬浮窗，请将录制条移出录制区域。", "Move this bar outside the capture area. Overlay exclusion failed."));
            if (!Desktop.RegisterHotKey(h, 1, 0x4003, 0x4D))
                Warn(L.Text("标记快捷键被占用，请点击标记按钮。", "Marker shortcut is in use. Use the marker button."));
            if (!Desktop.RegisterHotKey(h, 3, 0x4003, 0x50))
                Warn(L.Text("暂停快捷键被占用，请点击暂停按钮。", "Pause shortcut is in use. Use the pause button."));
            if (!Desktop.RegisterHotKey(h, 4, 0x4003, 0x53))
                Warn(L.Text("停止快捷键被占用，请点击停止按钮。", "Stop shortcut is in use. Use the stop button."));
            if (manualMotion)
            {
                focusHotkeyRegistered = Desktop.RegisterHotKey(h, 2, focusKey.Mod | 0x4000u, focusKey.Vk);
                if (!focusHotkeyRegistered)
                {
                    focusPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
                    focusPollTimer.Tick += (_, _) => PollManualFocusHotkey();
                    focusPollTimer.Start();
                }
            }
            HwndSource.FromHwnd(h)?.AddHook(Hook);
        };
        if (source.Kind == "camera") Loaded += (_, _) => { if (affinityOk) Notes(); };
        Closing += (_, e) => { if (!finished) { e.Cancel = true; Stop("complete"); } };
        timer.Tick += (_, _) => Tick(); timer.Start(); clock.Text = L.Text("正在准备…", "Preparing…");
    }

    static FrameworkElement MoreDots()
    {
        var g = new Grid { Width = 16, Height = 16 };
        for (int i = 0; i < 3; i++)
            g.Children.Add(new System.Windows.Shapes.Ellipse { Width = 3, Height = 3, Fill = DS.SecondaryText, HorizontalAlignment = HorizontalAlignment.Center, RenderTransform = new TranslateTransform((i - 1) * 5, 0) });
        return g;
    }

    void ShowMoreMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Top };
        var memo = new MenuItem { Header = L.Text("悬浮备忘录", "Floating memo") };
        memo.Click += (_, _) => FloatingMemo.Open(this, Stamp, true, Warn);
        menu.Items.Add(memo);
        var duration = new MenuItem { Header = L.Text("定时停止", "Stop after"), IsEnabled = ReadyForCommands };
        foreach (int minutes in new[] { 0, 1, 5, 10, 15, 30, 60, 90, 120 })
        {
            var opt = new MenuItem { Header = minutes == 0 ? L.Text("不限时", "No time limit") : L.Text($"再录 {minutes} 分钟", $"{minutes} more min") };
            opt.Click += (_, _) => SetStopTimer(minutes * 60);
            duration.Items.Add(opt);
        }
        duration.SubmenuOpened += (_, _) =>
        {
            if (PresentationSource.FromVisual((MenuItem)duration.Items[0]) is HwndSource flyout)
                Desktop.SetWindowDisplayAffinity(flyout.Handle, 0x11);
        };
        menu.Items.Add(duration);
        if (stats != null)
        {
            var details = new MenuItem { Header = L.Text("帧率和磁盘余量", "Frame rate and free space"), IsCheckable = true, IsChecked = stats.Visible };
            details.Click += (_, _) => stats.Visible = details.IsChecked;
            menu.Items.Add(details);
        }
        menu.Items.Add(new Separator());
        var restart = new MenuItem { Header = L.Text("重新录制…", "Restart recording…") };
        restart.Click += (_, _) =>
        {
            if (MessageBox.Show(L.Text("停止当前录制并重新开始？当前素材将移到回收站。", "Discard this take and restart with the same settings?"), "FoxRec", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                Stop("restart");
        };
        var discard = new MenuItem { Header = L.Text("丢弃这次录制…", "Discard recording…") };
        discard.Click += (_, _) =>
        {
            if (MessageBox.Show(L.Text("将这次录制移到回收站并返回录制条？", "Move this recording to the Recycle Bin and return to setup?"), "FoxRec", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                Stop("discard");
        };
        if (preview != null)
        {
            var toggle = new MenuItem { Header = L.Text("摄像头预览", "Camera preview"), IsChecked = preview.Visible, IsCheckable = true };
            toggle.Click += (_, _) =>
            {
                if (preview.Visible) preview.Hide();
                else if (!preview.Show(target)) Warn(L.Text("无法排除摄像头预览。", "Cannot exclude camera preview."));
            };
            menu.Items.Add(toggle);
            var shapeMenu = new MenuItem { Header = L.Text("预览形状", "Preview shape") };
            foreach (var shape in CameraMonitor.Shapes())
            {
                var choice = new MenuItem { Header = shape.Label, IsChecked = SettingsStore.CameraShape == shape.Value };
                choice.Click += (_, _) => { SettingsStore.CameraShape = shape.Value; preview.FitOverlay(); };
                shapeMenu.Items.Add(choice);
            }
            menu.Items.Add(shapeMenu);
        }
        menu.Opened += (_, _) =>
        {
            if (PresentationSource.FromVisual(menu) is HwndSource window) Desktop.SetWindowDisplayAffinity(window.Handle, 0x11);
        };
        menu.Items.Add(restart); menu.Items.Add(discard);
        menu.IsOpen = true;
    }

    internal void SetStopTimer(double activeSeconds)
    {
        if (!ReadyForCommands) return;
        stopAt = activeSeconds > 0 ? Elapsed() + activeSeconds : null;
        if (stats != null) stats.Visible = true;
        if (stopAt == null && stats == null) Warn(L.Text("已取消定时停止", "Time limit cancelled"));
    }
    internal double? StopTime => stopAt;

    internal bool IsPaused => isPaused;
    internal bool Saving => stopPending || finished;
    internal bool ReadyForCommands => !Saving && epoch != 0;
    internal void TrayPause() { if (ReadyForCommands) TogglePause(); }
    internal void TrayMark() { if (ReadyForCommands) Mark(); }
    internal double? LastStopClick { get; private set; }
    internal void TrayStop() { if (!Saving) Stop("complete"); }

    void TogglePause()
    {
        if (epoch == 0 || stopPending || File.Exists(Path.Combine(folder, ".stop"))) return;
        string pFile = Path.Combine(folder, ".pause");
        if (!isPaused)
        {
            try { File.WriteAllText(pFile, ""); }
            catch (Exception e) { Warn(e.Message); return; }
            isPaused = true; pauseStartedTicks = Stopwatch.GetTimestamp();
            statusDot.Visibility = Visibility.Collapsed;
            pausedBars.Visibility = Visibility.Visible;
            clock.Foreground = DS.SecondaryText;
            pauseBtn.Content = SwiftViews.Shared.Icon("play", 15, DS.PrimaryText);
            pauseBtn.ToolTip = L.Text("继续录制", "Resume recording");
            System.Windows.Automation.AutomationProperties.SetName(pauseBtn, L.Text("继续录制", "Resume recording"));
        }
        else
        {
            try { File.Delete(pFile); }
            catch (Exception e) { Warn(e.Message); return; }
            pausedSeconds += (Stopwatch.GetTimestamp() - pauseStartedTicks) / (double)Stopwatch.Frequency;
            isPaused = false;
            pausedBars.Visibility = Visibility.Collapsed;
            statusDot.Visibility = Visibility.Visible;
            statusDot.Fill = DS.Recording;
            SurfaceMotion.Record(statusDot);
            clock.Foreground = DS.PrimaryText;
            pauseBtn.Content = SwiftViews.Shared.Icon("pause", 15, DS.PrimaryText);
            pauseBtn.ToolTip = L.Text("暂停录制", "Pause recording");
            System.Windows.Automation.AutomationProperties.SetName(pauseBtn, L.Text("暂停录制", "Pause recording"));
        }
        notes?.RecordingPause(isPaused);
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x312)
        {
            int id = w.ToInt32();
            if (id == 1) { Mark(); handled = true; }
            else if (id == 2) { ToggleManualFocus(); handled = true; }
            else if (id == 3) { TogglePause(); handled = true; }
            else if (id == 4) { Stop("complete"); handled = true; }
        }
        return IntPtr.Zero;
    }
    void PollManualFocusHotkey()
    {
        if (!manualMotion || isPaused || stopPending) { focusKeyWasDown = false; return; }
        bool altRequired = (focusKey.Mod & 1) != 0;
        bool ctrlRequired = (focusKey.Mod & 2) != 0;
        bool altDown = (Desktop.GetAsyncKeyState(0x12) & 0x8000) != 0;
        bool ctrlDown = (Desktop.GetAsyncKeyState(0x11) & 0x8000) != 0;
        bool vkDown = (Desktop.GetAsyncKeyState((int)focusKey.Vk) & 0x8000) != 0;
        bool down = vkDown && (!altRequired || altDown) && (!ctrlRequired || ctrlDown);
        if (down && !focusKeyWasDown) ToggleManualFocus();
        focusKeyWasDown = down;
    }
    void UpdateFocusPillVisual(bool active)
    {
        if (focusPill == null || focusPillText == null) return;
        focusPill.Background = active ? SwiftViews.ColorBrush("#2F80ED") : DS.ControlWell;
        focusPillText.Foreground = active ? Brushes.White : DS.SecondaryText;
        focusPillText.Text = active ? L.Text("聚焦中", "Focused") : focusKey.Label;
        if (focusIconHost != null)
            focusIconHost.Content = SwiftViews.Shared.Icon("target", 13, active ? Brushes.White : DS.SecondaryText);
    }
    void ToggleManualFocus()
    {
        if (!manualMotion || epoch <= 0 || isPaused || stopPending) return;
        if (manualFocusStart == null)
        {
            manualFocusStart = Elapsed();
            UpdateFocusPillVisual(true);
        }
        else
        {
            FinishManualFocusSpan();
        }
    }
    void FinishManualFocusSpan()
    {
        if (!manualMotion || manualFocusStart == null) return;
        double s = manualFocusStart.Value;
        double e = Elapsed();
        manualFocusStart = null;
        UpdateFocusPillVisual(false);
        if (e - s >= 0.05)
        {
            manualFocusSpans.Add((s, e));
            SaveManualFocusFile();
        }
    }
    void SaveManualFocusFile()
    {
        if (!manualMotion) return;
        var lines = new List<string> { "# manual" };
        foreach (var (s, e) in manualFocusSpans)
            lines.Add($"{Tools.N(s)},{Tools.N(e)}");
        try { File.WriteAllLines(Path.Combine(folder, "manual-focus.txt"), lines); } catch { }
    }
    void Mark() => Stamp();
    double? Stamp()
    {
        if (epoch <= 0 || stopPending || isPaused) return null;
        double value = Elapsed();
        try { File.AppendAllText(Path.Combine(folder, "markers.txt"), Tools.N(value) + Environment.NewLine); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Warn(e.Message); return null; }
        markerCount++;
        markerBadge.Text = markerCount.ToString();
        markerBadge.Visibility = Visibility.Visible;
        return value;
    }
    double Elapsed()
    {
        ReadClock();
        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - epoch / 1e7;
        double livePause = isPaused ? (Stopwatch.GetTimestamp() - pauseStartedTicks) / (double)Stopwatch.Frequency : 0;
        return Math.Max(0, now - pausedSeconds - livePause);
    }
    void Warn(string message)
    {
        if (notification == null) return;
        notification.Text = message;
        notification.Visibility = Visibility.Visible;
    }
    void Notes()
    {
        if (notes != null) { notes.Activate(); return; }
        var prompt = new Teleprompter(microphone: micTrack);
        prompt.Closed += (_, _) => notes = null;
        notes = prompt;
        prompt.RecordingPause(isPaused);
        prompt.Show();
        if (!prompt.Excluded)
        {
            prompt.Close();
            Warn(L.Text("无法从录制中排除提词器，已关闭。", "Unable to exclude the teleprompter. It was closed."));
        }
    }
    void ReadClock()
    {
        // The local stopwatch gives immediate feedback. Reconcile it with
        // capture acknowledgements before persisting markers or focus spans.
        var path = Path.Combine(folder, "clock.txt");
        if (acknowledgedPause == isPaused && acknowledgedSeconds == pausedSeconds) return;
        try
        {
            using var input = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            string[] parts = input.ReadToEnd().Split(' ');
            if (parts.Length != 2 || !long.TryParse(parts[0], out long total) || !long.TryParse(parts[1], out long pausedAt)) return;
            if (isPaused != (pausedAt > 0)) return;
            acknowledgedPause = isPaused;
            acknowledgedSeconds = pausedSeconds = total / 1e7;
            if (isPaused) pauseStartedTicks = (long)(pausedAt / 1e7 * Stopwatch.Frequency);
        }
        catch (IOException) { }
    }
    void Stop(string mode)
    {
        if (stopPending) return;
        FinishManualFocusSpan();
        exitAction = mode;
        string sFile = Path.Combine(folder, ".stop");
        stopPending = true;
        micNotice.Dismiss();
        notes?.Close();
        stopRequestedTicks = Stopwatch.GetTimestamp();
        pausedBars.Visibility = Visibility.Collapsed;
        statusDot.Visibility = Visibility.Visible;
        statusDot.Fill = DS.SecondaryText;
        pauseBtn.IsEnabled = false;
        try { File.WriteAllText(sFile, ""); }
        catch (Exception e) { Warn(e.Message); }
        clock.Text = L.Text("正在保存…", "Saving…");
    }
    void Tick()
    {
        if (capture.HasExited)
        {
            CaptureExitCode = capture.ExitCode;
            if (presentation != 0) Desktop.RestorePresentation(capture.Id);
            FinishManualFocusSpan();
            focusPollTimer?.Stop();
            timer.Stop(); finished = true;
            var hwnd = new WindowInteropHelper(this).Handle;
            Desktop.UnregisterHotKey(hwnd, 1);
            Desktop.UnregisterHotKey(hwnd, 3);
            Desktop.UnregisterHotKey(hwnd, 4);
            if (focusHotkeyRegistered) { Desktop.UnregisterHotKey(hwnd, 2); focusHotkeyRegistered = false; }
            micNotice.Dismiss();
            notes?.Close(); preview?.Dispose(); stats?.Dispose(); capture.Dispose(); Close();
            if (exitAction is "discard" or "restart")
            {
                try { Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); }
                catch { }
                if (exitAction == "restart") RestartRequested?.Invoke(); else Discarded?.Invoke();
                return;
            }
            Completed?.Invoke(folder);
            return;
        }
        if (!stopPending && Desktop.WindowEnded(target))
            Stop("complete");
        if (stopPending)
        {
            double waitSec = (Stopwatch.GetTimestamp() - stopRequestedTicks) / (double)Stopwatch.Frequency;
            if (waitSec > 20.0)
            {
                try { File.AppendAllText(Path.Combine(folder, "capture.log"), "Capture finalize timed out. Check the recovered recording." + Environment.NewLine); } catch { }
                try { capture.Kill(entireProcessTree: true); } catch { }
            }
            return;
        }
        var path = Path.Combine(folder, "epoch.txt");
        if (epoch == 0 && File.Exists(path))
        {
            try { if (long.TryParse(File.ReadAllText(path), out epoch) && epoch > 0 && !stopPending) SurfaceMotion.Record(statusDot); }
            catch (IOException) { }
        }
        if (epoch == 0 && Stopwatch.GetElapsedTime(startup).TotalSeconds > 24)
        {
            Warn(L.Text("录制初始化超时，请检查设备与系统权限。", "Capture timed out. Check your device and Windows permissions."));
            Stop("complete");
        }
        string? warning = null;
        MicrophoneNotice.State? micState = null;
        foreach (string message in journal.Read(Path.Combine(folder, "capture.log")))
        {
            warning = CaptureMessages.Explain(message);
            if (!stopPending && micTrack != null && MicrophoneNotice.Parse(message) is { } state)
                micState = state;
        }
        if (micState != null)
        {
            micNotice.Show(micState.Value);
            if (micState == MicrophoneNotice.State.Lost)
                warning = L.Text("麦克风录音已停止。录制仍在继续，请检查设备与权限。", "Microphone stopped. Recording continues. Check device and permissions.");
            else if (micState == MicrophoneNotice.State.Reconnecting)
                warning = L.Text("麦克风已断开，正在重连原设备。", "Microphone disconnected. Reconnecting to the same device.");
            else warning = L.Text("麦克风已重新连接。", "Microphone reconnected.");
        }
        if (warning != null) Warn(warning);
        if (epoch > 0)
        {
            ReadClock();
            double seconds = Elapsed();
            clock.Text = Editor.Timecode(seconds)[..^3];
            stats?.Update(seconds, isPaused, stopAt);
            if (!spaceWarned && stats?.FreeMiB is >= 0 and < 1024)
            {
                spaceWarned = true;
                Warn(L.Text("可用空间不足 1 GB，建议尽快保存。", "Less than 1 GB free. Save the take soon."));
            }
            if (!isPaused && stopAt is double limit && seconds >= limit) Stop("complete");
        }
    }
}
