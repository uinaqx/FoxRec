using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace DogSC;

internal static partial class Verification
{
    static void CheckSoundScore(Project project, string folder, CancellationToken ct)
    {
        string target = Path.Combine(folder, "stereo-events.wav");
        SoundEvent[] events = [new("tone", .05, .2, 1, 440, -1), new("tone", .3, .2, 1, 880, 1)];
        SoundSynth.Write(target, events, .05, ct);
        byte[] bytes = File.ReadAllBytes(target);
        Check(BitConverter.ToInt16(bytes, 22) == 2 && BitConverter.ToInt32(bytes, 24) == 48000 &&
            bytes.Length == 44 + 26400 * 4, "stereo dimensions");
        int At(int frame, int channel) => BitConverter.ToInt16(bytes, 44 + 4 * frame + 2 * channel);
        for (int channel = 0; channel < 2; channel++)
        {
            int start = channel == 0 ? 2400 : 14400, last = start + 9600 - 1;
            int peak = 0, crossings = 0;
            for (int i = 0; i < 26400; i++)
            {
                int sample = At(i, channel);
                if (i <= start || i >= last)
                {
                    if (sample != 0) throw new Exception("Sound event leaked into gap or opposite channel.");
                    continue;
                }
                if (sample > 0 && At(i - 1, channel) <= 0) crossings++;
                peak = Math.Max(peak, Math.Abs(sample));
            }
            Check(peak > 7500 && Math.Abs(crossings - (channel == 0 ? 88 : 176)) <= 1, "event pitch or gain");
        }
        var all = SoundSynth.Styles.Select(s => new SoundEvent(s.Key, Volume: 1.5)).ToArray();
        Check(all.Length == 17 && all.Distinct().Count() == 17, "sound catalog");
        string first = Path.Combine(folder, "mix-a.wav"), second = Path.Combine(folder, "mix-b.wav");
        SoundSynth.Write(first, all, .05, ct); SoundSynth.Write(second, all, .05, ct);
        bytes = File.ReadAllBytes(first);
        Check(bytes.AsSpan().SequenceEqual(File.ReadAllBytes(second)), "inconsistent generated score");
        Check(Enumerable.Range(0, (bytes.Length - 44) / 4).All(i => At(i, 0) == At(i, 1) && Math.Abs(At(i, 0)) <= 32767),
            "unbalanced centre or overflow");
        static void Reject(params SoundEvent[] list)
        {
            try { SoundSynth.Validate(list, .05); throw new Exception("Invalid sound accepted"); }
            catch (InvalidDataException) { }
        }
        Reject(); Reject(Enumerable.Repeat(new SoundEvent("tone"), 257).ToArray()); Reject(new SoundEvent("unknown"));
        Reject(new SoundEvent("tick", 59.99)); Reject(new SoundEvent("boom", Pitch: 19)); Reject(new SoundEvent("hit", Pan: 1.1));
        Reject(new SoundEvent("tone", Volume: double.NaN)); Reject(new SoundEvent("ding", Duration: double.PositiveInfinity));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        string unwritten = Path.Combine(folder, "cancelled.wav");
        try { SoundSynth.Write(unwritten, all, .05, cancelled.Token); throw new Exception("Cancelled score created"); }
        catch (OperationCanceledException) { }
        Check(!File.Exists(unwritten), "cancelled score residual file");
        string asset;
        using (var batch = new Imports(project.Snapshot(), ct))
        {
            var item = batch.CreateScore(new SoundScore("Stereo", events, true));
            asset = project.Asset(item.File)!;
            Check(File.Exists(asset) && Math.Abs(item.Duration - .55) < 1e-6, "uncommitted generated sound");
        }
        Check(!File.Exists(asset), "preview did not remove temporary media");
    }
}
