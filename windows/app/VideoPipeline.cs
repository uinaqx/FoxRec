using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace DogSC;

internal static partial class Media
{
    // Bound memory independently of clip count. Each surface is written by
    // the compositor, handed to one pipe writer, and recycled only after
    // the last byte is accepted. Never reuse pixels still owned by FFmpeg.
    static void StreamFrames(Project project, Stream input, int width, int height, double start, int count,
        int fps, CancellationToken ct, Action<double> progress)
    {
        using var composer = new Composer(project);
        using var sequence = new FrameSequence();
        int sent = 0;
        void Write(SKBitmap frame)
        {
            input.Write(frame.GetPixelSpan());
            sent++;
            if (sent % 6 == 0 || sent == count) progress(.03 + .95 * sent / count);
        }
        if (count <= 2 || Environment.ProcessorCount <= 4 || (long)width * height > 4096 * 2160)
        {
            foreach (var range in Ranges(project, start, count, fps))
                Frames(project, project.Clips[range.ClipIndex], range.Source, range.Count, width, height,
                    fps, composer, ct, (frame, _) => Write(frame), range.ClipIndex, sequence);
        }
        else
        {
            using var failed = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = failed.Token;
            using var spare = new BlockingCollection<SKBitmap>();
            using var ready = new BlockingCollection<(SKBitmap Image, int Copies)>();
            using var first = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var second = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            spare.Add(first); spare.Add(second);
            var writer = Task.Run(() =>
            {
                try
                {
                    foreach (var (image, copies) in ready.GetConsumingEnumerable(token))
                    {
                        for (int n = 0; n < copies; n++) { token.ThrowIfCancellationRequested(); Write(image); }
                        spare.Add(image);
                    }
                }
                catch { failed.Cancel(); throw; }
            });
            try
            {
                foreach (var range in Ranges(project, start, count, fps))
                {
                    var clip = project.Clips[range.ClipIndex];
                    bool held = clip.Frozen && CanHold(project, clip,
                        composer.ClipStart(range.ClipIndex) + (range.Source - clip.Start) / clip.Speed);
                    Frames(project, clip, range.Source, held ? 1 : range.Count, width, height, fps, composer, token,
                        (image, _) => ready.Add((image, held ? range.Count : 1), token),
                        range.ClipIndex, sequence, () => spare.Take(token));
                }
            }
            finally
            {
                ready.CompleteAdding();
                writer.GetAwaiter().GetResult();
            }
        }
        ct.ThrowIfCancellationRequested();
        if (sent != count) throw new IOException($"Incomplete frame sequence ({sent}/{count})");
    }
}
