using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DogSC;

// Imports operate on a snapshot off the UI thread. All media is copied to
// owned paths before a single undoable project edit publishes the new state.
internal sealed class Imports : IDisposable
{
    readonly HashSet<string> created = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> directories = new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationToken ct;
    readonly Project p;
    internal Imports(Project destination, CancellationToken token) { p = destination; ct = token; }
    internal void Commit() { created.Clear(); directories.Clear(); }
    public void Dispose()
    {
        foreach (var file in created) try { File.Delete(file); } catch (IOException) { }
        foreach (var dir in directories) try { Directory.Delete(dir, false); } catch (IOException) { }
    }

    internal static bool IsProject(string path) => Path.GetExtension(path).ToLowerInvariant() is ".foxrec" or ".dogscwin";
    internal static string Library => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "Library");
    internal static string Kind(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" => "image",
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".m4v" => "video",
        ".mp3" or ".m4a" or ".aac" or ".wav" or ".flac" or ".ogg" => "audio",
        ".html" or ".htm" or ".dmhtml" => "html",
        _ => throw new InvalidDataException(L.Text("无法导入此文件格式", "Unsupported media type"))
    };
    void Copy(string src, string dest)
    {
        ct.ThrowIfCancellationRequested();
        using var source = File.OpenRead(src);
        using var target = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        created.Add(dest);
        byte[] buffer = new byte[256 * 1024];
        int n;
        while ((n = source.Read(buffer)) != 0) { ct.ThrowIfCancellationRequested(); target.Write(buffer, 0, n); }
    }
    string SourceDir(Guid id)
    {
        string dir = p.SourceFolder(id);
        Directory.CreateDirectory(dir);
        directories.Add(dir);
        return dir;
    }
    string CopyAsset(string path)
    {
        string file = $"media-{Guid.NewGuid():N}{Path.GetExtension(path).ToLowerInvariant()}";
        Copy(path, p.Asset(file)!);
        return file;
    }
    internal static void ToLibrary(string file, string name, CancellationToken token)
    {
        Directory.CreateDirectory(Library);
        string dest = Path.Combine(Library, Path.GetFileName(name));
        if (!Project.IsLocalFile(name) || Kind(file) != Kind(dest)) throw new InvalidDataException("Invalid asset name");
        for (int n = 2; File.Exists(dest); n++)
            dest = Path.Combine(Library, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        string temp = Path.Combine(Library, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var input = File.OpenRead(file))
            using (var output = File.Create(temp)) input.CopyToAsync(output, token).GetAwaiter().GetResult();
            File.Move(temp, dest);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal ProjectAsset CreateAudio(AudioCreation spec)
    {
        ct.ThrowIfCancellationRequested();
        string file = $"audio-{Guid.NewGuid():N}.wav";
        string path = p.Asset(file)!;
        created.Add(path);
        spec.Synthesize(path, ct);
        double duration = spec.Kind == "voice" ? Inspect(path, ct).Duration : spec.Duration;
        var asset = new ProjectAsset(Guid.NewGuid(), spec.Name + ".wav", file, "audio", duration, 0, 0, true);
        p.Assets.Add(asset);
        return asset;
    }

    internal ProjectAsset ImportAsset(string path, Guid? replace = null, Dictionary<string, string>? fields = null, bool deferMotion = false)
    {
        string kind = Kind(path);
        double duration = 0; int width = 0, height = 0; bool audio = false;
        if (kind == "image")
        {
            using var stream = File.OpenRead(path);
            using var codec = SkiaSharp.SKCodec.Create(stream) ?? throw new InvalidDataException("Invalid image");
            width = codec.Info.Width; height = codec.Info.Height;
            if ((long)width * height > 100_000_000) throw new InvalidDataException("Image too large");
        }
        else if (kind is "video" or "audio")
        {
            var meta = Inspect(path, ct);
            duration = meta.Duration; width = meta.Width; height = meta.Height; audio = meta.Audio;
            if (kind == "audio" && !audio || kind == "video" && (width <= 0 || height <= 0))
                throw new InvalidDataException(L.Text("文件没有所需的音视频轨道。", "Missing media stream."));
        }
        string? rendered = null;
        if (kind == "html")
        {
            var info = HtmlMotion.Describe(path);
            duration = info.Duration; width = 1280; height = 720;
            if (fields != null)
                foreach (var (key, value) in fields) info.Fields[key] = value;
            fields = info.Fields;
            if (!deferMotion)
            {
                rendered = $"motion-{Guid.NewGuid():N}.mov";
                string file = p.Asset(rendered)!;
                created.Add(file);
                HtmlMotion.Render(path, file, fields, duration, ct).GetAwaiter().GetResult();
            }
        }
        if (replace is Guid id && p.AssetById(id)?.Kind != kind) throw new InvalidDataException("Media types differ");
        var name = fields != null && replace is Guid prior ? p.AssetById(prior)?.Name ?? Path.GetFileName(path) : Path.GetFileName(path);
        var asset = new ProjectAsset(replace ?? Guid.NewGuid(), name, CopyAsset(path), kind, duration, width, height, audio)
        { Rendered = rendered, Fields = fields };
        p.Assets.RemoveAll(a => a.Id == replace);
        p.Assets.Add(asset);
        return asset;
    }
    internal static (int Width, int Height, double Duration, bool Audio) Inspect(string path, CancellationToken ct)
    {
        using var probe = Tools.Start("ffprobe", ["-v", "error", "-show_entries", "stream=codec_type,width,height:format=duration", "-of", "json", path], output: true);
        using var reg = ct.Register(() => Tools.Kill(probe));
        var err = probe.StandardError.ReadToEndAsync();
        var data = probe.StandardOutput.ReadToEnd();
        probe.WaitForExit();
        ct.ThrowIfCancellationRequested();
        if (probe.ExitCode != 0) throw new IOException(err.GetAwaiter().GetResult());
        using var json = JsonDocument.Parse(data);
        int w = 0, h = 0; bool audio = false;
        foreach (var s in json.RootElement.GetProperty("streams").EnumerateArray())
        {
            if (s.GetProperty("codec_type").GetString() == "audio") audio = true;
            if (w == 0 && s.GetProperty("codec_type").GetString() == "video")
            {
                w = s.GetProperty("width").GetInt32();
                h = s.GetProperty("height").GetInt32();
            }
        }
        if (!json.RootElement.GetProperty("format").TryGetProperty("duration", out var len) ||
            !double.TryParse(len.GetString(), System.Globalization.CultureInfo.InvariantCulture, out double duration) || duration is not (> 0 and < 1e8))
            throw new InvalidDataException("Unknown media duration");
        return (w, h, duration, audio);
    }

    internal static Project NewVideo(string path, string destination, CancellationToken token)
    {
        if (Directory.Exists(destination)) throw new IOException("Destination already exists");
        string stage = destination + ".import-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stage);
        try
        {
            NormalizeVideo(path, stage, token);
            var project = Project.Create(stage);
            project.Title = Path.GetFileNameWithoutExtension(path);
            project.Clips[0].Scene.AutoZoom = false;
            project.Save();
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, destination);
            return Project.Open(Path.Combine(destination, "project.foxrec"));
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }
    internal static void NormalizeVideo(string input, string folder, CancellationToken token)
    {
        var meta = Inspect(input, token);
        if (meta.Width < 2 || meta.Height < 2) throw new InvalidDataException("Missing video");
        string screen = Path.Combine(folder, "screen.mp4");
        string audio = Path.Combine(folder, "system.wav");
        var args = new List<string> { "-nostdin", "-v", "error", "-n", "-i", input, "-map", "0:v:0", "-an",
            "-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2", "-c:v", "libx264", "-preset", "veryfast", "-crf", "15",
            "-pix_fmt", "yuv420p", "-movflags", "+faststart", screen };
        if (meta.Audio) args.AddRange(["-map", "0:a:0", "-vn", "-c:a", "pcm_s16le", "-ac", "2", "-ar", "48000", "-rf64", "auto", audio]);
        Tools.Run(args, token);
    }

    internal Guid AddStill(string? path)
    {
        var id = Guid.NewGuid();
        string target = Path.Combine(SourceDir(id), "screen.mp4");
        created.Add(target);
        // A small seekable proxy supplies one frame. The timeline owns its
        // duration, so extending a still never duplicates the image on disk.
        string[] input = path == null ? ["-f", "lavfi", "-i", "color=c=black:s=1280x720:d=0.12"] : ["-i", path];
        Tools.Run(["-nostdin", "-v", "error", "-n", .. input, "-an", "-vf",
            "scale=w=min(iw\\,3840):h=min(ih\\,2160):force_original_aspect_ratio=decrease:force_divisible_by=2:flags=lanczos,tpad=stop_mode=clone:stop_duration=0.12",
            "-frames:v", "3", "-r", "30", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "8", "-pix_fmt", "yuv444p", target], ct);
        var meta = Tools.Probe(target);
        p.Sources.Add(new(id, path == null ? L.Text("动效底图", "Motion backdrop") : Path.GetFileName(path), meta.W, meta.H, meta.Seconds, 0, []));
        return id;
    }

    internal void AppendImage(string path, double seconds = 3)
    {
        var id = AddStill(path);
        p.Clips.Add(new(0, Math.Clamp(seconds, .05, 3600), 1, new Scene { AutoZoom = false })
        { SourceId = id, Group = id, FreezeFrame = 0 });
    }

    internal void AppendVideo(string path)
    {
        var id = Guid.NewGuid();
        string folder = SourceDir(id);
        foreach (var name in new[] { "screen.mp4", "system.wav" }) created.Add(Path.Combine(folder, name));
        NormalizeVideo(path, folder, ct);
        var meta = Tools.Probe(Path.Combine(folder, "screen.mp4"));
        p.Sources.Add(new(id, Path.GetFileName(path), meta.W, meta.H, meta.Seconds, 0, []));
        p.Clips.Add(new(0, meta.Seconds, 1, new Scene { AutoZoom = false }) { SourceId = id, Group = id });
    }

    internal void AppendProject(string path)
    {
        var incoming = Project.Open(path);
        double at = p.Length;
        var sourceMap = new Dictionary<Guid, Guid>();
        var groups = new Dictionary<Guid, Guid>();
        var lineages = new Dictionary<Guid, Guid>();
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var assets = new Dictionary<Guid, Guid>();
        static Guid Batch(Dictionary<Guid, Guid> map, Guid input)
        {
            if (!map.TryGetValue(input, out Guid value)) map[input] = value = Guid.NewGuid();
            return value;
        }
        string? FileFor(string? name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string src = incoming.Asset(name) ?? throw new InvalidDataException("Invalid project asset path");
            if (!files.TryGetValue(src, out var file))
            {
                _ = Kind(name);
                files[src] = file = CopyAsset(src);
            }
            return file;
        }
        Scene Remap(Scene s) => s with { BackgroundImage = FileFor(s.BackgroundImage), Sticker = FileFor(s.Sticker) };
        Guid CopyRecording(Guid recording)
        {
            if (!sourceMap.TryGetValue(recording, out Guid id))
            {
                id = Guid.NewGuid(); sourceMap.Add(recording, id);
                foreach (var point in incoming.CameraAnchors.Where(a => a.SourceId == recording))
                    p.SetAnchor(id, point.Time, point.Offset);
                foreach (var point in incoming.MicrophoneAnchors.Where(a => a.SourceId == recording))
                    p.SetAnchor(id, point.Time, point.Offset, microphone: true);
                var reference = new Clip(0, 1, 1, new Scene()) { SourceId = recording };
                var source = incoming.ForSource(reference);
                string dest = SourceDir(id);
                foreach (string name in Project.RawFiles)
                {
                    string src = Path.Combine(source.Folder, name);
                    if (File.Exists(src)) Copy(src, Path.Combine(dest, name));
                }
                p.Sources.Add(new(id, incoming.Source(reference)?.Name ?? incoming.DisplayTitle, source.Width, source.Height,
                                  source.Duration, source.AudioLead, [.. source.Markers]));
            }
            return id;
        }
        foreach (var clip in incoming.Clips)
            p.Clips.Add(clip with { SourceId = CopyRecording(clip.SourceId), Group = Batch(groups, clip.Group), Lineage = Batch(lineages, clip.Lineage), Scene = Remap(clip.Scene) });
        foreach (var e in incoming.Effects)
            if (groups.TryGetValue(e.Group, out Guid group))
                p.Effects.Add(e with { Id = Guid.NewGuid(), Group = group, Scene = Remap(e.Scene) });
        foreach (var asset in incoming.Assets)
            p.Assets.Add(asset with
            {
                Id = Batch(assets, asset.Id),
                RecordingId = asset.RecordingId is Guid take ? CopyRecording(take) : null,
                File = asset.RecordingId.HasValue ? "screen.mp4" : FileFor(asset.File)!,
                Rendered = FileFor(asset.Rendered)
            });
        var layerIds = new Dictionary<Guid, Guid>();
        foreach (var l in incoming.Layers)
            p.Layers.Add(l with { Id = Batch(layerIds, l.Id), AssetId = assets.GetValueOrDefault(l.AssetId), Start = at + l.Start, End = at + l.End,
                DetachedAudio = l.DetachedAudio is Guid audio ? Batch(layerIds, audio) : null });
        foreach (var c in incoming.Captions) p.Captions.Add(c with { Id = Guid.NewGuid(), Start = at + c.Start, End = at + c.End });
    }
}
