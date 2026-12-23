using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static string VerifyRetouch(string? reference)
    {
        using (var stream = typeof(CameraLandmarks).Assembly.GetManifestResourceStream("FoxRec.YuNet"))
            Check(stream != null && Convert.ToHexStringLower(SHA256.HashData(stream)) ==
                "d4914077f9b91524e9c52e34507abe9ea7fe274ad484038af8d16eede887803c", "embedded detector metadata");
        var tracking = new CameraRetouch();
        using var plain = new SKBitmap(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque);
        plain.Erase(SKColors.Gray);
        using var paint = new SKPaint();
        using var surface = new SKBitmap(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(surface))
        {
            var rect = SKRect.Create(320, 180);
            canvas.DrawBitmap(plain, 0, 0);
            tracking.Apply(canvas, plain, rect, rect, paint, 0, 0, Guid.Empty);
            Check(!CameraLandmarks.Loaded, "detector ran while smoothing was disabled");
            Check(CameraLandmarks.Locate(plain).Length == 0, "face on blank image");
            tracking.Apply(canvas, plain, rect, rect, paint, 1, .2, Guid.Empty);
            Check(plain.GetPixelSpan().SequenceEqual(surface.GetPixelSpan()), "changed frame without a face");
        }
        if (reference == null) return "embedded camera model, lazy loading and no-face bypass";
        byte[] data = File.ReadAllBytes(reference);
        Check(Convert.ToHexStringLower(SHA256.HashData(data)) ==
            "88431cd9653ccd539741b555fb0a46b61558b301d4110412b5bc28b5e3ea6cb5", "unexpected QA camera reference");
        using var image = SKBitmap.Decode(data);
        var found = CameraLandmarks.Locate(image);
        Check(found.Length == 1 && found[0].Box.Contains(.43f, .23f), "camera landmarks");
        var face = found[0];
        using var result = new SKBitmap(512, 512, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var stage = new SKCanvas(result);
        var full = SKRect.Create(512, 512);
        stage.DrawBitmap(image, full, paint);
        var source = result.GetPixelSpan().ToArray();
        tracking.Apply(stage, image, full, full, paint, 1, .4, Guid.Empty);
        stage.Flush();
        var pixels = result.GetPixelSpan();
        int difference = 0, outside = 0;
        for (int y = 0; y < 512; ++y)
            for (int x = 0; x < 512; ++x)
            {
                int n = (y * 512 + x) * 4;
                if (pixels.Slice(n, 4).SequenceEqual(source.AsSpan(n, 4))) continue;
                ++difference;
                if (x is < 169 or > 280 || y is < 56 or > 181) ++outside;
            }
        Check(difference > 200 && outside == 0, $"camera retouch extent {difference}, outside {outside}");
        foreach (var feature in new[] { face.EyeA, face.EyeB, face.Nose, face.MouthA, face.MouthB })
        {
            int offset = ((int)(feature.Y * 512) * 512 + (int)(feature.X * 512)) * 4;
            Check(pixels.Slice(offset, 4).SequenceEqual(source.AsSpan(offset, 4)), "protected feature changed");
        }
        stage.DrawBitmap(image, full, paint);
        tracking.Apply(stage, image, full, full, paint, 0, .5, Guid.Empty);
        Check(source.AsSpan().SequenceEqual(result.GetPixelSpan()), "camera smoothing bypass");
        // Reset after a seek even when the replacement uses the same frame size.
        using var empty = new SKBitmap(512, 512, SKColorType.Bgra8888, SKAlphaType.Opaque);
        empty.Erase(SKColors.Gray);
        tracking.Apply(stage, empty, full, full, paint, 1, .23, Guid.Empty);
        Check(source.AsSpan().SequenceEqual(result.GetPixelSpan()), "stale face after seeking");
        return $"camera smoothing changed {difference} pixels in the face, zero outside, protected features and bypass intact";
    }
}
