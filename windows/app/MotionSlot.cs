using System;
using System.IO;
using System.Text.Json;
using SkiaSharp;

namespace DogSC;

public sealed record MotionPoint(double X, double Y);
public sealed record MotionSlot(double X, double Y, double Width, double Height, double Aspect,
    double Radius, bool AboveGraphics, MotionPoint? ContentPosition = null, double? ContentScale = null)
{
    internal bool Valid => X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X + Width <= 1.000001 && Y + Height <= 1.000001 &&
        Aspect > 0 && double.IsFinite(Aspect) && Radius is >= 0 and <= .5 &&
        (ContentPosition == null || ContentPosition is { X: >= 0 and <= 1, Y: >= 0 and <= 1 }) &&
        ContentScale is null or (>= 1 and <= 4);

    internal static MotionSlot? Read(string html) => MotionScore.Script(html, "dogsc-camera-slot") is string json
        ? Parse(json) : null;
    internal static MotionSlot Parse(string json) =>
        JsonSerializer.Deserialize<MotionSlot>(json, JsonSerializerOptions.Web) is { Valid: true } slot
            ? slot : throw new InvalidDataException("Invalid DogSC camera slot");
}

internal sealed partial class Composer
{
    internal readonly record struct CameraPose2D(SKRect Box, float Radius, double PanX, double PanY, double Zoom,
        float Angle, float Decoration)
    {
        internal CameraPose2D Mix(CameraPose2D to, double fraction)
        {
            float v = (float)CubicBezierEase(fraction);
            float Blend(float a, float b) => a + (b - a) * v;
            return new(new SKRect(Blend(Box.Left, to.Box.Left), Blend(Box.Top, to.Box.Top),
                Blend(Box.Right, to.Box.Right), Blend(Box.Bottom, to.Box.Bottom)),
                Blend(Radius, to.Radius), PanX + (to.PanX - PanX) * v, PanY + (to.PanY - PanY) * v,
                Zoom + (to.Zoom - Zoom) * v, Blend(Angle, to.Angle), Blend(Decoration, to.Decoration));
        }
    }

    internal static (Layer Layer, ProjectAsset Asset, MotionSlot Slot)? SlotAt(Project p, double at)
    {
        for (int i = p.Layers.Count - 1; i >= 0; --i)
        {
            var layer = p.Layers[i];
            if (layer.Kind != "html" || layer.IgnoreSlot || at < layer.Start || at >= layer.End || layer.HidesCamera) continue;
            if (p.AssetById(layer.AssetId) is { } asset && (layer.SlotOverride ?? asset.CameraSlot) is { } slot)
                return (layer, asset, slot);
        }
        return null;
    }

    internal static CameraPose2D CameraFrame(Project p, double time, float w, float h, CameraLayout normal, Scene scene)
    {
        var basis = new CameraPose2D(normal.Box, normal.Radius, scene.CameraPanX, scene.CameraPanY, scene.CameraZoom, 0, 1);
        if (SlotAt(p, time) is not { } host) return basis;
        CameraPose2D Place((Layer Layer, ProjectAsset Asset, MotionSlot Slot) item, double t)
        {
            var (layer, asset, slot) = item;
            var metric = MeasureLayer(layer, asset, t, w, h);
            var canvas = Cover(metric.Box, asset.Width, asset.Height, FrameZoom(layer, t), layer.PanX, layer.PanY);
            double width = Math.Min(canvas.Width, canvas.Height * slot.Aspect);
            double height = width / slot.Aspect;
            var rect = SKRect.Create(canvas.MidX + (float)((slot.X - .5) * width), canvas.MidY + (float)((slot.Y - .5) * height),
                (float)(slot.Width * width), (float)(slot.Height * height));
            if (metric.Rotation != 0)
            {
                var center = SKMatrix.CreateRotationDegrees((float)metric.Rotation, metric.Box.MidX, metric.Box.MidY).MapPoint(rect.MidX, rect.MidY);
                rect.Offset(center.X - rect.MidX, center.Y - rect.MidY);
            }
            float radius = (float)slot.Radius * Math.Min(rect.Width, rect.Height);
            return new(rect, radius, slot.ContentPosition?.X ?? basis.PanX, slot.ContentPosition?.Y ?? basis.PanY,
                slot.ContentScale ?? basis.Zoom, (float)metric.Rotation, 0);
        }
        var placed = Place(host, time);
        // Match DogSC's 360 ms hand-off. A following slot receives the camera
        // directly instead of returning it to the user's native inset first.
        const double handoff = .36;
        double start = host.Layer.Start, end = host.Layer.End;
        bool enters = start > .0001 && SlotAt(p, start - .0001) == null;
        var following = SlotAt(p, end + .0001);
        bool leaves = following != null || end < p.Length - .0001;
        double duration = Math.Min(handoff, (end - start) / (enters && leaves ? 2 : 1));
        if (enters && time < start + duration) return basis.Mix(placed, (time - start) / duration);
        if (leaves && time > end - duration) return placed.Mix(following is { } next ? Place(next, end + .0001) : basis,
            (time - end + duration) / duration);
        return placed;
    }

    static double FrameZoom(Layer layer, double time) => layer.ZoomIn
        ? 1 + (layer.Zoom - 1) * CubicBezierEase((time - layer.Start) / Math.Max(.001, layer.End - layer.Start), .28, .08, .72, .92)
        : layer.Zoom;
}
