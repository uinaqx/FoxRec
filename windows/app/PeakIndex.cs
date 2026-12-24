using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

namespace DogSC;

// A compact max pyramid for the project's PCM16 stems. One base bin per
// 10 ms for common lengths, with a fixed upper bound even on RF64 files.
// Every sample is examined once. A short transient survives zooming out.
internal sealed class PeakIndex
{
    readonly byte[][] levels;
    readonly double binsPerSecond;
    internal bool Audible => levels[^1][0] != 0;
    internal int Bins => levels[0].Length;
    internal int Bytes { get; }
    internal double DisplayGain { get; }
    // Histogram and percentile used by DogSC EditorTimelineWaveformPresentation.
    // Normalization is for drawing only. Never apply it to preview or export audio.
    internal static double Gain(ReadOnlySpan<byte> bins)
    {
        Span<int> histogram = stackalloc int[256];
        histogram.Clear();
        int audible = 0;
        foreach (byte peak in bins)
            if (peak >= 8) { ++histogram[peak]; ++audible; }
        if (audible == 0) return 1;
        int remaining = Math.Max(1, (int)(audible * .90));
        for (int i = 8; i < 256; ++i)
            if ((remaining -= histogram[i]) <= 0) return Math.Clamp(.90 * 255 / i, 1, 12);
        return 1;
    }
    internal static PeakIndex FromLevels(float[] values, double seconds)
    {
        if (values.Length < 1 || !double.IsFinite(seconds) || seconds <= 0) throw new InvalidDataException("Invalid envelope");
        var bins = Array.ConvertAll(values, x => (byte)Math.Clamp((int)Math.Round(255 * x), 0, 255));
        return new(bins, bins.Length / seconds);
    }
    PeakIndex(byte[] bins, double frequency)
    {
        binsPerSecond = frequency;
        DisplayGain = Gain(bins);
        var rows = new List<byte[]> { bins };
        Bytes = bins.Length;
        while (bins.Length > 1)
        {
            byte[] next = new byte[(bins.Length + 1) / 2];
            for (int i = 0; i < next.Length; ++i)
                next[i] = Math.Max(bins[i * 2], bins[Math.Min(i * 2 + 1, bins.Length - 1)]);
            rows.Add(next);
            Bytes += next.Length;
            bins = next;
        }
        levels = [..rows];
    }
    internal float Peak(double from, double to)
    {
        if (to <= 0 || from >= Bins / binsPerSecond || to <= from) return 0;
        int low = (int)Math.Floor(Math.Clamp(from * binsPerSecond, 0, Bins - 1));
        int high = (int)Math.Ceiling(Math.Clamp(to * binsPerSecond, low + 1, Bins));
        byte peak = 0;
        for (int level = 0; low < high; ++level)
        {
            var data = levels[level];
            if ((low & 1) != 0) peak = Math.Max(peak, data[low++]);
            if ((high & 1) != 0) peak = Math.Max(peak, data[--high]);
            low >>= 1; high >>= 1;
        }
        return peak / 255f;
    }

    static int Magnitude(ReadOnlySpan<short> samples)
    {
        int peak = 0, i = 0;
        if (Vector.IsHardwareAccelerated && samples.Length >= Vector<short>.Count)
        {
            var hi = Vector<short>.Zero;
            var lo = Vector<short>.Zero;
            for (; i <= samples.Length - Vector<short>.Count; i += Vector<short>.Count)
            {
                var chunk = new Vector<short>(samples[i..]);
                hi = Vector.Max(hi, chunk);
                lo = Vector.Min(lo, chunk);
            }
            // Widen before negating so the most negative sample is retained.
            for (int n = 0; n < Vector<short>.Count; ++n)
                peak = Math.Max(peak, Math.Max((int)hi[n], -(int)lo[n]));
        }
        for (; i < samples.Length; i++) peak = Math.Max(peak, Math.Abs((int)samples[i]));
        return peak;
    }

    internal static PeakIndex? Read(string file, CancellationToken token, int budget = 1_200_000)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(file)) return null;
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            64 * 1024, FileOptions.SequentialScan);
        if (stream.Length < 44) return null;
        using var header = new BinaryReader(stream);
        if (header.ReadUInt32() is not (0x46464952 or 0x34364652)) return null; // RIFF or RF64
        stream.Position = 8;
        if (header.ReadUInt32() != 0x45564157) return null;
        int channels = 0, rate = 0;
        long bytes = 0, rf64 = 0;
        while (stream.Position + 8 <= stream.Length)
        {
            token.ThrowIfCancellationRequested();
            uint tag = header.ReadUInt32(), size = header.ReadUInt32();
            long next = stream.Position + size + (size & 1);
            if (tag == 0x61746164)
            {
                long available = stream.Length - stream.Position;
                bytes = Math.Min(available, size == uint.MaxValue ? rf64 > 0 ? rf64 : available : size);
                break;
            }
            if (next > stream.Length) return null;
            if (tag == 0x34367364 && size >= 24)
            {
                stream.Position += 8;
                rf64 = header.ReadInt64();
            }
            if (tag == 0x20746d66 && size >= 16)
            {
                var format = header.ReadUInt16();
                channels = header.ReadUInt16(); rate = header.ReadInt32();
                stream.Position += 4;
                int stride = header.ReadUInt16(), bits = header.ReadUInt16();
                if (format == 0xfffe && size >= 40) { stream.Position += 8; format = header.ReadUInt16(); }
                if (format != 1 || channels is < 1 or > 8 || bits != 16 || stride != 2 * channels || rate is < 8000 or > 384000) return null;
            }
            stream.Position = next;
        }
        if (bytes <= 0 || channels == 0 || rate == 0) return null;
        int strideBytes = 2 * channels;
        long frames = bytes / strideBytes;
        if (frames < 1) return null;
        long step = Math.Max(rate / 100, (long)Math.Ceiling(frames / (double)Math.Clamp(budget, 32, 1_200_000)));
        byte[] bins = new byte[(int)((frames + step - 1) / step)];
        byte[] buffer = new byte[256 * 1024];
        long consumed = 0;
        while (consumed < frames)
        {
            token.ThrowIfCancellationRequested();
            int n = (int)Math.Min(frames - consumed, buffer.Length / strideBytes);
            stream.ReadExactly(buffer, 0, n * strideBytes);
            var samples = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, n * strideBytes));
            for (int pos = 0; pos < n;)
            {
                long at = consumed + pos;
                int bin = (int)(at / step);
                int length = (int)Math.Min(n - pos, step - at % step);
                int max = Magnitude(samples.Slice(pos * channels, length * channels));
                bins[bin] = Math.Max(bins[bin], (byte)Math.Min(255, (max + 64) >> 7));
                pos += length;
            }
            consumed += n;
        }
        return new(bins, rate / (double)step);
    }
}
