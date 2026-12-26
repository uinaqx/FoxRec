using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

// Byte-exact comparison after all edits, including privacy masks, pointer,
// captions and colour conversion. A timestamped pipe carries the length of
// each run. No approximate scene detector and no access to project sidecars.
internal sealed class VariableVideo(PixelPipe pixels, int fps)
{
    readonly byte[] prefix = new byte[512];
    readonly List<(int Frames, int Packets)> runs = new();
    byte[]? picture;
    int first, pending;
    internal int Count { get; private set; }

    internal void Add(Stream input, SKBitmap frame, int copies)
    {
        if (copies <= 0) throw new ArgumentOutOfRangeException(nameof(copies));
        var data = pixels.Convert(frame);
        if (picture != null && data.SequenceEqual(picture))
        {
            pending = checked(pending + copies);
            return;
        }
        if (picture == null) pixels.Prefix(input, prefix, fps, -1, 0);
        else Commit(input);
        picture = pixels.Exchange(picture);
        pending = copies;
    }

    void Commit(Stream stream)
    {
        pixels.Prefix(stream, prefix, fps, first, pending);
        stream.Write(picture!);
        if (runs.Count > 0 && runs[^1].Frames == pending) runs[^1] = (pending, runs[^1].Packets + 1);
        else runs.Add((pending, 1));
        first = checked(first + pending);
        pending = 0;
        ++Count;
    }

    internal void Finish(Stream input, int expected)
    {
        if (picture == null || (long)first + pending != expected) throw new IOException("Incomplete VFR timeline");
        Commit(input);
        picture = null;
    }

    // Some hardware encoders impose a fixed frame duration or reorder frames
    // even with a no-B-frame request. Verify *all* MP4 samples, including the
    // last run, before publishing the file. An IOException triggers the normal
    // software retry for a hardware attempt. Never silently switch to CFR.
    internal void Verify(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var worker = Tools.Start("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries",
            "packet=pts,duration:stream=time_base,duration_ts", "-of", "compact=nokey=0", path], output: true);
        using var stop = ct.Register(() => Tools.Kill(worker));
        using var guard = new ExportActivity(worker, null);
        var errors = worker.StandardError.ReadToEndAsync();
        static long Read(string line, string key)
        {
            int begin = line.IndexOf(key, StringComparison.Ordinal);
            if (begin < 0) return -1;
            var field = line.AsSpan(begin + key.Length);
            int end = field.IndexOf('|');
            return long.TryParse(end < 0 ? field : field[..end], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;
        }
        static IOException Invalid() => new(Text("编码后的视频时序与剪辑不符。原文件已保留。",
            "The encoded timeline differs from the edit. The existing file was preserved."));
        int run = 0, consumed = 0;
        long time = 0;
        bool stream = false;
        try
        {
            while (worker.StandardOutput.ReadLine() is { } line)
            {
                guard.Pulse();
                ct.ThrowIfCancellationRequested();
                if (line.StartsWith("packet|", StringComparison.Ordinal))
                {
                    if (run == runs.Count) throw Invalid();
                    long duration = (long)runs[run].Frames * (60000 / fps);
                    if (Read(line, "|pts=") != time || Read(line, "|duration=") != duration) throw Invalid();
                    time += duration;
                    if (++consumed == runs[run].Packets) { ++run; consumed = 0; }
                }
                else if (line.StartsWith("stream|", StringComparison.Ordinal))
                {
                    if (stream || !(line + "|").Contains("|time_base=1/60000|", StringComparison.Ordinal) ||
                        Read(line, "|duration_ts=") != (long)first * (60000 / fps)) throw Invalid();
                    stream = true;
                }
            }
            worker.WaitForExit();
            guard.ThrowIfExpired(ct);
            if (worker.ExitCode != 0) throw new IOException(errors.GetAwaiter().GetResult());
            if (!stream || run != runs.Count || time != (long)first * (60000 / fps)) throw Invalid();
        }
        finally { Tools.FinishWriter(worker); }
    }
}
