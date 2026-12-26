using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DogSC;

internal sealed partial class Editor
{
    static async Task CheckWallpapers(string output)
    {
        string root = Directory.CreateDirectory(Path.Combine(output, "album-check")).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(root, "pictures")).FullName;
        var groups = await Task.Run(() =>
        {
            foreach (var name in new[] { "one", "two" })
            {
                var group = Directory.CreateDirectory(Path.Combine(folder, name)).FullName;
                for (int i = 0; i < 17; i++)
                    File.Copy(Path.Combine(output, i == 0 && name == "two" ? "capture-area.png" : "overview.png"), Path.Combine(group, i.ToString("D2") + ".png"));
                File.WriteAllText(Path.Combine(group, "ignore.txt"), "not an image");
            }
            return WallpaperLibrary.Read(folder);
        });
        if (groups.Length != 2 || groups.Any(g => g.Items.Length != 17))
            throw new InvalidOperationException("Album enumeration or extension filter");
        foreach (var item in groups.Select(g => g.Items.Last()).Concat(Wallpaper.Studio))
            if (await WallpaperLibrary.Thumb(item, CancellationToken.None) is not { IsFrozen: true, PixelWidth: > 0 and <= 200 })
                throw new InvalidOperationException("Album thumbnail");
        await Task.Run(() =>
        {
            string Copy(int group, int i) => WallpaperLibrary.Import(root, groups[group].Items[i].File!);
            var stored = Copy(0, 0);
            if (stored != Copy(0, 1) || stored == Copy(1, 0)) throw new InvalidOperationException("Album collision");
            var collision = Path.Combine(root, stored);
            File.WriteAllText(collision, "keep");
            if (stored == Copy(0, 0) || File.ReadAllText(collision) != "keep") throw new InvalidOperationException("A local file was overwritten");
            Directory.Delete(root, true);
        });
    }
}
