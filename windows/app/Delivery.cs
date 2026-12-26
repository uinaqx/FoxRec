using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

internal readonly record struct ExportInterval(double Start, double End)
{
    public double Duration => End - Start;
    // Older manifests used ffprobe's six decimal duration. A rounded-up
    // fractional microsecond must not become a duplicate frame at OUT.
    internal static int CoveringFrames(double duration, int fps) =>
        Math.Max(1, checked((int)Math.Ceiling((duration - .0000005) * fps - .0000001)));
    internal int FrameCount(Project p, int fps)
    {
        double ticks = Duration * fps;
        int rounded = Math.Max(1, checked((int)Math.Round(ticks)));
        if (rounded >= ticks - fps * .0000005 - .0000001 || p.Clips.Count == 0) return rounded;
        var last = p.Clips[p.Map(Math.Max(Start, End - .0000001)).Index];
        // The last WGC presentation may live for less than half a tick.
        // Cover that partial slot just as the player does. Keep legacy CFR
        // and imported projects on their original nearest-frame policy.
        return !last.Frozen && PreviewTiming.CaptureRate(p.Track(last, "screen.mp4")) != null
            ? CoveringFrames(Duration, fps) : rounded;
    }
    internal void Validate(Project p)
    {
        if (!double.IsFinite(Start) || !double.IsFinite(End) || Start < 0 || End > p.Length + .000001 || Duration < .000001)
            throw new ArgumentException(Text("导出范围超出时间线或为空。", "The export range must be inside the timeline."));
    }
}

internal static class HardwareEncoder
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayAdapter
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string RegistryKey;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string? device, uint i, ref DisplayAdapter info, uint flags);

    static IEnumerable<string> Candidates()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        var found = new HashSet<string>(StringComparer.Ordinal);
        for (uint i = 0; i < 32; i++)
        {
            var gpu = new DisplayAdapter { Size = Marshal.SizeOf<DisplayAdapter>() };
            if (!EnumDisplayDevices(null, i, ref gpu, 0)) break;
            string id = (gpu.Id + " " + gpu.Description).ToLowerInvariant();
            if (id.Contains("ven_10de") || id.Contains("nvidia")) found.Add("nvenc");
            if (id.Contains("ven_8086") || id.Contains("intel")) found.Add("qsv");
            if (id.Contains("ven_1002") || id.Contains("radeon")) found.Add("amf");
            if (id.Contains("adreno") || id.Contains("qualcomm")) found.Add("mf");
        }
        foreach (string encoder in new[] { "nvenc", "qsv", "amf", "mf" })
            if (found.Contains(encoder)) yield return encoder;
    }

    internal static IEnumerable<string> Options(string encoder)
    {
        if (encoder.EndsWith("_mf", StringComparison.Ordinal)) return ["-hw_encoding", "1"];
        if (encoder.EndsWith("_nvenc", StringComparison.Ordinal)) return ["-preset", "p4"];
        if (encoder.EndsWith("_qsv", StringComparison.Ordinal)) return ["-preset", "medium"];
        return [];
    }

    // Listing compiled FFmpeg encoders alone does not establish that a
    // driver can actually encode the requested dimensions and codec.
    static readonly ConcurrentDictionary<(bool Hevc, int Width, int Height, int Fps), string> tested = new();
    internal static string Select(bool hevc, int width, int height, int fps, CancellationToken ct)
    {
        var key = (hevc, width, height, fps);
        if (tested.TryGetValue(key, out var previous)) return previous;
        foreach (string accelerator in Candidates())
        {
            ct.ThrowIfCancellationRequested();
            string name = (hevc ? "hevc_" : "h264_") + accelerator;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                Tools.Run(["-nostdin", "-v", "error", "-f", "lavfi", "-i", $"color=size={width}x{height}:rate={fps}",
                    "-frames:v", "1", "-vf", "format=nv12", "-c:v", name, ..Options(name), "-f", "null", "-"], budget.Token);
                return tested[key] = name;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (IOException) { ct.ThrowIfCancellationRequested(); }
        }
        return tested[key] = "";
    }
}

internal static partial class Media
{
    static string TempFor(string destination, string extension) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, ".foxrec-" + Guid.NewGuid().ToString("N") + extension);

    internal static void RemoveStagedFile(string temp)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { File.Delete(temp); return; }
            catch (IOException ex) when (attempt < 6 && (ex.HResult & 0xffff) is 32 or 33)
            {
                // Short-lived Windows sharing violations can also come from
                // shell thumbnail or on-access readers of a just-closed file.
                Thread.Sleep(15 << attempt);
            }
        }
    }

    internal static void SaveFrame(Project p, string destination, double at, int height, CancellationToken ct)
    {
        if (ProtectedFile(p, destination)) throw new IOException(Text("无法覆盖工程原始素材。", "Cannot overwrite source media."));
        if (!double.IsFinite(at) || at < 0 || at > p.Length) throw new ArgumentOutOfRangeException(nameof(at));
        at = Math.Min(at, Math.Max(0, p.Length - .00001));
        ValidateMedia(p, false, new(at, Math.Min(p.Length, at + .000001)));
        string temp = TempFor(destination, ".png");
        try
        {
            ct.ThrowIfCancellationRequested();
            using var frame = RenderStillBitmap(p, at, height, ct);
            using var image = SKImage.FromBitmap(frame);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100) ?? throw new IOException("PNG encoding failed");
            using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write)) data.SaveTo(stream);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, destination, true);
        }
        finally { RemoveStagedFile(temp); }
    }

    internal static void ExportGif(Project p, string destination, ExportInterval interval, int height, int fps,
        CancellationToken ct, Action<double> progress)
    {
        ct.ThrowIfCancellationRequested();
        interval.Validate(p);
        if (height is not (360 or 480 or 720) || fps is not (10 or 15 or 20)) throw new ArgumentOutOfRangeException(nameof(fps));
        if (ProtectedFile(p, destination)) throw new IOException(Text("无法覆盖工程原始素材。", "Cannot overwrite source media."));
        ValidateMedia(p, false, interval);
        var (w, h) = p.Size(height);
        int total = Math.Max(1, checked((int)Math.Round(interval.Duration * fps)));
        string temp = TempFor(destination, ".gif");
        try
        {
            // One palette per frame keeps memory bounded for long selections.
            List<string> args = RawInput(w, h, fps);
            args.AddRange(["-filter_complex", "[0:v]split=2[a][b];[a]palettegen=stats_mode=single:reserve_transparent=0[p];[b][p]paletteuse=new=1:dither=bayer:bayer_scale=3[v]",
                "-map", "[v]", "-loop", "0", "-an", temp]);
            EncodePipe(p, args, w, h, interval.Start, total, fps, ct, progress);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, destination, true);
            progress(1);
        }
        finally { RemoveStagedFile(temp); }
    }

    static List<string> RawInput(int w, int h, int fps, PixelPipe? pixels = null)
    {
        List<string> args = ["-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-f", "rawvideo",
            "-pixel_format", pixels?.Format ?? "bgra", "-video_size", $"{w}x{h}", "-framerate", fps.ToString()];
        if (pixels != null) args.AddRange(["-colorspace", "bt709", "-color_range", "tv"]);
        args.AddRange(["-i", "pipe:0"]);
        return args;
    }

    static void EncodePipe(Project p, List<string> args, int w, int h, double start, int total, int fps,
        CancellationToken ct, Action<double> progress, PixelPipe? pixels = null, VariableVideo? variable = null)
    {
        // In particular, a static movie sends one picture and asks FFmpeg
        // to hold it. Continue monitoring output even after stdin closes.
        using var encoder = Tools.Start("ffmpeg", args, input: true);
        using var reg = ct.Register(() => Tools.Kill(encoder));
        using var activity = new ExportActivity(encoder, args[^1]);
        var errors = encoder.StandardError.ReadToEndAsync();
        try
        {
            StreamFrames(p, encoder.StandardInput.BaseStream, w, h, start, total, fps, ct,
                value => { activity.Pulse(); progress(value); }, pixels, variable);
            encoder.StandardInput.Close();
            encoder.WaitForExit();
            activity.ThrowIfExpired(ct);
            if (encoder.ExitCode != 0) throw new IOException(errors.GetAwaiter().GetResult());
        }
        catch (IOException e)
        {
            activity.ThrowIfExpired(ct);
            if (!encoder.WaitForExit(500)) throw;
            var detail = errors.GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(detail)) throw;
            throw new IOException(detail.Trim(), e);
        }
        finally { Tools.FinishWriter(encoder); }
    }
}
