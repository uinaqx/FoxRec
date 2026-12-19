using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PuppeteerSharp;

namespace DogSC;

// Only an explicit import or "render changes" starts a browser. Preview,
// playback and export read a project-owned transparent movie, so reopening
// a received project does not execute the author's scripts.
internal static class HtmlMotion
{
    static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);
    internal static bool IsPage(string name) => Path.GetExtension(name).ToLowerInvariant() is ".html" or ".htm" or ".dmhtml";
    internal static (double Duration, Dictionary<string, string> Fields) Describe(string path)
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
                    fields[entry.Name] = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString()! : entry.Value.GetRawText();
        }
        return (duration, fields);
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

    const string Prepare = """
        async fields => {
            const root = document.documentElement;
            for (const [key, value] of Object.entries(fields)) {
                root.style.setProperty('--' + key, value);
                for (const node of document.querySelectorAll('[data-param]'))
                    if (node.dataset.param === key) node.textContent = value;
            }
            for (const el of document.querySelectorAll('[data-split]')) {
                const units = el.dataset.split === 'words' ? el.textContent.split(/(\s+)/) : Array.from(el.textContent);
                let count = units.filter(unit => unit.trim()).length, index = 0;
                el.replaceChildren();
                for (const unit of units) {
                    if (!unit.trim()) { el.append(document.createTextNode(unit)); continue; }
                    let span = document.createElement('span');
                    span.textContent = unit;
                    span.className = 'dogsc-unit';
                    span.style.setProperty('--i', String(index++));
                    span.style.setProperty('--n', String(count));
                    el.append(span);
                }
            }
            if (typeof window.dogsc?.params === 'function') await window.dogsc.params(fields);
            await document.fonts.ready;
            return true;
        }
        """;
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
    internal static async Task Render(string source, string output, Dictionary<string, string> fields, double duration, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsPage(source) || new FileInfo(source).Length > 8 * 1024 * 1024) throw new InvalidDataException("Invalid HTML motion file");
        var html = await File.ReadAllTextAsync(source, ct);
        string exe = BrowserPath();
        using var browser = await Puppeteer.LaunchAsync(new LaunchOptions
        {
            ExecutablePath = exe, Headless = true, Pipe = true, Timeout = 20000,
            Args = ["--no-first-run", "--disable-extensions", "--disable-sync", "--disable-background-networking", "--mute-audio", "--disable-default-apps"]
        });
        using var registration = ct.Register(() => { if (browser.Process is { } proc) Tools.Kill(proc); });
        try
        {
            using var page = await browser.NewPageAsync().WaitAsync(Budget, ct);
            await page.SetViewportAsync(new ViewPortOptions { Width = 1280, Height = 720, DeviceScaleFactor = 1 }).WaitAsync(Budget, ct);
            await page.SetOfflineModeAsync(true).WaitAsync(Budget, ct);
            await page.SetContentAsync(Wrapper(html)).WaitAsync(Budget, ct);
            var frame = page.Frames.FirstOrDefault(f => f != page.MainFrame) ?? throw new InvalidDataException("Missing motion frame");
            await frame.EvaluateFunctionAsync(Prepare, fields).WaitAsync(Budget, ct);
            using var encoder = Tools.Start("ffmpeg", ["-nostdin", "-v", "error", "-n", "-f", "image2pipe", "-framerate", "30",
                "-c:v", "png", "-i", "pipe:0", "-an", "-c:v", "copy", "-f", "mov", output], input: true);
            using var stop = ct.Register(() => Tools.Kill(encoder));
            var diagnostics = encoder.StandardError.ReadToEndAsync();
            try
            {
                var options = new ScreenshotOptions { Type = ScreenshotType.Png, OmitBackground = true, OptimizeForSpeed = true };
                for (int i = 0; i < Math.Clamp((int)Math.Ceiling(duration * 30), 1, 3600); ++i)
                {
                    ct.ThrowIfCancellationRequested();
                    await frame.EvaluateFunctionAsync(Seek, i / 30d).WaitAsync(Budget, ct);
                    byte[] png = await page.ScreenshotDataAsync(options).WaitAsync(Budget, ct);
                    await encoder.StandardInput.BaseStream.WriteAsync(png, ct);
                }
                encoder.StandardInput.Close();
                await encoder.WaitForExitAsync(ct);
                if (encoder.ExitCode != 0) throw new IOException(await diagnostics);
            }
            finally { Tools.Kill(encoder); }
        }
        catch
        {
            if (browser.Process is { } proc) Tools.Kill(proc);
            ct.ThrowIfCancellationRequested();
            throw;
        }
    }
}
