using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace DogSC;

internal sealed partial class Editor
{
    // A single double-buffered GDI paint avoids clear/present gaps in
    // compositors that redraw a WPF surface when another HWND is resized.
    sealed class ColorChart : Forms.Form
    {
        int phase;
        Drawing.Point pinnedSize;
        readonly bool fullSurface;
        [StructLayout(LayoutKind.Sequential)]
        struct MinMaxInfo
        {
            internal Drawing.Point Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack;
        }
        [DllImport("user32")]
        static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr window, IntPtr target, ref Drawing.Point origin, ref Drawing.Size size,
            IntPtr source, ref Drawing.Point at, uint key, IntPtr blend, uint flags);
        [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr bitmap);
        [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32")] static extern bool DeleteObject(IntPtr obj);
        protected override Forms.CreateParams CreateParams
        {
            get
            {
                var args = base.CreateParams;
                if (fullSurface) args.ExStyle |= 0x80000; // WS_EX_LAYERED
                return args;
            }
        }
        // Ordinary GDI painting is clipped to the physical desktop. On a
        // 1024x768 runner both 4K probes are outside that rectangle. Present
        // an entire opaque bitmap, including off-screen corners, atomically.
        void Present(Drawing.Point origin)
        {
            var size = new Drawing.Size(pinnedSize.X, pinnedSize.Y);
            using var pixels = new Drawing.Bitmap(size.Width, size.Height, Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Drawing.Graphics.FromImage(pixels)) PaintChart(g, size);
            var bitmap = pixels.GetHbitmap();
            var dc = CreateCompatibleDC(IntPtr.Zero);
            var before = SelectObject(dc, bitmap);
            try
            {
                var zero = new Drawing.Point();
                if (dc == IntPtr.Zero || before == IntPtr.Zero || !UpdateLayeredWindow(Handle, IntPtr.Zero, ref origin,
                    ref size, dc, ref zero, 0, IntPtr.Zero, 4 /* ULW_OPAQUE */))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not present complete chart");
            }
            finally { SelectObject(dc, before); DeleteDC(dc); DeleteObject(bitmap); }
        }
        protected override void WndProc(ref Forms.Message message)
        {
            base.WndProc(ref message);
            if (pinnedSize.IsEmpty || message.Msg != 0x24) return; // WM_GETMINMAXINFO, only for this test HWND.
            var limits = Marshal.PtrToStructure<MinMaxInfo>(message.LParam);
            limits.MinTrack = limits.MaxTrack = limits.MaxSize = pinnedSize;
            Marshal.StructureToPtr(limits, message.LParam, false);
            message.Result = IntPtr.Zero;
        }
        internal void FitWindow(Desktop.Rect screen, int width, int height)
        {
            // Size via the HWND after Show. Form.Size is clamped to the
            // desktop tracking size (1044 x 788 on 1024 x 768 runners).
            pinnedSize = new Drawing.Point(width, height);
            if (fullSurface)
            {
                Present(new Drawing.Point((screen.L + screen.R - width) / 2, (screen.T + screen.B - height) / 2));
                return;
            }
            if (!SetWindowPos(Handle, IntPtr.Zero, (screen.L + screen.R - width) / 2,
                (screen.T + screen.B - height) / 2, width, height, 0x14)) throw new InvalidOperationException("Cannot size the HD test window");
            Refresh();
        }
        internal ColorChart(Desktop.Rect bounds, int width, int height)
        {
            fullSurface = width >= 3840;
            AutoScaleMode = Forms.AutoScaleMode.None;
            FormBorderStyle = Forms.FormBorderStyle.None;
            StartPosition = Forms.FormStartPosition.Manual;
            Location = new Drawing.Point(bounds.L + (bounds.R - bounds.L - width) / 2, bounds.T + (bounds.B - bounds.T - height) / 2);
            // WGC can capture the whole window even on a small hosted desktop.
            // Prevent WinForms from fitting the synthetic HD window to the monitor.
            if (width >= 1920) pinnedSize = new Drawing.Point(width, height);
            ClientSize = new Drawing.Size(width, height);
            DoubleBuffered = true;
            ResizeRedraw = true;
            TopMost = true;
            Text = "FoxRec Capture test";
        }
        // Confirm the actual desktop sees the chart before starting either
        // monitor backend. A busy or obscured desktop is not a video sample.
        internal async Task VerifyVisible(Desktop.Rect area, Action<string> log)
        {
            int right = area.R - Width, bottom = area.B - Height;
            using var pair = new Drawing.Bitmap(1, 2);
            using var surface = Drawing.Graphics.FromImage(pair);
            foreach (var origin in new[] {
                new Drawing.Point(area.L, area.T), new Drawing.Point(right, area.T),
                new Drawing.Point((area.L + right) / 2, (area.T + bottom) / 2),
                new Drawing.Point(area.L, bottom), new Drawing.Point(right, bottom)
            })
            {
                Location = origin;
                Activate(); BringToFront(); Refresh();
                await Task.Delay(350);
                var center = PointToScreen(new Drawing.Point(ClientSize.Width / 2, ClientSize.Height / 2));
                surface.CopyFromScreen(center.X, center.Y - 35, 0, 0, new Drawing.Size(1, 1));
                surface.CopyFromScreen(center.X, center.Y + 35, 0, 1, new Drawing.Size(1, 1));
                var a = pair.GetPixel(0, 0); var b = pair.GetPixel(0, 1);
                bool visible = a.B > a.G + 45 && b.G > b.B + 45;
                log($"Chart preflight {center.X},{center.Y} visible={visible} interactive={Environment.UserInteractive} session={Process.GetCurrentProcess().SessionId}");
                if (visible) return;
            }
            throw new InvalidOperationException("The desktop is covered or unavailable. The synthetic chart must be visible before starting a display capture.");
        }
        internal void SetPhase(int state)
        {
            phase = state;
            if (fullSurface) Present(Location); else Refresh();
        }
        protected override void OnPaintBackground(Forms.PaintEventArgs e) { }
        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            if (!fullSurface) PaintChart(e.Graphics, ClientSize);
        }
        void PaintChart(Drawing.Graphics graphics, Drawing.Size size)
        {
            var a = phase == 1 ? Drawing.Brushes.Red : phase == 0 ? Drawing.Brushes.RoyalBlue : Drawing.Brushes.LimeGreen;
            var b = phase == 1 ? Drawing.Brushes.Red : phase == 0 ? Drawing.Brushes.LimeGreen : Drawing.Brushes.RoyalBlue;
            int middle = size.Height / 2;
            graphics.FillRectangle(a, 0, 0, size.Width, middle);
            graphics.FillRectangle(b, 0, middle, size.Width, size.Height - middle);
        }
    }

    // Interactive capture test. A visible, topmost color chart covers the
    // complete test region. No microphone, loopback or camera is requested.
    internal static int VerifyCapture(Application app, string mode, string output)
    {
        if (mode is not ("gdi" or "gdi-hevc" or "gdi-source-60" or "gdi-source-hevc" or "gdi-source-half-60" or
            "gdi-1080" or "gdi-1080-hevc" or "wgc" or "window" or "window-1080-60" or "window-1080-source-60" or
            "window-1080-source-half-60" or "window-4k-source-half-60") || Directory.Exists(output)) return 2;
        Directory.CreateDirectory(output);
        void Log(string line) => File.AppendAllText(Path.Combine(output, "test.txt"), line + Environment.NewLine);
        void Require(bool condition, string why) { if (!condition) throw new InvalidOperationException(why); }
        int exit = 1;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            RecordingBar? bar = null;
            ColorChart? view = null;
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                bool window = mode.StartsWith("window", StringComparison.Ordinal);
                bool fullHd = mode.Contains("1080", StringComparison.Ordinal);
                bool uhd = mode == "window-4k-source-half-60";
                bool hevc = mode.EndsWith("hevc", StringComparison.Ordinal);
                bool adaptive = mode.Contains("-source-", StringComparison.Ordinal);
                bool half = mode.Contains("-half-", StringComparison.Ordinal);
                int fps = hevc || mode.EndsWith("-60", StringComparison.Ordinal) ? 60 : 30;
                int width = uhd ? 3840 : fullHd ? 1920 : 320, height = uhd ? 2160 : fullHd ? 1080 : 180;
                var display = Desktop.Sources().FirstOrDefault(s => s.Kind == "monitor" && (window ||
                    s.Bounds.R - s.Bounds.L >= width && s.Bounds.B - s.Bounds.T >= height)) ?? throw new InvalidOperationException($"Test requires a {width} × {height} display");
                var desktopBounds = display.Bounds;
                view = new ColorChart(display.Bounds, Math.Max(440, width), Math.Max(260, height));
                view.Show(); view.Refresh();
                if (!window) await view.VerifyVisible(display.Bounds, Log);
                else
                {
                    if (fullHd || uhd) view.FitWindow(display.Bounds, width, height);
                    await Task.Delay(400);
                    if (fullHd || uhd) Require(view.ClientSize == new Drawing.Size(width, height), $"Window size {view.ClientSize}");
                }
                var center = view.PointToScreen(new Drawing.Point(view.ClientSize.Width / 2, view.ClientSize.Height / 2));
                int x = center.X - display.Bounds.L, y = center.Y - display.Bounds.T;
                Desktop.Rect? crop = new Desktop.Rect { L = x - width / 2, R = x + width / 2, T = y - height / 2, B = y + height / 2 };
                if (window)
                {
                    display = new Desktop.Source(view.Text, "window", view.Handle, display.Bounds, (uint)Environment.ProcessId);
                    Require(!Desktop.WindowEnded(display), "live window detected as closed");
                    Require(Desktop.WindowEnded(display with { ProcessId = uint.MaxValue }), "window identity changed");
                    crop = null;
                }
                Log($"Starting {mode} {display.Name} ({x},{y})");
                bar = new RecordingBar(output, display, crop, fps, 0,
                    compatibility: mode.StartsWith("gdi", StringComparison.Ordinal), hevc: hevc, manual: true, sourceTiming: adaptive, halfSize: half);
                bar.Completed += _ => completed.TrySetResult();
                bar.Show();
                void StillRunning(string what)
                {
                    if (!completed.Task.IsCompleted) return;
                    string path = Path.Combine(output, "capture.log");
                    string detail = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
                    throw new IOException($"{mode} exited ({bar.CaptureExitCode}) before {what}. {detail}");
                }
                async Task Until(Func<bool> condition, string what)
                {
                    var timeout = Stopwatch.StartNew();
                    while (!condition())
                    {
                        StillRunning(what);
                        if (timeout.Elapsed.TotalSeconds > 20) throw new TimeoutException(what);
                        await Task.Delay(40);
                    }
                }
                string clock = Path.Combine(output, "clock.txt");
                long[] ClockState()
                {
                    try
                    {
                        if (File.Exists(clock)) return File.ReadAllText(clock).Trim().Split(' ').Select(long.Parse).ToArray();
                    }
                    catch (IOException) { }
                    return [];
                }
                await Until(() => File.Exists(Path.Combine(output, ".ready")), "waiting for first frame");
                await Task.Delay(650);
                if (uhd)
                {
                    // Recreate the WGC pool twice. The output dimensions
                    // and the order of colour changes must not follow it.
                    view.FitWindow(desktopBounds, 1920, 1080);
                    await Task.Delay(520);
                    StillRunning("resizing to 1080p");
                    view.FitWindow(desktopBounds, width, height);
                    await Task.Delay(520);
                    StillRunning("returning to 4K");
                }
                StillRunning("live status");
                Require(bar.Statistics is { Available: true, Frames: > 0, MicSamples: 0, SystemSamples: 0 }, "live frame and disabled audio reporting");
                Require(bar.Statistics is { SourceUpdates: > 0, Missed: >= 0, Dropped: >= 0 } &&
                    bar.Statistics.IsWgc == !mode.StartsWith("gdi", StringComparison.Ordinal), "live source and sampling counters");
                Require(bar.Statistics!.FollowsSource == adaptive && bar.Statistics.Accepted > 0, "source timing and live delivery");
                bar.SetStopTimer(12);
                Require(bar.StopTime is > 12 and < 17, "active time limit");
                var commands = WindowsTray.WhileRecording(bar).ToList();
                Require(commands.Count == 3 && commands.All(c => c.Enabled), "Tray capture actions");
                commands.Single(c => c.Name == "mark").Run();
                ClickUi(bar, "recorder.recording.manual-focus");
                await Task.Delay(480);
                ClickUi(bar, "recorder.recording.pause-resume");
                await Until(() => ClockState() is [_, > 0], "waiting for pause");
                Require(!WindowsTray.WhileRecording(bar).Single(c => c.Name == "mark").Enabled, "Tray mark while paused");
                view.SetPhase(1);
                await Task.Delay(950);
                if (mode == "window") { view.Width = 570; view.Height = 232; }
                view.SetPhase(2);
                await Task.Delay(250);
                ClickUi(bar, "recorder.recording.pause-resume");
                await Until(() => ClockState() is [> 0, 0], "waiting for resume");
                await Task.Delay(520);
                ClickUi(bar, "recorder.recording.manual-focus");
                ClickUi(bar, "recorder.recording.marker");
                await Task.Delay(670);
                StillRunning("reading storage counters");
                Require(bar.Statistics!.FreeMiB > 0, "free space reporting");
                Log($"Live stats {bar.Statistics.Frames} frames, {bar.Statistics.FreeMiB} MiB free, no inactive audio data");
                if (mode == "gdi-hevc") bar.SetStopTimer(.12);
                else if (mode == "window")
                {
                    view.Close();
                    Require(Desktop.WindowEnded(display), "window closure not detected by controller");
                }
                else
                {
                    bar.SetStopTimer(0);
                    Require(bar.StopTime == null, "cancel time limit");
                    ClickUi(bar, "recorder.stop");
                }
                await completed.Task.WaitAsync(TimeSpan.FromSeconds(mode == "window" ? 10 : 30));
                Require(bar.CaptureExitCode == 0 && bar.Statistics == null, "capture completed and released status");
                if (!view.IsDisposed) view.Close();
                if (mode == "window")
                {
                    Require(File.Exists(Path.Combine(output, "capture-stats.json")), "missing final counters after window close");
                    Log("PASS target window closed without a manual stop, video counters finalized");
                }

                var project = Project.Create(output);
                var size = CaptureDevices.ScreenSize(width, height, half);
                Require(mode == "window" || project.Width == size.W && project.Height == size.H, "physical region size");
                Require(project.Markers.Count == 2 && project.Effects.Count == 1 && project.Effects[0].Scene.FollowCursor, "manual focus and markers");
                double interval = project.Markers[1] - project.Markers[0];
                Require(interval is > .7 and < 1.95 && ClockState()[0] > 9_000_000, "paused time included");
                Require(project.Duration > 1.9 && project.Duration < 6, "clip length");
                string[] samples = File.ReadAllLines(Path.Combine(output, "pointer.csv")).Skip(1).ToArray();
                var times = samples.Select(line => double.Parse(line.Split(',')[0])).ToArray();
                Require(times.Length >= 10 && times.Zip(times.Skip(1)).All(e => e.First < e.Second) &&
                    Math.Abs(times[^1] - project.Duration) < .22, "pointer track timing");
                using var capture = new Decoder(project.Media, 0, 160, 90, 12, CancellationToken.None);
                int normal = 0, reversed = 0, invalid = 0;
                while (capture.Next())
                {
                    var a = capture.Frame.GetPixel(80, 26);
                    var b = capture.Frame.GetPixel(80, 64);
                    if (uhd)
                    {
                        foreach (int column in new[] { 8, 80, 152 })
                        {
                            var top = capture.Frame.GetPixel(column, 8);
                            var bottom = capture.Frame.GetPixel(column, 82);
                            Require(Math.Abs(top.Blue - a.Blue) < 30 && Math.Abs(top.Green - a.Green) < 30 &&
                                Math.Abs(bottom.Blue - b.Blue) < 30 && Math.Abs(bottom.Green - b.Green) < 30,
                                $"4K chart lost its outer region near column {column} at frame {normal + reversed + invalid}");
                        }
                    }
                    if ((normal + reversed + invalid) % 6 == 0) Log($"Chart RGB {a.Red},{a.Green},{a.Blue} / {b.Red},{b.Green},{b.Blue}");
                    if (a.Blue > a.Green + 45 && b.Green > b.Blue + 45) normal++;
                    else if (b.Blue > b.Green + 45 && a.Green > a.Blue + 45) reversed++;
                    else invalid++;
                }
                if (File.Exists(Path.Combine(output, "capture-stats.json")))
                {
                    Log(File.ReadAllText(Path.Combine(output, "capture-stats.json")));
                    var report = new RecordingDetails(output, new RecordingSource(Guid.Empty, "private-qa-window",
                        project.Width, project.Height, project.Duration, project.AudioLead, project.Markers));
                    Require(report.Sections.Count >= 2 && !report.Summary.Contains("private-qa-window") &&
                        (report.Summary.Contains("GDI") || report.Summary.Contains("WGC")), "recording summary");
                    Require(!adaptive || report.Summary.Contains("VFR"), "VFR summary");
                    if (half)
                    {
                        Require(report.Summary.Contains($"{width} × {height} → {size.W} × {size.H}"), "half-size source details");
                        Log($"PASS full selection {width}x{height} recorded as {size.W}x{size.H}");
                    }
                    Require(report.Fps == fps && report.Cadence.Length > 0 && report.Cadence[^1].End > 0, "capture cadence trace");
                    Log($"Capture trace: {report.Cadence.Length} intervals, {report.Cadence[^1].End} ticks");
                }
                Log($"Video {project.Width}x{project.Height} {project.Duration:F3}s, normal {normal}, reversed {reversed}, other {invalid}");
                Log($"Markers {project.Markers[0]:F3}s and {project.Markers[1]:F3}s, pause {ClockState()[0] / 1e7:F3}s, pointer samples {times.Length}");
                Require(normal > 3 && reversed > 3 && invalid == 0, "unexpected frame colors or paused frames");
                var reopened = Project.Open(project.ProjectFile);
                string export = Path.Combine(output, "edited.mp4");
                await Task.Run(() => Media.Export(reopened, export, 360, 30, false, CancellationToken.None, _ => { }));
                Require(Math.Abs(Tools.Probe(export).Seconds - project.Duration) < .08, "export duration");
                Log("PASS capture, pause/resume, two markers, manual focus, color order, pointer, reopen and MP4 export");
                exit = 0;
            }
            catch (Exception ex) { Log("FAILED " + ex); }
            finally
            {
                if (bar?.IsVisible == true)
                {
                    bar.Close();
                    try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(25)); } catch (TimeoutException) { }
                }
                view?.Dispose();
                app.Shutdown(exit);
            }
        };
        return app.Run();
    }
}
