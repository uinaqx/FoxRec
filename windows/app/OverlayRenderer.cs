using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Composer
{
    sealed record StreamState(Decoder Decoder, double Step)
    {
        internal double Time;
    }
    readonly Dictionary<Guid, StreamState> streams = [];
    internal int LayerDecoderStarts { get; private set; }
    void DisposeLayers()
    {
        ClearCaptionBoxes();
        foreach (var s in streams.Values) s.Decoder.Dispose();
        streams.Clear();
        foreach (var frame in borrowedFrames) frame.Dispose();
        borrowedFrames.Clear();
    }
    static SKRect Cover(SKRect box, float width, float height, double zoom, double x, double y)
    {
        float scale = Math.Max(box.Width / width, box.Height / height) * (float)Math.Clamp(zoom, 1, 5);
        return SKRect.Create(box.Left + (box.Width - width * scale) * (float)Math.Clamp(x, 0, 1),
            box.Top + (box.Height - height * scale) * (float)Math.Clamp(y, 0, 1), width * scale, height * scale);
    }

    static SKColor ParseColor(string text, SKColor fallback) => SKColor.TryParse(text, out var color) ? color : fallback;
    static IEnumerable<string> Lines(SKPaint font, string value, float maxWidth)
    {
        // Split on text elements so a wrap never halves a surrogate pair.
        var elements = StringInfo.GetTextElementEnumerator(value);
        string current = "";
        while (elements.MoveNext())
        {
            string next = elements.GetTextElement();
            if (current.Length > 0 && font.MeasureText(current + next) > maxWidth)
            {
                int space = current.LastIndexOf(' ');
                if (space > current.Length / 2 && next != " ")
                {
                    yield return current[..space];
                    current = current[(space + 1)..];
                }
                else { yield return current.TrimEnd(); current = ""; }
            }
            if (current.Length > 0 || next != " ") current += next;
        }
        if (current.Length > 0) yield return current;
    }

    // The synchronous preview may only read cached overlay frames. A seek
    // queues one accurate decode on the worker, shared by subsequent drags.
    readonly record struct OverlayKey(string File, long Length, long Stamp, long Time, int Width);
    static readonly LinkedList<(OverlayKey Key, SKBitmap Image)> layerCache = new();
    static long layerBytes;
    readonly List<SKBitmap> borrowedFrames = [];
    internal bool CachedLayersOnly { get; init; }
    internal bool LayersReady { get; private set; } = true;
    static void ClearLayerCache()
    {
        foreach (var pair in layerCache) pair.Image.Dispose();
        layerCache.Clear(); layerBytes = 0;
    }
    SKBitmap? ReadLayerFrame(OverlayKey key, bool approximate)
    {
        lock (assetGate)
        {
            LinkedListNode<(OverlayKey Key, SKBitmap Image)>? best = null;
            long nearest = approximate ? 4000 : 0;
            for (var n = layerCache.First; n != null; n = n.Next)
            {
                var k = n.Value.Key;
                if (k.File != key.File || k.Stamp != key.Stamp || k.Length != key.Length ||
                    !approximate && k.Width != key.Width) continue;
                long delta = Math.Abs(k.Time - key.Time);
                if (delta > nearest) continue;
                nearest = delta; best = n;
                if (delta == 0 && k.Width == key.Width) break;
            }
            if (best == null) return null;
            layerCache.Remove(best); layerCache.AddFirst(best);
            var bitmap = best.Value.Image.SharePixels();
            borrowedFrames.Add(bitmap);
            return bitmap;
        }
    }
    static void RememberLayerFrame(OverlayKey key, SKBitmap bitmap)
    {
        const int budget = 64 * 1024 * 1024;
        if (bitmap.ByteCount > budget) return;
        lock (assetGate)
        {
            if (layerCache.Any(p => p.Key == key)) return;
            var snapshot = bitmap.Copy();
            snapshot.SetImmutable();
            layerCache.AddFirst((key, snapshot));
            layerBytes += bitmap.ByteCount;
            while (layerBytes > budget || layerCache.Count > 64)
            {
                var oldest = layerCache.Last!.Value.Image;
                layerBytes -= oldest.ByteCount;
                layerCache.RemoveLast();
                oldest.Dispose();
            }
        }
    }

    SKBitmap? VideoLayer(Layer item, ProjectAsset asset, double time, int width, int fps, bool fast, CancellationToken ct)
    {
        string? path = project.LayerFile(item);
        if (path == null || !File.Exists(path)) return null;
        double source = Math.Clamp(item.Sample(time), 0, Math.Max(0, asset.Duration - .00001));
        double step = fps == 0 || item.Frozen ? 0 : item.Speed / fps;
        if (streams.TryGetValue(item.Id, out var previous))
        {
            if (Math.Abs(source - previous.Time) < .00001) return previous.Decoder.Frame;
            // Preview can intentionally omit a late composite. The overlay's
            // own pipe has not advanced during that time. Consume a bounded,
            // frame-aligned gap instead of starting FFmpeg again on every
            // recovery tick. Keep exact seeking for a rate or phase change.
            double gap = source - previous.Time - step;
            if (step > 0 && Math.Abs(previous.Step - step) < .0000001 &&
                (Math.Abs(gap) < .000001 || previous.Decoder.CrossGap(gap, 1 / step)))
            {
                previous.Decoder.Next(); previous.Time = source;
                return previous.Decoder.Frame;
            }
            previous.Decoder.Dispose(); streams.Remove(item.Id);
        }
        int sw = Math.Max(2, Math.Min(asset.Width, width) / 2 * 2);
        int sh = Math.Clamp((int)(sw * (double)asset.Height / Math.Max(1, asset.Width)) / 2 * 2, 2, 8192);
        OverlayKey key = default;
        if (fps == 0)
        {
            var file = new FileInfo(path);
            key = new(path, file.Length, file.LastWriteTimeUtc.Ticks, (long)Math.Round(source * 10000), sw);
            if (ReadLayerFrame(key, fast) is { } frame) return frame;
            if (CachedLayersOnly || fast) { LayersReady = false; return null; }
        }
        var decoder = new Decoder(path, source, sw, sh, step > 0 ? 1 / step : 30, ct, alpha: item.Kind == "html", single: step == 0);
        ++LayerDecoderStarts;
        streams.Add(item.Id, new(decoder, step) { Time = source });
        if (!decoder.Next()) throw new IOException(L.Text($"无法解码 {asset.Name}", $"Cannot decode {asset.Name}"));
        if (fps == 0) RememberLayerFrame(key, decoder.Frame);
        return decoder.Frame;
    }

    static void Mask(SKCanvas canvas, SKBitmap output, SKRect rect, SKPath path, Layer layer, float alpha)
    {
        if (alpha <= 0) return;
        canvas.Save();
        if (layer.Kind == "spotlight")
        {
            canvas.ClipPath(path, SKClipOperation.Difference, true);
            canvas.DrawColor(new SKColor(0, 0, 0, (byte)(255 * Math.Clamp(layer.SpotlightDimming, 0, 1) * alpha)), SKBlendMode.SrcOver);
        }
        else
        {
            canvas.ClipPath(path, SKClipOperation.Intersect, true);
            float unit = Math.Min(output.Width, output.Height);
            bool pixel = layer.Kind == "pixelate";
            float strength = (float)Math.Clamp(layer.Intensity, 0, 1);
            float scale = pixel ? 1 / Math.Max(4, unit * (.004f + .026f * strength)) : .5f;
            using var source = new SKBitmap(Math.Max(1, (int)(rect.Width * scale)), Math.Max(1, (int)(rect.Height * scale)), SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var brush = new SKPaint { FilterQuality = SKFilterQuality.Low };
            using (var copy = new SKCanvas(source)) copy.DrawBitmap(output, rect, SKRect.Create(source.Width, source.Height), brush);
            float blurRadius = unit * (.001f + .015f * strength);
            using var blur = pixel ? null : SKImageFilter.CreateBlur(blurRadius, blurRadius, SKShaderTileMode.Clamp);
            brush.ImageFilter = blur;
            brush.Color = SKColors.White.WithAlpha((byte)(255 * alpha));
            brush.FilterQuality = pixel ? SKFilterQuality.None : SKFilterQuality.Low;
            canvas.DrawBitmap(source, rect, brush);
        }
        canvas.Restore();
    }

    internal readonly record struct LayerMetrics(SKRect Box, double Reveal, string[]? TitleLines, float FontSize, double Rotation, double Opacity)
    {
        internal SKRect Bounds => Rotation == 0 ? Box :
            SKMatrix.CreateRotationDegrees((float)Rotation, Box.MidX, Box.MidY).MapRect(Box);
    }

    // The preview, hit tests and selection handles must use the same bounds
    // as export, including word wrap, aspect-ratio limits and entrance motion.
    internal static LayerMetrics MeasureLayer(Layer layer, ProjectAsset? asset, double time, float w, float h, OpeningPose? opening = null)
    {
        var pose = layer.Pose(time);
        var action = layer.AppearanceAt(time, pose, opening != null);
        float width = w * (float)Math.Clamp(pose.Size, .002, layer.Kind == "image" ? 2 : 1);
        float height = h * (float)Math.Clamp(pose.Height, .002, 1);
        string[]? lines = null;
        float fontSize = 0;
        if (layer.Kind == "title")
        {
            fontSize = Math.Min(w, h) * .075f * (float)Math.Clamp(pose.Size / .35, .3, 4);
            using var font = new SKPaint { TextSize = fontSize, Typeface = TextFaces.Resolve(layer.Font, layer.FontFamily, layer.Bold, layer.Text.ReplaceLineEndings("")), IsAntialias = true };
            lines = layer.Text.ReplaceLineEndings("\n").Split('\n').SelectMany(t => Lines(font, t, w * .92f)).Take(8).ToArray();
            width = lines.Select(t => font.MeasureText(t)).DefaultIfEmpty(0).Max();
            height = fontSize * 1.28f * lines.Length;
        }
        else
        {
            if (layer.Shape == "circle") height = width;
            else if (layer.Shape == "original" && asset is { Width: > 0, Height: > 0 }) height = width * asset.Height / asset.Width;
            if (height > h) { width *= h / height; height = h; }
        }
        float Center(double coordinate, float extent, float size) => extent >= size ?
            Math.Clamp((float)coordinate * extent, size / 2, extent - size / 2) : extent / 2;
        float x = Center(pose.X, w, width) + w * (float)action.X;
        float y = Center(pose.Y, h, height) + h * (float)action.Y;
        width *= (float)action.Scale; height *= (float)action.Scale; fontSize *= (float)action.Scale;
        var box = SKRect.Create(x - width / 2, y - height / 2, width, height);
        if (opening is { } intro) box = intro.Move(box, w, h);
        return new(box, action.Alpha * (opening?.Opacity ?? 1), lines, fontSize,
            layer.IsMask ? 0 : pose.Rotation, Math.Clamp(pose.Opacity, 0, 1));
    }

    internal OpeningPose? StickerOpening(Layer layer, double time) =>
        layer.Kind == "image" && layer.Start <= .0001 && layer.End > .0001 &&
        project.Opening is { Enabled: true } opening && opening.Included.Contains("stickers")
        ? Entrance("stickers", time) : null;

    internal static float LayerRadius(Layer layer, SKRect rect, float unit, float originalWidth)
    {
        float limit = Math.Min(rect.Width, rect.Height) * .5f;
        if (layer.Shape == "circle") return limit;
        if (layer.CornerPixels is double px)
            return (float)Math.Clamp(px * unit * (originalWidth > 0 ? rect.Width / originalWidth : 1), 0, limit);
        return limit * (float)Math.Clamp(layer.Radius, 0, 1);
    }

    readonly Dictionary<Guid, CameraRetouch> overlayRetouch = new();
    void DrawLayers(SKCanvas canvas, SKBitmap output, double time, bool behind, int fps, bool fast, CancellationToken ct,
        Clip clip, double source)
    {
        if (project.Layers.Count == 0) return;
        float w = output.Width, h = output.Height;
        foreach (var layer in project.Layers)
        {
            if (layer.Kind == "audio" || layer.SourceAttached || layer.BehindCamera != behind) continue;
            if (time < layer.Start || time >= layer.End)
            {
                if (streams.Remove(layer.Id, out var expired)) expired.Decoder.Dispose();
                continue;
            }
            var asset = project.AssetById(layer.AssetId);
            var measured = MeasureLayer(layer, asset, time, w, h, StickerOpening(layer, time));
            float originalWidth = measured.Box.Width;
            if (layer.Kind == "video") measured = ZoomVideo(measured, layer, asset, clip, source, time, w, h);
            float alpha = (float)(measured.Opacity * measured.Reveal);
            var rect = measured.Box;
            float width = rect.Width, height = rect.Height;
            float unit = Math.Min(w, h) / 1080;
            float radius = LayerRadius(layer, rect, unit, originalWidth);
            // Preserve the coverage of existing privacy masks and CSS art.
            using var path = ContinuousCorners.Create(rect, radius, layer.Kind != "video");
            if (layer.Kind is "spotlight" or "blur" or "pixelate") { Mask(canvas, output, rect, path, layer, alpha); continue; }
            using var restore = new SKAutoCanvasRestore(canvas);
            if (measured.Rotation != 0) canvas.RotateDegrees((float)measured.Rotation, rect.MidX, rect.MidY);
            if (layer.Kind == "title")
            {
                using var font = new SKPaint
                {
                    TextAlign = layer.TextAlign switch { "left" => SKTextAlign.Left, "right" => SKTextAlign.Right, _ => SKTextAlign.Center },
                    Typeface = TextFaces.Resolve(layer.Font, layer.FontFamily, layer.Bold, layer.Text.ReplaceLineEndings("")), IsAntialias = true,
                    TextSize = measured.FontSize
                };
                var lines = measured.TitleLines!;
                float lineHeight = font.TextSize * 1.28f;
                float center = layer.TextAlign switch { "left" => rect.Left, "right" => rect.Right, _ => rect.MidX };
                float top = rect.Top;
                foreach (var line in lines)
                {
                    float baseline = top + lineHeight / 2 - (font.FontMetrics.Ascent + font.FontMetrics.Descent) / 2;
                    font.Color = new SKColor(0, 0, 0, (byte)(alpha * 145));
                    canvas.DrawText(line, center, baseline + lineHeight * .045f, font);
                    if (layer.Outline > 0)
                    {
                        font.Style = SKPaintStyle.Stroke;
                        font.StrokeWidth = Math.Max(.8f, font.TextSize * (float)Math.Min(.18, layer.Outline));
                        canvas.DrawText(line, center, baseline, font);
                        font.Style = SKPaintStyle.Fill;
                    }
                    font.Color = ParseColor(layer.Color, SKColors.White).WithAlpha((byte)(alpha * 255));
                    canvas.DrawText(line, center, baseline, font);
                    top += lineHeight;
                }
                continue;
            }
            if (asset == null) continue;
            int demand = layer.Kind == "video" && Group(clip.Group)?.VideoZoom.Length > 0 ? output.Width : (int)Math.Min(w, width * 1.5);
            SKBitmap? image = layer.Kind is "video" or "html" ? VideoLayer(layer, asset, time, demand, fps, fast, ct)
                : CachedRawImage(project.Asset(asset.File));
            if (image == null) continue;
            if (layer.ShadowOpacity > 0 && alpha > 0)
            {
                using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(.2f, (float)layer.ShadowRadius * unit));
                using var shadow = new SKPaint { MaskFilter = blur, Color = SKColors.Black.WithAlpha((byte)(255 * alpha *
                    Math.Clamp(layer.ShadowOpacity, 0, 1))), IsAntialias = true };
                canvas.Save();
                canvas.Translate((float)layer.ShadowOffsetX * unit, (float)layer.ShadowOffsetY * unit);
                canvas.DrawPath(path, shadow);
                canvas.Restore();
            }
            using var imagePaint = new SKPaint { FilterQuality = paint.FilterQuality, Color = SKColors.White.WithAlpha((byte)(alpha * 255)), IsAntialias = true };
            canvas.Save();
            canvas.ClipPath(path, SKClipOperation.Intersect, true);
            double zoom = FrameZoom(layer, time);
            var framed = Cover(rect, image.Width, image.Height, zoom, layer.PanX, layer.PanY);
            if (layer.MainStyle is { PrimaryCamera: true } link && asset.RecordingId == link.SourceId)
            {
                var appearance = link.Scene;
                if (appearance.CameraMirror) { canvas.Translate(2 * rect.MidX, 0); canvas.Scale(-1, 1); }
                using var filter = ColorGrade.Filter(layer.Grade, appearance.CameraLight);
                imagePaint.ColorFilter = filter;
                if (!fast && appearance.CameraBeauty > 0)
                {
                    using var amount = new SKPaint { Color = imagePaint.Color };
                    canvas.SaveLayer(rect, amount);
                    imagePaint.Color = SKColors.White;
                    canvas.DrawBitmap(image, framed, imagePaint);
                    if (!overlayRetouch.TryGetValue(layer.Id, out var tracking))
                        overlayRetouch[layer.Id] = tracking = new();
                    tracking.Apply(canvas, image, SKRect.Create(image.Width, image.Height), framed, imagePaint,
                        appearance.CameraBeauty, layer.Sample(time), link.SourceId);
                    canvas.Restore();
                }
                else canvas.DrawBitmap(image, framed, imagePaint);
            }
            else
            {
                using var filter = ColorGrade.Filter(layer.Grade);
                if (filter != null) imagePaint.ColorFilter = filter;
                canvas.DrawBitmap(image, framed, imagePaint);
            }
            canvas.Restore();
            if (layer.BorderWidth > 0)
            {
                using var stroke = new SKPaint { IsAntialias = true, StrokeWidth = (float)layer.BorderWidth * unit, Style = SKPaintStyle.Stroke,
                    Color = ParseColor(layer.BorderColor, SKColors.White).WithAlpha((byte)(255 * alpha)) };
                canvas.DrawPath(path, stroke);
            }
        }
    }
}
