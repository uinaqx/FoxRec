using System;
using System.Linq;
using System.Threading.Tasks;
using SkiaSharp;

namespace DogSC;

// Each compositor/monitor has its own short-lived tracks. Seek, source and
// size changes invalidate them. No picture or landmarks go into the project.
internal sealed class CameraRetouch
{
    CameraFace[] faces = [];
    Task<CameraFace[]>? pending;
    double last = double.NegativeInfinity;
    Guid sourceId;
    int width, height;
    volatile bool unavailable;

    CameraFace[] Detect(SKBitmap frame)
    {
        if (unavailable) return [];
        try { return CameraLandmarks.Locate(frame); }
        catch (Exception e) when (e is not (OutOfMemoryException or AccessViolationException))
        {
            // An absent or incompatible optional runtime must never prevent
            // finishing a recording, previewing a frame or saving an export.
            unavailable = true;
            return [];
        }
    }

    void Update(CameraFace[] current)
    {
        if (faces.Length != 0)
        {
            for (int i = 0; i < current.Length; ++i)
            {
                var face = current[i];
                var nearest = faces.MaxBy(face.Overlap);
                current[i] = face.Stabilize(nearest);
            }
        }
        faces = current;
    }

    void Locate(SKBitmap frame, double time, Guid id, bool live)
    {
        bool reset = sourceId != id || frame.Width != width || frame.Height != height ||
            time < last || time - last > .35;
        if (reset)
        {
            faces = [];
            width = frame.Width; height = frame.Height;
            sourceId = id; last = double.NegativeInfinity;
        }
        if (live && pending != null)
        {
            if (!pending.IsCompleted) return;
            if (!reset && pending.IsCompletedSuccessfully) Update(pending.Result);
            pending = null;
        }
        if (time - last < (live ? .115 : .095)) return;
        last = time;
        if (!live)
        {
            Update(Detect(frame));
            return;
        }
        // The shared live bitmap is overwritten each tick. A single pending
        // copy caps queue size and keeps detection off the WPF dispatcher.
        var snapshot = frame.Copy();
        if (snapshot == null) return;
        pending = Task.Run(() => { using (snapshot) return Detect(snapshot); });
    }

    internal void Apply(SKCanvas canvas, SKBitmap frame, SKRect src, SKRect dst, SKPaint paint, double amount,
        double time, Guid id, bool live = false)
    {
        if (amount <= 0 || unavailable || src.IsEmpty || dst.IsEmpty) return;
        Locate(frame, time, id, live);
        foreach (var face in faces)
            Draw(canvas, frame, src, dst, paint, face, amount);
    }

    internal static void Draw(SKCanvas canvas, SKBitmap frame, SKRect src, SKRect dst, SKPaint paint,
        CameraFace face, double amount)
    {
        float sx = dst.Width / src.Width, sy = dst.Height / src.Height;
        SKPoint Map(SKPoint p) => new(dst.Left + (p.X * frame.Width - src.Left) * sx,
            dst.Top + (p.Y * frame.Height - src.Top) * sy);
        var center = Map(new(face.Box.MidX, face.Box.MidY));
        float w = face.Box.Width * frame.Width * sx, h = face.Box.Height * frame.Height * sy;
        if (w < 8 || h < 8 || !float.IsFinite(w + h)) return;
        float rx = w * .48f, ry = h * .49f;
        var region = SKRect.Create(center.X - rx, center.Y - ry, 2 * rx, 2 * ry);
        if (!region.IntersectsWith(dst)) return;
        using var scope = new SKAutoCanvasRestore(canvas);
        canvas.ClipRect(region, SKClipOperation.Intersect);
        using (var protect = new SKPath())
        {
            void Hole(SKPoint p, float a, float b)
            {
                var at = Map(p);
                protect.AddOval(SKRect.Create(at.X - a * w, at.Y - b * h, 2 * a * w, 2 * b * h));
            }
            Hole(face.EyeA, .152f, .083f);
            Hole(face.EyeB, .152f, .083f);
            Hole(face.Nose, .088f, .05f);
            Hole(new((face.MouthA.X + face.MouthB.X) * .5f, (face.MouthA.Y + face.MouthB.Y) * .5f), .26f, .091f);
            canvas.ClipPath(protect, SKClipOperation.Difference, true);
        }
        float sigma = Math.Clamp(Math.Min(w, h) * .017f, .6f, 10);
        using var blur = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var soft = paint.Clone();
        soft.ImageFilter = blur;
        soft.Color = SKColors.White.WithAlpha((byte)(Math.Clamp(amount, 0, 1) * paint.Color.Alpha * .64));
        canvas.SaveLayer(region, null);
        canvas.DrawBitmap(frame, src, dst, soft);
        // A feathered ellipse protects hairlines and the scene behind the person.
        canvas.Translate(center.X, center.Y);
        canvas.Scale(rx, ry);
        using var alpha = SKShader.CreateRadialGradient(SKPoint.Empty, 1,
            [SKColors.White, SKColors.White, SKColors.Transparent], [0f, .67f, 1f], SKShaderTileMode.Clamp);
        using var edge = new SKPaint { Shader = alpha, BlendMode = SKBlendMode.DstIn };
        canvas.DrawRect(-1, -1, 2, 2, edge);
        canvas.Restore();
    }
}
