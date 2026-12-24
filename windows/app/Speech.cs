using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using SherpaOnnx;

namespace DogSC;

// Run model loading and inference in an isolated worker. A missing CPU feature,
// invalid native library or interrupted model load cannot close the editor.
internal static partial class Speech
{
    internal sealed record Segment(double Start, double End, string Text, string English, double[]? TokenTimes = null);
    const int Rate = 16000;
    static bool HasMandarin => File.Exists(Path.Combine("tools", "zh-ctc.int8.onnx")) && File.Exists(Path.Combine("tools", "zh-tokens.txt"));
    static readonly string[] WhisperParts = ["-tokens.txt", "-encoder.int8.onnx", "-decoder.int8.onnx"];
    static string? WhisperModel => new[] { "small", "base", "tiny" }.FirstOrDefault(model =>
        WhisperParts.All(part => File.Exists(Path.Combine("tools", model + part))));
    static OfflineRecognizer Recognizer(string language, string task, int? threads = null)
    {
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = Rate; config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.NumThreads = threads ?? Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        config.ModelConfig.Provider = "cpu";
        if (language == "zh" && task == "transcribe" && HasMandarin)
        {
            config.ModelConfig.ZipformerCtc.Model = Path.Combine("tools", "zh-ctc.int8.onnx");
            config.ModelConfig.Tokens = Path.Combine("tools", "zh-tokens.txt");
            return new OfflineRecognizer(config);
        }
        string model = WhisperModel ?? throw new FileNotFoundException("Missing local Whisper model");
        config.ModelConfig.Whisper.Encoder = Path.Combine("tools", model + "-encoder.int8.onnx");
        config.ModelConfig.Whisper.Decoder = Path.Combine("tools", model + "-decoder.int8.onnx");
        config.ModelConfig.Tokens = Path.Combine("tools", model + "-tokens.txt");
        config.ModelConfig.Whisper.Language = language;
        config.ModelConfig.Whisper.Task = task;
        config.ModelConfig.Whisper.TailPaddings = 800;
        return new OfflineRecognizer(config);
    }
    static (string Text, double[]? Times) Decode(OfflineRecognizer engine, float[] samples, bool timed = false)
    {
        using var stream = engine.CreateStream();
        stream.AcceptWaveform(Rate, samples);
        engine.Decode(stream);
        var result = stream.Result;
        string text = result.Text.Trim();
        return (text, timed ? Subtitles.MandarinTimes(text, result.Tokens, result.Timestamps) : null);
    }

    internal static int Worker(string[] args)
    {
        if (args.Length != 5 || args[3] is not ("speech" or "bilingual" or "pauses") || args[4] is not ("auto" or "zh" or "en")) return 2;
        var input = Path.GetFullPath(args[1]); var output = Path.GetFullPath(args[2]);
        try
        {
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            var config = new VadModelConfig();
            config.SampleRate = Rate; config.NumThreads = 1;
            config.SileroVad.Model = Path.Combine("tools", "silero_vad_v5.onnx");
            config.SileroVad.WindowSize = 512;
            config.SileroVad.Threshold = .44f;
            config.SileroVad.MinSilenceDuration = args[3] == "pauses" ? .24f : args[3] == "bilingual" ? .65f : .38f;
            config.SileroVad.MinSpeechDuration = .18f;
            config.SileroVad.MaxSpeechDuration = args[3] == "pauses" ? 12f : 7.8f;
            if (!File.Exists(config.SileroVad.Model)) throw new FileNotFoundException("Missing local voice activity detector");
            using var vad = new VoiceActivityDetector(config, 40);
            string language = args[4] == "auto" ? "" : args[4];
            using var engine = args[3] == "pauses" ? null : Recognizer(language, "transcribe");
            using var translation = args[3] == "bilingual" && language != "en" ? Recognizer(language, "translate") : null;
            var results = new List<Segment>();
            using var decode = Tools.Start("ffmpeg", ["-nostdin", "-v", "error", "-i", input, "-vn", "-ar", "16000", "-ac", "1", "-f", "f32le", "pipe:1"], output: true);
            var errors = decode.StandardError.ReadToEndAsync();
            try
            {
                var samples = new float[512];
                var bytes = new byte[samples.Length * 4];
                while (true)
                {
                    int n = decode.StandardOutput.BaseStream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                    if (n == 0) vad.Flush();
                    else
                    {
                        Buffer.BlockCopy(bytes, 0, samples, 0, n);
                        if (n < bytes.Length) Array.Clear(samples, n / 4, samples.Length - n / 4);
                        vad.AcceptWaveform(samples);
                    }
                    while (!vad.IsEmpty())
                    {
                        var segment = vad.Front();
                        var data = segment.Samples;
                        double start = segment.Start / (double)Rate;
                        double end = start + data.Length / (double)Rate;
                        vad.Pop();
                        var (text, times) = engine == null ? ("", null) : Decode(engine, data, language == "zh" && HasMandarin);
                        string alt = translation == null ? "" : Decode(translation, data).Text;
                        results.Add(new(start, end, text, alt, times));
                    }
                    if (n == 0) break;
                }
                decode.WaitForExit();
                if (decode.ExitCode != 0) throw new IOException(errors.GetAwaiter().GetResult());
                using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                JsonSerializer.Serialize(file, results);
            }
            finally { Tools.Kill(decode); }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    internal static List<Segment> Analyze(Project p, string mode, string language, CancellationToken ct, Action<PeakIndex?>? peaks = null)
    {
        var work = Directory.CreateTempSubdirectory("FoxRec-speech-");
        try
        {
            var audio = Path.Combine(work.FullName, "voice.wav");
            var json = Path.Combine(work.FullName, "speech.json");
            // Use the selected microphone on segments that have one. Avoid
            // music beds and sound effects when finding speech pauses.
            foreach (var c in p.Clips)
                if (!c.Scene.MicMuted && c.Scene.MicVolume > .001 && File.Exists(p.Track(c, "mic.wav")))
                    c.Scene.SystemMuted = true;
            p.Layers.RemoveAll(l => l.Kind is not ("audio" or "video" or "html") || l.AudioRole != "voice" &&
                !(p.AssetById(l.AssetId) is { RecordingId: Guid id, File: "system.wav" } &&
                    !File.Exists(Path.Combine(p.SourceFolder(id), "mic.wav"))));
            AudioMix.Render(p, audio, work.FullName, p.Length, ct);
            peaks?.Invoke(PeakIndex.Read(audio, ct));
            ct.ThrowIfCancellationRequested();
            var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "FoxRec.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8,
                ArgumentList = { "--speech", audio, json, mode, language }
            };
            using var worker = Process.Start(psi) ?? throw new IOException("Cannot start speech worker");
            using var reg = ct.Register(() => Tools.Kill(worker));
            var errors = worker.StandardError.ReadToEnd();
            worker.WaitForExit(); ct.ThrowIfCancellationRequested();
            if (worker.ExitCode != 0 || !File.Exists(json))
                throw new IOException(L.Text("本地识别失败，请检查模型与运行库。", "Local transcription failed. Check the models and runtime.") +
                    (errors.Length == 0 ? "" : "\n" + errors[^Math.Min(360, errors.Length)..]));
            return JsonSerializer.Deserialize<List<Segment>>(File.ReadAllText(json)) ?? [];
        }
        finally { try { work.Delete(true); } catch (IOException) { } }
    }

    internal static List<Caption> Cues(List<Segment> detected, double length)
    {
        var result = new List<Caption>();
        foreach (var s in detected)
        {
            if (string.IsNullOrWhiteSpace(s.Text) || s.Start >= length) continue;
            double end = Math.Min(s.End, length);
            if (result.Count > 0 && s.Start - result[^1].End is > 0 and < .28)
                result[^1] = result[^1] with { End = s.Start };
            if (end > s.Start) result.AddRange(Subtitles.FromSpeech(s, end));
        }
        return result;
    }
    internal static List<(double Start, double End)> Pauses(IEnumerable<Segment> detected, double length, double threshold)
    {
        var gaps = new List<(double, double)>();
        double head = 0;
        foreach (var s in detected.OrderBy(s => s.Start))
        {
            if (s.Start - head > threshold) gaps.Add((head == 0 ? 0 : head + .18, s.Start - .15));
            head = Math.Max(head, s.End);
        }
        if (head > 0 && length - head > threshold) gaps.Add((head + .2, length));
        return gaps;
    }
}
