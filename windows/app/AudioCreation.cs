using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using System.Threading;
using SherpaOnnx;
using static DogSC.L;

namespace DogSC;

internal sealed record AudioCreation(string Kind, double Duration, double Pitch = 1, string Words = "", string Voice = "", int Rate = 0, double Pan = 0)
{
    internal const int SampleRate = 48000;
    internal static (string Key, string Label)[] Styles => SoundSynth.Styles;
    internal string Name => Kind == "voice" ? Text("配音", "Narration") : Styles.First(s => s.Key == Kind).Label;
    internal void Validate()
    {
        if (Kind == "voice")
        {
            if (string.IsNullOrWhiteSpace(Words) || Words.Length > 3000 || Voice.Length > 256 || Rate is < -8 or > 8)
                throw new InvalidDataException(Text("请填写 1 到 3000 个字符的旁白。", "Enter 1–3000 characters of narration."));
        }
        else if (!Styles.Any(s => s.Key == Kind) || !double.IsFinite(Duration) || Duration is < .04 or > 8 ||
                 !double.IsFinite(Pitch) || Pitch is < .5 or > 2 || Pan is not (>= -1 and <= 1))
            throw new InvalidDataException("Invalid sound effect");
    }
    // Pure synthesis at 48 kHz. No external clips or network requests.
    internal void Synthesize(string path, CancellationToken ct)
    {
        Validate();
        if (Kind == "voice")
        {
            string input = path + ".json";
            try
            {
                File.WriteAllText(input, JsonSerializer.Serialize(this));
                WorkerProcess("--narrate", input, path, ct);
                return;
            }
            finally { File.Delete(input); }
        }
        var sound = new SoundEvent(Kind, Duration: Duration, Pitch: SoundSynth.Frequency(Kind) * Pitch, Pan: Pan);
        SoundSynth.Write(path, [sound], 0, ct);
    }

    internal sealed record VoiceChoice(string Name, string Locale)
    {
        public override string ToString() => Name + "  ·  " + Locale;
    }

    internal const string LocalVoice = "MeloTTS";
    internal static bool HasLocalVoice => File.Exists(Path.Combine(AppContext.BaseDirectory, "tools", "melo.onnx"));
    static IEnumerable<string> Sentences(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            int count = i - start + 1;
            if (char.IsHighSurrogate(text[i])) continue;
            if (count < 160 && !"。！？!?\n".Contains(text[i]) && (count < 80 || !" ，,.".Contains(text[i]))) continue;
            string line = text[start..(i + 1)].Trim();
            if (line.Any(char.IsLetterOrDigit)) yield return line;
            start = i + 1;
        }
        if (start < text.Length && text[start..].Any(char.IsLetterOrDigit)) yield return text[start..].Trim();
    }
    void Narrate(string output)
    {
        output = Path.GetFullPath(output);
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        var config = new OfflineTtsConfig();
        config.Model.Provider = "cpu";
        config.Model.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        config.Model.Vits.Model = Path.Combine("tools", "melo.onnx");
        config.Model.Vits.Tokens = Path.Combine("tools", "melo-tokens.txt");
        config.Model.Vits.Lexicon = Path.Combine("tools", "melo-lexicon.txt");
        config.RuleFsts = string.Join(",", new[] { "date", "phone", "number", "new_heteronym" }
            .Select(name => Path.Combine("tools", "melo-" + name + ".fst")));
        config.MaxNumSentences = 1;
        using var tts = new OfflineTts(config);
        int sampleRate = tts.SampleRate;
        using var file = new BinaryWriter(new FileStream(output, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None));
        file.Write("RIFF"u8); file.Write(0); file.Write("WAVEfmt "u8);
        file.Write(16); file.Write((short)1); file.Write((short)1);
        file.Write(sampleRate); file.Write(sampleRate * 2); file.Write((short)2); file.Write((short)16);
        file.Write("data"u8); file.Write(0);
        bool first = true;
        float peak = 0;
        foreach (var sentence in Sentences(Words))
        {
            var audio = tts.Generate(sentence, (float)Math.Pow(1.07, Rate), 0);
            try
            {
                if (audio.NumSamples <= 0) continue;
                if (!first) file.Write(new byte[sampleRate / 5]);
                foreach (float value in audio.Samples)
                {
                    peak = Math.Max(peak, Math.Abs(value));
                    file.Write((short)Math.Round(Math.Clamp(value, -1, 1) * 32767));
                }
                first = false;
            }
            finally { audio.Dispose(); }
        }
        if (first) throw new InvalidDataException("No words could be spoken.");
        int size = checked((int)file.BaseStream.Length);
        file.Seek(4, SeekOrigin.Begin); file.Write(size - 8);
        file.Seek(40, SeekOrigin.Begin); file.Write(size - 44);
        // Normalize once over the complete script. Sentence-by-sentence gain
        // changes produce audible jumps, and mono voices lose level in stereo.
        if (peak is > .0001f and < .88f)
        {
            float gain = Math.Min(8, .88f / peak);
            file.Flush();
            byte[] buffer = new byte[65536];
            var stream = file.BaseStream;
            while (stream.Position < size)
            {
                int n = (int)Math.Min(buffer.Length, size - stream.Position);
                stream.ReadExactly(buffer, 0, n);
                var values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, n));
                foreach (ref short sample in values) sample = (short)Math.Clamp(Math.Round(sample * gain), -32767, 32767);
                stream.Seek(-n, SeekOrigin.Current); stream.Write(buffer, 0, n);
            }
        }
    }

    // Voice providers are installed by Windows and can include third-party
    // native COM components. Keep them outside the editor process.
    internal static int Worker(string[] args)
    {
        bool list = args is ["--voices", _];
        if (!list && args is not ["--narrate", _, _]) return 2;
        try
        {
            var spec = list ? null : JsonSerializer.Deserialize<AudioCreation>(File.ReadAllText(args[1]));
            if (!list)
            {
                if (spec?.Kind != "voice") return 2;
                spec.Validate();
                if (spec.Voice == LocalVoice || spec.Voice.Length == 0 && HasLocalVoice)
                {
                    spec.Narrate(args[2]);
                    return 0;
                }
            }
            using var synth = new SpeechSynthesizer();
            var voices = synth.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo).ToList();
            if (list)
            {
                using var output = new FileStream(args[1], FileMode.CreateNew, FileAccess.Write);
                JsonSerializer.Serialize(output, voices.Select(v => new VoiceChoice(v.Name, v.Culture.Name)));
                return 0;
            }
            if (spec == null) return 2;
            string language = spec.Words.Any(c => c is >= '\u3400' and <= '\u9fff') ? "zh" : "en";
            var voice = spec.Voice.Length > 0 ? voices.Find(v => v.Name == spec.Voice) :
                voices.Find(v => v.Culture.TwoLetterISOLanguageName == language) ?? voices.FirstOrDefault();
            if (voice == null) throw new InvalidOperationException("No Windows desktop voice available");
            synth.SelectVoice(voice.Name);
            synth.Rate = spec.Rate;
            using var outputFile = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write, FileShare.None);
            synth.SetOutputToWaveStream(outputFile);
            synth.Speak(spec.Words); // plain text only
            synth.SetOutputToNull();
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
    static void WorkerProcess(string mode, string input, string? output, CancellationToken ct)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "FoxRec.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add(mode); info.ArgumentList.Add(input);
        if (output != null) info.ArgumentList.Add(output);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(output == null ? 12 : 3600));
        using var worker = Process.Start(info) ?? throw new IOException("Voice worker unavailable");
        using var cancel = timeout.Token.Register(() => Tools.Kill(worker));
        string error = worker.StandardError.ReadToEnd();
        worker.WaitForExit(); ct.ThrowIfCancellationRequested();
        if (worker.ExitCode != 0 || timeout.IsCancellationRequested)
            throw new IOException(Text("无法使用 Windows 语音。请检查已安装的桌面语音包。", "Windows speech unavailable. Check installed desktop voices.") +
                (error.Length > 0 ? "\n" + error[..Math.Min(error.Length, 160)] : ""));
    }
    internal static List<VoiceChoice> ListVoices(CancellationToken ct)
    {
        var output = Path.Combine(Path.GetTempPath(), $"FoxRec-voices-{Guid.NewGuid():N}.json");
        try
        {
            WorkerProcess("--voices", output, null, ct);
            return JsonSerializer.Deserialize<List<VoiceChoice>>(File.ReadAllText(output)) ?? [];
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }
}
