using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace DogSC;

// Saved with the edit, never with device-specific encoder capabilities.
public sealed record VideoOutput(int Height = 0, int Fps = 60, bool Hevc = false, int Quality = 1, bool Variable = false)
{
    internal VideoOutput Valid() => this with
    {
        Height = Height is 720 or 1080 or 1440 or 2160 ? Height : 0,
        Fps = Fps is 30 or 60 ? Fps : 60,
        Quality = Quality is >= 0 and <= 2 ? Quality : 1
    };
}

internal readonly record struct ExportProfile(bool Hevc, int Quality, bool Hardware = false, bool Variable = false)
{
    internal static ExportProfile Default => new(false, 1);
    internal const int AudioRate = 192_000;

    // DogSC ExportSettings.outputDimensions. This is an output adaptation,
    // so changing the codec back to HEVC keeps the original canvas intact.
    internal (int Width, int Height) Dimensions(Project project, int height)
    {
        var (w, h) = project.Size(height);
        int edge = Math.Max(w, h);
        if (Hevc || edge <= 4096) return (w, h);
        int Fit(int value) => Math.Max(2, 2 * (int)Math.Round(value * 2048d / edge, MidpointRounding.AwayFromZero));
        return (Fit(w), Fit(h));
    }

    // DogSC RecorderCore/ExportPolicy.swift. The same policy drives the
    // inspector estimate and the bit budget given to x264/x265.
    internal int VideoRate(int width, int height, int fps)
    {
        (int Pixels, int Low, int High)[] anchors =
        [
            (1280 * 720, 5_000_000, 7_500_000), (1920 * 1080, 8_000_000, 12_000_000),
            (2560 * 1440, 16_000_000, 24_000_000), (3840 * 2160, 40_000_000, 55_000_000)
        ];
        double pixels = (double)width * height;
        double PixelRate(int i) => fps <= 30 ? anchors[i].Low * (fps / 30d) : fps >= 60 ? anchors[i].High * (fps / 60d)
            : anchors[i].Low + (anchors[i].High - anchors[i].Low) * ((fps - 30) / 30d);
        int hi = Array.FindIndex(anchors, a => a.Pixels >= pixels);
        int bound = hi < 0 ? anchors.Length - 1 : 0;
        double rate = PixelRate(bound) * pixels / anchors[bound].Pixels;
        if (hi > 0)
        {
            double fraction = (pixels - anchors[hi - 1].Pixels) / (anchors[hi].Pixels - anchors[hi - 1].Pixels);
            rate = PixelRate(hi - 1) + (PixelRate(hi) - PixelRate(hi - 1)) * fraction;
        }
        rate *= Quality switch { 0 => .6, 2 => 1.5, _ => 1 };
        return (int)Math.Round(Math.Max(250_000, rate * (Hevc ? .75 : 1)), MidpointRounding.AwayFromZero);
    }
}

internal static partial class Media
{
    public static void Export(Project p, string destination, int height, int fps, bool audioOnly, CancellationToken ct, Action<double> progress) =>
        ExportWithProfile(p, destination, height, fps, audioOnly, ExportProfile.Default, ct, progress);

    internal static bool ProtectedFile(Project p, string target)
    {
        string full = Path.GetFullPath(target);
        bool Same(string? path) => path != null && string.Equals(full, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        return Same(p.ProjectFile) || p.Sources.Select(a => a.Id).Prepend(Guid.Empty).Any(id =>
            Project.RawFiles.Any(n => Same(Path.Combine(p.SourceFolder(id), n)))) ||
            p.Assets.Any(a => Same(p.Asset(a.File)) || Same(p.Asset(a.Rendered))) ||
            p.Clips.Select(c => c.Scene).Concat(p.Effects.Select(e => e.Scene)).Concat(p.Layers.Where(l => l.MainStyle != null).Select(l => l.MainStyle!.Scene))
                .Any(s => Same(p.Asset(s.BackgroundImage)) || Same(p.Asset(s.Sticker)));
    }
    internal static void ValidateMedia(Project p, bool audioOnly, ExportInterval? region = null)
    {
        foreach (var layer in p.Layers.Where(l => !audioOnly || l.Kind == "audio" || l.Kind is "video" or "html" && !l.Muted && p.AssetById(l.AssetId)?.HasAudio == true))
        {
            if (layer.AssetId == Guid.Empty || region is { } r && (layer.Start >= r.End || layer.End <= r.Start)) continue;
            var path = p.LayerFile(layer);
            if (layer.Kind == "html" && (path == null || !File.Exists(path)))
                throw new IOException(L.Text("请在素材栏先渲染动效 ", "Render motion in the media panel before exporting ") + p.AssetById(layer.AssetId)?.Name);
            if (path == null || !File.Exists(path))
                throw new IOException(L.Text("请重新连接素材 ", "Relink missing media ") + p.AssetById(layer.AssetId)?.Name);
            if (layer.Kind == "image" && !Composer.ImageReadable(path))
                throw new IOException(L.Text("无法读取图片 ", "Cannot read image ") + path);
        }
        if (audioOnly) return;
        var clips = p.Clips;
        if (region is { } subset)
        {
            double head = 0;
            clips = [];
            foreach (var clip in p.Clips)
            {
                double from = Math.Max(0, subset.Start - head), to = Math.Min(clip.Length, subset.End - head);
                if (from < to) clips.Add(clip with { Start = clip.Start + from * clip.Speed, End = clip.Start + to * clip.Speed });
                head += clip.Length;
            }
        }
        var scenes = clips.Select(c => c.Scene).Concat(p.Effects.Where(e => e.Kind == EffectKind.Canvas &&
            clips.Any(c => c.Group == e.Group && c.Start < e.End && c.End > e.Start)).Select(e => e.Scene));
        foreach (string? image in scenes.SelectMany(s => new[] { s.Sticker, s.BackgroundImage }).Distinct())
            if (!string.IsNullOrWhiteSpace(image) && (p.VideoBackground(image) != null ? !File.Exists(p.Asset(image)) : !Composer.ImageReadable(p.Asset(image))))
                throw new IOException(L.Text("找不到贴图或背景，请重新连接或移除 ", "Relink or remove missing sticker or background ") + image);
    }

    public static void ExportWithProfile(Project p, string destination, int height, int fps, bool audioOnly, ExportProfile profile,
        CancellationToken ct, Action<double> progress, ExportInterval? region = null, Action<string>? reportEncoder = null)
    {
        ct.ThrowIfCancellationRequested();
        var interval = region ?? new ExportInterval(0, p.Length);
        interval.Validate(p);
        if (fps is not (30 or 60) || height < 0) throw new ArgumentOutOfRangeException(nameof(fps));
        if (ProtectedFile(p, destination)) throw new IOException(L.Text("无法覆盖工程原始素材。", "Cannot overwrite source media."));
        ValidateMedia(p, audioOnly, region);
        string temp = TempFor(destination, audioOnly ? ".m4a" : ".mp4");
        var work = Directory.CreateTempSubdirectory("FoxRec-");
        try
        {
            int total = audioOnly ? 0 : interval.FrameCount(p, fps);
            double duration = audioOnly ? interval.Duration : Math.Min(interval.Duration, total / (double)fps);
            if (audioOnly) AudioMix.Render(p, temp, work.FullName, duration, ct, interval.Start);
            ct.ThrowIfCancellationRequested();
            progress(audioOnly ? .95 : .03);
            if (!audioOnly)
            {
                var audio = AudioMix.ForVideo(p, work.FullName, duration, ct, interval.Start);
                var (w, h) = profile.Dimensions(p, height);
                int bitrate = profile.VideoRate(w, h, fps);
                bool staticMovie = p.Clips.Count == 1 && HoldRange(p, p.Clips[0], interval.Start, total, fps);
                string hardware = profile.Hardware ? HardwareEncoder.Select(profile.Hevc, w, h, fps, ct) : "";
                void Encode(string device)
                {
                    bool accelerated = device.Length > 0;
                    string codec = accelerated ? device : profile.Hevc ? "libx265" : "libx264";
                    reportEncoder?.Invoke(codec);
                    var pixels = PixelPipe.Create(w, h, accelerated);
                    VariableVideo? variable = profile.Variable
                        ? new(pixels ?? throw new IOException(L.Text("合并相同帧需要完整的 FoxRec 像素组件。",
                            "VFR export requires the FoxRec pixel library.")), fps) : null;
                    List<string> args = variable == null ? RawInput(w, h, fps, pixels) :
                        ["-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-f", "matroska",
                            "-probesize", "32", "-analyzeduration", "1", "-colorspace", "bt709", "-color_range", "tv", "-i", "pipe:0"];
                    args.AddRange(audio);
                    args.AddRange(["-c:v", codec]);
                    if (accelerated) args.AddRange(HardwareEncoder.Options(device));
                    else
                    {
                        args.AddRange(["-threads:v", Math.Clamp(Environment.ProcessorCount, 2, 12).ToString(), "-preset", "veryfast"]);
                        if (profile.Hevc) args.AddRange(["-x265-params", "pools=4:frame-threads=2:log-level=error"]);
                        // Every picture in this stream is the same. Keep the
                        // normal transform, CABAC and key-frame interval but
                        // skip scene detection and temporal lookahead.
                        else if (staticMovie) args.AddRange(["-x264-params",
                            "bframes=0:scenecut=0:rc-lookahead=0:mbtree=0:weightp=0"]);
                    }
                    var filters = new List<string>();
                    if (pixels == null) filters.Add("scale=out_color_matrix=bt709");
                    bool pad = staticMovie && variable == null;
                    if (pad) filters.Add($"tpad=stop_mode=clone:stop={total - 1}");
                    if (variable != null) args.AddRange(["-fps_mode:v", "passthrough", "-enc_time_base:v", $"1:{fps}",
                        "-video_track_timescale", "60000", "-bf:v", "0"]);
                    if (filters.Count > 0) args.AddRange(["-vf", string.Join(",", filters)]);
                    args.AddRange(["-b:v", bitrate.ToString(), "-pix_fmt", accelerated ? "nv12" : "yuv420p",
                        "-colorspace", "bt709", "-color_range", "tv", "-color_primaries", "bt709", "-color_trc", "bt709"]);
                    if (profile.Hevc) args.AddRange(["-tag:v", "hvc1"]);
                    args.AddRange(["-movflags", "+faststart", temp]);
                    EncodePipe(p, args, w, h, interval.Start, pad ? 1 : total, fps, ct, pad ? _ => { } : progress, pixels, variable);
                    variable?.Verify(temp, ct);
                }
                try { Encode(hardware); }
                catch (IOException) when (hardware.Length > 0 && !ct.IsCancellationRequested)
                {
                    // The driver can reject a real stream even after the probe.
                    // Reuse the exact same audio graph or multi-batch mix.
                    progress(.03);
                    Encode("");
                }
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, destination, true);
            progress(1);
        }
        finally
        {
            try { RemoveStagedFile(temp); } catch (IOException) { }
            try { work.Delete(true); } catch (IOException) { }
        }
    }

    internal static void ExportRaw(Project p, string destination, CancellationToken token, Action<double> progress)
    {
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException(L.Text("已存在同名文件夹，请更换导出名称。", "This destination exists. Choose another name."));
        string staging = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        var files = new List<(string Source, string Relative)>();
        foreach (var id in p.Sources.Select(s => s.Id).Prepend(Guid.Empty))
            foreach (string name in Project.RawFiles)
            {
                var source = Path.Combine(p.SourceFolder(id), name);
                if (File.Exists(source)) files.Add((source, Path.GetRelativePath(p.Folder, source)));
            }
        foreach (var asset in p.Assets.Where(a => a.RecordingId == null))
            foreach (var name in new[] { asset.File, asset.Rendered })
                if (p.Asset(name) is { } path && File.Exists(path) && files.All(f => !StringComparer.OrdinalIgnoreCase.Equals(path, f.Source))) files.Add((path, name!));
        foreach (string? name in p.Clips.Select(c => c.Scene).Concat(p.Effects.Select(e => e.Scene)).Concat(p.Layers.Where(l => l.MainStyle != null).Select(l => l.MainStyle!.Scene))
                     .SelectMany(s => new[] { s.BackgroundImage, s.Sticker }).Distinct())
            if (p.Asset(name) is { } path && File.Exists(path) && files.All(f => f.Source != path)) files.Add((path, name!));
        try
        {
            long copied = 0, total = Math.Max(1L, files.Sum(f => new FileInfo(f.Source).Length));
            byte[] buffer = new byte[1024 * 1024];
            foreach (var (source, relative) in files)
            {
                token.ThrowIfCancellationRequested();
                string path = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var from = File.OpenRead(source);
                using var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                int n;
                while ((n = from.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    to.Write(buffer, 0, n); copied += n;
                    progress(.99 * copied / total);
                }
            }
            Project.SaveJson(Path.Combine(staging, "project.foxrec"), System.Text.Json.JsonSerializer.Serialize(p, Project.Json));
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, destination); progress(1);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }
}
