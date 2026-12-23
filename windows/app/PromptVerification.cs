using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DogSC;

internal static partial class Verification
{
    static void VerifyPromptScript()
    {
        const string manuscript = "  开始录制。\r\n欢迎使用录屏软件！\n预览完成。请检查字幕内容。\n最后导出。";
        int start = manuscript.IndexOf("欢迎", StringComparison.Ordinal);
        var script = new PromptScript(manuscript, 17, start);
        Check(script.Language == "zh" && script.Position == 1 && script.Offset == start &&
            script.Lines.Count == 5, "reading from the manuscript caret");
        script.Hear("欢迎使用录屏", true);
        Check(script.Position == 1, "unfinished line advanced");
        script.Hear("欢迎使用录频软件", false);
        Check(script.Position == 2, "near match failed to advance");
        script.Hear("欢迎使用录频软件", false);
        Check(script.Position == 2, "duplicate partial advanced");
        script.Hear("另外这是一段临时添加的与提词器完全无关的话题", true);
        Check(script.OffScript && script.Position == 2, "off-script warning");
        script.Hear("请检查字幕内容", true);
        Check(!script.OffScript && script.Position == 4, "nearby skipped line");
        script.Hear("请检查字幕", true);
        Check(script.Position == 3, "retake of previous cue");
        script.Seek(0);
        script.Hear("开始录制", true);
        Check(script.Position == 1, "retake from the beginning");
        var accents = new PromptScript("Résumé in 4K.\nRehearse the last line.", 20);
        accents.Hear("resume IN ４k", true);
        Check(accents.Language == "en" && accents.Position == 1, "width and accent folding");
        var units = new PromptScript("小贴士🎙️录制 1,024 MB 文件，完成后查看。", 9);
        Check(units.Lines.Any(l => l.Text.Contains("1,024 MB")) && units.Lines.Any(l => l.Text.Contains("🎙️")), "split quantity or grapheme");
        var repeated = new PromptScript("在这里启动。\n在这里启动。\n接着完成。", 16);
        repeated.Hear("在这里启动", true);
        Check(repeated.Position == 1, "ambiguous first cue");
        repeated.Hear("在这里启动在这里启动", false);
        Check(repeated.Position == 2, "repeated cue not consumed");
    }

    static void VerifyLivePrompt(string folder, CancellationToken ct)
    {
        string pcm = Path.Combine(folder, "prompt.pcm"), path = Path.Combine(folder, "prompt.wav");
        Tools.Run(["-v", "error", "-nostdin", "-i", Path.Combine(folder, "narration.m4a"),
            "-af", "apad=pad_dur=0.6", "-ac", "2", "-ar", "48000", "-f", "s16le", pcm], ct);
        var data = File.ReadAllBytes(pcm);
        using var running = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read));
        running.Write("RIFF"u8); running.Write(72); running.Write("WAVEJUNK"u8); running.Write(28); running.Write(new byte[28]);
        running.Write("fmt "u8); running.Write(16); running.Write((short)1); running.Write((short)2);
        running.Write(48000); running.Write(192000); running.Write((short)4); running.Write((short)16);
        running.Write("data"u8); running.Write(0);
        // Existing sound must never be used as new speech when following starts.
        running.Write(data); running.Flush();
        long edge = 80 + data.Length;
        Check(PromptSpeech.Begin(path) == edge, "initial microphone offset");
        var input = new PromptSpeech("zh");
        long read = input.Read(path, edge, (_, _) => throw new Exception("stale speech replayed"), ct);
        Check(read == edge, "unexpected microphone offset");
        using var listening = new ManualResetEventSlim();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var script = new PromptScript("开始录制，欢迎使用录屏软件。\n进入下一行。", 20);
        var worker = Task.Run(() =>
        {
            try
            {
                PromptSpeech.Follow(path, "zh", (text, first) =>
                {
                    script.Hear(text, first);
                    if (script.Position == 1) deadline.Cancel();
                }, deadline.Token, listening.Set);
            }
            catch (Exception) when (deadline.IsCancellationRequested) { }
        });
        try
        {
            Check(listening.Wait(10000), "speech follower launch");
            running.Write(data); running.Flush();
            Check(worker.Wait(50000) && script.Position == 1, "local voice follow did not reach the next line");
            Check(running.BaseStream.Length == edge + data.Length, "follower altered microphone track");
        }
        finally { deadline.Cancel(); }
    }
}
