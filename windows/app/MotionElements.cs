using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PuppeteerSharp;

namespace DogSC;

// Immutable edits use DogSC keys (#id, param:, name:, path: or background).
// The stored image is a reference to an imported project asset, never a
// system path or a URL supplied by an HTML file.
public sealed record MotionEdit
{
    public double Dx { get; init; }
    public double Dy { get; init; }
    public bool Hidden { get; init; }
    public string? Text { get; init; }
    public double Scale { get; init; } = 1;
    public string? Color { get; init; }
    public string? FontFamily { get; init; }
    public int? FontWeight { get; init; }
    public string? Fill { get; init; }
    public Guid? ImageId { get; init; }
    public double? Radius { get; init; }
    public double? StrokeWidth { get; init; }
    public string? StrokeColor { get; init; }
    public double Rotation { get; init; }
    public double Opacity { get; init; } = 1;
    internal bool Valid => Math.Abs(Dx) <= 100000 && Math.Abs(Dy) <= 100000 && Scale is >= .001 and <= 100 &&
        Radius is null or (>= 0 and <= 50000) && StrokeWidth is null or (>= 0 and <= 1000) &&
        FontWeight is null or (>= 1 and <= 1000) && Opacity is >= 0 and <= 1 && Math.Abs(Rotation) <= 36000 &&
        Text is null or { Length: <= 65536 } && FontFamily is null or { Length: <= 512 } &&
        Color is null or { Length: <= 32 } && Fill is null or { Length: <= 32 } && StrokeColor is null or { Length: <= 32 };
}

internal sealed record MotionElement(string Key, string Name, string? Text, string? Color, string? Fill, bool Bold,
    double Left, double Top, double Width, double Height);

internal static partial class HtmlMotion
{
    static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    static readonly Lazy<string> Runtime = new(() =>
    {
        using var stream = typeof(HtmlMotion).Assembly.GetManifestResourceStream("FoxRec.MotionRuntime.js")
            ?? throw new InvalidOperationException("Missing motion runtime");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    static string Parameters(Project? project, Dictionary<string, string> fields, Dictionary<string, MotionEdit>? edits)
    {
        var images = new Dictionary<Guid, string>();
        edits ??= [];
        if (edits.Count > 256 || fields.Count > 128) throw new InvalidDataException("Too many motion properties");
        long bytes = 0;
        foreach (var item in edits.Values)
        {
            if (item == null || !item.Valid) throw new InvalidDataException("Invalid motion properties");
            if (item.ImageId is not Guid id || images.ContainsKey(id)) continue;
            if (project?.AssetById(id) is not { Kind: "image" } asset || project.Asset(asset.File) is not string path)
                throw new InvalidDataException("Missing motion image");
            var file = new FileInfo(path);
            if ((bytes += file.Length) > 24 * 1024 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Invalid motion image or over 24 MB of embedded images");
            string mime = file.Extension.ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "jpeg", ".webp" => "webp", ".bmp" => "bmp",
                ".png" => "png", _ => throw new InvalidDataException("Unsupported motion image")
            };
            images[id] = $"data:image/{mime};base64," + Convert.ToBase64String(File.ReadAllBytes(path));
        }
        return JsonSerializer.Serialize(new { fields, edits, images }, WebJson);
    }

    // One private browser per editing/render operation, with no access
    // to the user's browser profile. Refreshing resets authored styles.
    internal sealed class Session : IDisposable
    {
        readonly IBrowser browser;
        readonly IPage page;
        readonly CancellationTokenRegistration cancellation;
        readonly CancellationToken token;
        IFrame? content;
        string? lastParameters, lastSource;
        internal MotionScore? Score { get; private set; }
        internal MotionSlot? Slot { get; private set; }
        Session(IBrowser browser, IPage page, CancellationToken ct)
        {
            this.browser = browser; this.page = page; token = ct;
            cancellation = ct.Register(() => { if (browser.Process is { } proc) Tools.Kill(proc); });
        }

        internal static async Task<Session> Open(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var browser = await Puppeteer.LaunchAsync(new LaunchOptions
            {
                ExecutablePath = BrowserPath(), Headless = true, Pipe = true, Timeout = 20000,
                Args = ["--no-first-run", "--disable-extensions", "--disable-sync", "--disable-background-networking", "--mute-audio", "--disable-default-apps"]
            });
            try
            {
                var page = await browser.NewPageAsync().WaitAsync(Budget, ct);
                await page.SetViewportAsync(new ViewPortOptions { Width = 1280, Height = 720, DeviceScaleFactor = 1 }).WaitAsync(Budget, ct);
                await page.SetOfflineModeAsync(true).WaitAsync(Budget, ct);
                return new Session(browser, page, ct);
            }
            catch
            {
                browser.Dispose();
                throw;
            }
        }

        internal async Task Prepare(string source, Dictionary<string, string> fields, Dictionary<string, MotionEdit>? edits = null, Project? project = null)
        {
            token.ThrowIfCancellationRequested();
            string parameters = Parameters(project, fields, edits);
            if (content != null && lastParameters == parameters && source == lastSource) return;
            if (source != lastSource)
            {
                Score = MotionScore.Read(source);
                Slot = MotionSlot.Read(source);
            }
            content = null;
            await page.SetContentAsync(Wrapper(source)).WaitAsync(Budget, token);
            var inner = page.Frames.FirstOrDefault(f => f != page.MainFrame)
                ?? throw new InvalidDataException("Missing motion frame");
            await inner.EvaluateFunctionAsync(Runtime.Value, parameters).WaitAsync(Budget, token);
            lastSource = source; lastParameters = parameters; content = inner;
        }

        internal async Task<byte[]> Frame(double seconds)
        {
            token.ThrowIfCancellationRequested();
            await content!.EvaluateFunctionAsync(Seek, seconds).WaitAsync(Budget, token);
            return await page.ScreenshotDataAsync(new ScreenshotOptions
            {
                Type = ScreenshotType.Png, OmitBackground = true, OptimizeForSpeed = true
            }).WaitAsync(Budget, token);
        }

        internal async Task<MotionElement[]> Elements()
        {
            string result = await content!.EvaluateFunctionAsync<string>("() => window.__foxElements()").WaitAsync(Budget, token);
            if (result.Length > 2 * 1024 * 1024) throw new InvalidDataException("Too many motion elements");
            var elements = JsonSerializer.Deserialize<MotionElement[]>(result, WebJson) ?? [];
            if (elements.Length > 256 || elements.Any(e => e == null || string.IsNullOrEmpty(e.Key) || e.Key.Length > 1024 ||
                e.Name == null || e.Name.Length > 512 || Math.Abs(e.Left) > 1e7 || Math.Abs(e.Top) > 1e7 ||
                e.Width is < 0 or > 1e7 || e.Height is < 0 or > 1e7)) throw new InvalidDataException("Invalid motion bounds");
            return elements;
        }

        public void Dispose()
        {
            cancellation.Dispose();
            browser.Dispose();
        }
    }
}
