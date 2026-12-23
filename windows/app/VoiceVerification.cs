using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace DogSC;

internal static partial class Verification
{
    static string CheckVoiceProcessing(Project source, string folder, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(Path.Combine(folder, "voice-processing")).FullName;
        File.Copy(source.Media, Path.Combine(dir, "screen.mp4"));
        var p = Project.Create(dir);
        var scene = new Scene { MicVolume = 1, SystemVolume = 1 };
        p.Clips = [new Clip(0, 2, 1, scene)];
        const int rate = 48000, count = 2 * rate;
        void Generate(string file, Func<int, double> sample)
        {
            using var writer = new BinaryWriter(File.Create(Path.Combine(dir, file)));
            writer.Write("RIFF"u8); writer.Write(count * 4 + 36); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)2);
            writer.Write(rate); writer.Write(rate * 4); writer.Write((short)4); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(count * 4);
            for (int i = 0; i < count; ++i)
            {
                short v = (short)(32767 * Math.Clamp(sample(i), -1, 1));
                writer.Write(v); writer.Write(v);
            }
        }
        short[] Render(string name)
        {
            string output = Path.Combine(dir, name + ".wav");
            AudioMix.Render(p, output, dir, 2, ct);
            using var reader = new BinaryReader(File.OpenRead(output));
            reader.BaseStream.Position = 12;
            while (reader.ReadUInt32() != 0x61746164) { uint n = reader.ReadUInt32(); reader.BaseStream.Position += n + (n & 1); }
            Check(reader.ReadUInt32() == count * 4, "voice mix changed duration");
            var result = new short[count];
            for (int i = 0; i < count; i++) { result[i] = reader.ReadInt16(); reader.ReadInt16(); }
            return result;
        }
        static double Tone(int i, int hz) => Math.Sin(2 * Math.PI * hz * i / rate);
        static double Ratio(short[] samples, int hz)
        {
            double a = 0, b = 0;
            for (int i = 12000; i < 36000; ++i)
            {
                a += samples[i] * Tone(i, hz);
                b += samples[i] * Math.Cos(2 * Math.PI * hz * i / rate);
            }
            return Math.Sqrt(a * a + b * b) / 12000;
        }
        static double Noise(short[] samples) => Math.Sqrt(samples.Skip(60000).Take(24000).Average(x => (double)x * x));

        Generate("mic.wav", i => i is 300 or 12603 or 95399 ? .76 : 0);
        var key = AudioMix.PreviewKey(p);
        p.Voice = VoiceProcessing.Meeting with { Presence = 0, HighPass = 0, Compression = 1, DeEss = 0 };
        Check(AudioMix.NeedsMix(p) && key != AudioMix.PreviewKey(p), "voice processing cache");
        var impulses = Render("pulses");
        foreach (int index in new[] { 300, 12603, 95399 })
            Check(impulses[index] > 10000 && Math.Abs((int)impulses[index - 1]) < 1000, $"lost or delayed impulse {index}");

        var random = new Random(314);
        Generate("mic.wav", i => i < rate ? .10 * Tone(i, 35) + .08 * Tone(i, 1000) : (random.NextDouble() - .5) * .009);
        p.Voice = VoiceProcessing.Podcast with { Enabled = false };
        Check(!AudioMix.NeedsMix(p), "bypassed processors forced a mix");
        var dry = Render("dry");
        p.Voice = VoiceProcessing.Meeting;
        p.Save();
        Check(Project.Open(p.ProjectFile).Voice == p.Voice && p.Snapshot().Voice == p.Voice, "voice settings round trip");
        var clean = Render("meeting");
        double low = 20 * Math.Log10(Ratio(dry, 35) / Ratio(clean, 35));
        double reduction = 20 * Math.Log10(Noise(dry) / Math.Max(Noise(clean), .001));
        double main = 20 * Math.Log10(Ratio(clean, 1000) / Ratio(dry, 1000));
        Check(low > 12 && reduction > 3 && Math.Abs(main) < 5, $"voice response {low:F2} / {reduction:F2} / {main:F2}");

        Generate("system.wav", i => .15 * Tone(i, 35));
        scene.MicMuted = true;
        p.Voice = null;
        var bed = Render("system-original");
        p.Voice = VoiceProcessing.Speech;
        var unchanged = Render("system-with-voice");
        Check(bed.SequenceEqual(unchanged), "voice effects changed the system track");
        p.Assets.Add(new ProjectAsset(Guid.NewGuid(), "Voice", "mic.wav", "audio", 2, 0, 0, true));
        p.Layers = [new Layer { Start = 0, End = 2, Kind = "audio", AssetId = p.Assets.Last().Id, AudioRole = "voice", Volume = 1 }];
        scene.SystemMuted = true;
        p.Voice = VoiceProcessing.Meeting;
        var speech = Render("narration");
        Check(speech.SequenceEqual(clean), "voice layer and microphone paths differ");
        p.Voice = VoiceProcessing.Podcast; p.DuckMusic = p.NormalizeVoice = true;
        Check(Render("podcast").Max() > 1200, "stacked voice processing");
        return FormattableString.Invariant($"voice impulses aligned to the sample, 35 Hz reduced {low:F1} dB, noise {reduction:F1} dB, 1 kHz change {main:+0.0;-0.0;0} dB, system unchanged");
    }
}
