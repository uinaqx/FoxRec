using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DogSC;

internal sealed partial class Editor
{
    async Task CheckPreviewAudio(string output, Action<string> log)
    {
        var test = doc!.Snapshot();
        test.Clips = Enumerable.Range(0, 1000).Select(i => new Clip(i * .004, (i + 1) * .004, 1, new Scene { Radius = i / 5000d })).ToList();
        var grouped = AudioMix.Sections(test, 0, 4);
        if (grouped.Count != 1 || grouped[0].Start != 0 || grouped[0].End != 4) throw new Exception("picture-only cuts broke audio");
        test.Clips[500].Scene.MicVolume = .42;
        if (AudioMix.Sections(test, 0, 4).Count != 3) throw new Exception("volume edit lost");
        test.SetAnchor(Guid.Empty, .125, .1, microphone: true);
        if (AudioMix.Sections(test, 0, 4).Count != 4) throw new Exception("mic sync anchor merged");
        test.MicrophoneAnchors = [];
        log("PASS 1000 picture-only cuts coalesced, independent gains and microphone anchors kept");

        var ct = CancellationToken.None;
        string dir = Directory.CreateDirectory(Path.Combine(output, "rolling-audio")).FullName;
        string tone = Path.Combine(dir, "bed.wav");
        await Task.Run(() => Tools.Run(["-v","error","-nostdin","-f","lavfi","-i","sine=frequency=440:sample_rate=48000:duration=45",
            "-ac","2",tone], ct));
        using var batch = new Imports(test, ct);
        var music = batch.ImportAsset(tone);
        test.Layers = [new Layer { Kind = "audio", AssetId = music.Id, Start = 0, End = 45, FadeIn = 20, FadeOut = 18 }];
        test.Clips = [new Clip(0, 120, 1, new Scene { MicMuted = true, SystemMuted = true })];
        test.DuckMusic = true; test.NormalizeVoice = true;
        using var stop = new CancellationTokenSource();
        string temp;
        await using (var audio = new PreviewAudio(test, .5, stop.Token))
        {
            temp = audio.Location;
            await audio.Advance();
            if (audio.End != 12.5) throw new Exception("unbounded first audio mix");
            var boundary = audio.End;
            string one = Path.Combine(temp, "0.wav");
            long len = new FileInfo(one).Length;
            if (Math.Abs((len - 100) / 192000d - 13.1) > .002) throw new Exception("incorrect first mix length");
            var next = PreviewAudio.Range(boundary, test.Length, false);
            static short[] Signal(string file, double t)
            {
                using var s = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new BinaryReader(s);
                s.Position = 12;
                while (s.Position + 8 < s.Length)
                {
                    uint tag = reader.ReadUInt32(), n = reader.ReadUInt32();
                    if (tag == 0x61746164) break;
                    s.Position += n + (n & 1);
                }
                s.Position += 4 * (long)Math.Round(t * 48000);
                return Enumerable.Range(0, 9600).Select(_ => reader.ReadInt16()).ToArray();
            }
            var previous = Signal(one, boundary);
            await audio.Advance();
            var following = Signal(Path.Combine(temp, "1.wav"), next.Local(boundary));
            double delta = previous.Zip(following, (a, b) => Math.Abs(a - b)).Average();
            if (audio.End != 36.5 || previous.Max() < 500 || delta > 6)
                throw new Exception($"audio seam or fade error {previous.Max()} {delta}");
            stop.Cancel();
            log($"PASS 120 s project first preview {len} bytes, independent windows with fades and ducking, seam MAE {delta:0.000}");
        }
        if (Directory.Exists(temp)) throw new Exception("cancelled audio workspace retained");
    }
}
