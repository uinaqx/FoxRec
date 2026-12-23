using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using SkiaSharp;

namespace DogSC;

// Temporary image coordinates only. The model predicts boxes and five
// landmarks, with no identity, face templates, disk cache or network calls.
internal readonly record struct CameraFace(SKRect Box, SKPoint EyeA, SKPoint EyeB, SKPoint Nose,
    SKPoint MouthA, SKPoint MouthB)
{
    internal float Overlap(CameraFace other)
    {
        var both = SKRect.Intersect(Box, other.Box);
        if (both.IsEmpty) return 0;
        float area = both.Width * both.Height;
        return area / (Box.Width * Box.Height + other.Box.Width * other.Box.Height - area);
    }

    internal CameraFace Stabilize(CameraFace before)
    {
        float amount = Overlap(before) switch { > .94f => .32f, > .77f => .72f, _ => 1 };
        if (amount == 1) return this;
        float Mix(float a, float b) => a + (b - a) * amount;
        SKPoint Blend(SKPoint a, SKPoint b) => new(Mix(a.X, b.X), Mix(a.Y, b.Y));
        return new(new(Mix(before.Box.Left, Box.Left), Mix(before.Box.Top, Box.Top),
            Mix(before.Box.Right, Box.Right), Mix(before.Box.Bottom, Box.Bottom)),
            Blend(before.EyeA, EyeA), Blend(before.EyeB, EyeB), Blend(before.Nose, Nose),
            Blend(before.MouthA, MouthA), Blend(before.MouthB, MouthB));
    }
}

internal sealed class CameraLandmarks
{
    const int Edge = 320;
    const int Plane = Edge * Edge;
    static readonly Lazy<CameraLandmarks> detector = new(() => new());
    internal static bool Loaded => detector.IsValueCreated;
    readonly InferenceSession session;
    readonly float[] planes = GC.AllocateUninitializedArray<float>(Plane * 3, pinned: true);
    readonly object gate = new();
    static readonly int[] strides = [8, 16, 32];
    static readonly string[] outputs = strides.SelectMany(n => new[] { $"cls_{n}", $"obj_{n}", $"bbox_{n}", $"kps_{n}" }).ToArray();

    CameraLandmarks()
    {
        using var stream = typeof(CameraLandmarks).Assembly.GetManifestResourceStream("FoxRec.YuNet")
            ?? throw new InvalidDataException("Missing YuNet model");
        var model = new byte[stream.Length];
        stream.ReadExactly(model);
        using var config = new SessionOptions
        {
            IntraOpNumThreads = 1, InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
        session = new InferenceSession(model, config);
    }

    internal static CameraFace[] Locate(SKBitmap frame)
    {
        var model = detector.Value;
        lock (model.gate)
        {
            try { return model.Run(frame); }
            finally { Array.Clear(model.planes); }
        }
    }

    CameraFace[] Run(SKBitmap frame)
    {
        // YuNet takes unnormalized BGR planes padded on the right/bottom.
        float scale = Edge / (float)Math.Max(frame.Width, frame.Height);
        float width = frame.Width * scale, height = frame.Height * scale;
        using var small = new SKBitmap(Edge, Edge, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(small))
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.Low })
        {
            canvas.Clear(SKColors.Black);
            canvas.DrawBitmap(frame, SKRect.Create(width, height), paint);
        }
        var bytes = small.GetPixelSpan();
        for (int i = 0; i < Plane; ++i)
        {
            planes[i] = bytes[i * 4];
            planes[Plane + i] = bytes[i * 4 + 1];
            planes[Plane * 2 + i] = bytes[i * 4 + 2];
        }
        using var tensor = OrtValue.CreateTensorValueFromMemory(planes, [1, 3, Edge, Edge]);
        using var options = new RunOptions();
        using var results = session.Run(options, new Dictionary<string, OrtValue> { ["input"] = tensor }, outputs);
        var values = results.ToArray();
        var hits = new List<(float Score, CameraFace Face)>();
        for (int n = 0; n < strides.Length; ++n)
        {
            int stride = strides[n];
            var classes = values[n * 4].GetTensorDataAsSpan<float>();
            var objects = values[n * 4 + 1].GetTensorDataAsSpan<float>();
            var boxes = values[n * 4 + 2].GetTensorDataAsSpan<float>();
            var points = values[n * 4 + 3].GetTensorDataAsSpan<float>();
            for (int i = 0; i < classes.Length; ++i)
            {
                // YuNet confidence is the geometric mean of the two heads.
                float score = classes[i] * objects[i];
                if (!(score >= .8f * .8f)) continue;
                int x = i % (Edge / stride), y = i / (Edge / stride);
                float cx = (x + boxes[i * 4]) * stride / width, cy = (y + boxes[i * 4 + 1]) * stride / height;
                float w = MathF.Exp(boxes[i * 4 + 2]) * stride / width, h = MathF.Exp(boxes[i * 4 + 3]) * stride / height;
                if (!(cx is > 0 and < 1 && cy is > 0 and < 1 && w is > .025f and < 2 && h is > .025f and < 2)) continue;
                var box = SKRect.Create(cx - w / 2, cy - h / 2, w, h);
                SKPoint Point(ReadOnlySpan<float> data, int j) =>
                    new((x + data[j]) * stride / width, (y + data[j + 1]) * stride / height);
                var key = points.Slice(i * 10, 10);
                hits.Add((score, new(box, Point(key, 0), Point(key, 2), Point(key, 4), Point(key, 6), Point(key, 8))));
            }
        }

        var faces = new List<CameraFace>(4);
        foreach (var hit in hits.OrderByDescending(h => h.Score))
        {
            if (faces.All(other => hit.Face.Overlap(other) < .3f)) faces.Add(hit.Face);
            if (faces.Count == 8) break;
        }
        return faces.ToArray();
    }
}
