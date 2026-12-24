// Windows port of DogSC MotionSoundScore.swift, distributed under the MIT license.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using static DogSC.L;

namespace DogSC;

// Parse the declarative score, never evaluate code from the page to obtain
// audio. Only embedded samples are accepted. The HTML file stays unchanged.
internal sealed class MotionScore
{
    internal const int Rate = 24000;
    internal const double DefaultVolume = .65;
    sealed record Voice(double Seconds, double Hertz, double Glide, double Air, double Peak);
    sealed record Sample(short[] Data, int Channels);
    sealed record Cue(int Start, Sample Sample, float Gain);
    readonly List<Cue> cues = [];
    int channels = 1;

    static readonly Lazy<Dictionary<string, Sample>> voices = new(() => new()
    {
        ["air"] = Synthesize(new(.23, 235, 80, 1.1, .145), true),
        ["tap"] = Synthesize(new(.095, 425, 90, .24, .16)),
        ["step"] = Synthesize(new(.105, 550, 65, .12, .14)),
        ["settle"] = Synthesize(new(.18, 220, 155, .16, .175)),
        ["mark"] = Synthesize(new(.20, 590, -34, .06, .15))
    });

    static Sample Synthesize(Voice v, bool air = false)
    {
        var values = new double[(int)(v.Seconds * Rate)];
        double phase = 0, noise = 0, peak = .001;
        uint seed = 1977;
        for (int i = 0; i < values.Length; i++)
        {
            double t = i / (double)Rate, u = t / v.Seconds;
            seed = unchecked(seed * 1664525 + 1013904223);
            noise += .13 * (seed / (double)uint.MaxValue * 2 - 1 - noise);
            phase += Math.Tau * (v.Hertz + v.Glide * Math.Exp(-t / .025)) / Rate;
            double attack = Math.Min(t / (air ? .055 : .006), 1);
            double tail = Math.Min((v.Seconds - t) / .015, 1);
            double envelope = Math.Sin(attack * Math.PI / 2) * tail * Math.Exp(-u * (air ? 2.4 : 5.5));
            double body = Math.Sin(phase) + .21 * Math.Sin(phase * 1.51) + .07 * Math.Sin(phase * 2.03);
            values[i] = envelope * (body * (air ? .14 : .78) + noise * v.Air);
            peak = Math.Max(peak, Math.Abs(values[i]));
        }
        double scale = v.Peak / DefaultVolume * short.MaxValue / peak;
        return new(values.Select(v => (short)Math.Round(v * scale, MidpointRounding.AwayFromZero)).ToArray(), 1);
    }

    internal static string? Script(string html, string id)
    {
        if (!html.Contains(id, StringComparison.OrdinalIgnoreCase)) return null;
        var match = Regex.Match(html, """<script\b[^>]*\bid\s*=\s*["']""" + Regex.Escape(id) + """["'][^>]*>(.*?)</script\s*>""",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return match.Success ? match.Groups[1].Value : null;
    }

    static InvalidDataException Invalid() => new(Text("动效音效格式错误。请检查音效名称、时间、音量和内嵌的 24 kHz 16 位 PCM WAV。",
        "Check the motion cue name, timing, volume and embedded 24 kHz 16-bit PCM WAV."));

    internal static MotionScore? Read(string html)
    {
        if (Script(html, "dogsc-sound") is not string json) return null;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() > 1024) throw Invalid();
        if (doc.RootElement.GetArrayLength() == 0) return null;
        var score = new MotionScore();
        var bank = new Dictionary<string, Sample>(StringComparer.Ordinal);
        using var custom = Script(html, "dogsc-samples") is string entries ? JsonDocument.Parse(entries) : null;
        if (custom != null && custom.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object ||
                !entry.TryGetProperty("type", out var key) || key.ValueKind != JsonValueKind.String || key.GetString() is not { Length: > 0 } type ||
                !entry.TryGetProperty("at", out var stamp) || stamp.ValueKind != JsonValueKind.Number ||
                !stamp.TryGetDouble(out double at) || at is not (>= 0 and <= 3600) ||
                !entry.TryGetProperty("volume", out var gain) || gain.ValueKind != JsonValueKind.Number ||
                !gain.TryGetDouble(out double value) || value is not (>= 0 and <= 1.5)) throw Invalid();
            if (!bank.TryGetValue(type, out var sample))
            {
                if (custom != null && custom.RootElement.TryGetProperty(type, out var wav))
                {
                    if (wav.ValueKind != JsonValueKind.String) throw Invalid();
                    sample = Wave(wav.GetString()!);
                    score.channels = 2;
                }
                else if (!voices.Value.TryGetValue(type, out sample)) throw Invalid();
                bank[type] = sample;
            }
            score.cues.Add(new((int)Math.Round(Rate * at, MidpointRounding.AwayFromZero), sample, (float)value));
        }
        return score;
    }

    static Sample Wave(string uri)
    {
        const string prefix = "data:audio/wav;base64,";
        if (!uri.StartsWith(prefix, StringComparison.Ordinal)) throw Invalid();
        byte[] bytes;
        try { bytes = Convert.FromBase64String(uri[prefix.Length..]); }
        catch (FormatException) { throw Invalid(); }
        var data = bytes.AsSpan();
        if (data.Length < 44 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8,4).SequenceEqual("WAVE"u8)) throw Invalid();
        int channels = 0;
        Span<byte> pcm = default;
        for (int i = 12; i <= data.Length - 8; )
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(data[(i + 4)..]);
            if (length < 0 || length > data.Length - i - 8) throw Invalid();
            var tag = data.Slice(i, 4);
            var body = data.Slice(i + 8, length);
            if (tag.SequenceEqual("fmt "u8))
            {
                if (length < 16 || BinaryPrimitives.ReadInt16LittleEndian(body) != 1 ||
                    BinaryPrimitives.ReadInt32LittleEndian(body[4..]) != Rate || BinaryPrimitives.ReadInt16LittleEndian(body[14..]) != 16)
                    throw Invalid();
                channels = BinaryPrimitives.ReadInt16LittleEndian(body[2..]);
            }
            else if (tag.SequenceEqual("data"u8)) pcm = body;
            i += 8 + length + length % 2;
        }
        if (channels is not (1 or 2) || pcm.IsEmpty || pcm.Length % (2 * channels) != 0) throw Invalid();
        short[] values = new short[pcm.Length / 2];
        for (int i = 0; i < values.Length; i++) values[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * 2)..]);
        return new(values, channels);
    }

    // The source clock is shared with the transparent movie. Trailing cues
    // never extend it. A late event cannot allocate an hour-long PCM buffer.
    internal void Write(string path, int videoFrames, CancellationToken ct)
    {
        int frames = checked(videoFrames * (Rate / 30));
        int bytes = checked(frames * channels * 2);
        using var writer = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
        writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8); writer.Write(16);
        writer.Write((short)1); writer.Write((short)channels); writer.Write(Rate); writer.Write(Rate * 2 * channels);
        writer.Write((short)(2 * channels)); writer.Write((short)16); writer.Write("data"u8); writer.Write(bytes);
        const int blockSize = 4096;
        var mix = new float[blockSize * channels];
        var pcm = new byte[mix.Length * 2];
        for (int begin = 0; begin < frames; begin += blockSize)
        {
            ct.ThrowIfCancellationRequested();
            int end = Math.Min(frames, begin + blockSize);
            Array.Clear(mix);
            foreach (var (start, sample, gain) in cues)
            {
                int last = Math.Min(end, start + sample.Data.Length / sample.Channels);
                for (int i = Math.Max(begin, start); i < last; i++)
                {
                    int dest = (i - begin) * channels;
                    int src = (i - start) * sample.Channels;
                    mix[dest] += sample.Data[src] * gain;
                    if (channels == 2) mix[dest + 1] += sample.Data[src + sample.Channels - 1] * gain;
                }
            }
            int n = (end - begin) * channels;
            for (int i = 0; i < n; i++)
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), (short)Math.Clamp(MathF.Round(mix[i], MidpointRounding.AwayFromZero), short.MinValue, short.MaxValue));
            writer.Write(pcm, 0, n * 2);
        }
    }
}
