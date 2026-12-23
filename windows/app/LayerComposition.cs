using System;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Composer
{
    SKBitmap? maskedScreen;

    // Draw redactions in recording space before crop, zoom, perspective,
    // cursor and camera. Never draw into a decoder frame or shared cache.
    SKBitmap WithSourceMasks(SKBitmap original, double timeline)
    {
        SKCanvas? temp = null;
        try
        {
            foreach (var l in project.Layers)
            {
                if (!l.SourceAttached || !l.IsMask || timeline < l.Start || timeline >= l.End) continue;
                if (temp == null)
                {
                    if (maskedScreen == null || maskedScreen.Width != original.Width || maskedScreen.Height != original.Height)
                    {
                        maskedScreen?.Dispose();
                        maskedScreen = new SKBitmap(original.Width, original.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                    }
                    temp = new SKCanvas(maskedScreen);
                    temp.DrawBitmap(original, 0, 0);
                }
                var metrics = MeasureLayer(l, null, timeline, original.Width, original.Height);
                var rect = metrics.Box;
                float radius = Math.Min(rect.Width, rect.Height) * .5f * (l.Shape == "circle" ? 1 : (float)Math.Clamp(l.Radius, 0, 1));
                using var path = new SKPath(); path.AddRoundRect(rect, radius, radius);
                Mask(temp, maskedScreen!, rect, path, l, (float)(metrics.Opacity * metrics.Reveal));
            }
            return temp == null ? original : maskedScreen!;
        }
        finally { temp?.Dispose(); }
    }

    readonly record struct Treatment(double HideScreen, double HideCamera, double ScreenBlur, double CameraBlur);
    Treatment BackdropForLayers(double time)
    {
        double screen = 0, camera = 0, soften = 0, lens = 0;
        foreach (var item in project.Layers)
        {
            if (item.Kind == "audio" || item.Start > time || item.End <= time ||
                !item.HidesScreen && !item.HidesCamera && item.BackdropBlur <= 0) continue;
            var opening = StickerOpening(item, time);
            double alpha = item.AppearanceAt(time, item.Pose(time), opening != null).Alpha * (opening?.Opacity ?? 1);
            // If adjacent cards both require a treatment, hold it through
            // their join while the two cards animate independently.
            double Continued(Func<Layer, bool> needs)
            {
                if (alpha >= .99999) return alpha;
                foreach (var other in project.Layers)
                {
                    if (other == item || !needs(other)) continue;
                    if (time - item.Start < item.EnterDuration && Math.Abs(other.End - item.Start) < 1e-7 ||
                        item.End - time < item.ExitDuration && Math.Abs(other.Start - item.End) < 1e-7) return 1;
                }
                return alpha;
            }
            if (item.HidesScreen) screen = Math.Max(screen, Continued(l => l.HidesScreen));
            if (item.HidesCamera) camera = Math.Max(camera, Continued(l => l.HidesCamera));
            if (item.BackdropBlur <= 0) continue;
            var blur = Math.Min(128, item.BackdropBlur) * Continued(l => l.BackdropBlur > 0);
            if (!item.HidesScreen) soften = Math.Max(soften, blur);
            if (item.BackdropBlurIncludesCamera) lens = Math.Max(lens, blur);
        }
        return new(screen, camera, soften, lens);
    }

    static SKPaint? TreatmentPaint(double opacity, double blur, float unit)
    {
        if (opacity >= .99999 && blur <= .01) return null;
        var layer = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Clamp(255 * opacity, 0, 255)) };
        if (blur > .01)
        {
            float sigma = unit * (float)blur / 1080;
            using var effect = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
            layer.ImageFilter = effect;
        }
        return layer;
    }
}
