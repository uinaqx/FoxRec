using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace DogSC;

internal static class Tools
{
    static readonly ConcurrentDictionary<string, (long Len, long Ticks, int W, int H, double Seconds, double Fps)> probeCache = new(StringComparer.OrdinalIgnoreCase);
    public static string N(double n) => n.ToString("0.########", CultureInfo.InvariantCulture);
    public static Process Start(string name, IEnumerable<string> args, bool input = false, bool output = false)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "tools", name + ".exe");
        if (!File.Exists(path)) throw new FileNotFoundException("Missing media tool", path);
        var psi = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = input, RedirectStandardOutput = output, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi) ?? throw new InvalidOperationException(path);
    }
    public static (int W, int H, double Seconds, double Fps) Probe(string path)
    {
        string full = Path.GetFullPath(path);
        var fi = new FileInfo(full);
        if (fi.Exists && probeCache.TryGetValue(full, out var hit) && hit.Len == fi.Length && hit.Ticks == fi.LastWriteTimeUtc.Ticks)
            return (hit.W, hit.H, hit.Seconds, hit.Fps);
        using var p = Start("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height,avg_frame_rate:format=duration", "-of", "json", full], output: true);
        var data = p.StandardOutput.ReadToEnd(); var error = p.StandardError.ReadToEnd(); p.WaitForExit();
        if (p.ExitCode != 0) throw new IOException(error);
        using var json = JsonDocument.Parse(data); var s = json.RootElement.GetProperty("streams")[0];
        var rate = s.GetProperty("avg_frame_rate").GetString()?.Split('/') ?? [];
        double fps = rate.Length == 2 && double.TryParse(rate[0], out var numerator) && double.TryParse(rate[1], out var divisor) && divisor > 0 && numerator > 0 ? numerator / divisor : 30;
        var res = (s.GetProperty("width").GetInt32(), s.GetProperty("height").GetInt32(), double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture), fps);
        if (fi.Exists) probeCache[full] = (fi.Length, fi.LastWriteTimeUtc.Ticks, res.Item1, res.Item2, res.Item3, res.Item4);
        return res;
    }
    public static void Kill(Process p) { try { if (!p.HasExited) p.Kill(true); } catch { } }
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
    readonly byte[] bytes;
    public SKBitmap Frame { get; }
    bool seen;
    public Decoder(string file, double start, int w, int h, double fps, CancellationToken ct)
    {
        Frame = new(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bytes = new byte[Frame.ByteCount];
        process = Tools.Start("ffmpeg", ["-nostdin", "-v", "error", "-ss", Tools.N(Math.Max(0, start)), "-i", file, "-an", "-vf", $"fps={Tools.N(fps)},scale={w}:{h}:flags=bilinear", "-pix_fmt", "bgra", "-threads", "2", "-f", "rawvideo", "pipe:1"], output: true);
        errors = process.StandardError.ReadToEndAsync(); reg = ct.Register(() => Tools.Kill(process));
    }
    public bool Next()
    {
        int used = 0; while (used < bytes.Length) { int n = process.StandardOutput.BaseStream.Read(bytes, used, bytes.Length - used); if (n == 0) break; used += n; }
        if (used == bytes.Length) { Marshal.Copy(bytes, 0, Frame.GetPixels(), used); seen = true; return true; }
        if (!seen && process.HasExited && process.ExitCode != 0) throw new IOException(errors.GetAwaiter().GetResult());
        return false;
    }
    public void Dispose()
    {
        try { reg.Dispose(); } catch { }
        Tools.Kill(process);
        try { process.WaitForExit(1500); } catch { }
        try { process.Dispose(); } catch { }
        Frame.Dispose();
    }
}

internal static class Media
{
    static readonly object stillCacheGate = new();
    static string? cachedMediaPath;
    static int cachedW, cachedH;
    static readonly LinkedList<(int FrameKey, SKBitmap Screen, SKBitmap? Camera)> frameLru = new();

    public static void ClearCache()
    {
        lock (stillCacheGate)
        {
            foreach (var item in frameLru) { item.Screen.Dispose(); item.Camera?.Dispose(); }
            frameLru.Clear();
            cachedMediaPath = null;
        }
        Composer.ClearAssetCaches();
    }

    static (int, int) SourceSize(Project p, int w, int h)
    {
        double scale = Math.Min(1, Math.Max(w / (double)p.Width, h / (double)p.Height) * 1.3);
        return (Math.Max(2, (int)(p.Width * scale) / 2 * 2), Math.Max(2, (int)(p.Height * scale) / 2 * 2));
    }
    static double Offset(Project p)
    {
        var path = Path.Combine(p.Folder, "camera.offset");
        return File.Exists(path) && double.TryParse(File.ReadAllText(path), CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    static (SKBitmap Screen, SKBitmap? Camera) DecodeSourceCached(Project p, double sourceTime, int w, int h, CancellationToken ct)
    {
        var (sw, sh) = SourceSize(p, w, h);
        int key = (int)Math.Round(sourceTime * 30);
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
                if (node.Value.FrameKey == key)
                {
                    frameLru.Remove(node); frameLru.AddFirst(node);
                    return (node.Value.Screen.Copy(), node.Value.Camera?.Copy());
                }
            }
        }
        using var screen = new Decoder(p.Media, sourceTime, sw, sh, 30, ct); screen.Next();
        var camera = Path.Combine(p.Folder, "camera.mp4");
        Decoder? cam = null;
        try
        {
            if (File.Exists(camera) && sourceTime >= Offset(p))
            {
                cam = Camera(camera, sourceTime - Offset(p), w, 30, ct);
                cam.Next();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            cam?.Dispose();
            cam = null;
        }
        using var camGuard = cam;
        ct.ThrowIfCancellationRequested();
        var screenCopy = screen.Frame.Copy();
        var camCopy = cam?.Frame.Copy();
        lock (stillCacheGate)
        {
            if (string.Equals(cachedMediaPath, p.Media, StringComparison.OrdinalIgnoreCase) && cachedW == sw && cachedH == sh)
            {
                frameLru.AddFirst((key, screenCopy.Copy(), camCopy?.Copy()));
                while (frameLru.Count > 64)
                {
                    var last = frameLru.Last!.Value; frameLru.RemoveLast();
                    last.Screen.Dispose(); last.Camera?.Dispose();
                }
            }
        }
        return (screenCopy, camCopy);
    }

    static bool TryCopyCachedPair(Project p, double sourceTime, int sw, int sh, out SKBitmap? scr, out SKBitmap? cam)
    {
        int key = (int)Math.Round(sourceTime * 30);
        scr = null; cam = null;
        lock (stillCacheGate)
        {
            if (string.Equals(cachedMediaPath, p.Media, StringComparison.OrdinalIgnoreCase) && cachedW == sw && cachedH == sh)
            {
                for (var node = frameLru.First; node != null; node = node.Next)
                {
                    if (node.Value.FrameKey == key)
                    {
                        scr = node.Value.Screen.Copy(); cam = node.Value.Camera?.Copy();
                        return true;
                    }
                }
            }
        }
        return false;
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

    // Zero-PNG direct-pixel composite into a reusable SKBitmap (~1–3 ms vs ~60–120 ms with PNG+disk!)
    public static bool TryRenderFastTo(Project p, double timeline, int height, ref SKBitmap? target, bool fastQuality = true)
    {
        var (i, t) = p.Map(timeline); var clip = p.Clips[i]; t = Math.Clamp(t, 0, Math.Max(0, p.Duration - .1));
        var (w, h) = p.Size(height); var (sw, sh) = SourceSize(p, w, h);
        if (!TryCopyCachedPair(p, t, sw, sh, out var scr, out var cam) || scr == null) return false;
        using (scr) using (cam)
        {
            EnsureBitmap(ref target, w, h);
            using var compose = new Composer(p);
            compose.Draw(target!, scr, cam, clip, t, i, fastQuality);
            return true;
        }
    }

    // Zero-PNG, zero-FFmpeg scrub composite from high-res LRU or in-RAM ProjectMediaCache (instant 60fps dragging!)
    public static bool TryRenderScrubTo(Project p, double timeline, int height, ref SKBitmap? target)
    {
        if (TryRenderFastTo(p, timeline, height, ref target, fastQuality: true)) return true;
        var (i, t) = p.Map(timeline); var clip = p.Clips[i]; t = Math.Clamp(t, 0, Math.Max(0, p.Duration - .1));
        var cache = Analysis.CacheFor(p);
        using var scr = cache.CopyNearestFrame(t);
        if (scr == null) return false;
        var (w, h) = p.Size(height);
        EnsureBitmap(ref target, w, h);
        using var compose = new Composer(p);
        compose.Draw(target!, scr, null, clip, t, i, fastQuality: true);
        return true;
    }

    // Zero-PNG background high-res render directly into a fresh SKBitmap
    public static SKBitmap RenderStillBitmap(Project p, double timeline, int height, CancellationToken ct)
    {
        var (i, t) = p.Map(timeline); var clip = p.Clips[i]; t = Math.Clamp(t, 0, Math.Max(0, p.Duration - .1));
        var (w, h) = p.Size(height);
        var (scr, cam) = DecodeSourceCached(p, t, w, h, ct);
        var dest = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        try
        {
            using (scr) using (cam)
            using (var compose = new Composer(p))
            {
                compose.Draw(dest, scr, cam, clip, t, i, fastQuality: false);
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
    static Decoder Camera(string path, double t, int w, double fps, CancellationToken ct)
    {
        var meta = Tools.Probe(path); var cw = Math.Max(2, Math.Min(meta.W, w / 2) / 2 * 2);
        return new(path, t, cw, Math.Max(2, (int)(cw * (double)meta.H / meta.W) / 2 * 2), fps, ct);
    }
    static string[] AudioTracks(Project p) => new[] { "system.wav", "mic.wav" }.Select(n => Path.Combine(p.Folder, n)).Where(File.Exists).ToArray();
    static void AddAudio(List<string> args, string[] tracks, Clip c, int inputBase, double seconds, double audioLead)
    {
        var active = new List<(string Path, double Gain)>();
        foreach (string track in tracks)
        {
            bool isMic = Path.GetFileName(track).Equals("mic.wav", StringComparison.OrdinalIgnoreCase);
            bool muted = isMic ? c.Scene.MicMuted : c.Scene.SystemMuted;
            double vol = isMic ? c.Scene.MicVolume : c.Scene.SystemVolume;
            if (!muted && vol > 0.001) active.Add((track, Math.Clamp(vol, 0, 2)));
        }
        foreach (var (track, _) in active) args.AddRange(["-ss", Tools.N(Math.Max(0, c.Start + audioLead)), "-t", Tools.N(c.End - c.Start), "-i", track]);
        if (active.Count == 0) args.AddRange(["-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo"]);
        string filter;
        if (active.Count == 0) filter = $"[{inputBase}:a]";
        else if (active.Count == 1) filter = $"[{inputBase}:a]volume={Tools.N(active[0].Gain)},";
        else
        {
            var scaled = active.Select((t, idx) => $"[{inputBase + idx}:a]volume={Tools.N(t.Gain)}[a{idx}];");
            var refs = string.Concat(Enumerable.Range(0, active.Count).Select(i => $"[a{i}]"));
            filter = string.Concat(scaled) + $"{refs}amix=inputs={active.Count}:normalize=0,alimiter=limit=0.96:latency=1,";
        }
        if (active.Count > 0 && c.Start + audioLead < 0) filter += $"adelay={Math.Round(-(c.Start + audioLead) * 1000)}:all=1,";
        double speed = c.Speed;
        while (speed < .5) { filter += "atempo=0.5,"; speed /= .5; }
        filter += $"atempo={Tools.N(speed)},apad,atrim=duration={Tools.N(seconds)},asetpts=PTS-STARTPTS[a]";
        args.AddRange(["-filter_complex", filter, "-map", "[a]"]);
    }
    // A single source-time sampler feeds both interactive playback and encoded output.
    public static void Frames(Project p, Clip clip, double start, int count, int width, int height, int fps,
                              Composer composer, CancellationToken ct, Action<SKBitmap, int> visit, int clipIndex = -1)
    {
        var (sw, sh) = SourceSize(p, width, height);
        using var screen = new Decoder(p.Media, start, sw, sh, fps / clip.Speed, ct);
        var camera = Path.Combine(p.Folder, "camera.mp4");
        var offset = Offset(p);
        Decoder? cam = null;
        try
        {
            if (File.Exists(camera)) cam = Camera(camera, Math.Max(0, start - offset), width, fps / clip.Speed, ct);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            cam?.Dispose();
            cam = null;
        }
        using var camGuard = cam;
        using var output = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var source = start + i * clip.Speed / fps;
            screen.Next();
            bool show = cam != null && source >= offset;
            if (show)
            {
                try { cam!.Next(); }
                catch (Exception ex) when (ex is IOException or JsonException) { show = false; cam = null; }
            }
            composer.Draw(output, screen.Frame, show ? cam!.Frame : null, clip, source, clipIndex);
            visit(output, i);
        }
    }
    public static void Export(Project p, string destination, int height, int fps, bool audioOnly, CancellationToken ct, Action<double> progress)
    {
        var work = Path.Combine(Path.GetTempPath(), "FoxRec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, ".foxrec-" + Guid.NewGuid().ToString("N") + Path.GetExtension(destination));
        try
        {
            var (w, h) = p.Size(height);
            var tracks = AudioTracks(p);
            using var composer = new Composer(p);

            int done = 0, total = Math.Max(1, (int)Math.Round(p.Length * fps)); double end = 0;
            var parts = new List<string>();
            for (int clipIdx = 0; clipIdx < p.Clips.Count; clipIdx++)
            {
                var c = p.Clips[clipIdx];
                ct.ThrowIfCancellationRequested(); end += c.Length; int count = (int)Math.Round(end * fps) - done; if (count <= 0) continue;
                var part = Path.Combine(work, $"part{parts.Count:D5}.mkv");
                var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y" };
                if (!audioOnly) args.AddRange(["-f", "rawvideo", "-pixel_format", "bgra", "-video_size", $"{w}x{h}", "-framerate", fps.ToString(), "-i", "pipe:0"]);
                AddAudio(args, tracks, c, audioOnly ? 0 : 1, (double)count / fps, p.AudioLead);
                if (!audioOnly) args.AddRange(["-map", "0:v", "-c:v", "libx264", "-threads", "4", "-preset", "veryfast", "-crf", "19", "-pix_fmt", "yuv420p"]);
                args.AddRange(["-c:a", "pcm_s16le", part]);
                if (audioOnly) { Tools.Run(args, ct); done += count; progress(done / (double)total); }
                else
                {
                    using var encoder = Tools.Start("ffmpeg", args, input: true); using var reg = ct.Register(() => Tools.Kill(encoder));
                    var errors = encoder.StandardError.ReadToEndAsync();
                    try
                    {
                        var bytes = new byte[w * h * 4];
                        Frames(p, c, c.Start, count, w, h, fps, composer, ct, (frame, i) =>
                        {
                            Marshal.Copy(frame.GetPixels(), bytes, 0, bytes.Length);
                            encoder.StandardInput.BaseStream.Write(bytes);
                            done++;
                            if (i % 6 == 0 || i == count - 1) progress(done / (double)total);
                        }, clipIdx);
                        encoder.StandardInput.Close(); encoder.WaitForExit(); ct.ThrowIfCancellationRequested();
                        if (encoder.ExitCode != 0) throw new IOException(errors.Result);
                    }
                    finally { Tools.Kill(encoder); }
                }
                parts.Add("file '" + Path.GetFileName(part) + "'");
            }
            var list = Path.Combine(work, "parts.txt"); File.WriteAllLines(list, parts);
            var final = new List<string> { "-nostdin", "-v", "error", "-y", "-f", "concat", "-safe", "1", "-i", list };
            if (!audioOnly) final.AddRange(["-c:v", "copy"]);
            final.AddRange(["-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", temp]);
            Tools.Run(final, ct); ct.ThrowIfCancellationRequested(); File.Move(temp, destination, true); progress(1);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); Directory.Delete(work, true); }
    }
}