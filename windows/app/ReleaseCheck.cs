using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using static DogSC.L;

namespace DogSC;

// Manual checks only. The app neither runs an installer nor uses URLs from
// release bodies, asset metadata or project files.
internal static class ReleaseCheck
{
    const string Repo = "uinaqx/FoxRec";
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 2 * 1024 * 1024
    };
    internal static string Page(Version? version) => "https://github.com/" + Repo + "/releases" +
        (version == null ? "" : "/tag/windows-" + version.ToString(3));

    internal static Version? Latest(string json, string arch)
    {
        using var data = JsonDocument.Parse(json);
        Version? latest = null;
        foreach (var release in data.RootElement.EnumerateArray())
        {
            const string prefix = "windows-";
            if (release.ValueKind != JsonValueKind.Object ||
                !release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
                !release.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False ||
                !release.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
                tag.GetString() is not { } raw || !raw.StartsWith(prefix, StringComparison.Ordinal) ||
                !Version.TryParse(raw[prefix.Length..], out var parsed) || parsed.Build < 0 ||
                raw != prefix + parsed.ToString(3) || latest != null && parsed <= latest ||
                !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                continue;
            if (assets.EnumerateArray().Any(asset => asset.ValueKind == JsonValueKind.Object &&
                asset.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
                name.GetString() == $"FoxRec-Windows-{arch}-compact-Setup.exe" &&
                asset.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.String && state.GetString() == "uploaded" &&
                asset.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out long bytes) && bytes > 0))
                latest = parsed;
        }
        return latest;
    }

    internal static async Task<Version?> Fetch(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases?per_page=30");
        request.Headers.UserAgent.ParseAdd("FoxRec-Windows");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return Latest(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false),
            RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64");
    }
}

internal sealed partial class SettingsWindow
{
    void ReleaseControls(StackPanel page)
    {
        var label = DS.Text(Text("点击检查时才会访问 GitHub 的公开版本列表。", "Only a manual check contacts GitHub for public releases."), 12, DS.SecondaryText);
        label.TextWrapping = TextWrapping.Wrap;
        Version? target = null;
        async void Check()
        {
            var check = RecorderIsland.FindButton(this, "updates.check");
            if (check == null || !check.IsEnabled) return;
            check.IsEnabled = false;
            using var stop = new CancellationTokenSource();
            void Cancel(object? sender, EventArgs e) => stop.Cancel();
            Closed += Cancel;
            label.Text = Text("正在检查 Windows 正式版…", "Checking Windows releases…");
            try
            {
                target = await ReleaseCheck.Fetch(stop.Token);
                var local = typeof(App).Assembly.GetName().Version;
                label.Text = target == null ? Text("尚未找到适用于当前架构的正式版。", "No stable release found for this architecture.") :
                    target > local ? Text($"发现新版本 {target}，可在发布页查看更新。", $"Version {target} is available on the releases page.") :
                    Text($"当前已是最新版本。正式版 {target}", $"Up to date. Latest stable version {target}");
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
            {
                target = null;
                label.Text = Text("暂时无法检查更新，可直接查看发布页。", "Could not check for updates. Open the releases page to check manually.");
            }
            finally { Closed -= Cancel; check.IsEnabled = true; }
        }
        void Open()
        {
            try { Process.Start(new ProcessStartInfo(ReleaseCheck.Page(target)) { UseShellExecute = true }); }
            catch (Exception) { label.Text = ReleaseCheck.Page(target); }
        }
        var buttons = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        var update = DS.PillButton(Text("检查更新", "Check for updates"), Check, "refresh", id: "updates.check");
        update.Margin = new Thickness(0, 0, 5, 0); buttons.Children.Add(update);
        buttons.Children.Add(DS.PillButton(Text("查看发布页", "View releases"), Open, "external", id: "updates.open"));
        page.Children.Add(DS.Section(Text("Windows 正式版", "Windows releases"), [label, buttons]));
    }
}
