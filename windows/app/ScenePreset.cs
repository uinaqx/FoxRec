using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
namespace DogSC;

internal static class ScenePreset
{
    public static void Save(Project project, Scene scene, string destination)
    {
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                string? Include(string? asset, string role)
                {
                    var path = project.Asset(asset);
                    if (path == null || !File.Exists(path)) return null;
                    var entry = role + Path.GetExtension(path);
                    zip.CreateEntryFromFile(path, entry, CompressionLevel.NoCompression);
                    return entry;
                }
                var copy = scene with { Sticker = Include(scene.Sticker, "sticker"), BackgroundImage = Include(scene.BackgroundImage, "background") };
                using var stream = zip.CreateEntry("scene.json").Open(); JsonSerializer.Serialize(stream, copy, Project.Json);
            }
            File.Move(temp, destination, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static Scene Load(Project project, string path)
    {
        using var stream = File.OpenRead(path);
        int first = stream.ReadByte(); stream.Position = 0;
        if (first != 'P') return JsonSerializer.Deserialize<Scene>(stream) ?? throw new InvalidDataException("Invalid scene");
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var json = zip.GetEntry("scene.json") ?? throw new InvalidDataException("Missing scene.json");
        using var manifest = json.Open(); var scene = JsonSerializer.Deserialize<Scene>(manifest) ?? throw new InvalidDataException("Invalid scene");
        string? Import(string? name)
        {
            if (name == null) return null;
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp") || name != Path.GetFileName(name)) throw new InvalidDataException("Invalid scene asset");
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException("Missing scene asset");
            var target = "preset-" + Guid.NewGuid().ToString("N") + ext;
            entry.ExtractToFile(Path.Combine(project.Folder, target));
            return target;
        }
        return scene with { Sticker = Import(scene.Sticker), BackgroundImage = Import(scene.BackgroundImage) };
    }
}