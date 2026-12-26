using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace DogSC;

// Never change the global Windows timer period. Use a private waitable timer
// at the presentation deadline, with cancellation and a managed fallback.
internal sealed class PreviewTiming : IDisposable
{
    const uint HighResolution = 2, ModifyAndWait = 0x00100002;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr security, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period,
        IntPtr callback, IntPtr state, bool resume);

    sealed class TimerHandle : WaitHandle
    {
        internal TimerHandle() => SafeWaitHandle = CreateWaitableTimerExW(IntPtr.Zero, null, HighResolution, ModifyAndWait);
    }

    readonly TimerHandle timer = new();
    readonly CancellationToken token;
    readonly RegisteredWaitHandle? armed;
    readonly CancellationTokenRegistration cancellation;
    TaskCompletionSource? pending;
    long origin;
    internal PreviewTiming(CancellationToken ct)
    {
        token = ct;
        if (timer.SafeWaitHandle.IsInvalid) return;
        // Register once per playback. A blocking Task.Run per picture takes
        // a worker away from the video decoder and audio mix at every tick.
        armed = ThreadPool.UnsafeRegisterWaitForSingleObject(timer,
            static (state, _) => ((PreviewTiming)state!).Signal(), this, Timeout.Infinite, false);
        cancellation = ct.UnsafeRegister(static state => ((PreviewTiming)state!).Cancel(), this);
    }
    void Signal() => Interlocked.Exchange(ref pending, null)?.TrySetResult();
    void Cancel() => Interlocked.Exchange(ref pending, null)?.TrySetCanceled(token);

    internal void Align(double seconds) =>
        Interlocked.Exchange(ref origin, Stopwatch.GetTimestamp() - (long)(seconds * Stopwatch.Frequency));

    internal double Elapsed
    {
        get
        {
            long start = Interlocked.Read(ref origin);
            return start == 0 ? 0 : Stopwatch.GetElapsedTime(start).TotalSeconds;
        }
    }

    // Decode sequentially for timestamp accuracy but spare the cost of
    // compositing overdue pictures while the editor is catching up. Keep
    // every third frame even when heavily loaded so the UI can re-sync.
    internal bool Skip(int frame, int fps) => frame % 3 != 0 && frame + 2 < Elapsed * fps;

    internal Task Until(double seconds)
    {
        token.ThrowIfCancellationRequested();
        var remaining = seconds - Elapsed;
        if (remaining < .0005) return Task.CompletedTask;
        if (armed != null)
        {
            var pulse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Interlocked.CompareExchange(ref pending, pulse, null) != null)
                throw new InvalidOperationException("Only one playback deadline may be active");
            long due = -(long)(remaining * TimeSpan.TicksPerSecond);
            if (token.IsCancellationRequested) { Cancel(); return pulse.Task; }
            if (SetWaitableTimer(timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) return pulse.Task;
            Interlocked.CompareExchange(ref pending, null, pulse);
        }
        return Task.Delay(TimeSpan.FromSeconds(remaining), token);
    }

    // A source-timed recording may average 5 pictures/s across long static
    // intervals. The nominal editing grid and the capture target stay at 60.
    internal static double EditRate(string path, double measured) => CaptureRate(path) ?? measured;

    // Match the actual monitor pixels occupied by the preview (including DPI).
    // Never upscale. A predictable pixel budget avoids 4K frame buffers for
    // a small editor pane and keeps portrait/ultrawide framing unchanged.
    internal static (int W, int H) Fit((int W, int H) source, double viewportW, double viewportH, int fps)
    {
        if (!double.IsFinite(viewportW) || viewportW < 1 || !double.IsFinite(viewportH) || viewportH < 1)
            (viewportW, viewportH) = (1280, 720);
        double budget = fps >= 60 ? 1600 * 900 : 1920 * 1080;
        double scale = Math.Min(1, Math.Sqrt(budget / ((double)source.W * source.H)));
        double view = Math.Min(viewportW / source.W, viewportH / source.H);
        // A small overscan gives the monitor enough pixels for text edges and
        // rounds up to friendly sizes without making small thumbnails unreadable.
        int longest = Math.Max(source.W, source.H);
        double desired = Math.Max(640, Math.Ceiling(view * longest * 1.05 / 64) * 64);
        scale = Math.Min(scale, desired / longest);
        static int Even(double value) => Math.Max(2, 2 * (int)Math.Round(value / 2));
        return (Even(source.W * scale), Even(source.H * scale));
    }

    internal static int? CaptureRate(string path)
    {
        if (!string.Equals(Path.GetFileName(path), "screen.mp4", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var stats = new FileInfo(Path.Combine(Path.GetDirectoryName(path)!, "capture-stats.json"));
            if (stats.Exists && stats.Length is > 0 and <= 65536 && !stats.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                using var data = JsonDocument.Parse(File.ReadAllBytes(stats.FullName));
                var root = data.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("timing", out var mode) &&
                    mode.ValueKind == JsonValueKind.String && mode.GetString() == "source" &&
                    root.TryGetProperty("targetFps", out var rate) && rate.ValueKind == JsonValueKind.Number &&
                    rate.TryGetInt32(out int fps) && fps is 30 or 60) return fps;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    internal static int Rate(int choice, double nominal) =>
        choice is 30 or 60 ? choice : nominal >= 40 && Environment.ProcessorCount >= 4 ? 60 : 30;

    public void Dispose()
    {
        cancellation.Dispose();
        armed?.Unregister(null);
        Cancel();
        timer.Dispose();
    }
}
