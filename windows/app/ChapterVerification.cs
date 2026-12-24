using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DogSC;

internal static partial class Verification
{
    static void CheckChapterExport(Project sample, string folder, CancellationToken ct)
    {
        var root = Directory.CreateDirectory(Path.Combine(folder, "章节 test")).FullName;
        foreach (string name in new[] { "screen.mp4", "system.wav" })
            File.Copy(Path.Combine(sample.Folder, name), Path.Combine(root, name));
        var p = Project.Create(root);
        var scene = new Scene { AutoZoom = false, Cursor = "Hidden", Shadow = false };
        p.Clips = [new Clip(0, 1.4, 1, scene), new Clip(1.4, 4, 2, scene with { })];
        p.Markers = [.1, .45, .450001, 1.8, 3.8];
        p.LabelMarker(Guid.Empty, .45, "../CON:*? 名称");
        p.LabelMarker(Guid.Empty, 1.8, "../CON:*? 名称");
        p.Captions = [new(.30, .56, "第一节\nOne"), new(1.57, 1.72, "继续\nMore"), new(2.3, 2.65, "Excluded")];
        p.Save();
        var interval = new ExportInterval(.25, 2.25);
        var list = ChapterDelivery.Plan(p, interval, false, 30);
        Check(list.Count == 3 && list[0].Range.Start == .25 && list[2].Range.End == 2.25 &&
            list.Sum(item => (int)Math.Round(item.Range.Duration * 30)) == 60 &&
            list[1].Range.Start == list[0].Range.End && list[2].Range.Start == list[1].Range.End &&
            Math.Abs(list[2].Range.Start - 1.6) <= 1d/60 + 1e-7, "chapter boundary clock");
        string clips = Path.Combine(root, "视频");
        double last = 0;
        ChapterDelivery.Export(p, clips, interval, 360, 30, false, true, ExportProfile.Default, ct, x =>
        {
            Check(x >= last && x <= 1, "non-monotone batch progress"); last = x;
        });
        string manifest = Path.Combine(clips, "chapters.json");
        var data = File.ReadAllText(manifest);
        using var doc = JsonDocument.Parse(data);
        Check(last == 1 && doc.RootElement.GetArrayLength() == 3 && !data.Contains("screen.mp4") &&
            Directory.GetFiles(clips, "*.srt").Length == 3, "invalid batch result");
        for (int i = 0; i < list.Count; i++)
        {
            string file = doc.RootElement[i].GetProperty("file").GetString()!;
            Check(Path.GetFileName(file) == file && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                file.StartsWith($"00{i+1} - "), "unsafe chapter name");
            var meta = Tools.Probe(Path.Combine(clips, file));
            Check((meta.W, meta.H) == p.Size(360), $"chapter {i} source aspect {meta.W} × {meta.H}");
            Check(Math.Abs(meta.Seconds - list[i].Range.Duration) < .016, $"chapter {i} duration {meta.Seconds}");
            string srt = Path.Combine(clips, doc.RootElement[i].GetProperty("subtitles").GetString()!);
            var subs = Subtitles.Read(srt, list[i].Range.Duration);
            Check(subs.Count == (i == 1 ? 2 : 1) && !File.ReadAllText(srt).Contains("Excluded") &&
                (i == 0 || subs[0].Start == 0), "chapter caption bounds");
            if (i == 1) Check(subs[0].Text.Contains("One") && Math.Abs(subs[0].End - .11) < .001, "partial bilingual cue");
        }
        try
        {
            ChapterDelivery.Export(p, clips, interval, 360, 30, false, false, ExportProfile.Default, ct, _ => { });
            throw new Exception("batch overwrote existing output");
        }
        catch (IOException) { Check(data == File.ReadAllText(manifest), "existing chapter set changed"); }
        string cancel = Path.Combine(root, "cancel");
        using var stop = new CancellationTokenSource();
        try
        {
            ChapterDelivery.Export(p, cancel, interval, 360, 30, true, true, ExportProfile.Default, stop.Token,
                n => { if (n >= .099) stop.Cancel(); });
            throw new Exception("chapter cancellation ignored");
        }
        catch (OperationCanceledException) { }
        Check(!Directory.Exists(cancel) && !Directory.EnumerateDirectories(root, ".foxrec-chapters-*").Any(), "partial batch retained");
        string audio = Path.Combine(root, "M4A");
        Check(ExportCommand.Run(["--export", p.ProjectFile, audio, "--chapters", "m4a", "--from", "0.25", "--to", "1.25"]) == 0 &&
            Directory.GetFiles(audio, "*.m4a").Length == 2 && Directory.GetFiles(audio, "*.srt").Length == 0, "audio chapter CLI");
    }
}
