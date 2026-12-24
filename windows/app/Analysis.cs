using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace DogSC;

// A promoted video can retain its own editable audio layer. A detached
// voice take may also be shown when the editor requests all sound lanes.
internal readonly record struct StripSound(Layer Part, PeakIndex Audio)
{
    internal double Level(double a, double b)
    {
        if (Part.Muted || Part.Frozen || Part.Volume <= 0 || b <= Part.Start || a >= Part.End) return 0;
        double begin = Math.Max(0, a - Part.Start), length = Part.End - Part.Start;
        double end = Math.Min(length, b - Part.Start);
        double peak = Audio.Peak(Part.Offset + begin * Part.Speed, Part.Offset + end * Part.Speed);
        double gain = Math.Min(1, Part.Volume);
        if (Part.FadeIn > 0) gain *= Math.Min(1, end / Part.FadeIn);
        if (Part.FadeOut > 0) gain *= Math.Min(1, (length - begin) / Part.FadeOut);
        return Math.Min(1, peak * Audio.DisplayGain) * gain;
    }
}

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

    internal void RenderStripInto(SKBitmap bitmap, Clip c, bool wave, int w, int h, int offset = 0, int fullWidth = 0, Project? project = null,
        bool dark = false, double begin = 0, IReadOnlyList<StripSound>? audio = null)
    {
        fullWidth = Math.Max(w, fullWidth);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(dark ? new SKColor(48, 48, 47) : new SKColor(238, 240, 243));
        lock (gate)
        {
            if (disposed) return;
            bool sounds = HasSound(c) || audio is { Count: > 0 };
            if (wave && sounds)
            {
                DrawWave(canvas, c, w, h, true, dark, offset, fullWidth, project, begin, audio);
            }
            else if (!wave && frames.Count > 0)
            {
                int filmHeight = sounds ? (int)Math.Floor(h * .74) : h;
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
                    using var barBg = new SKPaint { Color = dark ? new SKColor(55, 55, 54) : new SKColor(249, 249, 248) };
                    canvas.DrawRect(0, filmHeight, w, h - filmHeight, barBg);
                    barBg.Color = dark ? SKColors.White.WithAlpha(26) : SKColors.Black.WithAlpha(26);
                    canvas.DrawRect(0, filmHeight, w, 1, barBg);
                    DrawWave(canvas, c, w, h, false, dark, offset, fullWidth, project, begin, audio);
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

    public BitmapSource RenderClipStripBitmap(Clip c, bool wave, int pixelWidth, int offset = 0, int fullWidth = 0, Project? project = null,
        bool dark = false, double begin = 0, IReadOnlyList<StripSound>? audio = null)
    {
        int w = Math.Clamp(pixelWidth, 2, 8192);
        const int h = 44;
        using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        RenderStripInto(bitmap, c, wave, w, h, offset, fullWidth, project, dark, begin, audio);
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

    // Use the same continuous, mirrored envelope in the compact 26% band
    // and the expanded track. Keep the cell grid anchored to the clip, with
    // a one-cell guard at both edges so panning cannot split a transient.
    void DrawWave(SKCanvas canvas, Clip c, int w, int h, bool expanded, bool dark, int offset, int fullWidth,
        Project? project, double begin, IReadOnlyList<StripSound>? audio)
    {
        double lead = project?.Source(c)?.AudioLead ?? project?.AudioLead ?? 0;
        double sysGain = c.Frozen || c.Scene.SystemMuted ? 0 : Math.Clamp(c.Scene.SystemVolume, 0, 1);
        double micGain = c.Frozen || c.Scene.MicMuted ? 0 : Math.Clamp(c.Scene.MicVolume, 0, 1);
        var curve = micGain > 0 && mic != null && project?.MicrophoneAnchors.Count > 0
            ? new SyncCurve(project, c.SourceId, true, includeSegments: false) : null;
        double MicTime(double t) => lead + t + (curve?.Shift(t) ?? 0);
        var ink = dark ? SKColors.White.WithAlpha(102) : SKColors.Black.WithAlpha(87);
        using var paint = new SKPaint { Color = ink, IsAntialias = true, Style = SKPaintStyle.Fill };
        float mid = h * (expanded ? .50f : .87f);
        float amplitude = h * (expanded ? .30f : .26f * .38f);
        int start = Math.Max(0, offset / 2 - 1);
        int last = Math.Min((fullWidth - 1) / 2, (offset + w + 1) / 2 + 1);
        if (last < start) return;
        var samples = System.Buffers.ArrayPool<float>.Shared.Rent(last - start + 1);
        try
        {
            for (int i = start; i <= last; i++)
            {
                double lo = (2d * i) / fullWidth, hi = Math.Min(1, (2d * i + 2) / fullWidth);
                double a = c.Start + (c.End - c.Start) * lo, b = c.Start + (c.End - c.Start) * hi;
                double level = system == null || sysGain == 0 ? 0 :
                    Math.Min(1, system.Peak(a + lead, b + lead) * system.DisplayGain) * sysGain;
                if (mic != null && micGain > 0)
                    level = Math.Max(level, Math.Min(1, mic.Peak(MicTime(a), MicTime(b)) * mic.DisplayGain) * micGain);
                if (audio != null)
                {
                    double left = begin + c.Length * lo, right = begin + c.Length * hi;
                    for (int k = 0; k < audio.Count; k++) level = Math.Max(level, audio[k].Level(left, right));
                }
                samples[i - start] = level > .0001 ? amplitude * (float)level : 0;
            }
            // Skia can pick different path rasterizers depending on the
            // bounding box of all visible runs. Integrate the two straight
            // envelope edges in each pixel instead. The same source cell
            // must produce the same coverage regardless of the viewport.
            using var mask = new SKBitmap(w, h, SKColorType.Alpha8, SKAlphaType.Premul);
            using var view = mask.PeekPixels();
            var coverage = view.GetPixelSpan<byte>();
            coverage.Clear();
            for (int i = start; i <= last; i++)
            {
                float value = samples[i - start];
                if (value <= 0) continue;
                float left = i > start ? samples[i - 1 - start] : 0;
                float right = i < last ? samples[i + 1 - start] : 0;
                int x = 2 * i - offset;
                if ((uint)x < w) EnvelopeColumn(coverage, mask.RowBytes, x, h, mid, left > 0 ? (value + left) / 2 : 0, value);
                if ((uint)(x + 1) < w) EnvelopeColumn(coverage, mask.RowBytes, x + 1, h, mid, value, right > 0 ? (value + right) / 2 : 0);
            }
            mask.NotifyPixelsChanged();
            canvas.DrawBitmap(mask, 0, 0, paint);
        }
        finally { System.Buffers.ArrayPool<float>.Shared.Return(samples); }
    }

    static void EnvelopeColumn(Span<byte> mask, int stride, int x, int height, double mid, double a, double b)
    {
        // Integral of clamp(t, 0, 1). The difference between the two
        // clipped edges also handles a one-column transient or quiet tip.
        static double Integral(double t) => t <= 0 ? 0 : t >= 1 ? t - .5 : t * t * .5;
        static double Area(double p, double q)
        {
            if (p <= 0 && q <= 0) return 0;
            if (p >= 1 && q >= 1) return 1;
            return Math.Abs(q - p) < 1e-7 ? Math.Clamp((p + q) * .5, 0, 1) : (Integral(q) - Integral(p)) / (q - p);
        }
        double high = Math.Max(a, b);
        int end = Math.Min(height, (int)Math.Ceiling(mid + high));
        for (int y = Math.Max(0, (int)Math.Floor(mid - high)); y < end; ++y)
        {
            double delta = mid - y;
            double area = Area(delta + a, delta + b) - Area(delta - a, delta - b);
            mask[y * stride + x] = (byte)Math.Clamp((int)(area * 255 + .5), 0, 255);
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
