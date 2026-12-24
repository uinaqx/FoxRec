// Adapted from DogSC/Sources/DogSCApp/Agent/SoundSynth.swift (MIT).
// Keep an uncompressed intermediate for sample-accurate reuse in the editor.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed record SoundEvent(string Type, double At = 0, double? Duration = null, double Volume = .8,
    double? Pitch = null, double Pan = 0)
{
    internal double Length => Duration ?? SoundSynth.Duration(Type);
}

internal sealed record SoundScore(string Name, SoundEvent[] Events, bool Place)
{
    internal double Duration => Events.Max(e => e.At + e.Length) + .05;
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 80 || Name.Any(char.IsControl) ||
            Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Use a sound name without a path.");
        SoundSynth.Validate(Events, .05);
    }
}

internal static class SoundSynth
{
    const int Rate = AudioCreation.SampleRate;
    internal static (string Key, string Label)[] Styles => [
        ("click", Text("轻触", "Click")), ("tick", Text("滴答", "Tick")), ("pop", Text("气泡", "Pop")), ("ding", Text("叮咚", "Ding")),
        ("whoosh", Text("掠过", "Whoosh")), ("swoosh_down", Text("下扫", "Sweep down")), ("riser", Text("蓄势", "Riser")),
        ("hit", Text("撞击", "Hit")), ("boom", Text("低鼓", "Boom")), ("glitch", Text("故障", "Glitch")),
        ("chime", Text("和弦", "Chime")), ("shimmer", Text("闪耀", "Shimmer")), ("tone", Text("纯音", "Tone")),
        ("typing", Text("键盘", "Typing")), ("shutter", Text("快门", "Shutter")), ("rise", Text("上升", "Rise")), ("bell", Text("清铃", "Bell"))
    ];
    internal static double Duration(string type) => type switch
    {
        "whoosh" or "swoosh_down" => .6, "riser" => 1.5, "boom" => 1.6, "click" or "tick" => .05, "pop" => .12,
        "ding" => 1.2, "chime" => 1.8, "shimmer" => 1.4, "glitch" => .3, _ => .5
    };
    internal static double Frequency(string type) => type switch
    {
        "riser" => 180, "hit" => 90, "boom" => 55, "click" => 2200, "tick" => 3500, "pop" => 500,
        "shimmer" => 1320, "chime" => 660, "rise" => 190, "bell" => 1174.66, "typing" => 730,
        "shutter" => 470, "whoosh" or "swoosh_down" => 300, _ => 880
    };

    internal static void Validate(SoundEvent[] events, double tail)
    {
        if (events.Length is < 1 or > 256 || tail is not (>= 0 and <= .05)) throw new InvalidDataException("Expected 1 to 256 sound events.");
        var keys = Styles.Select(s => s.Key).ToHashSet();
        foreach (var e in events)
            if (!keys.Contains(e.Type) || e.At is not (>= 0 and < 60) || e.Length is not (>= .01 and <= 60)
                || e.At + e.Length + tail > 60 || e.Volume is not (>= 0 and <= 1.5) || e.Pan is not (>= -1 and <= 1)
                || e.Pitch is double pitch && pitch is not (>= 20 and <= 20000))
                throw new InvalidDataException("Check sound preset, duration, gain, panning and pitch. Maximum total duration is 60 seconds.");
    }

    internal static void Write(string path, SoundEvent[] events, double tail, CancellationToken ct)
    {
        Validate(events, tail);
        ct.ThrowIfCancellationRequested();
        int frames = (int)Math.Round((events.Max(e => e.At + e.Length) + tail) * Rate);
        float[] mix = new float[2 * frames], mono = new float[(int)Math.Ceiling(events.Max(e => e.Length) * Rate)];
        for (int i = 0; i < events.Length; i++)
        {
            SoundEvent e = events[i];
            ct.ThrowIfCancellationRequested();
            if (e.Volume == 0) continue;
            int start = (int)Math.Round(e.At * Rate), n = Math.Min(frames - start, (int)Math.Round(e.Length * Rate));
            mono.AsSpan(0, n).Clear();
            Voice(mono, n, e, i, ct);
            double angle = (e.Pan + 1) * Math.PI / 4;
            float left = (float)(Math.Cos(angle) * e.Volume), right = (float)(Math.Sin(angle) * e.Volume);
            int fade = Math.Min(144, n / 2);
            for (int j = 0; j < n; ++j)
            {
                float sample = mono[j] * (Math.Min(Math.Min(j, n - 1 - j), fade) / (float)fade);
                mix[2 * (j + start)] += sample * left;
                mix[2 * (j + start) + 1] += sample * right;
            }
        }
        using var file = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
        file.Write("RIFF"u8); file.Write(36 + frames * 4); file.Write("WAVEfmt "u8);
        file.Write(16); file.Write((short)1); file.Write((short)2);
        file.Write(Rate); file.Write(Rate * 4); file.Write((short)4); file.Write((short)16);
        file.Write("data"u8); file.Write(frames * 4);
        for (int i = 0; i < mix.Length; ++i)
        {
            if ((i & 8191) == 0) ct.ThrowIfCancellationRequested();
            file.Write((short)Math.Round(32767 * Math.Tanh(mix[i] * .9)));
        }
    }

    static void Voice(float[] mono, int n, SoundEvent e, int index, CancellationToken ct)
    {
        double hz = e.Pitch ?? Frequency(e.Type), ratio = hz / Frequency(e.Type);
        if (e.Type is "ding" or "chime" or "shimmer" or "tone")
        {
            Bell(mono, n, e, hz, ct);
            return;
        }
        var rng = new Random(unchecked((int)0xD065C001) ^ (index + 1) ^ (int)(1000 * e.At));
        double phase = 0, low = 0, band = 0, hold = 0;
        double Step(double frequency) => Math.Tau * Math.Min(22000, frequency) / Rate;
        for (int i = 0; i < n; ++i)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            double t = i / (double)Rate, x = i / (double)(n - 1);
            double noise = rng.NextDouble() * 2 - 1, value;
            double Tap(double age, double freq) => age < 0 ? 0 : Math.Exp(-age * 145) *
                (.55 * noise + .65 * Math.Sin(Math.Tau * ratio * freq * age));
            switch (e.Type)
            {
                case "whoosh":
                case "swoosh_down":
                    bool up = e.Type == "whoosh";
                    double centre = ratio * (up ? 300 + 4200 * x * x : 4500 - 4100 * x);
                    double f = 2 * Math.Sin(Math.PI * Math.Min(centre, 12000) / Rate);
                    low += f * band;
                    band += f * (noise - low - .5 * band);
                    value = band * Math.Sin(Math.PI * Math.Pow(x, up ? .7 : .4)) * .9;
                    break;
                case "riser":
                    phase += Step(hz * Math.Pow(2, 2.5 * x));
                    value = (.5 * Math.Sin(phase) + .2 * Math.Sin(phase * 1.5)) * x * x * .6 + .25 * noise * x * x * x;
                    break;
                case "hit":
                case "boom":
                    phase += Step(hz * (1 + 2.5 * Math.Exp(-t * 30)));
                    value = Math.Sin(phase) * Math.Exp(-t * (e.Type == "boom" ? 2.2 : 7)) + .5 * noise * Math.Exp(-t * 60);
                    break;
                case "click":
                case "tick":
                    value = .8 * Math.Sin(Math.Tau * hz * t) * Math.Exp(-t * 180) + .3 * noise * Math.Exp(-t * 400);
                    break;
                case "pop":
                    phase += Step(hz * (1 + 1.8 * Math.Exp(-t * 60)));
                    value = Math.Sin(phase) * Math.Exp(-t * 35);
                    break;
                case "glitch":
                    if (i % Math.Clamp((int)(Rate / (900 * ratio)), 1, Rate) == 0) hold = noise;
                    value = hold * (i / 1440 % 2 == 0 ? 1 : .15) * (1 - x) * .6;
                    break;
                // Original Windows presets remain available alongside the DogSC voices.
                case "typing": value = Tap(t % .093, 730 + 100 * ((int)(t / .093) % 3)) + .5 * Tap(t % .093 - .041, 1300); break;
                case "shutter": value = Tap(t, 470) + .85 * Tap(t - .04, 260) + .9 * Tap(t - .12, 940) + .45 * Tap(t - .15, 550); break;
                case "rise": value = (.75 * Math.Sin(Math.Tau * hz * (t + 410.0 / 190 * x * t)) + noise * .18) * Math.Sin(Math.PI * x); break;
                case "bell": value = .85 * Math.Exp(-t * 5.5) * (1 - Math.Exp(-t * 550)) *
                        (Math.Sin(Math.Tau * hz * t) + .35 * Math.Sin(Math.Tau * hz * 1.5 * t)); break;
                default: throw new InvalidDataException("Unknown sound preset.");
            }
            mono[i] = (float)value;
        }
    }

    // A damped oscillator per partial avoids a separate exp and sin for every sample.
    static void Bell(float[] mono, int n, SoundEvent e, double hz, CancellationToken ct)
    {
        ReadOnlySpan<double> notes = e.Type switch
        {
            "chime" => [1, 1.25, 1.5], "shimmer" => [1, 1.5, 2, 2.5, 3], _ => [1]
        };
        ReadOnlySpan<double> harmonics = [1, 2.76, 5.4, 8.93], amplitudes = [1, .45, .25, .12], decays = [3, 5, 8, 12];
        for (int k = 0; k < notes.Length; k++)
        {
            int first = k * (e.Type == "shimmer" ? 3360 : 5760);
            for (int h = 0; h < (e.Type == "tone" ? 1 : harmonics.Length); h++)
            {
                double freq = hz * notes[k] * harmonics[h];
                if (freq >= Rate / 2) continue;
                double decay = Math.Exp(-decays[h] * 1.5 / Math.Max(e.Length, .2) / Rate);
                double phase = Math.Tau * freq / Rate, factor = 2 * decay * Math.Cos(phase);
                double a = -Math.Sin(phase) * amplitudes[h] * .35 / (Math.Sqrt(notes.Length) * decay), b = 0;
                for (int i = first; i < n; ++i)
                {
                    if ((i & 8191) == 0) ct.ThrowIfCancellationRequested();
                    mono[i] += (float)(b * Math.Min(1, (i - first) / 192.0));
                    (a, b) = (b, factor * b - decay * decay * a);
                }
            }
        }
    }
}
