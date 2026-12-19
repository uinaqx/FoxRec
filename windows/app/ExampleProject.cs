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

    async void OpenExample()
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
            var folder = Path.Combine(Root, $"{DateTime.Now:yyyy-MM-dd HH-mm-ss-fff} Demo-{Guid.NewGuid().ToString("N")[..5]}");
            ShowToast(Text("正在复制示例…", "Copying example…"));
            var example = await Task.Run(() =>
            {
                var master = Project.Open(file);
                Media.ExportRaw(master, folder, token.Token, _ => { });
                return Project.Open(Path.Combine(folder, "project.foxrec"));
            }, token.Token);
            operation = null; Load(example);
            ShowToast(Text("已建立示例副本，可直接编辑。", "You are editing a copy of the example."));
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
            if (args.Length is < 3 or > 7 || !Imports.IsProject(args[1]))
                throw new ArgumentException("FoxRec.exe --export PROJECT OUTPUT [source|720|1080|1440|2160] [30|60] [h264|hevc] [small|standard|maximum]");
            var target = Path.GetFullPath(args[2]);
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException("Output exists. Choose a new file.");
            string extension = Path.GetExtension(target).ToLowerInvariant();
            if (extension is not (".mp4" or ".m4a")) throw new ArgumentException("Use .mp4 or .m4a");
            int height = args.Length >= 4 && args[3] != "source" ? int.Parse(args[3]) : 0;
            int fps = args.Length >= 5 ? int.Parse(args[4]) : 30;
            string codec = args.Length >= 6 ? args[5] : "h264";
            int quality = args.Length >= 7 ? args[6] switch { "small" => 0, "standard" => 1, "maximum" => 2, _ => -1 } : 1;
            if (height is not (0 or 720 or 1080 or 1440 or 2160) || fps is not (30 or 60) ||
                codec is not ("h264" or "hevc") || quality < 0) throw new ArgumentException("Unsupported export options");
            var project = Project.Open(args[1]);
            Media.ExportWithProfile(project, target, height, fps, extension == ".m4a", new(codec == "hevc", quality), CancellationToken.None, _ => { });
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }
}
