using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    internal static string? ExamplePath()
    {
        var root = AppContext.BaseDirectory;
        return new[] { Path.Combine(root, "Demo"), Path.Combine(root, "..", "Demo") }
            .Select(d => Path.GetFullPath(Path.Combine(d, "project.foxrec"))).FirstOrDefault(File.Exists);
    }

    static Project MakePractice(Project master, string folder, CancellationToken token)
    {
        // The first two demo shots intentionally hide the recording. Start
        // from its actual editor footage, free of cuts and preset zooms.
        var source = master.Clips.First(c => !c.Scene.ScreenHidden && !c.Frozen);
        var project = Imports.NewVideo(master.Track(source, "screen.mp4"), folder, token);
        project.Title = Text("剪辑练习", "Editing practice");
        project.Clips[0].Scene.MockupStyle = "windows";
        project.Clips[0].Scene.FrameTitle = "FoxRec";
        project.Clips[0].Scene.Material = "wash-iris";
        project.Save();
        return project;
    }

    void OpenExample() => OpenSample(false);
    void OpenPractice() => OpenSample(true);
    async void OpenSample(bool practice)
    {
        if (operation != null || !FlushSave()) return;
        if (ExamplePath() is not { } file)
        {
            ShowToast(Text("未找到随包的 Demo 文件夹。", "The bundled Demo folder is missing."));
            return;
        }
        PausePlayer();
        using var token = operation = new CancellationTokenSource();
        try
        {
            var folder = Path.Combine(Root, $"{DateTime.Now:yyyy-MM-dd HH-mm-ss-fff} {(practice ? "Practice" : "Demo")}-{Guid.NewGuid().ToString("N")[..5]}");
            ShowToast(Text("正在复制示例…", "Copying example…"));
            var example = await Task.Run(() =>
            {
                var master = Project.Open(file);
                if (practice) return MakePractice(master, folder, token.Token);
                Media.ExportRaw(master, folder, token.Token, _ => { });
                return Project.Open(Path.Combine(folder, "project.foxrec"));
            }, token.Token);
            operation = null; Load(example);
            if (practice)
            {
                JumpTo(Math.Min(.85, example.Length / 3));
                ShowToast(Text("对准画面向上滚动，或把下方视频往右拖", "Scroll up on the picture or drag the clip to the right"));
            }
            else ShowToast(Text("已建立示例副本，可直接编辑。", "You are editing a copy of the example."));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Error(e); }
        finally { if (operation == token) operation = null; }
    }
}

internal static class ExportCommand
{
    // Non-interactive, local project export for repeatable Windows tests and
    // users who integrate the editor into a manual media processing script.
    internal static int Run(string[] args)
    {
        try
        {
            const string usage = "FoxRec.exe --export PROJECT OUTPUT [source|360|480|720|1080|1440|2160] [FPS] [h264|hevc] [small|standard|maximum] [--from SEC] [--to SEC] [--hardware] [--vfr] [--chapters mp4|m4a [--captions]]";
            if (args.Length < 3 || !Imports.IsProject(args[1])) throw new ArgumentException(usage);
            var target = Path.GetFullPath(args[2]);
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException("Output exists. Choose a new file.");
            string extension = Path.GetExtension(target).ToLowerInvariant();
            string? chapters = null;
            bool captions = false;
            var project = Project.Open(args[1]);
            double start = 0, end = project.Length;
            bool hardware = false, variable = false;
            var options = new System.Collections.Generic.List<string>();
            for (int i = 3; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--from" when i + 1 < args.Length: start = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--to" when i + 1 < args.Length: end = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--hardware": hardware = true; break;
                    case "--vfr": variable = true; break;
                    case "--chapters" when i + 1 < args.Length: chapters = args[++i]; break;
                    case "--captions": captions = true; break;
                    default: options.Add(args[i]); break;
                }
            }
            if (chapters != null)
            {
                if (chapters is not ("mp4" or "m4a")) throw new ArgumentException(usage);
                extension = "." + chapters;
            }
            else if (captions || extension is not (".mp4" or ".m4a" or ".png" or ".gif")) throw new ArgumentException(usage);
            bool gif = extension == ".gif";
            if (variable && extension != ".mp4") throw new ArgumentException(usage);
            int height = options.Count > 0 ? options[0] == "source" ? 0 : int.Parse(options[0]) : gif ? 480 : 0;
            int fps = options.Count > 1 ? int.Parse(options[1]) : gif ? 15 : 30;
            string codec = options.Count > 2 ? options[2] : "h264";
            int quality = options.Count > 3 ? options[3] switch { "small" => 0, "standard" => 1, "maximum" => 2, _ => -1 } : 1;
            if (options.Count > 4 || height is not (0 or 360 or 480 or 720 or 1080 or 1440 or 2160) ||
                codec is not ("h264" or "hevc") || quality < 0) throw new ArgumentException(usage);
            var ct = CancellationToken.None;
            if (chapters != null) ChapterDelivery.Export(project, target, new(start, end), height, fps, chapters == "m4a",
                captions, new(codec == "hevc", quality, hardware, variable), ct, _ => { });
            else if (extension == ".png") Media.SaveFrame(project, target, start, height, ct);
            else if (gif) Media.ExportGif(project, target, new(start, end), height, fps, ct, _ => { });
            else Media.ExportWithProfile(project, target, height, fps, extension == ".m4a", new(codec == "hevc", quality, hardware, variable),
                ct, _ => { }, new(start, end));
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }
}
