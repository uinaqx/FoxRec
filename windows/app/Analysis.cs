using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace DogSC;

// Cache decoded filmstrip frames and both waveform indexes across edits.
// Long sources publish a sparse preview before the full strip is available.
internal sealed class ProjectMediaCache : IDisposable
{
    readonly object gate = new();
    readonly List<(double Time, SKBitmap Frame)> frames = [];
    PeakIndex? system, mic;
    bool loadedFrames, loadedAudio;
    int revision;
    internal int Revision => Volatile.Read(ref revision);
    internal bool Ready { get { lock (gate) return loadedFrames && loadedAudio && !disposed; } }
    internal bool PreviewReady { get { lock (gate) return !disposed && frames.Count != 0; } }
    internal bool HasSound(Clip c) => !c.Frozen && (!c.Scene.SystemMuted && c.Scene.SystemVolume > 0 && system?.Audible == true ||
        !c.Scene.MicMuted && c.Scene.MicVolume > 0 && mic?.Audible == true);
    volatile bool disposed;
    public string Folder { get; }

    public ProjectMediaCache(string folder)
    {
        Folder = folder;
    }

    public bool HasFrames { get { lock (gate) return !disposed && loadedFrames && frames.Count > 0; } }

    static SKBitmap? DecodeSingleFrame(string media, double t, int fw, int fh, CancellationToken ct)
    {
        var frame = new SKBitmap(fw, fh, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var bytes = new byte[frame.ByteCount];
        System.Diagnostics.Process? proc = null;
        CancellationTokenRegistration reg = default;
        try
        {
            proc = Tools.Start("ffmpeg", [
                "-nostdin", "-v", "error", "-ss", Tools.N(Math.Max(0, t)), "-i", media,
                "-an", "-frames:v", "1", "-vf", $"scale={fw}:{fh}:flags=bilinear",
                "-pix_fmt", "bgra", "-threads", "1", "-f", "rawvideo", "pipe:1"
            ], output: true);
            reg = ct.Register(() => Tools.Kill(proc));
            var errTask = proc.StandardError.ReadToEndAsync();
            int used = 0;
            while (used < bytes.Length)
            {
                int n = proc.StandardOutput.BaseStream.Read(bytes, used, bytes.Length - used);
                if (n == 0) break;
                used += n;
            }
            if (used == bytes.Length)
            {
                System.Runtime.InteropServices.Marshal.Copy(bytes, 0, frame.GetPixels(), used);
                return frame;
            }
            frame.Dispose();
            return null;
        }
        catch
        {
            frame.Dispose();
            return null;
        }
        finally
        {
            try { reg.Dispose(); } catch { }
            if (proc != null)
            {
                Tools.Kill(proc);
                try { proc.WaitForExit(1000); } catch { }
                try { proc.Dispose(); } catch { }
            }
        }
    }

    public void EnsureFrames(Project p, CancellationToken ct, int frameBudget = 18 * 1024 * 1024, Action? preview = null)
    {
        lock (gate) { if (disposed || loadedFrames) return; }
        double scale = Math.Clamp(Math.Sqrt(frameBudget / (80d * 320 * 180 * 4)), .25, 1);
        double factor = Math.Min(320d / p.Width, 180d / p.Height) * scale;
        int fw = Math.Max(2, (int)(p.Width * factor / 2) * 2);
        int fh = Math.Max(2, (int)(p.Height * factor / 2) * 2);
        int maxFrames = Math.Max(2, frameBudget / (fw * fh * 4));
        var decoded = new List<(double Time, SKBitmap Frame)>();
        try
        {
            if (p.Duration <= 45.0)
            {
                int targetCount = Math.Min(maxFrames, Math.Clamp((int)Math.Ceiling(p.Duration * 2.5), 14, 72));
                double fps = targetCount / Math.Max(0.1, p.Duration);
                using var dec = new Decoder(p.Media, 0, fw, fh, fps, ct);
                int idx = 0;
                while (dec.Next())
                {
                    ct.ThrowIfCancellationRequested();
                    var copy = dec.Frame.Copy();
                    decoded.Add((idx / fps, copy));
                    idx++;
                    if (idx >= Math.Min(maxFrames, targetCount + 8)) break;
                }
            }
            else
            {
                int targetCount = Math.Min(maxFrames, Math.Clamp((int)Math.Ceiling(p.Duration / 10.0), 24, 48));
                var results = new (double Time, SKBitmap? Frame)[targetCount];
                double maxT = Math.Max(0, p.Duration - 0.15);
                var opts = new System.Threading.Tasks.ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4), CancellationToken = ct
                };
                try
                {
                    int[] priority = preview != null && targetCount > 6 ? [0, targetCount / 3, targetCount * 2 / 3, targetCount - 1] : [];
                    void Decode(int i)
                    {
                        ct.ThrowIfCancellationRequested();
                        double t = targetCount == 1 ? 0 : i * maxT / (targetCount - 1);
                        var bm = DecodeSingleFrame(p.Media, t, fw, fh, ct);
                        results[i] = (t, bm);
                    }
                    if (priority.Length != 0)
                    {
                        System.Threading.Tasks.Parallel.ForEach(priority, opts, Decode);
                        lock (gate)
                        {
                            if (!disposed && !loadedFrames && frames.Count == 0)
                                foreach (int n in priority)
                                    if (results[n].Frame is { } tile)
                                    {
                                        tile.SetImmutable();
                                        frames.Add((results[n].Time, tile.SharePixels()));
                                    }
                            ++revision;
                        }
                        preview!();
                    }
                    System.Threading.Tasks.Parallel.For(0, targetCount, opts, i =>
                    {
                        if (!priority.Contains(i)) Decode(i);
                    });
                }
                catch
                {
                    foreach (var r in results) r.Frame?.Dispose();
                    throw;
                }
                foreach (var r in results)
                    if (r.Frame != null) decoded.Add((r.Time, r.Frame));
                decoded.Sort((a, b) => a.Time.CompareTo(b.Time));
            }
        }
        catch
        {
            foreach (var (_, bm) in decoded) bm.Dispose();
            throw;
        }
        lock (gate)
        {
            if (disposed || loadedFrames)
            {
                foreach (var (_, bm) in decoded) bm.Dispose();
                return;
            }
            foreach (var (_, frame) in decoded) frame.SetImmutable();
            foreach (var (_, old) in frames) old.Dispose();
            frames.Clear();
            frames.AddRange(decoded);
            loadedFrames = true;
            ++revision;
        }
    }

    public void TrimToBudget(int bytes)
    {
        lock (gate)
        {
            if (disposed || frames.Count < 3) return;
            int count = Math.Max(2, bytes / frames[0].Frame.ByteCount);
            if (count >= frames.Count) return;
            double step = (frames.Count - 1d) / (count - 1);
            var keep = Enumerable.Range(0, count).Select(i => (int)Math.Round(i * step)).ToHashSet();
            for (int i = frames.Count - 1; i >= 0; --i)
                if (!keep.Contains(i)) { frames[i].Frame.Dispose(); frames.RemoveAt(i); }
            ++revision;
        }
    }

    public void EnsureAudio(Project p, CancellationToken ct, int binsPerTrack = 1_200_000)
    {
        lock (gate) { if (disposed || loadedAudio) return; }
        PeakIndex? Read(string name)
        {
            try { return PeakIndex.Read(Path.Combine(p.Folder, name), ct, binsPerTrack); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
        var sys = Read("system.wav");
        var voice = Read("mic.wav");
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (disposed || loadedAudio) return;
            system = sys; mic = voice; loadedAudio = true;
            ++revision;
        }
    }

    void RenderStripInto(SKBitmap bitmap, Clip c, bool wave, int w, int h, int offset = 0, int fullWidth = 0, Project? project = null)
    {
        fullWidth = Math.Max(w, fullWidth);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(238, 240, 243));
        lock (gate)
        {
            if (disposed) return;
            if (wave)
            {
                DrawWave(canvas, c, w, 0, h, new SKColor(65, 68, 76, 175), 1.5f, offset, fullWidth, project);
            }
            else if (frames.Count > 0)
            {
                int filmHeight = HasSound(c) ? h - 10 : h;
                int tileW = Math.Max(22, (int)Math.Round(filmHeight * frames[0].Frame.Width / (double)frames[0].Frame.Height));
                int count = Math.Max(1, (int)Math.Ceiling(fullWidth / (double)tileW));
                float actualTileW = fullWidth / (float)count;
                int first = Math.Max(0, (int)Math.Floor(offset / actualTileW));
                int last = Math.Min(count, (int)Math.Ceiling((offset + w) / actualTileW));
                using var paint = new SKPaint { FilterQuality = SKFilterQuality.Low, IsAntialias = false };
                for (int k = first; k < last; k++)
                {
                    double t = c.Start + (c.End - c.Start) * (k + 0.5) / count;
                    var frame = NearestFrame(c.Sample(t));
                    var dst = SKRect.Create(k * actualTileW - offset, 0, actualTileW + 0.5f, filmHeight);
                    canvas.DrawBitmap(frame, dst, paint);
                }
                if (filmHeight < h)
                {
                    using var barBg = new SKPaint { Color = new SKColor(255, 255, 255, 198) };
                    canvas.DrawRect(0, h - 10, w, 10, barBg);
                    DrawWave(canvas, c, w, h - 10, 10, new SKColor(50, 52, 58, 125), 1f, offset, fullWidth, project);
                }
            }
        }
    }

    public byte[] RenderClipStrip(Clip c, bool wave, int pixelWidth)
    {
        int w = Math.Clamp(pixelWidth, 64, 720);
        const int h = 44;
        using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        RenderStripInto(bitmap, c, wave, w, h);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 82);
        return data.ToArray();
    }

    public BitmapSource RenderClipStripBitmap(Clip c, bool wave, int pixelWidth, int offset = 0, int fullWidth = 0, Project? project = null)
    {
        int w = Math.Clamp(pixelWidth, 2, 8192);
        const int h = 44;
        using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        RenderStripInto(bitmap, c, wave, w, h, offset, fullWidth, project);
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bitmap.GetPixels(), bitmap.ByteCount, bitmap.RowBytes);
        bmp.Freeze();
        return bmp;
    }

    public SKBitmap? CopyNearestFrame(double t)
    {
        lock (gate) return disposed || frames.Count == 0 ? null : NearestFrame(t).SharePixels();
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

    void DrawWave(SKCanvas canvas, Clip c, int w, float top, float height, SKColor color, float stroke, int offset, int fullWidth, Project? project)
    {
        if (!HasSound(c)) return;
        double lead = project?.Source(c)?.AudioLead ?? project?.AudioLead ?? 0;
        bool correction = project?.MicrophoneAnchors.Count > 0;
        double MicTime(double t) => lead + t + (correction ? project!.MicCorrection(c.SourceId, t).Shift : 0);
        double sysGain = c.Scene.SystemMuted ? 0 : c.Scene.SystemVolume;
        double micGain = c.Scene.MicMuted ? 0 : c.Scene.MicVolume;
        using var pen = new SKPaint { Color = color, StrokeWidth = stroke, IsAntialias = true };
        float midY = top + height / 2f;
        float maxAmp = height * 0.43f;
        int step = stroke > 1.2f ? 2 : 3;
        for (int x = (step - offset % step) % step; x < w; x += step)
        {
            double a = c.Start + (c.End - c.Start) * (x + offset) / fullWidth;
            double b = c.Start + (c.End - c.Start) * Math.Min(fullWidth, x + offset + step) / fullWidth;
            double left = sysGain == 0 ? 0 : (system?.Peak(a + lead, b + lead) ?? 0) * sysGain;
            double right = micGain == 0 ? 0 : (mic?.Peak(MicTime(a), MicTime(b)) ?? 0) * micGain;
            float amp = Math.Max(.55f, maxAmp * (float)Math.Sqrt(Math.Clamp(Math.Max(left, right), 0, 1)));
            canvas.DrawLine(x, midY - amp, x, midY + amp, pen);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            foreach (var (_, bm) in frames) bm.Dispose();
            frames.Clear();
            system = mic = null;
            loadedFrames = loadedAudio = false;
        }
    }
}

internal static class Analysis
{
    static readonly Dictionary<string, ProjectMediaCache> caches = new(StringComparer.OrdinalIgnoreCase);
    static readonly object cacheGate = new();

    public static ProjectMediaCache CacheFor(Project p)
    {
        lock (cacheGate)
        {
            if (!caches.TryGetValue(p.Folder, out var cache))
                caches[p.Folder] = cache = new ProjectMediaCache(p.Folder);
            return cache;
        }
    }
    internal static int LimitTo(IEnumerable<Project> active)
    {
        var names = active.Select(p => p.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int budget = Math.Clamp(192 * 1024 * 1024 / Math.Max(1, names.Count), 32 * 1024, 18 * 1024 * 1024);
        lock (cacheGate)
        {
            foreach (var key in caches.Keys.ToArray())
            {
                if (names.Contains(key)) caches[key].TrimToBudget(budget);
                else { caches[key].Dispose(); caches.Remove(key); }
            }
        }
        return budget;
    }

    public static void Clear()
    {
        lock (cacheGate)
        {
            foreach (var cache in caches.Values) cache.Dispose();
            caches.Clear();
        }
    }

    public static byte[] Strip(Project p, Clip c, bool wave, CancellationToken ct, int pixelWidth = 384)
    {
        p = p.ForSource(c);
        var cache = CacheFor(p);
        cache.EnsureAudio(p, ct);
        if (!wave) cache.EnsureFrames(p, ct);
        return cache.RenderClipStrip(c, wave, pixelWidth);
    }
}
