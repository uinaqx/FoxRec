using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace DogSC;

internal static partial class Verification
{
    static string CheckPeaks(string folder, CancellationToken ct)
    {
        const int rate = 48000, frames = 90 * rate + 11;
        var dir = Directory.CreateDirectory(Path.Combine(folder, "filmstrip")).FullName;
        string path = Path.Combine(dir, "system.wav");
        using (var file = File.Create(path))
        using (var w = new BinaryWriter(file))
        {
            w.Write("RF64"u8); w.Write(uint.MaxValue); w.Write("WAVEds64"u8); w.Write(28);
            w.Write(72L + frames * 4); w.Write(frames * 4L); w.Write((long)frames); w.Write(0);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate);
            w.Write(rate * 4); w.Write((short)4); w.Write((short)16);
            w.Write("data"u8); w.Write(uint.MaxValue);
            file.SetLength(80L + frames * 4);
            // Single-sample peaks on both channels, including on a read boundary
            // and after the last complete bin. A 4 ms sparse probe misses these.
            file.Position = 80 + 45591 * 4 + 2; w.Write(short.MinValue);
            file.Position = 80 + 65536 * 4; w.Write((short)16384);
            file.Position = 80 + 71 * rate * 4 + 1616; w.Write((short)24000);
            file.Position = 80 + (frames - 1) * 4; w.Write(short.MaxValue);
        }
        var watch = Stopwatch.StartNew();
        var peaks = PeakIndex.Read(path, ct) ?? throw new Exception("missing PCM peaks");
        double ms = watch.Elapsed.TotalMilliseconds;
        Check(peaks.Bins == 9001 && peaks.Bytes < 18100 && peaks.Peak(.94, .95) > .99 &&
            peaks.Peak(1.36,1.37) is > .48f and < .52f && peaks.Peak(2, 70) == 0 &&
            peaks.Peak(70, 85) is > .72f and < .75f && peaks.Peak(90, 100) > .99 &&
            peaks.Peak(-5,-1) == 0 && peaks.Peak(0,90) > .99, "transient lost in peak pyramid");
        var coarse = PeakIndex.Read(path, ct, 80)!;
        Check(coarse.Bins <= 80 && coarse.Peak(0,90) > .99 && coarse.Peak(70, 88) > .72f, "peak budget");
        using (var abort = new CancellationTokenSource())
        {
            abort.Cancel();
            try { PeakIndex.Read(path, abort.Token); throw new Exception("peak cancellation"); }
            catch (OperationCanceledException) { }
        }
        Tools.Run(["-v","error","-nostdin","-f","lavfi","-i","testsrc2=size=80x48:rate=1:duration=90",
            "-an","-c:v","libx264","-g","1", Path.Combine(dir, "screen.mp4")], ct);
        var project = Project.Create(dir);
        using var cache = new ProjectMediaCache(dir);
        cache.EnsureAudio(project, ct);
        var clip = project.Clips.Single();
        Check(cache.HasSound(clip) && !cache.HasSound(clip with { FreezeFrame = 0 }) &&
            !cache.HasSound(clip with { Scene = clip.Scene with { SystemMuted = true } }), "silent waveform state");
        var first = -1;
        cache.EnsureFrames(project, ct, 1024 * 1024, () =>
        {
            first = cache.Revision;
            using var partial = cache.CopyNearestFrame(0);
            Check(!cache.Ready && cache.PreviewReady && partial != null, "progressive strip preview");
        });
        Check(first > 0 && cache.Ready && cache.HasFrames && cache.Revision > first, "complete strip did not replace preview");
        Check(PeakIndex.Gain([0, 5, 7]) == 1 && PeakIndex.Gain([8, 8, 8, 255]) == 12 &&
            Math.Abs(PeakIndex.Gain([32, 76, 128, 255]) - .9 * 255 / 128) < 1e-6, "waveform display gain");
        byte[] Paint(Clip item, bool full, int offset = 0, int width = 1800, bool dark = false, StripSound[]? audio = null)
        {
            using var bitmap = new SkiaSharp.SKBitmap(width, 44, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
            cache.RenderStripInto(bitmap, item, full, width, 44, offset, 1800, project, dark, 0, audio);
            return bitmap.Bytes;
        }
        static byte Ink(byte[] pixels, int x, int y) => pixels[(y * 1800 + x) * 4];
        var compact = Paint(clip, false);
        var full = Paint(clip, true);
        var unlit = Paint(clip, true, dark: true);
        Check(Ink(compact, 19, 38) < Ink(compact, 140, 38) && Ink(compact, 19, 33) == Ink(compact, 140, 33),
            "compact waveform escaped the lower 26% band");
        Check(Ink(full, 19, 20) < Ink(full, 140, 20) && Ink(unlit, 19, 20) > Ink(unlit, 140, 20) &&
            Ink(full, 140, 21) == Ink(full, 140, 2), "theme or silence line in waveform");
        var scrolled = Paint(clip, true, 17, 150);
        for (int y = 0; y < 44; ++y)
            Check(scrolled.AsSpan(y * 600, 600).SequenceEqual(full.AsSpan((1800 * y + 17) * 4, 600)),
                "waveform changed at viewport seam");
        var mute = clip with { Scene = clip.Scene with { SystemMuted = true } };
        var silent = Paint(mute, true);
        var part = new Layer { Kind = "audio", Offset = .5, Start = .5, End = 1, Speed = 2, Volume = .8 };
        var sound = new StripSound(part, peaks);
        Check(sound.Level(.71, .73) is > .79 and < .81 && sound.Level(.5, .51) == 0 &&
            new StripSound(part with { Muted = true }, peaks).Level(.71, .73) == 0 &&
            new StripSound(part with { FadeIn = .5 }, peaks).Level(.71, .73) is > .3 and < .4 &&
            new StripSound(part with { FadeOut = .5 }, peaks).Level(.71, .73) is > .4 and < .5,
            "companion timing, mute, fades or gain");
        var mixed = Paint(mute, true, audio: [sound]);
        Check(Ink(silent, 19, 21) == Ink(silent, 140, 21) && Ink(mixed, 15, 21) < Ink(silent, 15, 21),
            "assigned audio missing over a muted main track");
        return FormattableString.Invariant($"90 s RF64 peak index {peaks.Bytes} bytes, {ms:F1} ms, single-sample transients, mute, hold, bounds and progressive thumbnails");
    }
}
