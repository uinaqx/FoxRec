using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed record AssistantOptions(string? Executable = null, string Model = "", string Effort = "")
{
    internal static bool ValidModel(string model) => model.Length <= 128 &&
        (model.Length == 0 || char.IsAsciiLetterOrDigit(model[0]) &&
            model.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':' or '/' or '@' or '[' or ']'));

    internal string? Find(string provider)
    {
        if (provider is not ("codex" or "claude" or "agy")) return null;
        if (!string.IsNullOrWhiteSpace(Executable))
            return Path.IsPathFullyQualified(Executable) && Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Executable) ? Executable : null;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string folder = dir.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            string candidate = Path.Combine(folder, provider + ".exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    internal string[] Arguments(string provider, string reply)
    {
        List<string> args = provider switch
        {
            "codex" => ["exec", "--sandbox", "read-only", "--skip-git-repo-check", "--ephemeral", "--output-last-message", reply],
            "claude" => ["-p", "--output-format", "text", "--tools", ""],
            "agy" => ["--mode", "plan", "-p", "Read the edit request on stdin. Reply with JSON only."],
            _ => throw new ArgumentException(nameof(provider))
        };
        if (provider != "agy")
        {
            if (!string.IsNullOrEmpty(Model) && ValidModel(Model)) args.AddRange(["--model", Model]);
            if (Effort is "low" or "medium" or "high" or "xhigh")
            {
                if (provider == "codex") args.AddRange(["--config", $"model_reasoning_effort=\"{Effort}\""]);
                else args.AddRange(["--effort", Effort]);
            }
        }
        if (provider == "codex") args.Add("-");
        return args.ToArray();
    }

    internal static string McpConfig() => JsonSerializer.Serialize(new { mcpServers = new { foxrec = new
        { command = Environment.ProcessPath, args = new[] { "--mcp" } } } }, Project.Json);
}

internal sealed partial class AppSettingsData
{
    public string AssistantProvider { get; set; } = "local";
    public Dictionary<string, AssistantOptions>? Assistants { get; set; }
}

internal static partial class SettingsStore
{
    internal static string AssistantProvider
    {
        get => data.AssistantProvider is "codex" or "claude" or "agy" ? data.AssistantProvider : "local";
        set { data.AssistantProvider = value; Save(); }
    }
    internal static AssistantOptions Assistant(string provider) => data.Assistants?.GetValueOrDefault(provider) ?? new();
    internal static void SetAssistant(string provider, AssistantOptions options)
    {
        if (provider is not ("codex" or "claude" or "agy") || Assistant(provider) == options) return;
        (data.Assistants ??= [])[provider] = options;
        Save();
    }
}

internal sealed partial class SettingsWindow
{
    void AssistantSettings(StackPanel page)
    {
        var provider = SettingsStore.AssistantProvider;
        (string Id, string Name, string? Icon)[] choices = [
            ("local", Text("本机", "Local"), null), ("codex", "Codex", null), ("claude", "Claude", null), ("agy", "Antigravity", null)];
        var rows = new List<UIElement> {
            DS.Segmented(choices, provider, v => { SettingsStore.AssistantProvider = v; Render(); }, true)
        };
        if (provider is "codex" or "claude")
        {
            var config = SettingsStore.Assistant(provider);
            var box = Field(Text("模型名称", "Model name"), "settings.ai.model", config.Model ?? "");
            var help = DS.Text("", 11.5, DS.TertiaryText);
            help.TextWrapping = TextWrapping.Wrap;
            void Update()
            {
                bool valid = AssistantOptions.ValidModel(box.Text.Trim());
                help.Text = valid ? Text("留空使用程序默认模型。思考强度取决于所选模型和程序版本。",
                    "Leave blank to use the CLI default. Effort levels depend on the model and CLI version.")
                    : Text("模型名无效，已保留上一次保存的值。", "Invalid model name. Kept the last saved value.");
                help.Foreground = valid ? DS.TertiaryText : DS.DestructiveInk;
            }
            void SaveModel()
            {
                string name = box.Text.Trim();
                if (AssistantOptions.ValidModel(name))
                    SettingsStore.SetAssistant(provider, SettingsStore.Assistant(provider) with { Model = name });
            }
            box.TextChanged += (_, _) => Update();
            box.LostKeyboardFocus += (_, _) => SaveModel();
            box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { SaveModel(); e.Handled = true; } };
            Update();
            rows.Add(DS.Text(Text("模型", "Model"), 12, DS.SecondaryText));
            rows.Add(box); rows.Add(help);
            rows.Add(DS.Text(Text("思考强度", "Reasoning effort"), 12, DS.SecondaryText));
            rows.Add(DS.Segmented([("", Text("默认", "Default"), (string?)null), ("low", Text("低", "Low"), null),
                ("medium", Text("中", "Medium"), null), ("high", Text("高", "High"), null), ("xhigh", Text("极高", "Extra high"), null)],
                config.Effort ?? "", v => { SaveModel(); SettingsStore.SetAssistant(provider, SettingsStore.Assistant(provider) with { Effort = v }); Render(); }, true));
        }
        else rows.Add(DS.InfoNote("shield", provider == "local"
            ? Text("在本机识别剪辑指令，无需登录。也可以在对话框切换到已安装的外部程序。",
                "Process editing commands locally without signing in. Switch to an installed assistant in chat.")
            : Text("Antigravity 使用本机程序中的模型设置。", "Antigravity uses its own model settings.")));
        page.Children.Add(DS.Section(Text("默认 AI", "Default assistant"), rows.ToArray()));

        UIElement CliRow(string id, string name)
        {
            var options = SettingsStore.Assistant(id);
            var path = options.Find(id);
            var choose = DS.PillButton(Text("选择程序…", "Choose app…"), () =>
            {
                var picker = new OpenFileDialog { Filter = "Windows executable|*.exe", FileName = id + ".exe" };
                if (picker.ShowDialog(this) != true) return;
                SettingsStore.SetAssistant(id, SettingsStore.Assistant(id) with { Executable = picker.FileName });
                Render();
            }, "folder", id: "settings.ai." + id);
            var row = new DockPanel();
            DockPanel.SetDock(choose, Dock.Right); row.Children.Add(choose);
            if (options.Executable != null)
            {
                var auto = DS.PillButton(Text("自动", "Auto"), () =>
                {
                    SettingsStore.SetAssistant(id, SettingsStore.Assistant(id) with { Executable = null }); Render();
                }, id: "settings.ai.reset." + id);
                auto.Margin = new Thickness(0, 0, 6, 0); DockPanel.SetDock(auto, Dock.Right); row.Children.Add(auto);
            }
            string? version = null;
            if (path != null) try { version = FileVersionInfo.GetVersionInfo(path).FileVersion; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            var group = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            group.Children.Add(DS.Text(name + (string.IsNullOrWhiteSpace(version) ? "" : "   " + version), 12.5, DS.PrimaryText, FontWeights.Medium));
            var detail = DS.Text(path ?? Text("未找到程序", "Executable not found"), 11, DS.TertiaryText);
            detail.ToolTip = path ?? options.Executable;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            group.Children.Add(detail); row.Children.Add(group);
            return row;
        }
        page.Children.Add(DS.Section(Text("本地 CLI 与版本", "Local CLI and version"),
            choices.Skip(1).Select(c => CliRow(c.Id, c.Name)).ToArray()));
        page.Children.Add(DS.Section(Text("在其他 AI 中编辑 FoxRec", "Edit from another assistant"), [
            DS.InfoNote("shield", Text("复制配置后，还需要在当前工程的剪辑助手里开启 MCP。修改工程与共享媒体仍需逐次确认。",
                "Enable MCP in the project assistant after copying the configuration. Project edits and media sharing require separate approval.")),
            DS.PillButton(Text("复制 MCP 配置", "Copy MCP configuration"), () =>
            {
                try { Clipboard.SetText(AssistantOptions.McpConfig()); }
                catch (System.Runtime.InteropServices.COMException) { MessageBox.Show(this, Text("剪贴板被占用，请重试。", "Clipboard busy. Try again.")); }
            }, "code", id: "settings.ai.copy")
        ]));
    }
}
