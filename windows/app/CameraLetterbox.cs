// Adapted from DogSC CameraLetterboxAnalysis (MIT). Store a normalized
// aperture per source. The original camera file always stays untouched.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using SkiaSharp;

namespace DogSC;

public sealed record CameraCrop(double X, double Y, double Width, double Height, bool Enabled = true)
{
    internal bool Valid => X >= 0 && Y >= 0 && Width is >= .01 and <= 1 && Height is >= .01 and <= 1 &&
        X + Width <= 1.000001 && Y + Height <= 1.000001;

    internal SKRect Bounds(int w, int h) => new((float)(X * w), (float)(Y * h),
        (float)(Math.Min(1, X + Width) * w), (float)(Math.Min(1, Y + Height) * h));
}

public sealed partial class Project
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraCrop? CameraContentCrop { get; set; }

    internal CameraCrop? CameraAperture(Clip clip) =>
        clip.SourceId == Guid.Empty ? CameraContentCrop : Source(clip)?.CameraContentCrop;

    internal void SetCameraAperture(Clip clip, CameraCrop? crop)
    {
        if (crop is { Valid: false }) throw new InvalidDataException("Invalid camera aperture");
        if (clip.SourceId == Guid.Empty) CameraContentCrop = crop;
        else
        {
            int index = Sources.FindIndex(s => s.Id == clip.SourceId);
            if (index < 0) throw new InvalidDataException("Missing camera source");
            Sources[index] = Sources[index] with { CameraContentCrop = crop };
        }
    }
}

internal static class CameraLetterbox
{
    // Start with three samples. Ordinary full-frame cameras can skip the
    // remaining seeks. Run this on the recording/import worker, never on paint.
    internal static CameraCrop? Detect(string path, CancellationToken cancel, bool automatic = true)
    {
        cancel.ThrowIfCancellationRequested();
        if (!File.Exists(path)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(automatic ? 3 : 25));
        var token = timeout.Token;
        var candidates = new List<CameraCrop>();
        int sampled = 0;
        try
        {
            var (w, h, duration, _) = Tools.Probe(path, token);
            if (w < 8 || h < 8 || duration <= .2 || !double.IsFinite(duration)) return null;
            double scale = Math.Min(1, Math.Min(360d / w, 640d / h));
            int width = Math.Max(2, (int)Math.Round(w * scale)), height = Math.Max(2, (int)Math.Round(h * scale));
            foreach (int part in new[] { 2, 5, 8, 1, 3, 4, 6, 7, 9 })
            {
                if (sampled == 3 && candidates.Count == 0) break;
                token.ThrowIfCancellationRequested();
                using var frame = new Decoder(path, duration * part / 10d, width, height, 30, token, single: true);
                if (!frame.Next()) continue;
                ++sampled;
                if (Measure(frame.Frame) is { } crop) candidates.Add(crop);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or JsonException or InvalidDataException or
            FormatException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException or TimeoutException)
        {
            // A slow, incomplete or unplugged secondary camera must never
            // make a successfully recorded screen unavailable.
            cancel.ThrowIfCancellationRequested();
            if (!automatic && !timeout.IsCancellationRequested) throw;
        }
        cancel.ThrowIfCancellationRequested();
        return Stable(candidates, sampled);
    }

    internal static CameraCrop? Stable(IReadOnlyList<CameraCrop> candidates, int sampled)
    {
        // A single dark scene cannot change the framing of the entire take.
        static bool Near(CameraCrop a, CameraCrop b) => Math.Abs(a.X - b.X) <= .065 && Math.Abs(a.Y - b.Y) <= .065 &&
            Math.Abs(a.Width - b.Width) <= .065 && Math.Abs(a.Height - b.Height) <= .065;
        CameraCrop[] best = [];
        foreach (var reference in candidates)
        {
            var cluster = candidates.Where(c => c.Valid && Near(c, reference)).ToArray();
            if (cluster.Length > best.Length) best = cluster;
        }
        if (best.Length < 3 || best.Length * 2 <= sampled) return null;
        double Median(Func<CameraCrop, double> field) => best.Select(field).Order().ElementAt(best.Length / 2);
        var crop = new CameraCrop(Median(c => c.X), Median(c => c.Y), Median(c => c.Width), Median(c => c.Height));
        return crop.Valid ? crop : null;
    }

    internal static CameraCrop? Measure(SKBitmap frame)
    {
        int w = frame.Width, h = frame.Height;
        if (w < 8 || h < 8 || frame.ColorType != SKColorType.Bgra8888) return null;
        var pixels = frame.GetPixelSpan();
        var rows = new double[h];
        var columns = new double[w];
        var detail = new double[h];
        for (int y = 0; y < h; ++y)
        {
            double previous = 0;
            for (int x = 0, offset = y * frame.RowBytes; x < w; ++x, offset += 4)
            {
                double luma = .0722 * pixels[offset] + .7152 * pixels[offset + 1] + .2126 * pixels[offset + 2];
                rows[y] += luma;
                columns[x] += luma;
                if (x > 0) detail[y] += Math.Abs(luma - previous);
                previous = luma;
            }
            detail[y] /= w - 1;
        }

        // Omit one mixed sample on padded sides to avoid a dark resampling seam.
        CameraCrop? Region(int l, int t, int r, int b)
        {
            if (r - l < w * .2 || b - t < h * .2 || (w - r + l < w * .03 && h - b + t < h * .03)) return null;
            if (l > 0) ++l;
            if (t > 0) ++t;
            if (r < w) --r;
            if (b < h) --b;
            var crop = new CameraCrop((double)l / w, (double)t / h, (double)(r - l) / w, (double)(b - t) / h);
            return crop.Valid ? crop : null;
        }

        // A portrait container may have grey padding above and below a
        // landscape image. Accept a textured centre band with flat margins.
        if (h > w && DetailBand(detail) is { } band)
            return Region(0, band.Top, w, band.Bottom);
        int top = Array.FindIndex(rows, n => n > 8 * w), left = Array.FindIndex(columns, n => n > 8 * h);
        if (top == -1 && left == -1) return null;
        int bottom = top < 0 ? h : Array.FindLastIndex(rows, n => n > 8 * w) + 1;
        int right = left < 0 ? w : Array.FindLastIndex(columns, n => n > 8 * h) + 1;
        return Region(Math.Max(0, left), Math.Max(0, top), right, bottom);
    }

    static (int Top, int Bottom)? DetailBand(double[] detail)
    {
        int h = detail.Length;
        var smooth = new double[h];
        for (int i = 0; i < h; ++i)
        {
            int a = Math.Max(0, i - 2), b = Math.Min(h - 1, i + 2);
            for (int j = a; j <= b; ++j) smooth[i] += detail[j];
            smooth[i] /= b - a + 1;
        }
        double threshold = Math.Max(2.2, smooth.Order().ElementAt(h / 2) * .45);
        int gap = Math.Max(2, (int)(h * .012)), start = -1, last = -1;
        for (int i = 0; i <= h; ++i)
        {
            if (i < h && smooth[i] >= threshold)
            {
                if (start < 0) start = i;
                last = i;
            }
            if (start < 0 || (i < h && i - last <= gap)) continue;
            // Refine the two edges after smoothing and reject nonuniform
            // margins, e.g. a dim portrait scene with a sharply lit face.
            while (start <= last && detail[start] < threshold) ++start;
            while (last >= start && detail[last] < threshold) --last;
            if (start < h / 2 && last >= h / 2 && last - start + 1 >= h * .2 && last - start + 1 <= h * .8 &&
                detail.Take(start).All(v => v < threshold) && detail.Skip(last + 1).All(v => v < threshold))
                return (start, last + 1);
            start = last = -1;
        }
        return null;
    }
}
