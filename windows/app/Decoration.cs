using System;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Composer
{
    internal static SKRect SourceCrop(Scene s)
    {
        float x = (float)Math.Clamp(s.CropLeft, 0, .98), y = (float)Math.Clamp(s.CropTop, 0, .98);
        return new(x, y, Math.Max(x + .02f, 1 - (float)Math.Clamp(s.CropRight, 0, .98)),
            Math.Max(y + .02f, 1 - (float)Math.Clamp(s.CropBottom, 0, .98)));
    }

    static void ClickFeedback(SKCanvas c, Scene s, float x, float y, float unit, double phase)
    {
        var color = ParseColor(s.ClickColor, new SKColor(91, 219, 242));
        float radius = unit * (float)Math.Clamp(s.ClickScale, .3, 3);
        byte alpha = (byte)(255 * Math.Clamp(s.ClickOpacity, 0, 1) * (1 - phase));
        float r = radius * (.012f + .055f * (float)phase);
        using var ring = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeWidth = unit * .004f,
            Color = color.WithAlpha(alpha), IsAntialias = true, StrokeCap = SKStrokeCap.Round
        };
        switch (s.ClickStyle)
        {
            case "glow":
                using (var glow = SKShader.CreateRadialGradient(new(x, y), radius * .072f,
                    [color.WithAlpha(alpha), color.WithAlpha(0)], null, SKShaderTileMode.Clamp))
                {
                    ring.Shader = glow; ring.Style = SKPaintStyle.Fill; ring.Color = SKColors.White;
                    c.DrawCircle(x, y, radius * .072f, ring);
                }
                break;
            case "burst":
                for (int i = 0; i < 8; ++i)
                {
                    float dx = MathF.Cos(i * MathF.PI / 4), dy = MathF.Sin(i * MathF.PI / 4);
                    c.DrawLine(x + dx * r, y + dy * r, x + dx * (r + .012f * radius), y + dy * (r + .012f * radius), ring);
                }
                break;
            case "pulse":
                c.DrawCircle(x, y, r, ring);
                ring.StrokeWidth *= .6f;
                c.DrawCircle(x, y, r * .61f, ring); break;
            case "none": break;
            default: c.DrawCircle(x, y, r, ring); break;
        }
    }

    static void WindowDecoration(SKCanvas canvas, SKRect outer, float radius, float height, string key, string title)
    {
        bool dark = key.EndsWith("Dark", StringComparison.Ordinal);
        bool browser = key.StartsWith("browser", StringComparison.Ordinal);
        using var path = new SKPath();
        path.AddRoundRect(outer, radius, radius);
        canvas.Save(); canvas.ClipPath(path, SKClipOperation.Intersect, true);
        using var fill = new SKPaint { Color = dark ? new SKColor(47, 48, 52) : new SKColor(244, 244, 243), IsAntialias = true };
        canvas.DrawRect(SKRect.Create(outer.Left, outer.Top, outer.Width, height), fill);
        float center = outer.Top + height * .5f;
        if (key == "windows")
        {
            fill.Color = new SKColor(63, 65, 71);
            fill.Style = SKPaintStyle.Stroke; fill.StrokeWidth = Math.Max(.7f, height * .035f);
            float x = outer.Right - height * .65f, r = height * .13f;
            canvas.DrawLine(x - r, center - r, x + r, center + r, fill);
            canvas.DrawLine(x + r, center - r, x - r, center + r, fill);
            x -= height * 1.15f;
            canvas.DrawRect(SKRect.Create(x - r, center - r, 2 * r, 2 * r), fill);
            x -= height * 1.15f;
            canvas.DrawLine(x - r, center, x + r, center, fill);
        }
        else
        {
            float dotR = height * (browser ? .105f : .16f);
            SKColor[] dots = [new(255, 95, 86), new(255, 189, 46), new(39, 201, 63)];
            for (int i = 0; i < 3; i++)
            {
                fill.Color = dots[i];
                canvas.DrawCircle(outer.Left + height * .55f + i * dotR * 3.1f, center, dotR, fill);
            }
        }
        if (browser)
        {
            fill.Color = dark ? new SKColor(68, 69, 73) : SKColors.White;
            var address = SKRect.Create(outer.MidX - outer.Width * .27f, center - height * .29f, outer.Width * .54f, height * .58f);
            canvas.DrawRoundRect(address, height * .15f, height * .15f, fill);
        }
        if (!string.IsNullOrWhiteSpace(title))
        {
            using var font = new SKPaint
            {
                Color = dark ? new SKColor(226, 226, 226) : new SKColor(79, 80, 82),
                Typeface = TextFaces.Resolve("bundled", null, false, title), TextSize = height * (browser ? .29f : .37f), IsAntialias = true, TextAlign = SKTextAlign.Center
            };
            string text = title.Length > 128 ? title[..128] : title;
            while (text.Length > 1 && font.MeasureText(text) > outer.Width * .48f) text = text[..^1];
            canvas.DrawText(text, outer.MidX, center - (font.FontMetrics.Ascent + font.FontMetrics.Descent) / 2, font);
        }
        canvas.Restore();
    }
}
