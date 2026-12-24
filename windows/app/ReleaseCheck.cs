using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using static DogSC.L;

namespace DogSC;

// Never execute installers or open a URL from the feed. The browser target
// comes only from this repository, the canonical tag and a known file name.
internal static class ReleaseCheck
{
    internal const string Repo = "uinaqx/FoxRec";
    internal static string ArchitectureName => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
    internal sealed record Info(Version Version, string FileName, long Size, string? Digest, string Notes)
    {
        internal string Download => $"https://github.com/{Repo}/releases/download/windows-{Version.ToString(3)}/{FileName}";
        internal async Task<bool> Matches(string path, CancellationToken token)
        {
            if (Digest == null) return false;
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (file.Length != Size) return false;
            token.ThrowIfCancellationRequested();
            var actual = await SHA256.HashDataAsync(file, token).ConfigureAwait(false);
            return string.Equals(Convert.ToHexString(actual), Digest, StringComparison.OrdinalIgnoreCase);
        }
    }
    internal static bool Due(bool enabled, DateTimeOffset? last, DateTimeOffset now) =>
        enabled && (last == null || last > now || now - last >= TimeSpan.FromHours(24));
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 2 * 1024 * 1024
    };
    internal static string Page(Version? version) => "https://github.com/" + Repo + "/releases" +
        (version == null ? "" : "/tag/windows-" + version.ToString(3));

    internal static Version? Latest(string json, string arch) => Read(json, arch)?.Version;
    internal static Info? Read(string json, string arch)
    {
        if (arch is not ("x64" or "arm64")) return null;
        using var data = JsonDocument.Parse(json);
        if (data.RootElement.ValueKind != JsonValueKind.Array) return null;
        Info? latest = null;
        var filename = $"FoxRec-Windows-{arch}-compact-Setup.exe";
        foreach (var release in data.RootElement.EnumerateArray())
        {
            const string prefix = "windows-";
            if (release.ValueKind != JsonValueKind.Object ||
                !release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
                !release.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False ||
                !release.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
                tag.GetString() is not { } raw || !raw.StartsWith(prefix, StringComparison.Ordinal) ||
                !Version.TryParse(raw[prefix.Length..], out var parsed) || parsed.Build < 0 ||
                raw != prefix + parsed.ToString(3) || latest != null && parsed <= latest.Version ||
                !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object ||
                    !asset.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                    name.GetString() != filename ||
                    !asset.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.String || state.GetString() != "uploaded" ||
                    !asset.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out long bytes) || bytes <= 0)
                    continue;
                string? sha = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String &&
                    d.GetString() is { Length: 71 } digest && digest.StartsWith("sha256:", StringComparison.Ordinal) &&
                    digest[7..].All(Uri.IsHexDigit) ? digest[7..] : null;
                var text = release.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String
                    ? body.GetString() ?? "" : "";
                if (text.Length > 6000) text = text[..6000] + "…";
                // Plain text only. No links, embedded images, scripts or HTML.
                var notes = Regex.Replace(text, @"!?\[([^\]\r\n]+)\]\([^)\r\n]+\)", "$1", RegexOptions.NonBacktracking)
                    .Replace("**", "").Replace("`", "").Replace("\r", "");
                latest = new(parsed, filename, bytes, sha, notes);
                break;
            }
        }
        return latest;
    }

    internal static async Task<Info?> Fetch(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases?per_page=30");
        request.Headers.UserAgent.ParseAdd("FoxRec-Windows");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return Read(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false), ArchitectureName);
    }
}

internal sealed partial class SettingsWindow
{
    internal static Version CurrentBuild => typeof(App).Assembly.GetName().Version!;
    internal bool ReplayGuide { get; private set; }
    static void OpenLink(string url, TextBlock status)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { status.Text = url; }
    }

    static TextBlock Paragraph(string text)
    {
        var label = DS.Text(text, 12, DS.SecondaryText);
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    static Window Sheet(Window owner, string title, StackPanel body, double width)
    {
        body.Margin = new Thickness(22, 18, 22, 20);
        var window = new Window
        {
            Owner = owner, Title = title, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(width, SystemParameters.WorkArea.Width - 16), ShowInTaskbar = false,
            MaxHeight = SystemParameters.WorkArea.Height - 16, SizeToContent = SizeToContent.Height,
            Background = DS.PanelSurface, FontFamily = App.InterfaceFont,
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; window.Close(); } };
        return window;
    }

    internal static Window SupportSheet(Window owner)
    {
        var body = new StackPanel();
        var title = Text("支持 DogSC 原作者", "Support the original DogSC author");
        var win = Sheet(owner, title, body, 448);
        body.Children.Add(DS.Text(title, 16, DS.PrimaryText, FontWeights.SemiBold));
        var note = Paragraph(Text("神烦老狗 · laogou717。以下是原版 DogSC 提供的赞赏码。自愿支持，与 Windows 版功能无关。",
            "This optional code comes from DogSC and supports its original author, laogou717. FoxRec is free."));
        note.Margin = new Thickness(0, 6, 0, 12);
        body.Children.Add(note);
        using var stream = typeof(App).Assembly.GetManifestResourceStream("DogSC.Support.jpg");
        BitmapFrame? source = null;
        if (stream != null)
        {
            try { source = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); }
            catch (Exception e) when (e is IOException or NotSupportedException or System.Runtime.InteropServices.COMException) { }
        }
        if (source != null)
        {
            var graphic = new Image { Source = source, MaxWidth = 400, MaxHeight = 400, Margin = new Thickness(0, 0, 0, 14) };
            System.Windows.Automation.AutomationProperties.SetName(graphic, Text("DogSC 原作者赞赏码", "Original DogSC author support code"));
            body.Children.Add(graphic);
        }
        else body.Children.Add(Paragraph(Text("原版图片暂时无法显示", "The original image is unavailable.")));
        body.Children.Add(DS.PillButton(Text("关闭", "Close"), win.Close, id: "support.close"));
        return win;
    }

    internal static Window ReleaseSheet(Window owner, ReleaseCheck.Info info)
    {
        var body = new StackPanel();
        var win = Sheet(owner, Text("软件更新", "Software update"), body, 514);
        var header = DS.Text(info.Version > CurrentBuild ? Text("发现新版本", "Update available") :
            Text("Windows 正式版", "Windows release"), 20, DS.PrimaryText, FontWeights.SemiBold);
        body.Children.Add(header);
        var subtitle = Paragraph($"FoxRec {info.Version}    ·    {ReleaseCheck.ArchitectureName}    ·    {info.Size / 1048576d:N1} MiB");
        subtitle.Margin = new Thickness(0, 5, 0, 14);
        body.Children.Add(subtitle);
        var notes = Paragraph(string.IsNullOrWhiteSpace(info.Notes) ? Text("详情见发布页。", "See the release page for details.") : info.Notes);
        notes.Foreground = DS.PrimaryText;
        notes.Margin = new Thickness(12);
        body.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = DS.Hairline,
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 215, Content = notes }
        });
        var status = Paragraph(info.Digest == null
            ? Text("GitHub 未提供校验值。请在发布页核对安装包。", "No digest available. Check the installer on the release page.")
            : Text("用浏览器下载精简安装版，再选择本地文件核对 SHA-256。未签名的安装程序需自行运行。请先保存工程并退出 FoxRec。",
                "Download the compact installer in your browser, then select the file to compare its SHA-256. Save and close FoxRec before running the unsigned installer yourself."));
        status.Margin = new Thickness(0, 14, 0, 12);
        body.Children.Add(status);
        var controls = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        void Add(Button b) { b.Margin = new Thickness(3); controls.Children.Add(b); }
        Button? verify = null;
        async Task Verify()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Text("选择已下载的安装程序", "Select the downloaded installer"),
                Filter = "FoxRec (*.exe)|*.exe", FileName = info.FileName
            };
            if (dialog.ShowDialog(win) != true || !win.IsVisible) return;
            var localPath = dialog.FileName;
            using var stop = new CancellationTokenSource();
            void Cancel(object? sender, EventArgs args) => stop.Cancel();
            win.Closed += Cancel;
            verify!.IsEnabled = false;
            status.Text = Text("正在核对安装包…", "Checking the installer…");
            try
            {
                status.Text = await Task.Run(() => info.Matches(localPath, stop.Token))
                    ? Text("大小和 SHA-256 与 GitHub 发布文件一致。此校验不验证发布者身份。",
                        "Size and SHA-256 match the GitHub release. This check does not verify publisher identity.")
                    : Text("文件与发布的安装包不一致。请勿运行。", "This file does not match the release. Do not run it.");
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException)
            { status.Text = Text("无法读取文件，请确认下载已完成后重试。", "Could not read this file. Wait for the download to finish and retry."); }
            finally { win.Closed -= Cancel; verify.IsEnabled = true; }
        }
        Add(DS.PillButton(Text("查看更新说明", "Release notes"), () => OpenLink(ReleaseCheck.Page(info.Version), status), "external", id: "updates.notes"));
        verify = DS.PillButton(Text("校验安装包…", "Verify installer…"), () => _ = Verify(), id: "updates.verify");
        verify.IsEnabled = info.Digest != null;
        Add(verify);
        Add(DS.PillButton(Text("稍后", "Later"), win.Close, id: "updates.later"));
        Add(DS.PillButton(Text("在浏览器下载", "Download in browser"), () => OpenLink(info.Download, status), "download", "export", "updates.download"));
        body.Children.Add(controls);
        return win;
    }

    void ReleaseControls(StackPanel page)
    {
        static string Hint() => SettingsStore.DailyUpdateCheck
            ? Text("启动时访问 GitHub，每 24 小时最多检查一次。新版本显示在托盘菜单中。", "Checks GitHub at startup at most once every 24 hours. Updates appear in the tray menu.")
            : Text("仅在手动检查时访问 GitHub 的公开版本列表。", "Only a manual check contacts GitHub for public releases.");
        var label = Paragraph(Hint());
        var buttons = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        ReleaseCheck.Info? result = ReleaseNotice.Available;
        if (result != null) label.Text = Text($"发现新版本 {result.Version}", $"Version {result.Version} is available.");
        async void Check()
        {
            var check = RecorderIsland.FindButton(this, "updates.check");
            if (check == null || !check.IsEnabled) return;
            check.IsEnabled = false;
            using var stop = new CancellationTokenSource();
            void Cancel(object? sender, EventArgs e) => stop.Cancel();
            Closed += Cancel;
            void Leave(object sender, RoutedEventArgs e) => stop.Cancel();
            check.Unloaded += Leave;
            var cancel = DS.PillButton(Text("取消", "Cancel"), stop.Cancel, id: "updates.cancel");
            cancel.Margin = new Thickness(0, 0, 5, 0);
            buttons.Children.Insert(0, cancel);
            check.Visibility = Visibility.Collapsed;
            label.Text = Text("正在检查 Windows 正式版…", "Checking Windows releases…");
            try
            {
                var found = await ReleaseCheck.Fetch(stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                result = found;
                if (SettingsStore.DailyUpdateCheck) SettingsStore.LastReleaseCheck = DateTimeOffset.UtcNow;
                ReleaseNotice.Update(result);
                label.Text = result == null ? Text("尚未找到适用于当前架构的正式版。", "No stable release found for this architecture.") :
                    result.Version > CurrentBuild ? Text($"发现新版本 {result.Version}", $"Version {result.Version} is available.") :
                    Text($"当前已是最新版本。正式版 {result.Version}", $"Up to date. Latest stable version {result.Version}");
                if (result != null && IsVisible && check.IsLoaded && section == "about") ReleaseSheet(this, result).ShowDialog();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { label.Text = Hint(); }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
            {
                label.Text = Text("暂时无法检查更新，可直接查看发布页。", "Could not check for updates. Open the releases page to check manually.");
            }
            finally
            {
                Closed -= Cancel;
                check.Unloaded -= Leave;
                buttons.Children.Remove(cancel);
                check.Visibility = Visibility.Visible;
                check.IsEnabled = true;
            }
        }
        var update = DS.PillButton(Text("检查更新", "Check for updates"), Check, "refresh", id: "updates.check");
        update.Margin = new Thickness(0, 0, 5, 0);
        buttons.Children.Add(update);
        buttons.Children.Add(DS.PillButton(Text("查看发布页", "View releases"), () => OpenLink(ReleaseCheck.Page(result?.Version), label), "external", id: "updates.open"));
        var daily = DS.ToggleRow(Text("自动检查更新", "Automatically check for updates"), SettingsStore.DailyUpdateCheck, value =>
        {
            SettingsStore.DailyUpdateCheck = value;
            if (!value) ReleaseNotice.Cancel();
            label.Text = Hint();
        });
        page.Children.Add(DS.Section(Text("Windows 正式版", "Windows releases"), [daily, label, buttons]));

        var links = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        void Link(string title, Action click, string id, bool external = false)
        {
            var button = DS.PillButton(title, click, external ? "external" : null, id: id);
            button.Margin = new Thickness(3);
            links.Children.Add(button);
        }
        Link(Text("反馈问题", "Report an issue"), () => OpenLink("https://github.com/" + ReleaseCheck.Repo + "/issues", label), "about.issues", true);
        Link(Text("源代码", "Source code"), () => OpenLink("https://github.com/" + ReleaseCheck.Repo, label), "about.source", true);
        Link(Text("重看使用引导", "Replay tour"), () => { ReplayGuide = true; Close(); }, "about.tour");
        Link(Text("支持 DogSC 原作者", "Support DogSC’s author"), () => SupportSheet(this).ShowDialog(), "about.support");
        page.Children.Add(DS.Section(Text("开源与反馈", "Project and feedback"), [links]));
    }
}

internal sealed partial class AppSettingsData
{
    public bool DailyUpdateCheck { get; set; }
    public DateTimeOffset? LastReleaseCheck { get; set; }
}

internal static partial class SettingsStore
{
    internal static bool DailyUpdateCheck { get => data.DailyUpdateCheck; set { data.DailyUpdateCheck = value; Save(); } }
    internal static DateTimeOffset? LastReleaseCheck { get => data.LastReleaseCheck; set { data.LastReleaseCheck = value; Save(); } }
}

// Foreground launches only. No background service, automatic downloads,
// popups over a recording or announcements from worker / QA processes.
internal static class ReleaseNotice
{
    internal static ReleaseCheck.Info? Available { get; private set; }
    static CancellationTokenSource? pending;
    internal static void Cancel() => pending?.Cancel();
    internal static void Update(ReleaseCheck.Info? found)
    {
        Cancel();
        Available = found != null && found.Version > SettingsWindow.CurrentBuild ? found : null;
    }
    internal static async Task OnStartup()
    {
        var now = DateTimeOffset.UtcNow;
        if (pending != null || !ReleaseCheck.Due(SettingsStore.DailyUpdateCheck, SettingsStore.LastReleaseCheck, now)) return;
        SettingsStore.LastReleaseCheck = now;
        using var check = pending = new CancellationTokenSource();
        try
        {
            var latest = await ReleaseCheck.Fetch(check.Token);
            if (!check.IsCancellationRequested && SettingsStore.DailyUpdateCheck)
                Available = latest != null && latest.Version > SettingsWindow.CurrentBuild ? latest : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException) { }
        finally { pending = null; }
    }
}
