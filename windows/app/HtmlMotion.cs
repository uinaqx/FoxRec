using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DogSC;

// Only an explicit import or "render changes" starts a browser. Preview,
// playback and export read a project-owned transparent movie, so reopening
// a received project does not execute the author's scripts.
internal static partial class HtmlMotion
{
    static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);
    internal static bool IsPage(string name) => Path.GetExtension(name).ToLowerInvariant() is ".html" or ".htm" or ".dmhtml";
    internal static string FieldValue(JsonElement entry) => entry.ValueKind switch
    {
        JsonValueKind.True => "1", JsonValueKind.False => "0",
        JsonValueKind.String => entry.GetString() ?? "", _ => entry.GetRawText()
    };
    internal static (double Duration, Dictionary<string, string> Fields, bool HasScore, MotionSlot? Slot) Describe(string path)
    {
        if (!IsPage(path) || new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException("Invalid HTML motion file");
        string html = File.ReadAllText(path);
        var meta = Regex.Match(html, """<meta\b(?=[^>]*\bname\s*=\s*["']dogsc-duration["'])[^>]*\bcontent\s*=\s*["']([^"']+)""",
            RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        double duration = 3;
        if (meta.Success && double.TryParse(meta.Groups[1].Value, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n)) duration = Math.Clamp(n, .1, 120);
        var script = Regex.Match(html, """<script\b[^>]*\bid\s*=\s*["']dogsc-params["'][^>]*>(.*?)</script\s*>""",
            RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
        var fields = new Dictionary<string, string>();
        if (script.Success)
        {
            using var parameters = JsonDocument.Parse(script.Groups[1].Value);
            foreach (var entry in parameters.RootElement.EnumerateObject().Take(64))
                if (entry.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.False or JsonValueKind.True)
                {
                    var value = FieldValue(entry.Value);
                    if (entry.Name.Length > 512 || value.Length > 65536) throw new InvalidDataException("Motion parameter too long");
                    fields[entry.Name] = value;
                }
        }
        return (duration, fields, MotionScore.Read(html) != null, MotionSlot.Read(html));
    }
    static string BrowserPath()
    {
        if (!OperatingSystem.IsWindows() && File.Exists("/usr/bin/chromium")) return "/usr/bin/chromium";
        foreach (var location in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
        {
            string root = Environment.GetFolderPath(location);
            if (string.IsNullOrEmpty(root)) continue;
            foreach (string relative in new[] { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" })
            {
                string path = Path.Combine(root, relative);
                if (File.Exists(path)) return path;
            }
        }
        throw new FileNotFoundException(L.Text("渲染 HTML 动效需要安装 Microsoft Edge 或 Chrome。", "HTML rendering needs Microsoft Edge or Chrome."));
    }
    internal static string Wrapper(string html)
    {
        const string policy = """
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; base-uri 'none'; form-action 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data: blob:; font-src data:; media-src data: blob:; connect-src 'none'; frame-src 'none'; object-src 'none'; worker-src 'none'">
            <style>html,body{margin:0;overflow:hidden}</style>
            <script>window.__dogscTimelineControlled=true;</script>
            """;
        return "<!doctype html><meta charset=utf-8><style>html,body,iframe{margin:0;border:0;display:block;width:100%;height:100%;background:transparent;overflow:hidden}</style>" +
            "<iframe sandbox=\"allow-scripts\" referrerpolicy=\"no-referrer\" srcdoc=\"" + WebUtility.HtmlEncode(policy + html) + "\"></iframe>";
    }

    const string Seek = """
        async seconds => {
            if (typeof window.dogsc?.seek === 'function') await window.dogsc.seek(seconds);
            for (const animation of document.getAnimations()) {
                animation.pause();
                animation.currentTime = 1000 * seconds;
            }
            await new Promise(resolve => requestAnimationFrame(() => resolve()));
            return true;
        }
        """;
    internal static Task Render(string source, string output, Dictionary<string, string> fields, double duration, CancellationToken ct) =>
        RenderEdited(source, output, fields, duration, null, null, ct);

    internal static async Task RenderEdited(string source, string output, Dictionary<string, string> fields, double duration,
        Dictionary<string, MotionEdit>? edits, Project? project, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsPage(source) || new FileInfo(source).Length > 8 * 1024 * 1024) throw new InvalidDataException("Invalid HTML motion file");
        var html = await File.ReadAllTextAsync(source, ct);
        using var session = await Session.Open(ct);
        try
        {
            await session.Prepare(html, fields, edits, project);
            await Encode(session, output, duration, ct);
        }
        catch { ct.ThrowIfCancellationRequested(); throw; }
    }

    internal static async Task Encode(Session session, string output, double duration, CancellationToken ct, IProgress<double>? progress = null)
    {
        int count = Math.Clamp((int)Math.Ceiling(duration * 30), 1, 3600);
        string? sound = null;
        try
        {
            if (session.Score != null)
            {
                sound = Path.Combine(Path.GetTempPath(), $"FoxRec-score-{Guid.NewGuid():N}.wav");
                session.Score.Write(sound, count, ct);
            }
            await EncodeMovie(session, output, count, sound, ct, progress);
        }
        finally { if (sound != null) Media.RemoveStagedFile(sound); }
    }

    static async Task EncodeMovie(Session session, string output, int count, string? sound, CancellationToken ct, IProgress<double>? progress)
    {
        var args = new List<string> { "-nostdin", "-v", "error", "-n", "-f", "image2pipe", "-framerate", "30",
            "-c:v", "png", "-i", "pipe:0" };
        if (sound == null) args.Add("-an");
        else args.AddRange(["-i", sound, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "pcm_s16le"]);
        args.AddRange(["-c:v", "copy", "-f", "mov", output]);
        using var encoder = Tools.Start("ffmpeg", args, input: true);
        using var stop = ct.Register(() => Tools.Kill(encoder));
        var diagnostics = encoder.StandardError.ReadToEndAsync();
        try
        {
            for (int i = 0; i < count; ++i)
            {
                byte[] png = await session.Frame(i / 30d);
                await encoder.StandardInput.BaseStream.WriteAsync(png, ct);
                progress?.Report((i + 1d) / count);
            }
            encoder.StandardInput.Close();
            await encoder.WaitForExitAsync(ct);
            if (encoder.ExitCode != 0) throw new IOException(await diagnostics);
        }
        finally { Tools.FinishWriter(encoder); }
    }
}
