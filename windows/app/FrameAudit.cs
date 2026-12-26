using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using static DogSC.L;

namespace DogSC;

// A checksum describes one decoded frame, before playback resampling. The
// analysis never writes a second movie or retains a list of frame hashes.
internal sealed record FrameAudit(long Frames, long Repeats, double Span, double LastEnd,
    double MedianMs, double P95Ms, double MaximumMs, FrameAudit.Hold[] Longest, FrameAudit.Band[] Distribution)
{
    internal readonly record struct Band(string Label, long Count, double First, double End);
    internal readonly record struct Hold(double Start, double End, long Frames, long Ticks)
    {
        public double Length => End - Start;
    }

    internal double Rate => Span > 0 ? (Frames - 1) / Span : 0;
    internal double Changes => Span > 0 ? (Frames - 1 - Repeats) / Span : 0;
    internal static string Quantile(double ms) => ms >= 1000 ? "≥1000" : $"{ms:0.##}";
    internal string Summary => string.Join(Environment.NewLine, new[]
    {
        Text($"解码帧数  {Frames}    相邻重复  {Repeats}", $"Decoded frames  {Frames}    Adjacent repeats  {Repeats}"),
        Text($"平均帧率  {Rate:0.00} FPS    每秒变化  {Changes:0.00}", $"Frame rate  {Rate:0.00} FPS    Changes/s  {Changes:0.00}"),
        Text($"帧间隔  中位数 {Quantile(MedianMs)} ms    P95 {Quantile(P95Ms)} ms    最长 {MaximumMs:0.##} ms",
            $"Intervals  Median {Quantile(MedianMs)} ms    P95 {Quantile(P95Ms)} ms    Max {MaximumMs:0.##} ms")
    });
    internal static string Clock(double value)
    {
        long ms = (long)Math.Round(value * 1000);
        return $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}";
    }

    internal string Diagnostics => string.Join(Environment.NewLine, new[] { Summary }
        .Concat(Distribution.Select(b => $"{b.Label} ms   × {b.Count}")).Concat(Longest.Select(h =>
        $"{Clock(h.Start)} – {Clock(h.End)}   {h.Length * 1000:0.##} ms   × {h.Frames}")));

    // The JSON format deliberately excludes input paths and frame hashes.
    // Publish a complete report with create-new semantics, as for an export.
    internal static int Run(string[] args)
    {
        try
        {
            if (args.Length != 3 || !Path.GetExtension(args[2]).Equals(".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("FoxRec.exe --inspect-frames VIDEO REPORT.json");
            string output = Path.GetFullPath(args[2]);
            if (File.Exists(output) || Directory.Exists(output)) throw new IOException("Report already exists.");
            var report = Inspect(args[1], CancellationToken.None);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, frames = report.Frames, adjacentRepeats = report.Repeats,
                firstToLastSeconds = report.Span, meanFps = Math.Round(report.Rate, 8), changesPerSecond = Math.Round(report.Changes, 8),
                intervalMs = new { median = report.MedianMs, p95 = report.P95Ms, percentileLimit = 1000, maximum = report.MaximumMs },
                distribution = report.Distribution.Select(b => new { intervalMs = b.Label, count = b.Count, firstSeconds = b.First }),
                holds = report.Longest.Select(h => new { start = h.Start, end = h.End, frames = h.Frames })
            }, new JsonSerializerOptions { WriteIndented = true });
            string tmp = Path.Combine(Path.GetDirectoryName(output)!, Guid.NewGuid().ToString("N") + ".tmp");
            var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream) stream.Write(json);
                File.Move(tmp, output);
            }
            catch { File.Delete(tmp); throw; }
            return 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Console.Error.WriteLine(e.Message); return 1; }
    }

    internal static FrameAudit Inspect(string file, CancellationToken ct, Action<long, double>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        var path = new FileInfo(file);
        if (!path.Exists || path.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        long size = path.Length;
        var modified = path.LastWriteTimeUtc;
        using var worker = Tools.Start("ffmpeg", ["-nostdin", "-v", "error", "-xerror", "-protocol_whitelist", "file",
            "-f", "mov", "-threads", "2", "-i", path.FullName, "-map", "0:v:0", "-an", "-sn", "-dn",
            "-fps_mode", "passthrough", "-enc_time_base", "demux", "-threads:v", "1", "-c:v", "rawvideo",
            "-f", "framehash", "-hash", "sha256", "pipe:1"], output: true);
        using var stop = ct.Register(() => Tools.Kill(worker));
        var errors = worker.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            var result = Parse(worker.StandardOutput, ct, progress);
            worker.WaitForExit();
            errors.GetAwaiter().GetResult();
            ct.ThrowIfCancellationRequested();
            path.Refresh();
            if (worker.ExitCode != 0 || !path.Exists || path.Length != size || path.LastWriteTimeUtc != modified)
                throw new InvalidDataException("Video decode failed or the source changed during inspection.");
            return result;
        }
        finally { Tools.FinishWriter(worker); }
    }

    // framehash v2 provides the presentation time and duration in stream
    // ticks. Count exact successive matches separately from timestamp gaps.
    // Limit storage to six holds, one previous hash and a 0.1 ms histogram.
    internal static FrameAudit Parse(TextReader reader, CancellationToken ct, Action<long, double>? progress = null)
    {
        var bins = new long[10001];
        string[] labels = ["≤ 17", "17 – 25", "25 – 34", "34 – 50", "50 – 100", "> 100"];
        var bands = new Band[labels.Length];
        var longest = new List<Hold>(7);
        long frames = 0, repeats = 0, run = 0, origin = 0, previous = 0;
        long runStart = 0, frameTicks = 0;
        double scale = 0, at = 0, maximum = 0;
        string? prior = null;
        bool sha = false, raw = false;
        long lastUpdate = Environment.TickCount64 - 200;
        static long Read(string field)
        {
            if (!long.TryParse(field, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ||
                value is < -9007199254740991L or > 9007199254740991L)
                throw new InvalidDataException("Invalid frame field");
            return value;
        }
        void Record(long end)
        {
            if (run == 0 || end <= runStart) return;
            // Rank in original stream ticks. Subtracting decimal seconds
            // would arbitrarily promote later frames in a constant-rate take.
            var hold = new Hold((runStart - origin) * scale, (end - origin) * scale, run, end - runStart);
            if (longest.Count == 6 && hold.Ticks <= longest[^1].Ticks) return;
            int i = longest.FindIndex(h => h.Ticks < hold.Ticks);
            longest.Insert(i < 0 ? longest.Count : i, hold);
            if (longest.Count > 6) longest.RemoveAt(6);
        }
        while (reader.ReadLine() is { } line)
        {
            ct.ThrowIfCancellationRequested();
            if (line.Length > 2048) throw new InvalidDataException("Malformed frame hash");
            if (line.StartsWith('#'))
            {
                if (line.StartsWith("#tb 0:", StringComparison.Ordinal))
                {
                    string[] fields = line[6..].Split('/');
                    if (scale != 0 || fields.Length != 2 || Read(fields[0]) <= 0 || Read(fields[1]) <= 0)
                        throw new InvalidDataException("Invalid time base");
                    scale = Read(fields[0]) / (double)Read(fields[1]);
                }
                if (line == "#hash: SHA256") sha = true;
                if (line == "#codec_id 0: rawvideo") raw = true;
                continue;
            }
            string[] row = line.Split(',', StringSplitOptions.TrimEntries);
            if (scale <= 0 || !sha || !raw || row.Length < 6 || row[0] != "0" || Read(row[4]) <= 0 ||
                row[5].Length != 64 || !row[5].All(char.IsAsciiHexDigit))
                throw new InvalidDataException("Invalid frame checksum");
            long pts = Read(row[2]);
            if (frames == 0) origin = pts;
            frameTicks = Read(row[3]);
            at = (pts - origin) * scale;
            if (frameTicks < 0 || at + frameTicks * scale > 31536000 || frames > 0 && pts <= previous)
                throw new InvalidDataException("Invalid frame time");
            if (frames != 0)
            {
                double dt = (pts - previous) * scale;
                ++bins[(int)Math.Min(10000, Math.Round(dt * 10000))];
                int group = dt switch { <= .017 => 0, <= .025 => 1, <= .034 => 2, <= .05 => 3, <= .1 => 4, _ => 5 };
                var band = bands[group];
                bands[group] = band.Count == 0 ? new(labels[group], 1, (previous - origin) * scale, at)
                    : band with { Count = band.Count + 1 };
                maximum = Math.Max(maximum, dt);
            }
            if (row[5] == prior) ++repeats;
            else { Record(pts); runStart = pts; run = 0; }
            prior = row[5];
            ++frames;
            ++run;
            previous = pts;
            if (progress != null && Environment.TickCount64 - lastUpdate >= 150)
            {
                lastUpdate = Environment.TickCount64;
                progress(frames, at);
            }
        }
        ct.ThrowIfCancellationRequested();
        if (frames == 0) throw new InvalidDataException("No frames decoded");
        Record(previous + frameTicks);
        double Percentile(int p)
        {
            if (frames == 1) return 0;
            long rank = ((frames - 1) * p + 99) / 100;
            for (int i = 0; i < bins.Length; ++i)
                if ((rank -= bins[i]) <= 0) return i / 10d;
            throw new InvalidDataException("Missing frame intervals");
        }
        return new(frames, repeats, at, at + frameTicks * scale, Percentile(50), Percentile(95), maximum * 1000,
            [.. longest], bands.Where(b => b.Count > 0).ToArray());
    }
}
