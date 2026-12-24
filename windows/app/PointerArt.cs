using System;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Composer
{
    static readonly SKPath arrow = SKPath.ParseSvgPathData("M0,0 L1.5,21 L7,15 L11,23 L15,21 L11,13 L19,12 Z");
    static readonly SKPath winArrow = SKPath.ParseSvgPathData("M0,0 V20.4 L5.1,15.5 L8.7,23 L12,21.45 L8.5,14.1 H15.8 Z");
    static readonly SKPath pointing = SKPath.ParseSvgPathData(
        "M0,0 Q-2,0 -2,2 V12 L-5,9 Q-8,7 -8,10 Q-8,11 -7,12 L-2,20 Q-1,22 1,22 H10 Q12,22 12,20 L13,11 Q13,8 10,8 H9 Q8,5.7 5.5,7 Q4,4.7 2,6 V2 Q2,0 0,0 Z");
    static readonly SKPath openHand = SKPath.ParseSvgPathData(
        "M-7,0 L-11,-4 Q-14,-5 -13,-1 L-7,8 Q-5,11 -2,11 H6 Q9,10 10,3 L12,-5 Q12,-8 9,-7 L7,-2 L8,-9 Q7,-12 5,-10 L3,-3 L3,-11 Q2,-14 0,-12 L-1,-3 L-3,-10 Q-6,-13 -7,-9 Z");
    static readonly SKPath fist = SKPath.ParseSvgPathData(
        "M-9,1 V-4 Q-8,-9 -4,-7 Q-2,-10 1,-7 Q4,-9 6,-6 Q11,-7 10,-2 L9,6 Q8,10 4,10 H-4 Q-7,10 -8,7 L-12,1 Q-12,-2 -9,-1 Z");
    static readonly SKPath doubleArrow = SKPath.ParseSvgPathData("M-12,0 L-6,-5 V-1.5 H6 V-5 L12,0 L6,5 V1.5 H-6 V5 Z");
    internal static void DrawCursor(SKCanvas c, float x, float y, float size, string? shape, float swing, double time)
    {
        if (shape == "Hidden") return;
        using var restore = new SKAutoCanvasRestore(c);
        c.Translate(x, y); c.Scale(size / 24);
        if (shape is "arrow" or "Arrow" or "winArrow" or "hand" or "open" or "grab" or "busy" or "help") c.RotateDegrees(swing);
        using var ink = new SKPaint { IsAntialias = true, Color = SKColors.White, StrokeWidth = 2,
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        void Icon(SKPath path, bool light)
        {
            ink.Color = light ? SKColors.Black : SKColors.White;
            ink.Style = SKPaintStyle.Stroke; ink.StrokeWidth = light ? 2.3f : 2;
            c.DrawPath(path, ink);
            ink.Style = SKPaintStyle.Fill; ink.Color = light ? SKColors.White : SKColors.Black; c.DrawPath(path, ink);
        }
        void Progress(float dx, float dy)
        {
            using var spin = new SKPaint { Color = SKColors.White, StrokeWidth = 5, Style = SKPaintStyle.Stroke, IsAntialias = true };
            c.DrawCircle(dx, dy, 7, spin); spin.StrokeWidth = 3;
            spin.Color = new SKColor(33, 132, 222); spin.StrokeCap = SKStrokeCap.Round;
            c.DrawArc(SKRect.Create(dx - 7, dy - 7, 14, 14), (float)((time * 320) % 360), 255, false, spin);
        }
        switch (shape)
        {
            case "text": case "cross":
                for (int step = 0; step < 2; step++)
                {
                    ink.Color = step == 0 ? SKColors.White : SKColors.Black; ink.StrokeWidth = step == 0 ? 3.1f : 1.4f;
                    c.DrawLine(0, -9, 0, 9, ink);
                    if (shape == "cross") c.DrawLine(-9, 0, 9, 0, ink);
                    else { c.DrawLine(-4, -9, 4, -9, ink); c.DrawLine(-4, 9, 4, 9, ink); }
                }
                break;
            case "Dot":
                c.DrawCircle(0, 0, 6, ink); ink.Color = new SKColor(23, 24, 25, 192); c.DrawCircle(0, 0, 4.7f, ink); break;
            case "no":
                ink.Color = new SKColor(207, 43, 42); ink.Style = SKPaintStyle.Stroke;
                ink.StrokeWidth = 4.8f; ink.Color = SKColors.White;
                for (int step = 0; step < 2; step++)
                {
                    c.DrawCircle(0, 0, 8.5f, ink); c.DrawLine(-6, -6, 6, 6, ink);
                    ink.Color = new SKColor(207, 43, 42); ink.StrokeWidth = 2.8f;
                }
                break;
            case "ew": case "ns": case "nesw": case "nwse": case "move":
                c.RotateDegrees(shape switch { "ns" => 90, "nesw" => -45, "nwse" => 45, _ => 0 });
                Icon(doubleArrow, false);
                if (shape == "move") { c.RotateDegrees(90); Icon(doubleArrow, false); ink.Color = SKColors.Black; c.DrawCircle(0, 0, 2, ink); }
                break;
            case "hand":
                Icon(pointing, true);
                ink.Color = SKColors.Black; ink.StrokeWidth = .8f;
                c.DrawLine(2, 6, 2, 11, ink); c.DrawLine(5.5f, 7, 5.5f, 11, ink); c.DrawLine(9, 8, 9, 12, ink);
                break;
            case "open": Icon(openHand, true); break;
            case "grab":
                Icon(fist, true); ink.Color = SKColors.Black; ink.StrokeWidth = 1;
                c.DrawLine(-4, -7, -4, -2, ink); c.DrawLine(1, -7, 1, -2, ink); c.DrawLine(6, -6, 6, -1, ink);
                break;
            case "wait": Progress(0, 0); break;
            case "busy": Icon(winArrow, true); Progress(18, -1); break;
            case "help":
                Icon(winArrow, true);
                ink.Color = new SKColor(22, 103, 216); c.DrawCircle(16, 2, 6, ink);
                ink.TextSize = 11; ink.TextAlign = SKTextAlign.Center; ink.Color = SKColors.White; c.DrawText("?", 16, 6, ink);
                break;
            case "winArrow": Icon(winArrow, true); break;
            default: Icon(arrow, false); break;
        }
    }
}
