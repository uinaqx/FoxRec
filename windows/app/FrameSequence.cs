using System;
using System.Collections.Generic;
using System.Threading;

namespace DogSC;

internal static partial class Media
{
    internal readonly record struct FrameRange(int ClipIndex, int FrameIndex, double Source, int Count);

    // A single output clock covers every cut, including sub-frame clips.
    // Repeatedly rounding each duration adds spurious frames on long projects.
    internal static IEnumerable<FrameRange> Ranges(Project project, double from, int total, int fps)
    {
        double begin = 0;
        int done = 0;
        for (int i = 0; i < project.Clips.Count && done < total; ++i)
        {
            var clip = project.Clips[i];
            double end = begin + clip.Length;
            double boundary = (end - from) * fps;
            int stop = i == project.Clips.Count - 1 ? total : (int)Math.Clamp(Math.Ceiling(boundary - .0000001), 0, total);
            int count = stop - done;
            if (count > 0)
            {
                double at = clip.Start + Math.Max(0, from + done / (double)fps - begin) * clip.Speed;
                yield return new FrameRange(i, done, Math.Min(clip.End, at), count);
                done = stop;
            }
            begin = end;
        }
    }

    // Keep the primary decoder alive across adjacent cuts and short exact
    // gaps. Seek for a speed change, hold, fractional cut or different take.
    internal sealed class FrameSequence : IDisposable
    {
        Decoder? decoder;
        string? file;
        double next, rate;
        internal CameraSequence Camera { get; } = new();

        internal Decoder Get(string path, double at, int w, int h, double fps, int count, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (decoder == null || !string.Equals(file, path, StringComparison.OrdinalIgnoreCase) ||
                decoder.Frame.Width != w || decoder.Frame.Height != h || Math.Abs(rate - fps) > 1e-7 ||
                Math.Abs(at - next) > .000001 && !decoder.CrossGap(at - next, rate))
            {
                CloseScreen();
                decoder = new Decoder(path, at, w, h, fps, ct);
                file = path;
                rate = fps;
            }
            next = at + count / fps;
            return decoder;
        }
        internal void CloseScreen()
        {
            decoder?.Dispose();
            decoder = null;
            file = null;
        }
        public void Dispose()
        {
            CloseScreen();
            Camera.Dispose();
        }
    }
}
