using System;
using System.Collections.Generic;
using System.Globalization;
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
    internal void Discard(ProjectAsset imported)
    {
        string? file = p.Asset(imported.File);
        if (file == null || !created.Contains(file)) return;
        File.Delete(file);
        created.Remove(file);
        p.Assets.Remove(imported);
    }
    public void Dispose()
    {
        foreach (var file in created) try { File.Delete(file); } catch (IOException) { }
        foreach (var dir in directories) try { Directory.Delete(dir, false); } catch (IOException) { }
    }

    internal static bool IsProject(string path) => Path.GetExtension(path).ToLowerInvariant() is ".foxrec" or ".dogscwin";
    internal static string Library => SettingsStore.LibraryFolder;
    internal static string Kind(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" => "image",
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".m4v" or ".gif" => "video",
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
    static bool SameFile(string a, string b, CancellationToken token)
    {
        var first = new FileInfo(a);
        var second = new FileInfo(b);
        if (!first.Exists || !second.Exists || first.Length != second.Length) return false;
        if (string.Equals(first.FullName, second.FullName, StringComparison.OrdinalIgnoreCase)) return true;
        using var left = first.OpenRead();
        using var right = second.OpenRead();
        var one = new byte[65536];
        var two = new byte[65536];
        for (;;)
        {
            token.ThrowIfCancellationRequested();
            int n = left.ReadAtLeast(one, one.Length, throwOnEndOfStream: false);
            if (right.ReadAtLeast(two, two.Length, throwOnEndOfStream: false) != n || !one.AsSpan(0, n).SequenceEqual(two.AsSpan(0, n))) return false;
            if (n < one.Length) return true;
        }
    }
    internal static void ToLibrary(string file, string name, CancellationToken token)
    {
        Directory.CreateDirectory(Library);
        string dest = Path.Combine(Library, Path.GetFileName(name));
        if (!Project.IsLocalFile(name) || Kind(file) != Kind(dest)) throw new InvalidDataException("Invalid asset name");
        for (int n = 2; File.Exists(dest); n++)
        {
            if (SameFile(file, dest, token)) return;
            dest = Path.Combine(Library, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        }
        string temp = Path.Combine(Library, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var input = File.OpenRead(file))
            using (var output = File.Create(temp)) input.CopyToAsync(output, token).GetAwaiter().GetResult();
            File.Move(temp, dest);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal string ExtractPreset(System.IO.Compression.ZipArchiveEntry entry)
    {
        ct.ThrowIfCancellationRequested();
        var kind = Kind(entry.Name);
        if (entry.Length <= 0 || kind is not ("image" or "video")) throw new InvalidDataException("Invalid preset media");
        if (Path.GetPathRoot(p.Folder) is string root && new DriveInfo(root).AvailableFreeSpace < entry.Length + 32L * 1024 * 1024)
            throw new IOException(L.Text("剩余空间不足以导入预设。", "Not enough disk space for the preset."));
        var file = $"preset-{Guid.NewGuid():N}{Path.GetExtension(entry.Name)}";
        var path = p.Asset(file)!;
        using (var input = entry.Open())
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            created.Add(path);
            byte[] bytes = new byte[65536];
            int read;
            while ((read = input.Read(bytes)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (output.Position + read > entry.Length) throw new InvalidDataException("Preset length mismatch");
                output.Write(bytes, 0, read);
            }
            if (output.Length != entry.Length) throw new EndOfStreamException();
        }
        if (kind == "video")
        {
            var meta = Inspect(path, ct);
            if (meta.Width < 2 || meta.Height < 2) throw new InvalidDataException("Invalid video background");
            p.Assets.Add(new(Guid.NewGuid(), entry.Name, file, kind, meta.Duration, meta.Width, meta.Height, meta.Audio) { InBin = false });
        }
        else
        {
            using var stream = File.OpenRead(path);
            using var codec = SkiaSharp.SKCodec.Create(stream) ?? throw new InvalidDataException("Invalid preset image");
            if ((long)codec.Info.Width * codec.Info.Height > 100_000_000) throw new InvalidDataException("Image too large");
        }
        return file;
    }

    internal ProjectAsset PrepareTemplate(MotionTemplate template)
    {
        string file = $"motion-{Guid.NewGuid():N}.html";
        string dest = p.Asset(file)!;
        using (var stream = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            created.Add(dest);
            using var writer = new StreamWriter(stream);
            writer.Write(template.Source);
        }
        var meta = HtmlMotion.Describe(dest);
        return new(Guid.NewGuid(), template.Name + ".html", file, "html", meta.Duration, 1280, 720, meta.HasScore)
        { Fields = meta.Fields, CameraSlot = meta.Slot };
    }

    internal ProjectAsset CreateGraphic(MotionTemplate template)
    {
        ct.ThrowIfCancellationRequested();
        var source = PrepareTemplate(template);
        string file = ReserveRender();
        HtmlMotion.Render(p.Asset(source.File)!, p.Asset(file)!, source.Fields!, source.Duration, ct).GetAwaiter().GetResult();
        var asset = source with { Rendered = file };
        p.Assets.Add(asset);
        return asset;
    }

    internal string ReserveRender()
    {
        string file = $"motion-{Guid.NewGuid():N}.mov";
        created.Add(p.Asset(file)!);
        return file;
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

    internal ProjectAsset CreateScore(SoundScore score)
    {
        ct.ThrowIfCancellationRequested();
        score.Validate();
        string file = $"audio-{Guid.NewGuid():N}.wav";
        string path = p.Asset(file)!;
        created.Add(path);
        SoundSynth.Write(path, score.Events, .05, ct);
        var asset = new ProjectAsset(Guid.NewGuid(), score.Name + ".wav", file, "audio", score.Duration, 0, 0, true);
        p.Assets.Add(asset);
        return asset;
    }

    internal ProjectAsset ImportAsset(string path, Guid? replace = null, Dictionary<string, string>? fields = null, bool deferMotion = false,
        Dictionary<string, MotionEdit>? elementEdits = null)
    {
        string kind = Kind(path);
        if (replace == null && kind != "html")
        {
            var known = p.Assets.Find(a => a.RecordingId == null && a.Kind == kind &&
                string.Equals(a.Name, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) &&
                p.Asset(a.File) is string previous && SameFile(path, previous, ct));
            if (known != null)
            {
                if (known.InBin) return known;
                return p.Assets[p.Assets.IndexOf(known)] = known with { InBin = true };
            }
        }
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
        MotionSlot? slot = null;
        if (kind == "html")
        {
            if (replace is Guid previous && p.AssetById(previous) is { } motion && fields != null)
                elementEdits ??= motion.ElementEdits;
            var info = HtmlMotion.Describe(path);
            duration = info.Duration; width = 1280; height = 720; audio = info.HasScore; slot = info.Slot;
            if (fields != null)
                foreach (var (key, value) in fields) info.Fields[key] = value;
            fields = info.Fields;
            if (!deferMotion)
            {
                rendered = $"motion-{Guid.NewGuid():N}.mov";
                string file = p.Asset(rendered)!;
                created.Add(file);
                HtmlMotion.RenderEdited(path, file, fields, duration, elementEdits, p, ct).GetAwaiter().GetResult();
            }
        }
        if (replace is Guid id && p.AssetById(id)?.Kind != kind) throw new InvalidDataException("Media types differ");
        var name = fields != null && replace is Guid prior ? p.AssetById(prior)?.Name ?? Path.GetFileName(path) : Path.GetFileName(path);
        var asset = new ProjectAsset(replace ?? Guid.NewGuid(), name, CopyAsset(path), kind, duration, width, height, audio)
        { Rendered = rendered, Fields = fields, ElementEdits = elementEdits, CameraSlot = slot };
        if (replace is Guid target && p.AssetById(target) is { } old)
        {
            foreach (var scene in p.Clips.Select(c => c.Scene).Concat(p.Effects.Select(e => e.Scene)))
            {
                if (scene.BackgroundImage == old.File) scene.BackgroundImage = asset.File;
                if (scene.Sticker == old.File) scene.Sticker = asset.File;
            }
            p.Assets[p.Assets.IndexOf(old)] = asset;
        }
        else p.Assets.Add(asset);
        return asset;
    }
    internal static (int Width, int Height, double Duration, bool Audio, bool CanRemux, double Fps) Inspect(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var probe = Tools.Start("ffprobe", ["-v", "error", "-show_entries", "stream=codec_type,width,height,codec_name,pix_fmt,avg_frame_rate,sample_aspect_ratio,start_time,field_order,duration_ts,time_base:stream_side_data=rotation:stream_tags=rotate:format=duration", "-of", "json", path], output: true);
        using var reg = ct.Register(() => Tools.Kill(probe));
        var err = probe.StandardError.ReadToEndAsync();
        var data = probe.StandardOutput.ReadToEnd();
        probe.WaitForExit();
        ct.ThrowIfCancellationRequested();
        if (probe.ExitCode != 0) throw new IOException(err.GetAwaiter().GetResult());
        using var json = JsonDocument.Parse(data);
        int w = 0, h = 0; bool audio = false, remux = false;
        double fps = 30, videoDuration = 0;
        static double Ratio(string? value, char separator, double fallback)
        {
            if (value?.Split(separator) is [var x, var y] &&
                double.TryParse(x, CultureInfo.InvariantCulture, out double a) &&
                double.TryParse(y, CultureInfo.InvariantCulture, out double b) &&
                a > 0 && b > 0 && double.IsFinite(a / b)) return a / b;
            return fallback;
        }
        foreach (var s in json.RootElement.GetProperty("streams").EnumerateArray())
        {
            if (s.GetProperty("codec_type").GetString() == "audio") audio = true;
            if (w == 0 && s.GetProperty("codec_type").GetString() == "video")
            {
                w = s.GetProperty("width").GetInt32();
                h = s.GetProperty("height").GetInt32();
                // A plain progressive MP4 can keep its encoded video stream.
                // Rotated, anamorphic, odd-sized or offset inputs still need
                // the normalisation pass so all screens share the same clock.
                remux = string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase) &&
                    w % 2 == 0 && h % 2 == 0 &&
                    s.TryGetProperty("codec_name", out var codec) && codec.GetString() is "h264" or "hevc" &&
                    s.TryGetProperty("pix_fmt", out var format) && format.GetString() == "yuv420p" &&
                    (!s.TryGetProperty("field_order", out var fields) || fields.GetString() == "progressive") &&
                    s.TryGetProperty("start_time", out var time) && double.TryParse(time.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var start) && Math.Abs(start) < .000001 &&
                    (!s.TryGetProperty("sample_aspect_ratio", out var sar) || sar.GetString() is "1:1" or "N/A") &&
                    (!s.TryGetProperty("tags", out var tags) || !tags.TryGetProperty("rotate", out _)) &&
                    (!s.TryGetProperty("side_data_list", out var side) || !side.EnumerateArray().Any(item => item.TryGetProperty("rotation", out _)));
                if (s.TryGetProperty("avg_frame_rate", out var rate)) fps = Ratio(rate.GetString(), '/', 30);
                if (s.TryGetProperty("duration_ts", out var ticks) && ticks.ValueKind == JsonValueKind.Number &&
                    ticks.TryGetInt64(out long stamp) && stamp > 0 &&
                    s.TryGetProperty("time_base", out var unit) && unit.ValueKind == JsonValueKind.String)
                    videoDuration = stamp * Ratio(unit.GetString(), '/', 0);
                // FFmpeg autorotates phone footage before filtering. Use
                // display dimensions everywhere we place those decoded frames.
                if (s.TryGetProperty("sample_aspect_ratio", out var pixelRatio))
                {
                    double display = w * Ratio(pixelRatio.GetString(), ':', 1);
                    if (display is >= 2 and <= 32768) w = (int)Math.Round(display);
                }
                double rotation = 0;
                if (s.TryGetProperty("tags", out var labels) && labels.TryGetProperty("rotate", out var angle))
                    double.TryParse(angle.ToString(), CultureInfo.InvariantCulture, out rotation);
                if (s.TryGetProperty("side_data_list", out var rotations))
                    foreach (var item in rotations.EnumerateArray())
                        if (item.TryGetProperty("rotation", out var degrees) &&
                            double.TryParse(degrees.ToString(), CultureInfo.InvariantCulture, out var value))
                        { rotation = value; break; }
                if (Math.Abs(Math.Abs(rotation % 180) - 90) < 1) (w, h) = (h, w);
            }
        }
        if (!json.RootElement.GetProperty("format").TryGetProperty("duration", out var len) ||
            !double.TryParse(len.GetString(), System.Globalization.CultureInfo.InvariantCulture, out double duration) || duration is not (> 0 and < 1e8))
            throw new InvalidDataException("Unknown media duration");
        // MP4's container clock can round a 1/60 second endpoint up to the
        // next millisecond. The video-only recording has a finer track clock.
        // Keep other imports and containers with audio on their original span.
        if (!audio && videoDuration > 0 && Math.Abs(videoDuration - duration) < .002 &&
            PreviewTiming.CaptureRate(path) != null) duration = videoDuration;
        return (w, h, duration, audio, remux, fps);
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
    internal static void NormalizeVideo(string input, string folder, CancellationToken token, bool includeAudio = true)
    {
        var meta = Inspect(input, token);
        if (meta.Width < 2 || meta.Height < 2) throw new InvalidDataException("Missing video");
        string screen = Path.Combine(folder, "screen.mp4");
        string audio = Path.Combine(folder, "system.wav");
        var args = new List<string> { "-nostdin", "-v", "error", "-n", "-i", input, "-map", "0:v:0", "-an", "-map_metadata", "-1" };
        if (meta.CanRemux) args.AddRange(["-c:v", "copy"]);
        else args.AddRange(["-vf", $"scale={meta.Width}:{meta.Height},setsar=1,pad=ceil(iw/2)*2:ceil(ih/2)*2", "-c:v", "libx264", "-preset", "veryfast",
            "-crf", "15", "-pix_fmt", "yuv420p"]);
        args.AddRange(["-movflags", "+faststart", screen]);
        if (meta.Audio && includeAudio) args.AddRange(["-map", "0:a:0", "-vn", "-c:a", "pcm_s16le", "-ac", "2", "-ar", "48000", "-rf64", "auto", audio]);
        Tools.Run(args, token);
    }

    internal int InsertSolid(double at, double seconds, string color)
    {
        if (!double.IsFinite(at) || at < 0 || at > p.Length + .000001 || !SolidCard.Valid(seconds, color))
            throw new InvalidDataException(L.Text("请检查色卡时长与颜色。", "Check card duration and colour."));
        ct.ThrowIfCancellationRequested();
        var shade = color.ToUpperInvariant();
        string name = (shade == "#000000" ? L.Text("黑场", "Black") : L.Text("色卡 ", "Card ") + shade) + ".png";
        string file = $"card-{Guid.NewGuid():N}.png";
        string path = p.Asset(file)!;
        var (w, h) = p.Size(180);
        using (var bitmap = new SkiaSharp.SKBitmap(w, h))
        using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            created.Add(path);
            bitmap.Erase(SkiaSharp.SKColor.Parse(shade));
            using var encoded = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            encoded.SaveTo(target);
        }
        var asset = new ProjectAsset(Guid.NewGuid(), name, file, "image", 0, w, h, false);
        p.Assets.Add(asset);
        var layer = new Layer { Kind = "image", AssetId = asset.Id, End = seconds, Size = 1, X = .5, Y = .5, Radius = 0 };
        p.Layers.Add(layer);
        int index = p.PromoteVisual(layer.Id, at, this);
        var card = p.Clips[index];
        p.Sources[^1] = p.Sources[^1] with { Name = name };
        // Fill any aspect ratio exactly. Keep the original PNG as the
        // backdrop and overlay source to avoid a second colour conversion.
        card.Scene.ScreenHidden = true;
        card.Scene.BackgroundImage = file;
        card.Scene.Background = shade;
        card.Scene.CameraHidden = true;
        card.Scene.Intro = false;
        return index;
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
        var picture = ImportAsset(path);
        var id = AddStill(p.Asset(picture.File));
        double duration = Math.Clamp(seconds, .05, 3600);
        p.Clips.Add(new(0, duration, 1, new Scene { AutoZoom = false })
        {
            SourceId = id, Group = id, FreezeFrame = 0,
            OverlayOrigin = new Layer { Kind = "image", AssetId = picture.Id, Start = 0, End = duration, Size = 1, Radius = 0 }
        });
    }

    internal void AppendVideo(string path, bool includeAudio = true)
    {
        var id = Guid.NewGuid();
        string folder = SourceDir(id);
        foreach (var name in new[] { "screen.mp4", "system.wav" }) created.Add(Path.Combine(folder, name));
        NormalizeVideo(path, folder, ct, includeAudio);
        var meta = Tools.Probe(Path.Combine(folder, "screen.mp4"));
        p.Sources.Add(new(id, Path.GetFileName(path), meta.W, meta.H, meta.Seconds, 0, []));
        p.Clips.Add(new(0, meta.Seconds, 1, new Scene { AutoZoom = false }) { SourceId = id, Group = id });
    }

    internal Guid? AppendProject(string path)
    {
        var incoming = Project.Open(path);
        // Stable across renames, independent of the absolute source path.
        // Only reuse a previous import if both the manifest and recordings
        // are unchanged. An edited project can still be imported again.
        using var stream = File.OpenRead(incoming.ProjectFile);
        var stamp = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        var signature = new System.Text.StringBuilder(stamp);
        void Include(string file)
        {
            var f = new FileInfo(file);
            if (f.Exists) signature.Append('|').Append(f.Length).Append('/').Append(f.LastWriteTimeUtc.Ticks);
        }
        foreach (var id in incoming.Sources.Select(s => s.Id).Prepend(Guid.Empty))
            foreach (var name in Project.RawFiles) Include(Path.Combine(incoming.SourceFolder(id), name));
        foreach (var a in incoming.Assets.Where(a => a.RecordingId == null))
            if (incoming.Asset(a.File) is string file) Include(file);
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(signature.ToString())));
        var existing = p.Sources.Find(s => s.ImportKey == key);
        if (existing != null && File.Exists(Path.Combine(p.SourceFolder(existing.Id), "screen.mp4"))) return existing.Id;
        double at = p.Length;
        var sourceMap = new Dictionary<Guid, Guid>();
        var groups = new Dictionary<Guid, Guid>();
        var audioGroups = new Dictionary<Guid, Guid>();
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
                foreach (var note in incoming.MarkerLabels.Where(a => a.SourceId == recording))
                    p.LabelMarker(id, note.Time, note.Name);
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
                                  source.Duration, source.AudioLead, [.. source.Markers])
                { ImportKey = recording == incoming.Clips[0].SourceId ? key : null, CameraContentCrop = source.CameraContentCrop });
            }
            return id;
        }
        var layerIds = new Dictionary<Guid, Guid>();
        Layer MappedLayer(Layer layer) => layer with
        {
            Id = Batch(layerIds, layer.Id),
            AssetId = layer.AssetId == Guid.Empty ? Guid.Empty : Batch(assets, layer.AssetId),
            MainGroup = layer.MainGroup is Guid primary ? Batch(groups, primary) : null,
            AudioOrigin = layer.AudioOrigin is { } sound ? sound with { Group = Batch(audioGroups, sound.Group) } : null,
            MainStyle = layer.MainStyle is { } look ? look with
            {
                SourceId = look.StyleOnly ? Guid.Empty : CopyRecording(look.SourceId),
                Group = Batch(groups, look.Group), Scene = Remap(look.Scene),
                AssetFile = incoming.AssetById(layer.AssetId)?.RecordingId.HasValue == true ? "screen.mp4" :
                    FileFor(incoming.AssetById(layer.AssetId)?.File) ?? ""
            } : null,
            DetachedAudio = layer.DetachedAudio is Guid audio ? Batch(layerIds, audio) : null
        };
        foreach (var layer in incoming.Layers)
            if (layer.MainStyle is { } style) Batch(groups, style.Group);
        foreach (var clip in incoming.Clips)
            p.Clips.Add(clip with { SourceId = CopyRecording(clip.SourceId), Group = Batch(groups, clip.Group),
                Lineage = Batch(lineages, clip.Lineage), Scene = Remap(clip.Scene),
                SoundBinding = clip.SoundBinding is { } split ? split with { Group = Batch(audioGroups, split.Group) } : null,
                OverlayOrigin = clip.OverlayOrigin is { } origin ? MappedLayer(origin) : null });
        foreach (var e in incoming.Effects)
            if (groups.TryGetValue(e.Group, out Guid group))
                p.Effects.Add(e with { Id = Guid.NewGuid(), Group = group, Scene = Remap(e.Scene) });
        foreach (var asset in incoming.Assets)
            p.Assets.Add(asset with
            {
                Id = Batch(assets, asset.Id),
                RecordingId = asset.RecordingId is Guid take ? CopyRecording(take) : null,
                File = asset.RecordingId.HasValue ? asset.File : FileFor(asset.File)!,
                Rendered = FileFor(asset.Rendered),
                ElementEdits = asset.ElementEdits?.ToDictionary(kv => kv.Key, kv =>
                    kv.Value.ImageId is Guid id ? kv.Value with { ImageId = Batch(assets, id) } : kv.Value)
            });
        foreach (var l in incoming.Layers)
            p.Layers.Add(MappedLayer(l) with { Start = at + l.Start, End = at + l.End });
        foreach (var c in incoming.Captions) p.Captions.Add(c with { Id = Guid.NewGuid(), Start = at + c.Start, End = at + c.End });
        return null;
    }
}
