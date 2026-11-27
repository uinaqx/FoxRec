using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace DogSC;

// Project-level filmstrip & audio peak cache: decoded ONCE per project via a single FFmpeg pass,
// so splitting, trimming, reordering, zooming, or editing effects renders clip strips in <2 ms
// with zero white flashes and zero extra FFmpeg spawns.
internal sealed class ProjectMediaCache : IDisposable
{
    readonly object gate = new();
    readonly List<(double Time, SKBitmap Frame)> frames = [];
    float[]? audioPeaks;
    double duration;
    bool loadedFrames, loadedAudio;
    public string Folder { get; }

    public ProjectMediaCache(string folder, double duration)
    {
        Folder = folder;
        this.duration = Math.Max(0.05, duration);
    }

    public bool HasFrames { get { lock (gate) return loadedFrames && frames.Count > 0; } }

    public void EnsureFrames(Project p, CancellationToken ct)
    {
        lock (gate) { if (loadedFrames) return; }
        int targetCount = Math.Clamp((int)Math.Ceiling(p.Duration * 2.5), 12, 60);
        double fps = targetCount / Math.Max(0.1, p.Duration);
        const int fw = 96, fh = 54;
        var decoded = new List<(double, SKBitmap)>(targetCount + 2);
        try
        {
            using var dec = new Decoder(p.Media, 0, fw, fh, fps, ct);
            int idx = 0;
            while (dec.Next())
            {
                ct.ThrowIfCancellationRequested();
                var copy = dec.Frame.Copy();
                decoded.Add((idx / fps, copy));
                idx++;
                if (idx >= targetCount + 8) break;
            }
        }
        catch (OperationCanceledException)
        {
            foreach (var (_, bm) in decoded) bm.Dispose();
            throw;
        }
        lock (gate)
        {
            if (loadedFrames)
            {
                foreach (var (_, bm) in decoded) bm.Dispose();
                return;
            }
            frames.AddRange(decoded);
            duration = Math.Max(0.05, p.Duration);
            loadedFrames = true;
        }
    }

    public void EnsureAudio(Project p, CancellationToken ct)
    {
        lock (gate) { if (loadedAudio) return; }
        const int bins = 1200;
        var peaks = new float[bins];
        var names = new[] { "system.wav", "mic.wav" }.Select(n => Path.Combine(p.Folder, n)).Where(File.Exists).ToArray();
        foreach (string path in names)
        {
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length <= 44) continue;
                long totalFrames = (stream.Length - 44) / 4;
                if (totalFrames <= 0) continue;
                using var br = new BinaryReader(stream);
                for (int i = 0; i < bins; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    long samplePos = (long)(i / (double)bins * totalFrames);
                    stream.Position = 44 + samplePos * 4;
                    int peak = 0;
                    for (int j = 0; j < 192 && stream.Position + 4 <= stream.Length; j++)
                    {
                        int v = Math.Abs((int)br.ReadInt16());
                        br.ReadInt16();
                        if (v > peak) peak = v;
                    }
                    float norm = peak / 32768f;
                    if (norm > peaks[i]) peaks[i] = norm;
                }
            }
            catch (IOException) { }
        }
        lock (gate)
        {
            if (!loadedAudio) { audioPeaks = peaks; loadedAudio = true; }
        }
    }

    public byte[] RenderClipStrip(Clip c, bool wave, int pixelWidth)
    {
        int w = Math.Clamp(pixelWidth, 64, 720);
        const int h = 44;
        using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(238, 240, 243));
        lock (gate)
        {
            if (wave)
            {
                DrawWave(canvas, c, w, 0, h, new SKColor(65, 68, 76, 175), 1.5f);
            }
            else if (frames.Count > 0)
            {
                int tileW = Math.Max(48, (int)Math.Round(h * 16.0 / 9.0));
                int count = Math.Max(1, (int)Math.Ceiling(w / (double)tileW));
                float actualTileW = w / (float)count;
                using var paint = new SKPaint { FilterQuality = SKFilterQuality.Low, IsAntialias = false };
                for (int k = 0; k < count; k++)
                {
                    double t = c.Start + (c.End - c.Start) * (k + 0.5) / count;
                    var frame = NearestFrame(t);
                    var dst = SKRect.Create(k * actualTileW, 0, actualTileW + 0.5f, h);
                    canvas.DrawBitmap(frame, dst, paint);
                }
                if (audioPeaks != null && audioPeaks.Any(v => v > 0.002f))
                {
                    using var barBg = new SKPaint { Color = new SKColor(255, 255, 255, 198) };
                    canvas.DrawRect(0, h - 10, w, 10, barBg);
                    DrawWave(canvas, c, w, h - 10, 10, new SKColor(50, 52, 58, 125), 1f);
                }
            }
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 82);
        return data.ToArray();
    }

    public SKBitmap? CopyNearestFrame(double t)
    {
        lock (gate) return frames.Count == 0 ? null : NearestFrame(t).Copy();
    }

    SKBitmap NearestFrame(double t)
    {
        int lo = 0, hi = frames.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (frames[mid].Time < t) lo = mid + 1; else hi = mid;
        }
        if (lo > 0 && Math.Abs(frames[lo - 1].Time - t) < Math.Abs(frames[lo].Time - t)) return frames[lo - 1].Frame;
        return frames[lo].Frame;
    }

    void DrawWave(SKCanvas canvas, Clip c, int w, float top, float height, SKColor color, float stroke)
    {
        if (audioPeaks == null || audioPeaks.Length == 0) return;
        using var pen = new SKPaint { Color = color, StrokeWidth = stroke, IsAntialias = true };
        float midY = top + height / 2f;
        float maxAmp = height * 0.43f;
        int step = stroke > 1.2f ? 2 : 3;
        for (int x = 0; x < w; x += step)
        {
            double t = c.Start + (c.End - c.Start) * x / w;
            int idx = Math.Clamp((int)(t / duration * audioPeaks.Length), 0, audioPeaks.Length - 1);
            float amp = Math.Max(0.8f, maxAmp * audioPeaks[idx]);
            canvas.DrawLine(x, midY - amp, x, midY + amp, pen);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            foreach (var (_, bm) in frames) bm.Dispose();
            frames.Clear();
            audioPeaks = null;
            loadedFrames = loadedAudio = false;
        }
    }
}

internal static class Analysis
{
    static ProjectMediaCache? activeCache;
    static readonly object cacheGate = new();

    public static ProjectMediaCache CacheFor(Project p)
    {
        lock (cacheGate)
        {
            if (activeCache == null || !string.Equals(activeCache.Folder, p.Folder, StringComparison.OrdinalIgnoreCase))
            {
                activeCache?.Dispose();
                activeCache = new ProjectMediaCache(p.Folder, p.Duration);
            }
            return activeCache;
        }
    }

    public static byte[] Strip(Project p, Clip c, bool wave, CancellationToken ct, int pixelWidth = 384)
    {
        var cache = CacheFor(p);
        cache.EnsureAudio(p, ct);
        if (!wave) cache.EnsureFrames(p, ct);
        return cache.RenderClipStrip(c, wave, pixelWidth);
    }
}
