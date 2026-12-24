using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

// Built-in backgrounds are resolution-independent and travel with the scene.
// Only a wallpaper chosen from Windows is copied into the project folder.
internal sealed record Wallpaper(string Key, string Name, string? File = null, string? Sky = null, string? Horizon = null,
    string? Glow = null, float X = .75f, float Y = .2f)
{
    internal static Wallpaper[] Studio => [
        new("wash-lagoon", Text("深海", "Lagoon"), null, "#111C38", "#244884", "#2FE2C4"),
        new("wash-apricot", Text("杏色", "Apricot"), null, "#814354", "#F79471", "#FFE2A8", .25f, .15f),
        new("wash-iris", Text("鸢尾", "Iris"), null, "#1E1741", "#883884", "#869BFF", .22f, .68f),
        new("wash-sand", Text("浅沙", "Sand"), null, "#AE977F", "#D2B6A4", "#FFF7E7", .4f, .05f),
        new("wash-fir", Text("松针", "Fir"), null, "#08201F", "#20574A", "#B5D18E", .3f, .25f),
        new("wash-glacier", Text("冰川", "Glacier"), null, "#5182C5", "#A2D3E8", "#E2FCF6", .9f, .8f),
        new("wash-night", Text("暮色", "Dusk"), null, "#191728", "#344164", "#B08EC6", .48f, .95f),
        new("wash-smoke", Text("烟灰", "Smoke"), null, "#15171A", "#484C53", "#919BA7", .16f, .19f),
        new("wash-poppy", Text("朱砂", "Poppy"), null, "#631E39", "#BF5247", "#FFBA71", .8f, .72f)
    ];
    static readonly Dictionary<string, Wallpaper> palette = Studio.ToDictionary(x => x.Key);
    internal static bool Draw(SKCanvas canvas, float w, float h, string key)
    {
        if (!palette.TryGetValue(key, out var item)) return false;
        using var sky = SKShader.CreateLinearGradient(new SKPoint(w, 0), new SKPoint(0, h),
            [SKColor.Parse(item.Sky!), SKColor.Parse(item.Horizon!)], null, SKShaderTileMode.Clamp);
        using var ink = new SKPaint { Shader = sky };
        canvas.DrawRect(0, 0, w, h, ink);
        var color = SKColor.Parse(item.Glow!);
        using var glow = SKShader.CreateRadialGradient(new SKPoint(w * item.X, h * item.Y), Math.Max(w, h) * .78f,
            [color, color.WithAlpha(156), color.WithAlpha(0)], [0, .28f, 1], SKShaderTileMode.Clamp);
        ink.Shader = glow; canvas.DrawRect(0, 0, w, h, ink);
        return true;
    }
}

internal static class WallpaperLibrary
{
    internal sealed record Group(string Name, Wallpaper[] Items);
    internal static readonly Lazy<Task<Group[]>> Windows = new(() => Task.Run(() =>
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return Path.IsPathFullyQualified(system) ? Read(Path.Combine(system, "Web", "Wallpaper")) : [];
    }));

    internal static Group[] Read(string root)
    {
        if (!Directory.Exists(root)) return [];
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden
        };
        try
        {
            return Directory.EnumerateFiles(root, "*", options)
                .Where(p => Path.GetExtension(p).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp")
                .Order(StringComparer.OrdinalIgnoreCase)
                .GroupBy(p => Path.GetDirectoryName(p)!, StringComparer.OrdinalIgnoreCase)
                .Select(g => new Group(Path.GetFileName(g.Key), g.Select(p => new Wallpaper(p, Path.GetFileNameWithoutExtension(p), p)).ToArray()))
                .ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // The digest avoids collisions across albums with the same file names.
    // Never overwrite a user file, even when its name looks like our cache.
    internal static string Import(string folder, string source)
    {
        using var input = File.OpenRead(source);
        string digest = Convert.ToHexString(SHA256.HashData(input));
        string suffix = Path.GetExtension(source);
        string relative = "wallpaper-" + digest[..24] + suffix;
        string target = Path.Combine(folder, relative);
        if (File.Exists(target))
        {
            if (!File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))
            {
                using var prior = File.OpenRead(target);
                if (prior.Length == input.Length && Convert.ToHexString(SHA256.HashData(prior)) == digest) return relative;
            }
            relative = "wallpaper-" + Guid.NewGuid().ToString("N") + suffix;
            target = Path.Combine(folder, relative);
        }
        input.Position = 0;
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try { input.CopyTo(output); }
        catch { output.Dispose(); File.Delete(target); throw; }
        return relative;
    }

    static readonly SemaphoreSlim reading = new(2);
    // Only the dispatcher accesses this bounded cache. Disk and decode work
    // is done off-thread and cancelled when another page replaces the shelf.
    static readonly Dictionary<string, BitmapSource> thumbnails = [];
    internal static async Task<BitmapSource?> Thumb(Wallpaper item, CancellationToken ct)
    {
        if (thumbnails.TryGetValue(item.Key, out var existing)) return existing;
        await reading.WaitAsync(ct);
        try
        {
            if (thumbnails.TryGetValue(item.Key, out existing)) return existing;
            var source = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (item.File == null)
                {
                    using var tile = new SKBitmap(180, 152);
                    using var surface = new SKCanvas(tile);
                    Wallpaper.Draw(surface, tile.Width, tile.Height, item.Key);
                    var bitmap = BitmapSource.Create(tile.Width, tile.Height, 96, 96, PixelFormats.Bgra32, null,
                        tile.GetPixels(), tile.ByteCount, tile.RowBytes);
                    bitmap.Freeze();
                    return bitmap;
                }
                using var stream = File.OpenRead(item.File);
                var image = new BitmapImage(); image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream; image.DecodePixelWidth = 200;
                image.EndInit(); image.Freeze();
                return (BitmapSource)image;
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (thumbnails.Count >= 72) thumbnails.Remove(thumbnails.Keys.First());
            thumbnails[item.Key] = source;
            return source;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or
            FileFormatException or ArgumentException or System.Runtime.InteropServices.COMException)
        { return null; }
        finally { reading.Release(); }
    }
}
