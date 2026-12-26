using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace DogSC;

internal static class Tools
{
    static readonly MediaWorkers Workers = new();
    static readonly ConcurrentDictionary<string, (long Len, long Ticks, int W, int H, double Seconds, double Fps)> probeCache = new(StringComparer.OrdinalIgnoreCase);
    public static string N(double n) => n.ToString("0.########", CultureInfo.InvariantCulture);
    public static Process Start(string name, IEnumerable<string> args, bool input = false, bool output = false) =>
        Workers.Start(MediaStartInfo(name, args, input, output), out _);
    internal static ProcessStartInfo MediaStartInfo(string name, IEnumerable<string> args, bool input, bool output)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "tools", name + ".exe");
        if (!File.Exists(path)) throw new FileNotFoundException("Missing media tool", path);
        var psi = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = input, RedirectStandardOutput = output, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }
    public static (int W, int H, double Seconds, double Fps) Probe(string path) => Probe(path, default);
    internal static (int W, int H, double Seconds, double Fps) Probe(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string full = Path.GetFullPath(path);
        var fi = new FileInfo(full);
        if (fi.Exists && probeCache.TryGetValue(full, out var hit) && hit.Len == fi.Length && hit.Ticks == fi.LastWriteTimeUtc.Ticks)
            return (hit.W, hit.H, hit.Seconds, hit.Fps);
        var info = Imports.Inspect(full, token);
        if (info.Width <= 0 || info.Height <= 0) throw new IOException("Missing video stream");
        var res = (info.Width, info.Height, info.Duration, info.Fps);
        if (fi.Exists) probeCache[full] = (fi.Length, fi.LastWriteTimeUtc.Ticks, res.Item1, res.Item2, res.Item3, res.Item4);
        return res;
    }
    public static void Kill(Process p) { try { if (!p.HasExited) p.Kill(true); } catch { } }
    // Process.Kill initiates termination. On Windows the output handle
    // can still be live until WaitForExit signals. Only join on a worker,
    // never inside a cancellation callback on the UI dispatcher.
    internal static void FinishWriter(Process process)
    {
        Kill(process);
        if (!process.WaitForExit(5000)) throw new IOException("Timed out closing the media writer");
    }

    public static void Run(IEnumerable<string> args, CancellationToken ct)
    {
        using var p = Start("ffmpeg", args); using var reg = ct.Register(() => Kill(p));
        var error = p.StandardError.ReadToEnd(); p.WaitForExit(); ct.ThrowIfCancellationRequested(); if (p.ExitCode != 0) throw new IOException(error);
    }
}
internal sealed class Decoder : IDisposable
{
    readonly Process process;
    readonly Task<string> errors;
    readonly CancellationTokenRegistration reg;
    SKPixmap pixels;
    readonly Timer timeout;
    volatile bool timedOut;
    public SKBitmap Frame { get; private set; }
    static long nextVersion;
    internal long PictureVersion { get; private set; }
    ReadAhead? nextPicture;
    bool disposed;
    bool seen, ended, prefetched;
    readonly CancellationToken token;

    // WGC can deliver successive 60 Hz presentations 15.625 ms apart. A
    // straight fps filter can put both in one output slot and duplicate the
    // next one. Give every acquired picture a distinct slot before applying
    // the requested speed. Retain gaps and anchor to the original media
    // grid, including keyframe pre-roll and non-zero or sub-frame cuts.
    internal static string CaptureGrid(string file, double start)
    {
        if (PreviewTiming.CaptureRate(file) is not { } rate) return "";
        const int units = 6000000; // exact 30/60 and microsecond seek times
        long offset = (long)Math.Round(Math.Max(0, start) * units);
        int step = units / rate;
        // A late presentation belongs to the interval that contains it.
        // Nearest rounding could push a 6.567 ms final picture past OUT.
        // SourceClock never admits a timestamp in the last 1 ms of a
        // slot. Allow just 50 us for rational time base and seek rounding.
        string time = $"(floor((PTS+{offset}+300)/{step})*{step}-{offset})";
        // Limit drift even if a replaced file has an obsolete sidecar.
        return $"settb=1/{units},setpts='if(isnan(PREV_OUTPTS),{time},min({time}+{step * 5},max(PREV_OUTPTS+{step},{time})))',";
    }

    public Decoder(string file, double start, int w, int h, double fps, CancellationToken ct, bool alpha = false, bool single = false, bool poster = false,
        int limit = 0)
    {
        token = ct;
        ct.ThrowIfCancellationRequested();
        Frame = new(w, h, SKColorType.Bgra8888, alpha ? SKAlphaType.Unpremul : SKAlphaType.Opaque);
        pixels = Frame.PeekPixels() ?? throw new OutOfMemoryException();
        // Keep keyframe preroll until the fps filter selects the most recent
        // timestamp at or before each sample. Rounding an average frame rate
        // can show a future frame after a backward seek, especially with VFR.
        // One cloned tail frame covers seeks rounded to the stream endpoint.
        var args = new List<string> { "-nostdin", "-v", "error", "-ss", Tools.N(Math.Max(0, start)), "-noaccurate_seek" };
        if (single || limit > 0) args.AddRange(["-threads", "2"]);
        if (poster) args.AddRange(["-protocol_whitelist", "file", "-f", "mov"]);
        args.AddRange(["-i", file, "-an", "-vf", poster
            ? $"scale={w}:{h}:force_original_aspect_ratio=decrease:flags=bilinear,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2"
            : CaptureGrid(file, start) + $"tpad=stop_mode=clone:stop=1,fps={Tools.N(fps)}:start_time=0:round=up:eof_action=pass,scale={w}:{h}:flags=bilinear"]);
        if (single || limit > 0) args.AddRange(["-frames:v", single ? "1" : limit.ToString(CultureInfo.InvariantCulture)]);
        // Each packet is a full uncompressed picture. Avoid copying its
        // megabytes through AVIO's small intermediate output buffer.
        args.AddRange(["-pix_fmt", "bgra", "-threads", "2", "-f", "rawvideo", "-avioflags", "direct", "pipe:1"]);
        try { process = Tools.Start("ffmpeg", args, output: true); }
        catch { pixels.Dispose(); Frame.Dispose(); throw; }
        errors = process.StandardError.ReadToEndAsync(); reg = ct.Register(() => Tools.Kill(process));
        timeout = new Timer(_ => { timedOut = true; Tools.Kill(process); });
    }
    // Reading a short, frame-aligned gap is cheaper than restarting FFmpeg
    // at a keyframe. Bound the cost by both picture count and pipe traffic.
    // Require the first *kept* picture before reporting success. An EOF in
    // the gap must never leave a cut picture available to the compositor.
    internal bool CrossGap(double interval, double fps)
    {
        if (prefetched || ended || !seen || interval <= 0 || !double.IsFinite(interval * fps)) return false;
        double frames = Math.Round(interval * fps);
        if (frames is < 1 or > 12 || frames * Frame.ByteCount > 32L * 1024 * 1024 ||
            Math.Abs(frames / fps - interval) > .0000001) return false;
        for (int i = 0; i <= (int)frames; i++)
            if (!Next()) return false;
        return prefetched = true;
    }

    // Overlap a full pipe read with drawing the current screen. A reader
    // gets exactly one request at a time, only within a known frame range.
    // It never runs through a cut or reads while playback is suspended.
    sealed class ReadAhead : IDisposable
    {
        readonly Decoder owner;
        readonly AutoResetEvent request = new(false), ready = new(false);
        readonly Thread reader;
        volatile bool closing;
        SKBitmap spare;
        SKPixmap view;
        Exception? error;
        bool success;
        internal bool SamePicture { get; private set; }
        internal bool Pending { get; private set; }

        internal ReadAhead(Decoder owner)
        {
            this.owner = owner;
            spare = new(owner.Frame.Info);
            view = spare.PeekPixels() ?? throw new OutOfMemoryException();
            reader = new Thread(Run) { Name = "FoxRec video input", IsBackground = true };
            reader.Start();
        }
        void Run()
        {
            while (true)
            {
                request.WaitOne();
                if (closing) return;
                try
                {
                    success = owner.Read(spare, view);
                    // While this read is outstanding, the displayed buffer is
                    // immutable. Compare on this thread before releasing the
                    // current image, without allocating a third source bitmap.
                    SamePicture = success && view.GetPixelSpan<byte>().SequenceEqual(owner.pixels.GetPixelSpan<byte>());
                }
                catch (Exception e) { error = e; }
                ready.Set();
                if (error != null || !success) return;
            }
        }
        internal void Start()
        {
            Pending = true;
            request.Set();
        }
        internal bool Take()
        {
            ready.WaitOne();
            Pending = false;
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            if (!success) return false;
            // Never expose partially filled pixels. The previous surface
            // is available only once the consumer asks for its successor.
            (owner.Frame, spare) = (spare, owner.Frame);
            (owner.pixels, view) = (view, owner.pixels);
            return true;
        }
        public void Dispose()
        {
            closing = true;
            request.Set();
            reader.Join();
            ready.Dispose(); request.Dispose();
            view.Dispose(); spare.Dispose();
        }
    }

    public bool Next(bool readAhead = false)
    {
        token.ThrowIfCancellationRequested();
        if (ended) return false;
        if (prefetched) prefetched = false;
        else
        {
            var pending = nextPicture is { Pending: true } ? nextPicture : null;
            bool ok = pending?.Take() ?? Read(Frame, pixels);
            if (!ok) { ended = true; return false; }
            if (pending?.SamePicture != true) PictureVersion = Interlocked.Increment(ref nextVersion);
            seen = true;
        }
        if (readAhead)
        {
            nextPicture ??= new ReadAhead(this);
            nextPicture.Start();
        }
        return true;
    }

    bool Read(SKBitmap surface, SKPixmap writable)
    {
        // The decoder owns both the bitmap and its writable view until Dispose.
        // Read directly into it. An incomplete frame must never reach the renderer.
        var bytes = writable.GetPixelSpan<byte>();
        int size = surface.ByteCount;
        int used;
        // Only time a pending frame read. The UI can pause indefinitely
        // between requests without the guard firing on an idle decoder.
        timeout.Change(30000, Timeout.Infinite);
        try
        {
            used = process.StandardOutput.BaseStream.ReadAtLeast(bytes, size, throwOnEndOfStream: false);
            if (used != size) process.WaitForExit();
        }
        finally { timeout.Change(Timeout.Infinite, Timeout.Infinite); }
        token.ThrowIfCancellationRequested();
        if (timedOut) throw new TimeoutException(L.Text("视频解码超时，请检查源文件。", "Video decoding timed out. Check the source file."));
        if (used == size)
        {
            surface.NotifyPixelsChanged();
            return true;
        }
        if (process.ExitCode != 0) throw new IOException(errors.GetAwaiter().GetResult());
        if (used != 0) throw new InvalidDataException(L.Text("视频帧不完整。", "Incomplete video frame."));
        if (!seen) throw new IOException(L.Text("无法读取视频帧。", "No decodable video frame."));
        return false;
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { reg.Dispose(); } catch { }
        Tools.Kill(process);
        nextPicture?.Dispose();
        timeout.Dispose();
        try { process.WaitForExit(1500); } catch { }
        try { process.Dispose(); } catch { }
        pixels.Dispose();
        Frame.Dispose();
    }
}

internal static partial class Media
{
    static readonly object stillCacheGate = new();
    static string? cachedMediaPath;
    static int cachedW, cachedH;
    static readonly LinkedList<((long Time, long Offset) FrameKey, SKBitmap Screen, SKBitmap? Camera, CameraDemand Demand)> frameLru = new();
    static (long Time, long Offset) FrameKey(double time, double lead) =>
        ((long)Math.Round(time * 10000000), (long)Math.Round(lead * 10000000));
    static void TrimFrames()
    {
        long bytes = 0;
        for (var node = frameLru.First; node != null; node = node.Next)
            bytes += node.Value.Screen.ByteCount + (long)(node.Value.Camera?.ByteCount ?? 0);
        while (frameLru.Count > 1 && (frameLru.Count > 64 || bytes > 160L * 1024 * 1024))
        {
            var last = frameLru.Last!.Value;
            frameLru.RemoveLast();
            bytes -= last.Screen.ByteCount + (long)(last.Camera?.ByteCount ?? 0);
            last.Screen.Dispose(); last.Camera?.Dispose();
        }
    }

    // Each consumer owns its SKBitmap handle. ExtractSubset shares Skia's
    // ref-counted pixels, so eviction can safely dispose the cache handle
    // without copying a full 4K frame or invalidating an in-progress draw.
    internal static SKBitmap SharePixels(this SKBitmap source)
    {
        if (!source.IsImmutable) throw new InvalidOperationException("Frame is still writable");
        var view = new SKBitmap();
        if (source.ExtractSubset(view, new SKRectI(0, 0, source.Width, source.Height))) return view;
        view.Dispose();
        return source.Copy();
    }

    public static void ClearCache(string? keepPointer = null)
    {
        lock (stillCacheGate)
        {
            foreach (var item in frameLru) { item.Screen.Dispose(); item.Camera?.Dispose(); }
            frameLru.Clear();
            cachedMediaPath = null;
        }
        Composer.ClearAssetCaches(keepPointer);
        Analysis.Clear();
    }

    static (int, int) SourceSize(Project p, Clip clip, int w, int h)
    {
        var crop = Composer.SourceCrop(clip.Scene);
        double scale = Math.Min(1, Math.Max(w / (p.Width * (double)crop.Width), h / (p.Height * (double)crop.Height)) * 1.3);
        return (Math.Max(2, (int)(p.Width * scale) / 2 * 2), Math.Max(2, (int)(p.Height * scale) / 2 * 2));
    }
    static double Offset(Project p)
    {
        var path = Path.Combine(p.Folder, "camera.offset");
        return File.Exists(path) && double.TryParse(File.ReadAllText(path), CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    // Arrow-key inspection tends to continue in the same direction. Keep a
    // short run of immutable *source* frames, never baked edits. Restrict
    // this to known 30/60 grids, one clip, and no independent camera clock.
    static SKBitmap? StepWindow(Project input, Clip clip, double sample, double lead, int w, int h, int step, CancellationToken ct)
    {
        if (clip.Frozen || step == 0 || File.Exists(Path.Combine(input.Folder, "camera.mp4"))) return null;
        int capacity = (int)Math.Min(8, 64L * 1024 * 1024 / (4L * w * h));
        if (capacity < 2) return null;
        double rate = PreviewTiming.EditRate(input.Media, Tools.Probe(input.Media, ct).Fps);
        if (rate is not (30 or 60)) return null;
        int count = 1;
        for (; count < capacity; ++count)
        {
            double t = sample + Math.Sign(step) * count / rate;
            if (t < clip.Start - .0000001 || t > Math.Min(clip.End, input.Duration) - .00001) break;
        }
        if (count < 2) return null;
        int at = step > 0 ? 0 : count - 1;
        double from = Math.Max(0, sample - at / rate);
        using var stream = new Decoder(input.Media, from, w, h, rate, ct, limit: count);
        var pictures = new List<SKBitmap>(count);
        try
        {
            while (pictures.Count < count && stream.Next())
            {
                var copy = stream.Frame.Copy();
                pictures.Add(copy);
                copy.SetImmutable();
            }
            if (pictures.Count <= at) return null;
            lock (stillCacheGate)
            {
                ct.ThrowIfCancellationRequested();
                if (string.Equals(cachedMediaPath, input.Media, StringComparison.OrdinalIgnoreCase) && cachedW == w && cachedH == h)
                {
                    for (int i = 0; i < pictures.Count; i++)
                    {
                        var key = FrameKey(from + i / rate, lead);
                        if (!frameLru.Any(frame => frame.FrameKey == key && frame.Demand == default))
                            frameLru.AddFirst((key, pictures[i].SharePixels(), null, default));
                    }
                    TrimFrames();
                }
            }
            return pictures[at].SharePixels();
        }
        finally { foreach (var picture in pictures) picture.Dispose(); }
    }

    static (SKBitmap Screen, SKBitmap? Camera) DecodeSourceCached(Project p, Clip clip, double sourceTime, double cameraLead,
        int w, int h, CameraDemand demand, CancellationToken ct, int step)
    {
        var (sw, sh) = SourceSize(p, clip, w, h);
        var key = FrameKey(sourceTime, cameraLead);
        lock (stillCacheGate)
        {
            if (!string.Equals(cachedMediaPath, p.Media, StringComparison.OrdinalIgnoreCase) || cachedW != sw || cachedH != sh)
            {
                foreach (var item in frameLru) { item.Screen.Dispose(); item.Camera?.Dispose(); }
                frameLru.Clear();
                cachedMediaPath = p.Media; cachedW = sw; cachedH = sh;
            }
            for (var node = frameLru.First; node != null; node = node.Next)
            {
                if (node.Value.FrameKey == key && node.Value.Demand == demand)
                {
                    frameLru.Remove(node); frameLru.AddFirst(node);
                    return (node.Value.Screen.SharePixels(), node.Value.Camera?.SharePixels());
                }
            }
        }
        if (step != 0 && StepWindow(p, clip, sourceTime, cameraLead, sw, sh, step, ct) is { } ahead)
            return (ahead, null);
        using var screen = new Decoder(p.Media, sourceTime, sw, sh, 30, ct, single: true); screen.Next();
        var camera = Path.Combine(p.Folder, "camera.mp4");
        Decoder? cam = null;
        try
        {
            if (File.Exists(camera) && sourceTime + cameraLead >= Offset(p))
            {
                double position = sourceTime + cameraLead - Offset(p);
                var meta = Tools.Probe(camera, ct);
                if (position < meta.Seconds)
                {
                    var (cw, ch) = demand.Fit(meta.W, meta.H);
                    cam = new Decoder(camera, position, cw, ch, 30, ct, single: true);
                    cam.Next();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            cam?.Dispose();
            cam = null;
        }
        catch { cam?.Dispose(); throw; }
        using var camGuard = cam;
        ct.ThrowIfCancellationRequested();
        // Single-frame decoders cannot write to these pixels again.
        screen.Frame.SetImmutable();
        cam?.Frame.SetImmutable();
        var screenCopy = screen.Frame.SharePixels();
        var camCopy = cam?.Frame.SharePixels();
        lock (stillCacheGate)
        {
            if (string.Equals(cachedMediaPath, p.Media, StringComparison.OrdinalIgnoreCase) && cachedW == sw && cachedH == sh)
            {
                frameLru.AddFirst((key, screenCopy.SharePixels(), camCopy?.SharePixels(), demand));
                TrimFrames();
            }
        }
        return (screenCopy, camCopy);
    }

    static bool TryCopyCachedPair(Project edit, Clip clip, Project input, double sourceTime, double cameraLead,
        int width, int height, out SKBitmap? scr, out SKBitmap? cam, bool reduced = false)
    {
        var (sw, sh) = SourceSize(input, clip, width, height);
        var demand = File.Exists(edit.Track(clip, "camera.mp4")) ? CameraDemand.For(edit, clip, width, height) : default;
        var key = FrameKey(sourceTime, cameraLead);
        scr = null; cam = null;
        lock (stillCacheGate)
        {
            if (string.Equals(cachedMediaPath, input.Media, StringComparison.OrdinalIgnoreCase) &&
                (cachedW == sw && cachedH == sh || reduced && cachedW >= sw && cachedH >= sh))
            {
                for (var node = frameLru.First; node != null; node = node.Next)
                {
                    if (node.Value.FrameKey == key)
                    {
                        if (node.Value.Demand != demand) continue;
                        scr = node.Value.Screen.SharePixels(); cam = node.Value.Camera?.SharePixels();
                        return true;
                    }
                }
            }
        }
        return false;
    }

    static SKBitmap? NearestCamera(Project p, double sourceTime, double cameraLead)
    {
        lock (stillCacheGate)
        {
            if (!string.Equals(cachedMediaPath, p.Media, StringComparison.OrdinalIgnoreCase) || frameLru.Count == 0) return null;
            var at = (long)Math.Round((sourceTime + cameraLead) * 10000000);
            var closest = frameLru.MinBy(entry => Math.Abs(entry.FrameKey.Time + entry.FrameKey.Offset - at));
            return Math.Abs(closest.FrameKey.Time + closest.FrameKey.Offset - at) <= 4000000 ? closest.Camera?.SharePixels() : null;
        }
    }

    static void EnsureBitmap(ref SKBitmap? target, int w, int h)
    {
        if (target != null && (target.Width != w || target.Height != h))
        {
            target.Dispose();
            target = null;
        }
        target ??= new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
    }

    static (int Index, Clip Clip, Project Input, double Time, double Sample, double CameraLead) Locate(Project p, double timeline)
    {
        var (i, t) = p.Map(timeline);
        var clip = p.Clips[i];
        var input = p.ForSource(clip);
        t = Math.Clamp(t, clip.Start, Math.Max(clip.Start, clip.End - .00001));
        double position = Math.Clamp(clip.Sample(t), 0, Math.Max(0, input.Duration - .00001));
        var correction = p.CameraCorrection(clip.SourceId, clip.Sample(t));
        return (i, clip, input, t, position, p.SceneAt(clip, t).CameraLead + correction.Shift);
    }

    // Composite directly into a reusable bitmap during an interactive edit.
    public static bool TryRenderFastTo(Project p, double timeline, int height, ref SKBitmap? target, bool fastQuality = true)
    {
        var (i, clip, input, t, sample, cameraLead) = Locate(p, timeline);
        var (w, h) = p.Size(height);
        SKBitmap? scr, cam;
        if (clip.IsGap || p.SceneAt(clip, t).ScreenHidden && !File.Exists(p.Track(clip, "camera.mp4")))
        { scr = new SKBitmap(2, 2); cam = null; }
        else if (!TryCopyCachedPair(p, clip, input, sample, cameraLead, w, h, out scr, out cam, fastQuality) || scr == null) return false;
        using (scr) using (cam)
        {
            EnsureBitmap(ref target, w, h);
            using var compose = new Composer(p) { CachedLayersOnly = true };
            compose.Draw(target!, scr, cam, clip, t, i, fastQuality);
            return compose.LayersReady;
        }
    }

    // Scrub from the high-resolution LRU or the nearest filmstrip frame.
    public static bool TryRenderScrubTo(Project p, double timeline, int height, ref SKBitmap? target)
    {
        if (TryRenderFastTo(p, timeline, height, ref target, fastQuality: true)) return true;
        var (i, clip, input, t, sample, cameraLead) = Locate(p, timeline);
        var cache = Analysis.CacheFor(input);
        using var scr = cache.CopyNearestFrame(sample);
        if (scr == null) return false;
        var (w, h) = p.Size(height);
        EnsureBitmap(ref target, w, h);
        using var cam = NearestCamera(input, sample, cameraLead);
        using var compose = new Composer(p) { CachedLayersOnly = true };
        compose.Draw(target!, scr, cam, clip, t, i, fastQuality: true);
        return true;
    }

    // Zero-PNG background high-res render directly into a fresh SKBitmap
    public static SKBitmap RenderStillBitmap(Project p, double timeline, int height, CancellationToken ct) =>
        RenderStepBitmap(p, timeline, height, ct, 0);
    internal static SKBitmap RenderStepBitmap(Project p, double timeline, int height, CancellationToken ct, int direction)
    {
        var (i, clip, input, t, sample, cameraLead) = Locate(p, timeline);
        var (w, h) = p.Size(height);
        bool hasCamera = !clip.IsGap && File.Exists(p.Track(clip, "camera.mp4"));
        var (scr, cam) = p.SceneAt(clip, t).ScreenHidden && !hasCamera
            ? (new SKBitmap(2, 2), (SKBitmap?)null)
            : DecodeSourceCached(input, clip, sample, cameraLead, w, h, hasCamera ? CameraDemand.For(p, clip, w, h) : default, ct, direction);
        var dest = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        try
        {
            using (scr) using (cam)
            using (var compose = new Composer(p))
            {
                compose.Draw(dest, scr, cam, clip, t, i, fastQuality: false, ct: ct);
                return dest;
            }
        }
        catch { dest.Dispose(); throw; }
    }

    // Fast synchronous composite returning PNG bytes (kept for verification & CLI usage).
    public static byte[]? TryFastStill(Project p, double timeline, int height)
    {
        SKBitmap? bmp = null;
        try
        {
            if (!TryRenderFastTo(p, timeline, height, ref bmp, fastQuality: false) || bmp == null) return null;
            using var image = SKImage.FromBitmap(bmp); using var png = image.Encode(SKEncodedImageFormat.Png, 82);
            return png.ToArray();
        }
        finally { bmp?.Dispose(); }
    }

    // Ultra-fast scrub preview returning PNG bytes (kept for verification).
    public static byte[]? TryScrubStill(Project p, double timeline, int height)
    {
        SKBitmap? bmp = null;
        try
        {
            if (!TryRenderScrubTo(p, timeline, height, ref bmp) || bmp == null) return null;
            using var image = SKImage.FromBitmap(bmp); using var png = image.Encode(SKEncodedImageFormat.Png, 75);
            return png.ToArray();
        }
        finally { bmp?.Dispose(); }
    }

    public static byte[] Still(Project p, double timeline, int height, CancellationToken ct)
    {
        using var bmp = RenderStillBitmap(p, timeline, height, ct);
        using var image = SKImage.FromBitmap(bmp); using var png = image.Encode(SKEncodedImageFormat.Png, 85);
        return png.ToArray();
    }
    // A freeze locks source time, but timed overlays, captions, intros or
    // effect spans can still change the visible result on the edit clock.
    internal static bool CanHold(Project p, Clip clip, double firstTime = 0, double lastTime = double.PositiveInfinity)
    {
        if (!clip.Frozen || (p.Opening is { } intro ? intro.Enabled && firstTime < intro.Duration : clip.Scene.Intro))
            return false;
        return !p.Effects.Any(e => e.Group == clip.Group && e.Start < clip.End && e.End > clip.Start) &&
            !p.Layers.Any(l => l.Kind != "audio" && l.Start < lastTime && l.End > firstTime) &&
            (!p.CaptionStyle.Visible || !p.Captions.Any(c => c.Start < lastTime && c.End > firstTime));
    }

    internal static bool HoldRange(Project p, Clip clip, double start, int count, int fps)
        => clip.Frozen && count > 1 && CanHold(p, clip, start, start + count / (double)fps);

    // A single source-time sampler feeds both interactive playback and encoded output.
    public static void Frames(Project p, Clip clip, double start, int count, int width, int height, int fps,
                              Composer composer, CancellationToken ct, Action<SKBitmap, int> visit, int clipIndex = -1,
                              FrameSequence? sequence = null, Func<SKBitmap>? acquire = null, Func<int, bool>? skipRender = null)
    {
        var input = p.ForSource(clip);
        var (sw, sh) = SourceSize(input, clip, width, height);
        double at = Math.Clamp(clip.Sample(start), 0, Math.Max(0, input.Duration - .00001));
        bool hide = clip.IsGap || clip.Scene.ScreenHidden && !p.Effects.Any(e => e.Kind == EffectKind.Canvas && e.Group == clip.Group && !e.Scene.ScreenHidden);
        using var blank = hide ? new SKBitmap(2, 2) : null;
        if (hide || clip.Frozen) sequence?.CloseScreen();
        using var local = !hide && (sequence == null || clip.Frozen) ?
            new Decoder(input.Media, at, sw, sh, clip.Frozen ? 30 : fps / clip.Speed, ct, single: clip.Frozen) : null;
        var screen = hide ? null : local ?? sequence!.Get(input.Media, at, sw, sh, fps / clip.Speed, count, ct);
        var camera = Path.Combine(input.Folder, "camera.mp4");
        var offset = Offset(input);
        var cameraInfo = !clip.IsGap && File.Exists(camera) ? Tools.Probe(camera, ct) : default;
        using var localCamera = sequence == null ? new CameraSequence() : null;
        var reader = sequence?.Camera ?? localCamera!;
        var cameraSize = cameraInfo.Seconds > 0
            ? CameraDemand.For(p, clip, width, height).Fit(cameraInfo.W, cameraInfo.H) : default;
        if (cameraInfo.Seconds <= 0) reader.Dispose();
        using var owned = acquire == null ? new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque) : null;
        bool hold = owned != null && clip.Frozen && CanHold(p, clip,
            composer.ClipStart(clipIndex < 0 ? p.Clips.IndexOf(clip) : clipIndex) + (start - clip.Start) / clip.Speed);
        bool overlap = !clip.Frozen && screen != null && count >= 6 && Environment.ProcessorCount > 2 &&
            screen.Frame.ByteCount is >= 512 * 1024 and <= 36 * 1024 * 1024;
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i > 0 && hold) { visit(owned!, i); continue; }
            var source = Math.Min(clip.End - .0000001, start + i * clip.Speed / fps);
            if (i == 0 || !clip.Frozen) screen?.Next(overlap && i + 1 < count);
            if (cameraInfo.Seconds <= 0)
            {
                if (skipRender?.Invoke(i) == true) continue;
                var frame = owned ?? acquire!();
                composer.Draw(frame, screen?.Frame ?? blank!, null, clip, source, clipIndex, renderFps: fps, ct: ct, decoder: screen);
                visit(frame, i);
                continue;
            }
            var scene = p.EffectAt(EffectKind.Camera, source, clip.Group)?.Scene ?? clip.Scene;
            var adjustment = p.CameraCorrection(clip.SourceId, clip.Sample(source));
            double cameraTime = clip.Sample(source) - offset + scene.CameraLead + adjustment.Shift;
            // A hidden target can still contribute pixels during entry and return.
            bool show = adjustment.Rate > .0001 && cameraTime >= 0 && cameraTime < cameraInfo.Seconds &&
                scene.CameraSize > 0 && CameraLayout.At(p, clip, source, width, height, cameraInfo.W / (double)cameraInfo.H).Opacity > 0;
            double step = clip.Frozen ? 0 : clip.Speed * adjustment.Rate / fps;
            var cam = show ? reader.Read(camera, cameraTime, cameraSize.W, cameraSize.H, step, ct) : null;
            if (skipRender?.Invoke(i) == true) continue;
            var output = owned ?? acquire!();
            composer.Draw(output, screen?.Frame ?? blank!, cam, clip, source, clipIndex, renderFps: fps, ct: ct, decoder: screen);
            visit(output, i);
        }
    }
}
