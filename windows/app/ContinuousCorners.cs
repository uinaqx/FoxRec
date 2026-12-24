using System;
using SkiaSharp;

namespace DogSC;

// DogSC MediaEngine/ContinuousCornerMask.swift, build 24. A shoulder
// occupies 1.5 radii. It follows a 3.2-power superellipse and blends
// into a circular end as the radius approaches half the short side.
// Reuse a vector path for preview, export and the video selection target.
// No per-frame mask texture or per-pixel exponentiation is needed.
internal static class ContinuousCorners
{
    // Two tangent-matched cubic curves per quadrant. A is the edge handle,
    // D is the diagonal point and B is its handle along the diagonal.
    // Samples at blend = i / 10, fitted to the zero level of DogSC's
    // distance function. Verification checks the full range between knots.
    static readonly (float B, float D)[] Knots =
    [
        (.19475483f, .80524517f), (.19094605f, .79554890f),
        (.18737779f, .78603469f), (.18421344f, .77662762f),
        (.18153451f, .76725590f), (.17945666f, .75784730f),
        (.17814620f, .74832529f), (.17784633f, .73860441f),
        (.17891901f, .72858410f), (.18191334f, .71813953f),
        (.18767649f, .70710678f)
    ];

    internal static SKPath Create(SKRect box, float radius, bool circular = false)
    {
        var path = new SKPath();
        Append(path, box, radius, circular: circular);
        return path;
    }

    internal static void Append(SKPath path, SKRect box, float radius, bool flatTop = false, bool circular = false)
    {
        float half = Math.Min(box.Width, box.Height) * .5f;
        if (half <= 0) return;
        float r = Math.Clamp(radius, 0, half);
        if (r <= .001f) { path.AddRect(box); return; }
        if (!flatTop && !circular && r >= half - .25f && Math.Abs(box.Width - box.Height) < .5f)
        {
            path.AddOval(box);
            return;
        }
        if (circular || r >= half)
        {
            if (!flatTop) { path.AddRoundRect(box, r, r); return; }
            using var rect = new SKRoundRect();
            rect.SetRectRadii(box, [new(0, 0), new(0, 0), new(r, r), new(r, r)]);
            path.AddRoundRect(rect);
            return;
        }
        float mix = Math.Clamp((r / Math.Max(half, 1) - .85f) / .15f, 0, 1);
        float extent = Math.Min(1.5f * r, half);
        extent += (r - extent) * mix;
        int index = Math.Min((int)(mix * 10), 9);
        float t = mix * 10 - index;
        var l = Knots[index]; var h = Knots[index + 1];
        float a = (.31f - .045f * mix) * extent;
        float d = (l.D + (h.D - l.D) * t) * extent;
        float b = (l.B + (h.B - l.B) * t) * extent;
        float near = d - b, far = Math.Min(extent, d + b);

        // Rotate the top-right corner by quarter turns. Both endpoints
        // stay tangent to their edge, including legacy flat title bars.
        void Corner(float x, float y, int dx, int dy)
        {
            SKPoint Point(float u, float v) => new(x + u * dx - v * dy, y + u * dy + v * dx);
            path.LineTo(Point(0, -extent));
            path.CubicTo(Point(a, -extent), Point(near, -far), Point(d, -d));
            path.CubicTo(Point(far, -near), Point(extent, -a), Point(extent, 0));
        }
        path.MoveTo(box.Left + (flatTop ? 0 : extent), box.Top);
        if (flatTop) path.LineTo(box.Right, box.Top);
        else Corner(box.Right - extent, box.Top + extent, 1, 0);
        Corner(box.Right - extent, box.Bottom - extent, 0, 1);
        Corner(box.Left + extent, box.Bottom - extent, -1, 0);
        if (!flatTop) Corner(box.Left + extent, box.Top + extent, 0, -1);
        path.Close();
    }

    internal static void Draw(SKCanvas canvas, SKRect box, float radius, SKPaint paint)
    {
        using var path = Create(box, radius);
        canvas.DrawPath(path, paint);
    }
}
