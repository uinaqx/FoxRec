using System;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void VerifyDelivery(Project source, string dir, CancellationToken ct)
    {
        var p = source.Snapshot();
        p.Split(1.5);
        p.Clips[1] = p.Clips[1] with { Speed = 1.25, Scene = p.Clips[1].Scene with { Padding = .22 } };
        p.Captions = [new(1.2, 1.86, "Range 范围")];
        p.Layers.Add(new() { Start = 1.1, End = 1.85, Kind = "title", Text = "Test", Animated = true });
        string png = Path.Combine(dir, "frame.png"), gif = Path.Combine(dir, "range.gif"), mp4 = Path.Combine(dir, "range.mp4");
        var interval = new ExportInterval(1.36, 1.96);
        Media.SaveFrame(p, png, interval.Start, 360, ct);
        using var expected = Media.RenderStillBitmap(p, interval.Start, 360, ct);
        using var image = SKBitmap.Decode(png);
        Check(image.Width == 640 && image.Height == 360 && expected.GetPixelSpan().SequenceEqual(image.GetPixelSpan()), "PNG at playhead");
        Media.ExportGif(p, gif, interval, 360, 15, ct, _ => { });
        var info = Tools.Probe(gif);
        Check(info is { W: 640, H: 360 } && Math.Abs(info.Seconds - .6) < .08, "animated GIF");
        string? codec = null;
        Media.ExportWithProfile(p, mp4, 360, 30, false, new(false, 1, true), ct, _ => { }, interval, v => codec = v);
        Check(!string.IsNullOrWhiteSpace(codec) && Math.Abs(Tools.Probe(mp4).Seconds - .6) < .06, "ranged MP4");
        var audioOnly = Path.Combine(dir, "range.m4a");
        Media.ExportWithProfile(p, audioOnly, 0, 30, true, ExportProfile.Default, ct, _ => { }, interval);
        byte[] DecodeAudio(string path, string name)
        {
            string raw = Path.Combine(dir, name);
            Tools.Run(["-nostdin", "-v", "error", "-i", path, "-map", "0:a:0", "-ac", "2", "-ar", "48000", "-f", "s16le", raw], ct);
            try { return File.ReadAllBytes(raw); } finally { File.Delete(raw); }
        }
        var mix = DecodeAudio(audioOnly, "audio-only.raw");
        Check(mix.Length >= 48000 * 4 * .59 && mix.AsSpan().SequenceEqual(DecodeAudio(mp4, "in-video.raw")),
            "one-pass stereo mix differs from audio-only output");
        using var video = new Decoder(mp4, 0, 640, 360, 30, ct);
        for (int i = 0; i < 18; ++i)
        {
            Check(video.Next(), "missing selected video frame");
            if (i is not (0 or 5 or 16)) continue;
            using var still = Media.RenderStillBitmap(p, interval.Start + i / 30d, 360, ct);
            long delta = 0;
            for (int y = 0; y < 360; y += 4)
                for (int x = 0; x < 640; x += 4)
                {
                    var a = video.Frame.GetPixel(x, y);
                    var b = still.GetPixel(x, y);
                    delta += Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue);
                }
            Check(delta / (160 * 90 * 3d) < 10, $"ranged video diverges on frame {i}");
        }
        foreach (var region in new[] { new ExportInterval(-.1, .5), new(.8, .8), new(0, p.Length + 1), new(double.NaN, 1) })
        {
            try { region.Validate(p); throw new Exception("invalid export interval"); } catch (ArgumentException) { }
        }
        try { Media.SaveFrame(p, p.Media, 0, 360, ct); throw new Exception("input overwrite"); } catch (IOException) { }
        var before = File.ReadAllBytes(gif);
        // Interrupt both mid-write and at the final frame, then immediately
        // reopen the destination and scan for Windows sharing violations.
        for (int pass = 0; pass < 6; pass++)
        {
            using var cancel = new CancellationTokenSource();
            double threshold = pass % 2 == 0 ? .2 : .9;
            try
            {
                Media.ExportGif(p, gif, interval, 360, 15, cancel.Token, n => { if (n >= threshold) cancel.Cancel(); });
                throw new Exception("GIF cancellation ignored");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            Check(before.SequenceEqual(File.ReadAllBytes(gif)) && !Directory.EnumerateFiles(dir, ".foxrec-*.gif").Any(),
                $"GIF staging cleanup on pass {pass + 1}");
        }
    }

    static void VerifyMicSync(Project original, string folder, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(Path.Combine(folder, "microphone-sync")).FullName;
        File.Copy(original.Media, Path.Combine(dir, "screen.mp4"));
        var p = Project.Create(dir);
        string mic = Path.Combine(dir, "mic.wav");
        // An isolated 100 ms tone begins 100 ms late at the input. In the
        // selected interval it must begin half a second after the cut.
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i", "sine=frequency=900:sample_rate=48000:duration=0.1",
            "-af", "adelay=1100:all=1,apad=whole_dur=3", "-ac", "2", "-c:a", "pcm_s16le", mic], ct);
        p.Clips = [new(0, 3, 1, new Scene())];
        var key = AudioMix.PreviewKey(p);
        p.SetAnchor(Guid.Empty, 1, .1, true);
        p.SetAnchor(Guid.Empty, 2, .1, true);
        p.SetAnchor(Guid.Empty, 3, -.04, true);
        Check(AudioMix.NeedsMix(p) && AudioMix.PreviewKey(p) != key && p.CameraAnchors.Count == 0, "mic cache separation");
        p.Save();
        var restored = Project.Open(p.ProjectFile);
        Check(restored.MicrophoneAnchors.Count == 3 && Math.Abs(restored.MicCorrection(Guid.Empty, .5).Shift - .05) < 1e-6 &&
            Math.Abs(restored.MicCorrection(Guid.Empty, 2.5).Rate - .86) < 1e-6, "microphone curve");
        string output = Path.Combine(dir, "trim.wav");
        AudioMix.Render(restored, output, dir, 1.25, ct, .5);
        using var reader = new BinaryReader(File.OpenRead(output));
        reader.BaseStream.Position = 12;
        while (reader.ReadUInt32() != 0x61746164) { uint n = reader.ReadUInt32(); reader.BaseStream.Position += n + (n & 1); }
        Check(reader.ReadUInt32() == 60000 * 4, "trimmed audio length");
        int first = -1, last = -1;
        for (int i = 0; i < 60000; ++i)
        {
            int level = Math.Abs((int)reader.ReadInt16()); reader.ReadInt16();
            if (level <= 300) continue;
            if (first < 0) first = i;
            last = i;
        }
        Check(Math.Abs(first - 24000) < 240 && Math.Abs(last - 28800) < 240, $"trimmed mic sync {first}–{last}");
    }
}
