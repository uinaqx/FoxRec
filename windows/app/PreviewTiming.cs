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
    readonly WaitHandle[] waits;
    long origin;
    internal PreviewTiming(CancellationToken ct)
    {
        token = ct;
        waits = [timer, ct.WaitHandle];
    }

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

    internal async Task Until(double seconds)
    {
        token.ThrowIfCancellationRequested();
        var remaining = seconds - Elapsed;
        if (remaining < .0005) return;
        long due = -(long)(remaining * TimeSpan.TicksPerSecond);
        if (!timer.SafeWaitHandle.IsInvalid &&
            SetWaitableTimer(timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
        {
            // WPF must remain responsive to a pause or seek during this wait.
            await Task.Run(() => WaitHandle.WaitAny(waits, TimeSpan.FromSeconds(remaining + .1)), token).ConfigureAwait(false);
        }
        else await Task.Delay(TimeSpan.FromSeconds(remaining), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    // A source-timed recording may average 5 pictures/s across long static
    // intervals. The nominal editing grid and the capture target stay at 60.
    internal static double EditRate(string path, double measured) => CaptureRate(path) ?? measured;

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

    public void Dispose() => timer.Dispose();
}
