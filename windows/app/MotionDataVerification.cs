using System;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void CheckPresenter(string folder, CancellationToken token)
    {
        var dir = Directory.CreateDirectory(Path.Combine(folder, "camera-slot")).FullName;
        string screen = Path.Combine(dir, "screen.mp4");
        Tools.Run(["-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=black:s=640x360:r=30:d=2", "-c:v", "libx264", screen], token);
        Tools.Run(["-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=magenta:s=320x240:r=30:d=2", "-c:v", "libx264",
            Path.Combine(dir, "camera.mp4")], token);
        var p = Project.Create(dir);
        p.Clips = [new Clip(0, 2, 1, new Scene { ScreenHidden = true, CameraIntro = false, CameraSize = .21, CameraHidden = false })];
        p.Ratio = "16:9";
        using (var batch = new Imports(p, token))
        {
            var graphic = batch.CreateGraphic(MotionTemplate.Design(new Proposal("graphic", 0, 1.1, "Presenter", Style: "presenter"), true));
            Check(graphic is { HasAudio: true, CameraSlot.AboveGraphics: true }, "presenter metadata");
            p.Layers.Add(new Layer { Kind = "html", AssetId = graphic.Id, Start = .4, End = 1.5, Size = 1, Radius = 0,
                BehindCamera = true, AudioRole = "effect", Volume = MotionScore.DefaultVolume });
            p.Save(); batch.Commit();
        }
        p = Project.Open(p.ProjectFile);
        string path = Path.Combine(dir, "presenter.mp4");
        Media.Export(p, path, 360, 30, false, token, _ => { });
        using (var reader = new Decoder(path, .94, 640, 360, 30, token, single: true))
        {
            reader.Next();
            var camera = reader.Frame.GetPixel(472,180);
            var corner = reader.Frame.GetPixel(361,45);
            Check(camera.Red > 225 && camera.Blue > 225 && camera.Green < 40 && corner.Blue < 192, "camera aperture pixel or radius");
        }
        int Level(string movie, string name, double start, double span)
        {
            string raw = Path.Combine(dir, name + ".pcm");
            Tools.Run(["-nostdin", "-v", "error", "-i", movie, "-ss", Tools.N(start), "-t", Tools.N(span),
                "-map", "0:a", "-ac", "1", "-ar", "24000", "-f", "s16le", raw], token);
            var bytes = File.ReadAllBytes(raw);
            Check(bytes.Length > 3500, "missing audio segment");
            int peak = 0;
            for (int j = 0; j + 1 < bytes.Length; j += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(bytes, j)));
            return peak;
        }
        Check(Level(path, "before", .05, .25) < 32 && Level(path, "audible", .45, .33) > 250 &&
            Level(path, "after", 1.55, .25) < 32, "shifted score in delivered AAC");
        var host = p.Layers.Single();
        host.Start = .8; host.End = 1.9;
        string shifted = Path.Combine(dir, "moved.wav");
        AudioMix.Render(p, shifted, dir, p.Length, token);
        Check(Level(shifted, "previous", .45, .28) == 0 && Level(shifted, "new", .88, .25) > 250, "audio did not follow the graphic");
        host.Muted = true;
        string silent = Path.Combine(dir, "muted.wav");
        AudioMix.Render(p, silent, dir, p.Length, token);
        Check(Level(silent, "silent", 0, 1.99) == 0, "muted score audible");
    }

    static void CheckMotionData(Project example, string folder, CancellationToken token)
    {
        static string Script(string id, string value) => $"<script type='application/json' id='{id}'>{value}</script>";
        static string Bank(int channels)
        {
            using var output = new MemoryStream();
            using var file = new BinaryWriter(output);
            file.Write("RIFF"u8); file.Write(50 + 4 * channels); file.Write("WAVE"u8);
            file.Write("JUNK"u8); file.Write(5); file.Write("extra!"u8);
            file.Write("data"u8); file.Write(4 * channels);
            file.Write((short)20000); if (channels == 2) file.Write((short)-16000);
            file.Write((short)1024); if (channels == 2) file.Write((short)-64);
            file.Write("fmt "u8); file.Write(16); file.Write((short)1); file.Write((short)channels);
            file.Write(24000); file.Write(48000 * channels); file.Write((short)(channels * 2)); file.Write((short)16);
            return "data:audio/wav;base64," + Convert.ToBase64String(output.ToArray());
        }
        const string custom = """
            [{"at":0.05,"type":"mono","volume":1.2},{"at":0.05,"type":"mono","volume":1.2},
             {"at":0.1,"type":"stereo","volume":0.5},{"at":3600,"type":"tap","volume":1}]
            """;
        var score = MotionScore.Read(Script("dogsc-sound", custom) + Script("dogsc-samples", "{\"mono\":\"" + Bank(1) + "\",\"stereo\":\"" + Bank(2) + "\"}"));
        string wave = Path.Combine(folder, "score.wav");
        score!.Write(wave, 15, token);
        var raw = File.ReadAllBytes(wave);
        int Read(int index, int channel) => BitConverter.ToInt16(raw, 44 + 4 * index + channel * 2);
        Check(raw.Length == 44 + 48000 && Read(1199, 0) == 0 && Read(1200, 0) == 32767 && Read(1200, 1) == 32767 &&
            Read(2400, 0) == 10000 && Read(2400, 1) == -8000 && Read(2401, 1) == -32, "custom score sampling and saturation");
        foreach (var name in new[] { "tap", "step", "settle", "mark", "air" })
        {
            string path = Path.Combine(folder, name + "-motion.wav");
            MotionScore.Read(Script("dogsc-sound", "[{\"at\":0.03,\"type\":\"" + name + "\",\"volume\":1}]"))!.Write(path, 18, token);
            byte[] bytes = File.ReadAllBytes(path);
            Check(bytes.Length == 28844 && bytes.Skip(44).Take(1440).All(b => b == 0) &&
                bytes.Skip(1500).Take(1200).Any(b => b > 0) && bytes.Skip(15500).All(b => b == 0), "score voice " + name);
        }
        foreach (string data in new[] {
            Script("dogsc-sound", """[{"at":-1,"type":"step","volume":1}]"""),
            Script("dogsc-sound", """[{"at":1,"type":"tap","volume":1.51}]"""),
            Script("dogsc-sound", """[{"at":0,"type":"none","volume":1}]"""),
            Script("dogsc-sound",custom) + Script("dogsc-samples","""{"mono":"https://invalid.example/sound.wav"}"""),
            Script("dogsc-sound",custom) + Script("dogsc-samples","""{"mono":"data:audio/wav;base64,AA=="}""") })
        {
            try { MotionScore.Read(data); throw new Exception("untrusted sound accepted"); }
            catch (InvalidDataException) { }
        }

        var project = example.Snapshot();
        var slot = MotionSlot.Read(MotionTemplate.All(true).Single(c => c.Key == "presenter").Source)!;
        Check(slot is { AboveGraphics: true, Radius: .08 } && !(slot with { X = .91 }).Valid &&
            !(slot with { ContentScale = 10 }).Valid, "slot validation");
        var source = new ProjectAsset(Guid.NewGuid(), "Motion", "motion.html", "html", 3, 1280, 720, true)
            { CameraSlot = slot, Rendered = "render.mov" };
        project.Assets = [source];
        var style = new Scene { CameraZoom = 1.25 };
        project.Clips = [new Clip(0, 5, 1, style)];
        var host = new Layer { Kind = "html", AssetId = source.Id, Start = 1, End = 3, Size = 1, Radius = 0,
            BehindCamera = true, Volume = .65, AudioRole = "effect" };
        project.Layers = [host];
        Check(AudioMix.NeedsMix(project), "motion score missing in mix");
        var key = AudioMix.PreviewKey(project);
        host.Muted = true;
        Check(!AudioMix.NeedsMix(project) && AudioMix.PreviewKey(project) != key, "motion mute invalidation");
        host.Muted = false;
        project.ToggleLayerAudio(host);
        var audio = project.Layers.Single(l => l.Kind == "audio");
        Check(host.Muted && audio.Volume == .65 && project.LayerFile(audio) == project.LayerFile(host), "detach motion score");
        project.ToggleLayerAudio(host);
        Check(!host.Muted && project.Layers.Count == 1, "reattach motion score");
        var native = new CameraLayout(SKRect.Create(100, 110, 180, 180), 90, 1);
        Composer.CameraPose2D Frame(double t) => Composer.CameraFrame(project, t, 1280, 720, native, style);
        var enter = Frame(1.18);
        var settled = Frame(1.7);
        Check(Frame(.95).Box == native.Box && Frame(1).Box == native.Box && enter.Box.Left > 100 && enter.Box.Left < settled.Box.Left &&
            Math.Abs(settled.Box.Left - 716.8) < .1 && Math.Abs(settled.Box.Height - 547.2) < .1 && settled.Zoom == style.CameraZoom &&
            Math.Abs(settled.Radius - 36.864) < .1 && Frame(3).Box == native.Box, "camera aperture geometry and handoff");
        var next = host with { Id = Guid.NewGuid(), Start = 3, End = 4, SlotOverride = slot with { X = .1, ContentScale = 2 } };
        project.Layers.Add(next);
        Check(Math.Abs(Frame(2.99999).Box.Left - Frame(3).Box.Left) < .03 && Frame(3).Zoom == 2, "adjacent slot transition");
        next.IgnoreSlot = true;
        Check(Frame(3.5).Box == native.Box, "disabled camera slot");
    }
}
