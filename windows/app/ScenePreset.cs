using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using static DogSC.L;

namespace DogSC;

internal static class ScenePreset
{
    internal static string Library => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "Scenes");
    internal const string Extension = ".foxrecscene";
    sealed record Presentation(int Version, string Ratio, OpeningSequence? Opening);

    internal static string Named(string name, string? folder = null)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 80 || !Project.IsLocalFile(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.EndsWith('.') || System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|NUL|AUX|COM[1-9]|LPT[1-9])(\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new InvalidDataException(Text("请输入有效的预设名称。", "Use a valid preset name."));
        return Path.Combine(folder ?? Library, name + Extension);
    }

    internal static IEnumerable<string> List()
    {
        if (!Directory.Exists(Library)) return [];
        return Directory.EnumerateFiles(Library, "*" + Extension)
            .OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
    }

    internal static void Save(Project project, Scene scene, string destination, CancellationToken ct = default, bool replace = true)
    {
        if (Media.ProtectedFile(project, destination)) throw new IOException(Text("不能覆盖项目素材", "Choose a different preset file"));
        string directory = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".foxrec-preset-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                string? Include(string? asset, string role)
                {
                    if (string.IsNullOrEmpty(asset)) return null;
                    if (project.Asset(asset) is not string path || !File.Exists(path))
                        throw new FileNotFoundException(Text("预设引用的文件缺失。", "The preset references missing media."), asset);
                    var name = role + Path.GetExtension(path);
                    using var source = File.OpenRead(path);
                    using var output = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    source.CopyToAsync(output, ct).GetAwaiter().GetResult();
                    return name;
                }
                var copy = scene with { Sticker = Include(scene.Sticker, "sticker"), BackgroundImage = Include(scene.BackgroundImage, "background") };
                using (var output = zip.CreateEntry("scene.json").Open()) JsonSerializer.Serialize(output, copy, Project.Json);
                using (var output = zip.CreateEntry("presentation.json").Open())
                    JsonSerializer.Serialize(output, new Presentation(2, project.Ratio, project.Opening), Project.Json);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, destination, replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // These are tied to source timing and sound. Applying a reusable visual
    // style must not shift a recording, unmute a clip or erase its mix.
    internal static Scene ApplyLook(Scene original, Scene preset) => preset with
    {
        CameraLead = original.CameraLead, CursorOffset = original.CursorOffset,
        SystemVolume = original.SystemVolume, MicVolume = original.MicVolume,
        SystemMuted = original.SystemMuted, MicMuted = original.MicMuted
    };

    internal static void Apply(Project project, string file, IReadOnlySet<int> targets, bool includeRatio, Imports batch, CancellationToken ct)
    {
        if (targets.Count == 0 || targets.Any(i => i < 0 || i >= project.Clips.Count)) throw new InvalidOperationException("Select one or more clips.");
        ct.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(file);
        int first = stream.ReadByte(); stream.Position = 0;
        Scene look;
        if (first == 'P')
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            static T Read<T>(ZipArchiveEntry entry)
            {
                if (entry.Length > 1024 * 1024) throw new InvalidDataException("Preset metadata is too large");
                using var data = entry.Open();
                return JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException("Invalid preset");
            }
            look = Read<Scene>(zip.GetEntry("scene.json") ?? throw new InvalidDataException("Missing scene.json"));
            if (targets.Count == project.Clips.Count && zip.GetEntry("presentation.json") is { } layout)
            {
                var metadata = Read<Presentation>(layout);
                if (metadata.Version == 2 && metadata.Opening != null) project.Opening = metadata.Opening.Normalize();
                if (includeRatio && metadata.Version == 2 && metadata.Ratio is { Length: > 0 and <= 40 }) project.Ratio = metadata.Ratio;
            }
            string? MediaFile(string? name, bool background)
            {
                if (name == null) return null;
                if (!Project.IsLocalFile(name) || Imports.Kind(name) is not ("image" or "video") || !background && Imports.Kind(name) != "image")
                    throw new InvalidDataException("Invalid scene asset");
                return batch.ExtractPreset(zip.GetEntry(name) ?? throw new InvalidDataException("Missing scene asset"));
            }
            look = look with { BackgroundImage = MediaFile(look.BackgroundImage, true), Sticker = MediaFile(look.Sticker, false) };
        }
        else
        {
            if (stream.Length > 1024 * 1024) throw new InvalidDataException("Preset metadata is too large");
            look = JsonSerializer.Deserialize<Scene>(stream) ?? throw new InvalidDataException("Invalid scene");
            foreach (var name in new[] { look.BackgroundImage, look.Sticker })
                if (name != null && !File.Exists(project.Asset(name))) throw new InvalidDataException("Missing scene asset");
        }
        if (look.CameraCorner == null || look.CameraShape == null || look.FrameTitle == null ||
            look.ContentScale is < .01 or > 100 || look.Radius is < 0 or > 1 || look.Zoom is < .01 or > 100 ||
            look.CropLeft + look.CropRight >= 1 || look.CropTop + look.CropBottom >= 1) throw new InvalidDataException("Invalid preset layout");
        ct.ThrowIfCancellationRequested();
        foreach (int i in targets)
        {
            var clip = project.Clips[i];
            if (!clip.IsGap) project.Clips[i] = clip with { Scene = ApplyLook(clip.Scene, look) };
        }
    }
}
