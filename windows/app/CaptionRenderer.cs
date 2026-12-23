using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Composer
{
    readonly record struct RenderLine(string Text, float Width, float Size, SKColor Color, SKTypeface Face, bool Primary);
    sealed record CaptionBox(Caption Cue, RenderLine[] Lines, float Width, float Height, float PadX, float PadY, int[] Starts)
    {
        internal SKBitmap? Pixels;
        internal int Visible = -1;
    }

    // One working set per playback or export. A one-hour timeline consumes
    // only an index and the bitmaps for captions currently on screen.
    CueIndex? cueIndex;
    List<Caption>? indexedCues;
    int indexedCount;
    double validFrom, validUntil;
    CaptionAppearance? lastCaptionStyle;
    readonly List<CaptionBox> captionBoxes = [];
    int captionWidth, captionHeight;
    internal int CaptionRasterCount { get; private set; }

    void ClearCaptionBoxes()
    {
        foreach (var box in captionBoxes) box.Pixels?.Dispose();
        captionBoxes.Clear();
    }

    static CaptionBox LayoutCaption(Caption cue, CaptionAppearance style, float w, float h, int remaining)
    {
        float unit = style.BottomAligned ? h : Math.Min(w, h);
        float size = Math.Max(8, unit * .046f * (float)Math.Clamp(style.Scale, .3, 2.5));
        float padX = size * (style.BottomAligned ? .45f : .544f);
        float padY = size * (style.BottomAligned ? .2475f : .34f);
        float max = Math.Max(1, Math.Min(w - 2 * padX, w * (style.FitLine ? .9f : .86f)));
        var lines = new List<RenderLine>();
        using var paint = new SKPaint { IsAntialias = true, SubpixelText = true };
        int lineNo = 0;
        foreach (string raw in cue.Text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            bool primary = lineNo++ == 0;
            if (!primary && !style.ShowTranslation) break;
            float fontSize = primary ? size : size * (float)Math.Clamp(style.TranslationScale, .45, 1.3);
            var face = TextFaces.Resolve(style.Font, style.FontFamily, style.Bold, raw);
            paint.Typeface = face;
            paint.TextSize = fontSize;
            var ink = ParseColor(primary ? style.Color : style.TranslationColor, SKColors.White);
            if (style.FitLine)
            {
                float length = paint.MeasureText(raw);
                if (length > max) paint.TextSize = Math.Max(.01f, fontSize * max / length);
                lines.Add(new(raw, paint.MeasureText(raw), paint.TextSize, ink, face, primary));
            }
            else foreach (string line in Lines(paint, raw, max).Take(remaining - lines.Count))
                lines.Add(new(line, paint.MeasureText(line), fontSize, ink, face, primary));
            if (lines.Count >= remaining) break;
        }
        float width = lines.Count == 0 ? 0 : lines.Max(l => l.Width);
        float height = lines.Sum(l => l.Size * 1.26f);
        int[] starts = style.Entrance == "typewriter" ? StringInfo.ParseCombiningCharacters(string.Concat(lines.Where(l => l.Primary).Select(l => l.Text))) : [];
        return new(cue, [.. lines], Math.Min(w, MathF.Ceiling(width + 2 * padX)), MathF.Ceiling(height + 2 * padY), padX, padY, starts);
    }

    void LayoutActiveCaptions(int w, int h, double time)
    {
        var style = project.CaptionStyle;
        var cues = project.Captions;
        time += 1e-7;
        bool rebuild = indexedCues != cues || indexedCount != cues.Count;
        if (!rebuild && w == captionWidth && h == captionHeight && time >= validFrom && time < validUntil && lastCaptionStyle == style) return;
        ClearCaptionBoxes();
        if (rebuild)
        {
            indexedCues = cues;
            indexedCount = cues.Count;
            cueIndex = new(cues);
        }
        captionWidth = w; captionHeight = h;
        lastCaptionStyle = style with { };
        validFrom = time; validUntil = double.PositiveInfinity;
        int remaining = 8;
        for (int i = cueIndex!.FirstPossible(time); i < cues.Count; i++)
        {
            var cue = cues[i];
            if (cue.Start > time) { validUntil = Math.Min(validUntil, cue.Start); break; }
            if (cue.End <= time) continue;
            var layout = LayoutCaption(cue, style, w, h, remaining);
            if (layout.Lines.Length == 0) continue;
            validUntil = Math.Min(validUntil, cue.End);
            captionBoxes.Add(layout);
            remaining -= layout.Lines.Length;
            if (remaining <= 0) break;
        }
    }

    static int VisibleChars(CaptionBox box, double elapsed)
    {
        int n = box.Starts.Length;
        if (n == 0) return int.MaxValue;
        double progress = Math.Clamp(elapsed / Math.Min(n * .045, 1.2), 0, 1);
        return progress >= 1 ? int.MaxValue : box.Starts[(int)(progress * n)];
    }

    SKBitmap Raster(CaptionBox box, int count)
    {
        if (box.Pixels != null && count == box.Visible) return box.Pixels;
        var style = project.CaptionStyle;
        box.Pixels ??= new SKBitmap((int)box.Width, (int)box.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        box.Visible = count;
        CaptionRasterCount++;
        using var canvas = new SKCanvas(box.Pixels);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { IsAntialias = true, SubpixelText = true };
        paint.Color = ParseColor(style.Background, SKColors.Black).WithAlpha((byte)(Math.Clamp(style.Backdrop, 0, 1) * 255));
        float radius = style.BottomAligned ? box.PadX * .667f : box.PadY;
        canvas.DrawRoundRect(SKRect.Create(box.Width, box.Height), radius, radius, paint);
        float y = box.PadY;
        foreach (var line in box.Lines)
        {
            string text = line.Primary && count < line.Text.Length ? line.Text[..Math.Max(0, count)] : line.Text;
            if (line.Primary) count -= line.Text.Length;
            paint.Typeface = line.Face; paint.TextSize = line.Size;
            float baseline = y + line.Size * .63f - (paint.FontMetrics.Ascent + paint.FontMetrics.Descent) / 2;
            float left = (box.Width - line.Width) / 2;
            if (style.Outline > 0)
            {
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = Math.Max(.8f, line.Size * (float)Math.Min(.18, style.Outline));
                paint.Color = new SKColor(0, 0, 0, 180);
                canvas.DrawText(text, left, baseline + .02f * line.Size, paint);
            }
            paint.Style = SKPaintStyle.Fill; paint.Color = line.Color;
            canvas.DrawText(text, left, baseline, paint);
            y += line.Size * 1.26f;
        }
        return box.Pixels;
    }

    // Rectangles are calculated in the same coordinate space for canvas
    // gestures and rendering. The unanimated box remains easy to grab.
    SKRect CaptionBounds(int index, int w, int h)
    {
        float height = 0, offset = 0;
        for (int i = 0; i < captionBoxes.Count; ++i)
        {
            if (i == index) offset = height;
            height += captionBoxes[i].Height;
        }
        var style = project.CaptionStyle;
        var box = captionBoxes[index];
        float scale = Math.Min(1, h / Math.Max(1, height));
        float top = h * (float)style.Y - height * scale * (style.BottomAligned ? 1 : .5f);
        float y = Math.Clamp(top, 0, Math.Max(0, h - height * scale)) + offset * scale;
        return SKRect.Create(MathF.Round((w - box.Width * scale) / 2), MathF.Round(y), box.Width * scale, box.Height * scale);
    }

    internal (Caption Cue, SKRect Bounds)? CaptionAt(int w, int h, double time, SKPoint? hit = null, Guid? id = null)
    {
        if (!project.CaptionStyle.Visible || project.Captions.Count == 0) return null;
        LayoutActiveCaptions(w, h, time);
        for (int i = 0; i < captionBoxes.Count; i++)
        {
            var box = captionBoxes[i];
            if (id != null && id != box.Cue.Id) continue;
            var bounds = CaptionBounds(i, w, h);
            if (hit == null || bounds.Contains(hit.Value.X, hit.Value.Y)) return (box.Cue, bounds);
        }
        return null;
    }

    internal void DrawCaptions(SKCanvas canvas, int w, int h, double time)
    {
        var style = project.CaptionStyle;
        if (!style.Visible || project.Captions.Count == 0) return;
        LayoutActiveCaptions(w, h, time);
        for (int i = 0; i < captionBoxes.Count; i++)
        {
            var box = captionBoxes[i];
            var bounds = CaptionBounds(i, w, h);
            double elapsed = Math.Max(0, time - box.Cue.Start);
            double exit = Math.Clamp((box.Cue.End - time) / .28, 0, 1);
            double ease = 1 - Math.Pow(1 - Math.Min(elapsed / .28, exit), 3);
            double opacity = style.Entrance switch { "typewriter" => exit, "fade" or "pop" or "rise" => ease, _ => 1 };
            if (opacity <= 0) continue;
            var pixels = Raster(box, VisibleChars(box, elapsed));
            if (opacity >= .9999 && bounds.Width == pixels.Width)
            {
                canvas.DrawBitmap(pixels, bounds.Left, bounds.Top);
                continue;
            }
            if (style.Entrance == "rise") bounds.Offset(0, bounds.Height * .35f * (float)(1 - ease));
            if (style.Entrance == "pop") bounds.Inflate(bounds.Width * .07f * (float)(ease - 1), bounds.Height * .07f * (float)(ease - 1));
            using var alpha = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * opacity)), IsAntialias = true, FilterQuality = SKFilterQuality.Low };
            canvas.DrawBitmap(pixels, bounds, alpha);
        }
    }
}
