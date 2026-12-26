using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using static DogSC.L;

namespace DogSC;

// Match DogSC's two-minute inactivity window, independent of the thread
// blocked on the encoder pipe. A long export with steady progress has no
// overall time limit. All paths still publish through a staging file.
internal sealed class ExportActivity : IDisposable
{
    readonly Process worker;
    readonly string? destination;
    readonly Timer watchdog;
    readonly long timeout;
    long previousSize, previousWrite, last = Environment.TickCount64;
    int state; // 0 active, 1 timed out, 2 stopped

    internal ExportActivity(Process process, string? output, int timeoutMs = 120000)
    {
        worker = process; destination = output; timeout = timeoutMs;
        int period = Math.Clamp(timeoutMs / 4, 20, 2000);
        watchdog = new Timer(Check, null, period, period);
    }

    internal void Pulse() => Interlocked.Exchange(ref last, Environment.TickCount64);
    internal bool Expired => Volatile.Read(ref state) == 1;

    void Check(object? _)
    {
        if (Volatile.Read(ref state) != 0) return;
        if (destination != null)
        {
            try
            {
                var output = new FileInfo(destination);
                if (output.Exists)
                {
                    long size = output.Length, stamp = output.LastWriteTimeUtc.Ticks;
                    bool grew = Interlocked.Exchange(ref previousSize, size) != size;
                    if (Interlocked.Exchange(ref previousWrite, stamp) != stamp || grew) Pulse();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        if (Environment.TickCount64 - Interlocked.Read(ref last) < timeout) return;
        try { if (worker.HasExited) return; }
        catch (InvalidOperationException) { return; }
        if (Interlocked.CompareExchange(ref state, 1, 0) == 0) Tools.Kill(worker);
    }

    internal void ThrowIfExpired(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Expired) throw new IOException(Text("导出连续 120 秒没有进展，已停止并保留原文件。请检查可用空间或尝试关闭硬件编码。",
            "No export progress for 120 seconds. The original file was preserved. Check free space or try disabling hardware encoding."));
    }

    public void Dispose()
    {
        Interlocked.CompareExchange(ref state, 2, 0);
        watchdog.Dispose();
    }

    internal static void EncodeAudio(List<string> args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = Tools.Start("ffmpeg", args);
        using var stop = token.Register(() => Tools.Kill(process));
        using var guard = new ExportActivity(process, args[^1]);
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        guard.ThrowIfExpired(token);
        if (process.ExitCode != 0) throw new IOException(error);
    }
}
