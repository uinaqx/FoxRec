using System;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace DogSC;

// Minimum source dimensions before cropping. A portrait mask can need more
// vertical samples than a wide one showing the same fraction of the stage.
internal readonly record struct CameraDemand(int Width, int Height)
{
    internal static CameraDemand For(Project doc, Clip clip, int width, int height)
    {
        var crop = doc.CameraAperture(clip);
        double visibleX = crop is { Enabled: true } ? crop.Width : 1;
        double visibleY = crop is { Enabled: true } ? crop.Height : 1;
        double x = width / 2d, y = 0;
        void Include(Scene scene)
        {
            double size = scene.CameraSize * Math.Clamp(scene.CameraScaleDuringZoom, 1, 2);
            double w = scene.CameraFullscreen ? width : width * Math.Clamp(size, .02, .95);
            double h = scene.CameraFullscreen ? height : scene.CameraShape switch
            {
                "circle" or "square" => w,
                "portrait" => w * 4 / 3,
                "wide" => w * 9 / 16,
                _ => 0 // original aspect follows the cropped source
            };
            if (!scene.CameraFullscreen && scene.CameraDocked)
            {
                h = Math.Min(width, height) * Math.Clamp(size, 72d / 1080, 1.2);
                // Original aspect is determined by the decoded height.
                w = scene.CameraShape == "rounded" ? 0 : h * CameraLayout.DockAspect(scene.CameraShape, 1);
            }
            double zoom = Math.Clamp(scene.CameraZoom, 1, 4);
            x = Math.Max(x, w * zoom / visibleX);
            y = Math.Max(y, Math.Min(h, height * (scene.CameraDocked ? 1.2 : 1)) * zoom / visibleY);
        }
        Include(clip.Scene);
        // Decode at one stable size through the entire transition. A change
        // in target pose must never force a decoder restart on every frame.
        foreach (var span in doc.Effects)
            if (span.Kind == EffectKind.Camera && span.Group == clip.Group && span.End >= clip.Start && span.Start <= clip.End)
                Include(span.Scene);
        if (doc.Layers.Any(l => l.Kind == "html" && !l.IgnoreSlot && !l.HidesCamera &&
            (l.SlotOverride ?? doc.AssetById(l.AssetId)?.CameraSlot) != null))
            return new(int.MaxValue, int.MaxValue);
        return new((int)Math.Ceiling(x), (int)Math.Ceiling(y));
    }

    internal (int W, int H) Fit(int width, int height)
    {
        double scale = Math.Min(1, Math.Max(Width / (double)width, Height / (double)height));
        int Even(int length) => Math.Min(length, Math.Max(2, 2 * (int)Math.Ceiling(length * scale * .5 - 1e-7)));
        return (Even(width), Even(height));
    }
}

internal static partial class Media
{
    // The camera has its own source clock, independent from screen cuts.
    // Keep at most one decoder alive. Re-open on a seek, source, resolution
    // or rate change. A held source can reuse its already decoded pixels.
    internal sealed class CameraSequence : IDisposable
    {
        Decoder? reader;
        string? file;
        double last, decodedAt, stride;
        internal int Opened { get; private set; }

        internal SKBitmap Read(string path, double time, int width, int height, double step, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            double fps = step == 0 ? 30 : Math.Clamp(1 / step, .1, 480);
            bool restart = reader == null || !string.Equals(file, path, StringComparison.OrdinalIgnoreCase) ||
                reader.Frame.Width != width || reader.Frame.Height != height ||
                stride != step || step > 10;
            if (!restart && Math.Abs(time - last - step) > .000001)
            {
                if (step > 0 && Math.Abs(1 / fps - step) < .0000001 &&
                    reader!.CrossGap(time - decodedAt - step, fps))
                    decodedAt = time - step;
                else restart = true;
            }
            if (restart)
            {
                Dispose();
                reader = new Decoder(path, time, width, height, fps, token, single: step == 0);
                file = path;
                stride = step;
                reader.Next();
                decodedAt = time;
                ++Opened;
            }
            else if (step > 0 && time - decodedAt >= 1 / fps - .000001)
            {
                // A slow sync ramp can request >480 Hz. Reuse the preceding
                // sample until the next decoder tick instead of re-seeking.
                reader!.Next();
                decodedAt += 1 / fps;
            }
            last = time;
            return reader!.Frame;
        }
        public void Dispose()
        {
            reader?.Dispose();
            reader = null;
            file = null;
        }
    }
}
