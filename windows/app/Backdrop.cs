using System;
using System.Collections.Generic;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Composer
{
    internal bool CacheChrome { get; init; } = true;
    readonly record struct Chrome(Geometry Shape, double Shadow, string Title);
    Chrome? previousChrome;
    // A video or animated background cannot include a pre-baked frame.
    // Keep only the coverage of the last stable shadow. No screen or
    // wallpaper pixels, at most 9 MiB even for a 4096 x 2304 output.
    SKBitmap? shadowCoverage;
    (int W, int H, SKRect Box, float Radius, float Sigma) shadowKey;
    internal int ShadowBuilds { get; private set; }

    void DrawShadow(SKCanvas canvas, SKRect box, float radius, float sigma, byte opacity, int w, int h)
    {
        using var tint = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha(opacity) };
        if (w <= 0 || h <= 0 || (long)w * h > 4096 * 2304 || !canvas.TotalMatrix.IsIdentity)
        {
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sigma);
            tint.MaskFilter = blur;
            ContinuousCorners.Draw(canvas, box, radius, tint);
            return;
        }
        var key = (w, h, box, radius, sigma);
        if (shadowCoverage == null || shadowKey != key)
        {
            shadowCoverage?.Dispose();
            shadowCoverage = null;
            using var mask = new SKBitmap(w, h, SKColorType.Alpha8, SKAlphaType.Premul);
            using (var layer = new SKCanvas(mask))
            {
                layer.Clear(SKColors.Transparent);
                using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sigma);
                using var brush = new SKPaint { IsAntialias = true, Color = SKColors.White, MaskFilter = blur };
                ContinuousCorners.Draw(layer, box, radius, brush);
            }
            mask.SetImmutable();
            shadowCoverage = mask.SharePixels();
            shadowKey = key;
            ShadowBuilds++;
        }
        canvas.DrawBitmap(shadowCoverage, 0, 0, tint);
    }

    // A resting tilted card has the same frame, shadow and homography on
    // every sample, even when its contents are moving. Wait for two matching
    // poses before admitting it so an animation cannot evict stable pictures.
    bool ReusableChrome(Chrome style, bool stationary)
    {
        bool match = stationary || previousChrome == style;
        previousChrome = style;
        return match;
    }

    static SKRect CoveredCore(SKRect box, float radius, SKMatrix projection)
    {
        float inset = MathF.Ceiling(.32f * radius) + 3;
        float x0 = MathF.Ceiling(box.Left + inset), y0 = MathF.Ceiling(box.Top + inset);
        float x1 = MathF.Floor(box.Right - inset), y1 = MathF.Floor(box.Bottom - inset);
        if (x0 >= x1 || y0 >= y1) return SKRect.Empty;
        if (projection.IsIdentity) return new(x0, y0, x1, y1);
        // Take an inner axis-aligned rectangle, never the bounding box of
        // the perspective quad. Inverted or highly rotated edges may leave
        // no suitable interior in this orientation, in which case draw all.
        var a = projection.MapPoint(x0, y0); var b = projection.MapPoint(x1, y0);
        var c = projection.MapPoint(x1, y1); var d = projection.MapPoint(x0, y1);
        return new SKRect(MathF.Ceiling(Math.Max(a.X, d.X)) + 2, MathF.Ceiling(Math.Max(a.Y, b.Y)) + 2,
            MathF.Floor(Math.Min(b.X, c.X)) - 2, MathF.Floor(Math.Min(c.Y, d.Y)) - 2);
    }

    // Draw the parts behind the screen image. A static shadow, bezel and
    // title bar depend on the layout but never on screen, camera or cursor
    // pixels. Animated framing and content-dependent effects bypass baking.
    void DrawChrome(SKCanvas canvas, float unit, Chrome style, int w = 0, int h = 0)
    {
        var (_, mockup, window, frameScale, titleBarH, frameBox, box, radius, _) = style.Shape;
        var outer = style.Shape.Trim?.Outer ?? radius;
        var shadowStrength = style.Shadow;
        if (shadowStrength > .01)
        {
            var r = frameBox; r.Offset(0, unit * .014f);
            DrawShadow(canvas, r, outer, Math.Max(1, unit * .018f * (float)(.6 + shadowStrength * .6)),
                (byte)(210 * shadowStrength), w, h);
        }
        if (mockup is "dark" or "phone" or "tablet")
        {
            float inset = style.Shape.Trim?.Bezel ?? unit * frameScale * (mockup == "tablet" ? .026f : .011f);
            float corner = style.Shape.Trim?.Outer ?? (radius + inset);
            using var bezel = new SKPaint { Color = new SKColor(23, 23, 25), IsAntialias = true };
            var r = box; r.Inflate(inset, inset);
            using var edge = ContinuousCorners.Create(r, corner);
            canvas.DrawPath(edge, bezel);
            bezel.Style = SKPaintStyle.Stroke; bezel.StrokeWidth = Math.Max(1, inset * .21f);
            bezel.Color = new SKColor(100, 100, 103); canvas.DrawPath(edge, bezel);
            if (mockup == "tablet" && style.Shape.Trim != null)
            {
                float x = box.MidX, y = box.Top - inset / 2, d = Math.Max(1, inset * .26f);
                bezel.Style = SKPaintStyle.Fill;
                bezel.Color = new SKColor(36, 38, 43); canvas.DrawCircle(x, y, d * .68f, bezel);
                bezel.Color = new SKColor(10, 13, 20); canvas.DrawCircle(x, y, d * .5f, bezel);
                bezel.Color = new SKColor(255, 255, 255, 71); canvas.DrawCircle(x - d * .08f, y - d * .16f, d * .14f, bezel);
            }
        }
        else if (window)
        {
            if (style.Shape.Trim != null)
            {
                using var body = new SKPaint { Color = mockup.EndsWith("Dark", StringComparison.Ordinal)
                    ? new SKColor(30, 30, 33) : new SKColor(238, 238, 240), IsAntialias = true };
                ContinuousCorners.Draw(canvas, frameBox, outer, body);
            }
            WindowDecoration(canvas, frameBox, outer, titleBarH, mockup, style.Title);
        }
    }

    // Only cache the background, never foreground content or project timing.
    // The immutable wallpaper reference is replaced if its timestamp changes.
    readonly record struct BackdropKey(int Width, int Height, string Color, string? Material,
        double Scale, double Opacity, double Blur, SKBitmap? Wallpaper, Chrome? Frame, SKFilterQuality Filter);

    // Keep one private, already rendered background and screen. Never bake
    // cursor, camera, subtitles or layers into it. The reader only repeats a
    // version after comparing every byte of the two decoded frames.
    readonly record struct BaseKey(BackdropKey Backdrop, SKRect Source, long Version, ColorGrade? Grade);
    BaseKey? previousBase, savedBase;
    SKBitmap? stationaryScreen;
    int unchanged;
    internal int BaseReuses { get; private set; }
    internal int BaseCopies { get; private set; }

    bool TryRestoreBase(SKCanvas canvas, BaseKey? key, out bool store)
    {
        store = false;
        if (!key.HasValue || previousBase != key)
        {
            previousBase = key;
            unchanged = 0;
            return false;
        }
        if (savedBase == key && stationaryScreen != null)
        {
            canvas.DrawBitmap(stationaryScreen, 0, 0);
            ++BaseReuses;
            return true;
        }
        // Each pair of frames in a 30-to-60 export can be the same. Avoid
        // writing a new full-size bitmap for every such short pair.
        store = ++unchanged >= 2;
        return false;
    }

    void SaveBase(SKCanvas canvas, SKBitmap output)
    {
        savedBase = null;
        canvas.Flush();
        if (stationaryScreen?.Width != output.Width || stationaryScreen.Height != output.Height)
        {
            stationaryScreen?.Dispose();
            stationaryScreen = new SKBitmap(output.Info);
        }
        using var target = stationaryScreen.PeekPixels() ?? throw new OutOfMemoryException();
        output.GetPixelSpan().CopyTo(target.GetPixelSpan<byte>());
        stationaryScreen.NotifyPixelsChanged();
        GC.KeepAlive(output);
        savedBase = previousBase;
        ++BaseCopies;
    }

    static readonly LinkedList<(BackdropKey Key, SKBitmap Image)> backdrops = new();
    static long backdropBytes;
    SKBitmap? fluid;
    BackdropKey lastBackdrop;
    SKBitmap? activeBackdrop;

    static void ClearBackdrops()
    {
        foreach (var entry in backdrops) entry.Image.Dispose();
        backdrops.Clear();
        backdropBytes = 0;
    }

    static SKBitmap? FindBackdrop(BackdropKey key)
    {
        lock (assetGate)
        {
            for (var node = backdrops.First; node != null; node = node.Next)
            {
                if (node.Value.Key != key) continue;
                backdrops.Remove(node);
                backdrops.AddFirst(node);
                return node.Value.Image.SharePixels();
            }
        }
        return null;
    }

    static void AddBackdrop(BackdropKey key, SKBitmap bitmap)
    {
        lock (assetGate)
        {
            backdrops.AddFirst((key, bitmap.SharePixels()));
            backdropBytes += bitmap.ByteCount;
            while (backdrops.Count > 5 || backdropBytes > 80 * 1024 * 1024)
            {
                var old = backdrops.Last!.Value.Image;
                backdropBytes -= old.ByteCount;
                backdrops.RemoveLast();
                old.Dispose();
            }
        }
    }

    void Backdrop(SKCanvas canvas, Scene scene, int w, int h, SKBitmap? image, bool movie, double time, Chrome? frame)
    {
        float sigma = (float)Math.Clamp(scene.BackgroundBlur, 0, 1) * Math.Min(w, h) * .05f;
        if (image != null && sigma <= .01f && !frame.HasValue)
        {
            if (!movie) canvas.DrawBitmap(image, 0, 0);
            else canvas.DrawBitmap(image, Cover(SKRect.Create(w, h), image.Width, image.Height, 1, .5, .5), paint);
            return;
        }
        if (image == null && Materials.IsFluid(scene.Material))
        {
            // Wide soft gradients have no fine geometry. Evaluate the moving
            // light field on a small grid, upsample once, then draw sharp
            // screen, pointer, text and camera at the real output resolution.
            float k = Math.Min(1, 240f / Math.Min(w, h));
            int fw = Math.Max(1, (int)Math.Ceiling(w * k)), fh = Math.Max(1, (int)Math.Ceiling(h * k));
            if (fluid == null || fluid.Width != fw || fluid.Height != fh)
            {
                fluid?.Dispose();
                fluid = new SKBitmap(fw, fh, SKColorType.Bgra8888, SKAlphaType.Opaque);
            }
            using (var light = new SKCanvas(fluid)) Materials.Draw(light, fw, fh, scene, time);
            fluid.NotifyPixelsChanged();
            using var bilinear = new SKPaint { FilterQuality = SKFilterQuality.Low };
            canvas.DrawBitmap(fluid, SKRect.Create(w, h), bilinear);
            return;
        }
        if (image == null && scene.Material is "cyberDriftGrid" or "starfieldDots")
        {
            Materials.Draw(canvas, w, h, scene, time);
            return;
        }

        void Rasterize(SKCanvas target)
        {
            if (image != null)
            {
                if (sigma <= .01f) { target.DrawBitmap(image, 0, 0); return; }
                using var blur = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
                using var brush = new SKPaint { ImageFilter = blur, FilterQuality = paint.FilterQuality };
                target.DrawBitmap(image, Cover(SKRect.Create(w, h), image.Width, image.Height, 1, .5, .5), brush);
                return;
            }
            var bg = ParseColor(scene.Background, new SKColor(23, 54, 87));
            target.Clear(bg);
            if (scene.Material != null) Materials.Draw(target, w, h, scene, time);
            else
            {
                using var shader = SKShader.CreateLinearGradient(new(0, 0), new(w, h), [bg.WithAlpha(0), new SKColor(0, 0, 0, 100)], null, SKShaderTileMode.Clamp);
                using var gradient = new SKPaint { Shader = shader };
                target.DrawRect(0, 0, w, h, gradient);
            }
        }
        if (movie || (long)w * h * 4 > 40 * 1024 * 1024) { Rasterize(canvas); return; }
        var key = new BackdropKey(w, h, scene.Background, scene.Material, scene.MaterialScale,
            scene.MaterialOpacity, scene.BackgroundBlur, image, frame,
            image != null && sigma > .01f ? paint.FilterQuality : SKFilterQuality.None);
        // A playback or export owns one immutable view. Avoid taking the
        // shared cache lock, moving an LRU node and allocating a Skia handle
        // on every frame of an unchanged scene. The shared cache can evict
        // its own reference while this draw is still in flight.
        if (activeBackdrop != null && lastBackdrop == key)
        {
            canvas.DrawBitmap(activeBackdrop, 0, 0);
            return;
        }
        activeBackdrop?.Dispose();
        activeBackdrop = null;
        lastBackdrop = key;
        activeBackdrop = FindBackdrop(key);
        if (activeBackdrop != null) { canvas.DrawBitmap(activeBackdrop, 0, 0); return; }
        using var result = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(result))
        {
            Rasterize(c);
            if (frame is { } style)
            {
                var projection = style.Shape.Projection;
                if (!projection.IsIdentity) c.Concat(ref projection);
                DrawChrome(c, Math.Min(w, h), style);
            }
        }
        result.SetImmutable();
        AddBackdrop(key, result);
        activeBackdrop = result.SharePixels();
        canvas.DrawBitmap(activeBackdrop, 0, 0);
    }
}
