using System;
using System.IO;
using System.Text.Json;
using SkiaSharp;

namespace DogSC;

// Save only appearance and requested resolution. No camera name, ID or image
// is stored in the setup file, including when the editor recovers a take.
internal sealed record CameraProfile(int Height = 0, bool Mirror = false, double Smooth = 0, double Light = 0)
{
    internal const string Filename = "camera-setup.json";
    sealed record Metadata(bool Primary, CameraProfile Options);
    internal CameraProfile Valid() => this with
    {
        Height = Height is 480 or 720 or 1080 or 2160 ? Height : 0,
        Smooth = double.IsFinite(Smooth) ? Math.Clamp(Smooth, 0, 1) : 0,
        Light = double.IsFinite(Light) ? Math.Clamp(Light, 0, 1) : 0
    };
    internal void Save(string folder, bool primary) =>
        Project.SaveJson(Path.Combine(folder, Filename), JsonSerializer.Serialize(new Metadata(primary, Valid())));
    internal static Clip Restore(string folder, Clip clip)
    {
        var path = Path.Combine(folder, Filename);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 4096) return clip;
            var saved = JsonSerializer.Deserialize<Metadata>(File.ReadAllText(path));
            if (saved?.Options == null || !saved.Primary && !File.Exists(Path.Combine(folder, "camera.mp4"))) return clip;
            var profile = saved.Options.Valid();
            var style = clip.Scene with { CameraMirror = profile.Mirror, CameraLight = profile.Light, CameraBeauty = profile.Smooth };
            if (saved.Primary)
                style = style with { Padding = 0, Radius = 0, Shadow = false, AutoZoom = false };
            return clip with { PrimaryCamera = saved.Primary, Scene = style };
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return clip; }
    }

    // Reuse the same correction for the live preview, the primary camera and
    // the picture-in-picture renderer. Keep the original recorded pixels intact.
    internal static SKColorFilter? Brighten(double value)
    {
        // Skia interprets matrix offsets in [0,1]. Keep the white point
        // fixed, lifting black by at most 46 of the 255 output levels.
        float lift = (float)Math.Clamp(value, 0, 1) * (46f / 255f), gain = 1 - lift;
        return lift > 0 ? SKColorFilter.CreateColorMatrix([
            gain,0,0,0,lift, 0,gain,0,0,lift, 0,0,gain,0,lift, 0,0,0,1,0]) : null;
    }
    internal static void Soften(SKCanvas canvas, SKBitmap input, SKRect source, SKRect target,
        SKPaint basePaint, float unit, double amount)
    {
        if (amount <= 0) return;
        float radius = Math.Max(1, unit * .0028f);
        using var blur = SKImageFilter.CreateBlur(radius, radius, SKShaderTileMode.Clamp);
        using var soft = basePaint.Clone();
        soft.ImageFilter = blur;
        soft.Color = SKColors.White.WithAlpha((byte)(Math.Clamp(amount, 0, 1) * basePaint.Color.Alpha * (155.0 / 255)));
        canvas.DrawBitmap(input, source, target, soft);
    }
}
