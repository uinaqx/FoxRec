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
using Rectangle = System.Windows.Shapes.Rectangle;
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
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr hwnd, out Rect r);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] public static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32")] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mod, uint key);
    [DllImport("user32")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int vKey);
    public sealed record Source(string Name, string Kind, IntPtr Handle, Rect Bounds) { public override string ToString() => Name; }
    public static List<Source> Sources()
    {
        var list = new List<Source>(); bool Monitor(IntPtr h, IntPtr dc, ref Rect r, IntPtr arg) { var m = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() }; GetMonitorInfo(h, ref m); list.Add(new($"▣   {m.Name.Replace(@"\\.\", "")}    {r.R - r.L} × {r.B - r.T}", "monitor", h, r)); return true; }
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, Monitor, IntPtr.Zero);
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == Environment.ProcessId || !IsWindowVisible(h) || !GetWindowRect(h, out var r) || r.R - r.L < 4 || r.B - r.T < 4) return true;
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            var title = new StringBuilder(512); GetWindowText(h, title, 512); if (title.Length > 0 && title.ToString() != "Program Manager") list.Add(new("▢   " + title, "window", h, r)); return true;
        }, IntPtr.Zero); return list;
    }
    public static Rect? SelectArea(Window owner, Source display)
    {
        var r = display.Bounds; var win = new Window { Owner = owner, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = new SolidColorBrush(Color.FromArgb(105, 0, 0, 0)), Topmost = true, ShowInTaskbar = false, Cursor = System.Windows.Input.Cursors.Cross };
        var canvas = new Canvas(); win.Content = canvas;
        var border = new Rectangle { Stroke = Brushes.Turquoise, StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(30, 0, 255, 220)) };
        canvas.Children.Add(border); Point? start = null; Rect? result = null;
        win.SourceInitialized += (_, _) => SetWindowPos(new WindowInteropHelper(win).Handle, new IntPtr(-1), r.L, r.T, r.R - r.L, r.B - r.T, 0);
        win.MouseLeftButtonDown += (_, e) => { start = e.GetPosition(canvas); canvas.CaptureMouse(); };
        win.MouseMove += (_, e) => { if (start is not Point a) return; var b = e.GetPosition(canvas); Canvas.SetLeft(border, Math.Min(a.X, b.X)); Canvas.SetTop(border, Math.Min(a.Y, b.Y)); border.Width = Math.Abs(a.X - b.X); border.Height = Math.Abs(a.Y - b.Y); };
        win.MouseLeftButtonUp += (_, e) =>
        {
            if (start is not Point a) return; var b = e.GetPosition(canvas);
            int X(double x) => (int)Math.Clamp(Math.Round(x * (r.R - r.L) / canvas.ActualWidth), 0, r.R - r.L);
            int Y(double y) => (int)Math.Clamp(Math.Round(y * (r.B - r.T) / canvas.ActualHeight), 0, r.B - r.T);
            var box = new Rect { L = X(Math.Min(a.X, b.X)), T = Y(Math.Min(a.Y, b.Y)), R = X(Math.Max(a.X, b.X)), B = Y(Math.Max(a.Y, b.Y)) };
            if (box.R - box.L >= 4 && box.B - box.T >= 4) result = box; win.Close();
        };
        win.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) win.Close(); };
        win.ShowDialog(); return result;
    }
}

internal sealed class RecordingBar : Window
{
    readonly string folder; readonly Process capture;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly TextBlock clock = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = DS.PrimaryText };
    readonly System.Windows.Shapes.Ellipse statusDot = new() { Fill = DS.Recording, Width = 8, Height = 8, Margin = new Thickness(0, 0, 9, 0) };
    readonly TextBlock markerBadge = new() { FontSize = 9, FontWeight = FontWeights.Bold, Foreground = DS.PrimaryText, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0), Visibility = Visibility.Collapsed };
    readonly Button pauseBtn;
    readonly bool manualMotion = SettingsStore.ManualMotionMode;
    readonly (uint Mod, uint Vk, string Label) focusKey = SettingsStore.ManualFocusHotkeySpec();
    readonly List<(double Start, double End)> manualFocusSpans = [];
    double? manualFocusStart;
    bool focusHotkeyRegistered, focusKeyWasDown;
    DispatcherTimer? focusPollTimer;
    Border? focusPill;
    TextBlock? focusPillText;
    ContentControl? focusIconHost;
    Window? notes; bool finished, isPaused, stopPending;
    string exitAction = "complete"; // "complete" | "discard" | "restart"
    long epoch;
    double pausedSeconds;
    long pauseStartedTicks, stopRequestedTicks;
    int markerCount;
    public Action<string>? Completed;
    public Action? Discarded;
    public Action? RestartRequested;

    public RecordingBar(string dir, Desktop.Source source, Desktop.Rect? crop, int fps, int mask)
    {
        folder = dir; Directory.CreateDirectory(dir);
        if (manualMotion)
        {
            try { File.WriteAllText(Path.Combine(folder, "manual-focus.txt"), "# manual" + Environment.NewLine); } catch { }
        }
        Title = "FoxRec"; RecorderIsland.Configure(this); Loaded += (_, _) => RecorderIsland.Locate(this);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Height = 48, Margin = new Thickness(16, 0, 6, 0) };
        Content = RecorderIsland.Shell(panel);
        panel.Children.Add(statusDot);
        clock.MinWidth = 56; clock.FontSize = 15; clock.Margin = new Thickness(0, 0, 8, 0); panel.Children.Add(clock);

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

        var notesBtn = SwiftViews.Hit(L.Text("提词器", "Notes"), "recorder.recording.notes", SwiftViews.Shared.Icon("pencil", 15, DS.PrimaryText), _ => Notes());
        notesBtn.Width = notesBtn.Height = 36; panel.Children.Add(notesBtn);

        pauseBtn = SwiftViews.Hit(L.Text("暂停录制", "Pause recording"), "recorder.recording.pause-resume", SwiftViews.Shared.Icon("pause", 15, DS.PrimaryText), _ => TogglePause());
        pauseBtn.Width = pauseBtn.Height = 36; panel.Children.Add(pauseBtn);

        var moreBtn = SwiftViews.Hit(L.Text("更多录制操作", "More recording actions"), "recorder.recording.more", MoreDots(), ShowMoreMenu);
        moreBtn.Width = 32; moreBtn.Height = 36; panel.Children.Add(moreBtn);

        var stopEl = SwiftViews.Shared.Draw(SwiftViews.Shared.Stop, new() { Invoke = (_, _, _) => Stop("complete") });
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
        var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "FoxRec.Capture.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var v in new[] { dir, source.Kind, source.Handle.ToInt64().ToString(), r.L.ToString(), r.T.ToString(), (r.R - r.L).ToString(), (r.B - r.T).ToString(), fps.ToString(), mask.ToString(), Environment.ProcessId.ToString() }) psi.ArgumentList.Add(v);
        capture = Process.Start(psi) ?? throw new IOException("Capture process unavailable");
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Desktop.SetWindowDisplayAffinity(h, 0x11);
            Desktop.RegisterHotKey(h, 1, 3, 0x4D);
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
        menu.Items.Add(restart); menu.Items.Add(discard);
        menu.IsOpen = true;
    }

    void TogglePause()
    {
        if (epoch == 0 || File.Exists(Path.Combine(folder, ".stop"))) return;
        string pFile = Path.Combine(folder, ".pause");
        if (!isPaused)
        {
            File.WriteAllText(pFile, "");
            isPaused = true; pauseStartedTicks = Stopwatch.GetTimestamp();
            statusDot.Fill = SwiftViews.ColorBrush("#F5AD47");
            clock.Foreground = DS.SecondaryText;
            pauseBtn.Content = SwiftViews.Shared.Icon("play", 15, DS.PrimaryText);
            pauseBtn.ToolTip = L.Text("继续录制", "Resume recording");
            System.Windows.Automation.AutomationProperties.SetName(pauseBtn, L.Text("继续录制", "Resume recording"));
        }
        else
        {
            if (File.Exists(pFile)) File.Delete(pFile);
            pausedSeconds += (Stopwatch.GetTimestamp() - pauseStartedTicks) / (double)Stopwatch.Frequency;
            isPaused = false;
            statusDot.Fill = DS.Recording;
            clock.Foreground = DS.PrimaryText;
            pauseBtn.Content = SwiftViews.Shared.Icon("pause", 15, DS.PrimaryText);
            pauseBtn.ToolTip = L.Text("暂停录制", "Pause recording");
            System.Windows.Automation.AutomationProperties.SetName(pauseBtn, L.Text("暂停录制", "Pause recording"));
        }
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x312)
        {
            int id = w.ToInt32();
            if (id == 1) { Mark(); handled = true; }
            else if (id == 2) { ToggleManualFocus(); handled = true; }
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
    void Mark()
    {
        if (epoch <= 0) return;
        File.AppendAllText(Path.Combine(folder, "markers.txt"), Tools.N(Elapsed()) + Environment.NewLine);
        markerCount++;
        markerBadge.Text = markerCount.ToString();
        markerBadge.Visibility = Visibility.Visible;
    }
    double Elapsed()
    {
        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - epoch / 1e7;
        double livePause = isPaused ? (Stopwatch.GetTimestamp() - pauseStartedTicks) / (double)Stopwatch.Frequency : 0;
        return Math.Max(0, now - pausedSeconds - livePause);
    }
    void Notes()
    {
        if (notes != null) { notes.Activate(); return; }
        notes = new Window
        {
            Title = L.Text("悬浮提词器", "Floating notes"), Topmost = true, Width = 410, Height = 200,
            Background = DS.PanelSurface, FontFamily = App.InterfaceFont,
            Content = new TextBox
            {
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 17, Padding = new Thickness(14),
                BorderThickness = new Thickness(0), Background = DS.PanelSurface, Foreground = DS.PrimaryText
            }
        };
        notes.SourceInitialized += (_, _) => Desktop.SetWindowDisplayAffinity(new WindowInteropHelper(notes).Handle, 0x11);
        notes.Closed += (_, _) => notes = null; notes.Show();
    }
    void Stop(string mode)
    {
        FinishManualFocusSpan();
        exitAction = mode;
        string pFile = Path.Combine(folder, ".pause");
        try { if (File.Exists(pFile)) File.Delete(pFile); } catch { }
        string sFile = Path.Combine(folder, ".stop");
        if (!stopPending)
        {
            stopPending = true;
            stopRequestedTicks = Stopwatch.GetTimestamp();
            statusDot.Fill = DS.SecondaryText;
            pauseBtn.IsEnabled = false;
        }
        try { if (!File.Exists(sFile)) File.WriteAllText(sFile, ""); } catch { }
        clock.Text = L.Text("正在保存…", "Saving…");
    }
    void Tick()
    {
        if (capture.HasExited)
        {
            FinishManualFocusSpan();
            focusPollTimer?.Stop();
            timer.Stop(); finished = true;
            var hwnd = new WindowInteropHelper(this).Handle;
            Desktop.UnregisterHotKey(hwnd, 1);
            if (focusHotkeyRegistered) { Desktop.UnregisterHotKey(hwnd, 2); focusHotkeyRegistered = false; }
            notes?.Close(); capture.Dispose(); Close();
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
        if (stopPending)
        {
            double waitSec = (Stopwatch.GetTimestamp() - stopRequestedTicks) / (double)Stopwatch.Frequency;
            if (waitSec > 12.0)
            {
                try { File.AppendAllText(Path.Combine(folder, "capture.log"), "Capture finalize timed out; recovered recording." + Environment.NewLine); } catch { }
                try { capture.Kill(entireProcessTree: true); } catch { }
            }
            return;
        }
        var path = Path.Combine(folder, "epoch.txt");
        if (epoch == 0 && File.Exists(path)) { try { long.TryParse(File.ReadAllText(path), out epoch); } catch (IOException) { } }
        if (epoch > 0)
        {
            var span = TimeSpan.FromSeconds(Elapsed());
            clock.Text = span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"mm\:ss");
        }
    }
}
