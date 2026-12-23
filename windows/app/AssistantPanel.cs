using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    string assistantRequest = "", assistantMessage = "", assistantLanguage = English ? "auto" : "zh", provider = "local";
    byte[]? proposalBase;
    EditPlan? proposal, review;
    readonly HashSet<int> skippedEdits = [];
    long? appliedUndo;
    string? appliedRevision;
    int reviewPage;
    bool CanUndoProposal => appliedUndo != null && appliedRevision == revision && pendingUndo == null &&
        operation == null && appliedUndo == undo.Head;
    void UndoProposal()
    {
        if (!CanUndoProposal)
        {
            ShowToast(Text("已有新的编辑，请先检查撤销顺序。", "Later edits exist. Check your undo order first."));
            return;
        }
        Undo();
    }

    void AppliedPlan(EditPlan plan, byte[] before, long serial)
    {
        if (undo.Serial != serial + 1 || !undo.Peek().AsSpan().SequenceEqual(before))
        {
            appliedRevision = null; appliedUndo = null;
            assistantMessage = Text("未产生新的修改。", "No changes were made.");
            return;
        }
        appliedUndo = undo.Head;
        appliedRevision = revision;
        string details = string.Join("  ·  ", plan.Operations.GroupBy(o => o.Kind)
            .Select(group => $"{EditLabel(group.Key)} {group.Count()}"));
        assistantMessage = Text($"已应用 {plan.Operations.Count} 项修改", $"Applied {plan.Operations.Count} edits") + "\n" + details;
        RecordTurn(plan.Operations);
    }
    static string EditLabel(string kind) => kind switch
    {
        "patch" => Text("修改片段", "Update item"), "removeItem" => Text("移除片段", "Remove item"),
        "setting" => Text("工程设置", "Project setting"), "score" => Text("合成音效", "Synthesize sound"),
        "captionList" => Text("替换字幕", "Replace captions"),
        "solid" => Text("插入色卡", "Colour card"),
        "asset" => Text("放置素材", "Place asset"),
        "graphic" => Text("生成动效", "Graphic"), "marker" => Text("标记", "Marker"), "3d" => Text("屏幕 3D", "Screen 3D"),
        "cut" => Text("删剪", "Cut"), "zoom" => Text("运镜", "Zoom"), "title" => Text("文字", "Text"),
        "duck" => Text("压低背景", "Duck"), "level" => Text("调节响度", "Level"), "translate" => Text("翻译", "Translate"),
        "sound" => Text("音效", "Sound"), "narrate" => Text("配音", "Narration"),
        "correct" => Text("校对", "Correct"), "caption" => Text("字幕", "Caption"), _ => LayerTitle(kind)
    };
    string? lastRequest;
    readonly Dictionary<string, string> cliPaths = new();
    bool translation;
    double gapThreshold = .9;
    void ResetAssistant()
    {
        RevokeReview(); bridge?.Dispose(); bridge = null; sharePointer = false;
        revision = Guid.NewGuid().ToString("N");
        history = doc == null ? null : new AssistantHistory(doc.ProjectFile);
        shownTurn = null; showAssistantTools = false;
        assistantRequest = assistantMessage = "";
        appliedUndo = null; appliedRevision = null; reviewPage = 0;
        proposalBase = null; proposal = null; review = null; skippedEdits.Clear(); lastRequest = null;
    }

    void AssistantPanel(StackPanel body)
    {
        if (ShowReviewCard(body)) return;
        AssistantHeader(body);
        if (handoff?.Ready == true && operation == null)
            body.Children.Add(DS.PillButton(Text("清除本次共享", "Clear shared result"),
                () => { RevokeReview(); assistantMessage = ""; RenderSidePanel(); }, "shield", id: "assistant.review.clear"));
        if (!string.IsNullOrWhiteSpace(lastRequest) && (shownTurn == null || lastRequest != shownTurn.Question ||
            shownTurn.Reply == assistantMessage)) Question(body, lastRequest);
        if (operation != null)
        {
            var busy = DS.Text(assistantMessage, 12, DS.SecondaryText); busy.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(DS.Section(null, [busy, new ProgressBar { IsIndeterminate = true, Height = 4 },
                DS.PillButton(Text("取消", "Cancel"), () => operation?.Cancel(), "stop")]));
            return;
        }
        if (assistantMessage.Length > 0)
        {
            var reply = DS.Text(assistantMessage, 12, DS.PrimaryText); reply.TextWrapping = TextWrapping.Wrap;
            if (proposal == null && CanUndoProposal)
                body.Children.Add(DS.Section(null, [reply, DS.PillButton(Text("撤销本次修改", "Undo these changes"),
                    UndoProposal, "undo", id: "assistant.undo")]));
            else body.Children.Add(DS.Section(null, [reply]));
            if (shownTurn != null && shownTurn.Reply == assistantMessage) ReplyTools(body, shownTurn);
        }
        if (proposal != null)
        {
            var plan = proposal;
            var summary = new StackPanel();
            if (!ReferenceEquals(plan, review)) { skippedEdits.Clear(); reviewPage = 0; review = plan; }
            const int pageSize = 32;
            int pages = Math.Max(1, (plan.Operations.Count + pageSize - 1) / pageSize);
            reviewPage = Math.Clamp(reviewPage, 0, pages - 1);
            var chosen = DS.Text("", 11, DS.SecondaryText);
            var apply = DS.PillButton(Text("应用方案", "Apply changes"), ApplyProposal, "check", "primary", "assistant.apply");
            void RefreshCount()
            {
                chosen.Text = Text($"已选 {plan.Operations.Count - skippedEdits.Count} / {plan.Operations.Count} 项",
                    $"Selected {plan.Operations.Count - skippedEdits.Count} / {plan.Operations.Count}");
                apply.IsEnabled = skippedEdits.Count < plan.Operations.Count;
            }
            RefreshCount();
            for (int index = reviewPage * pageSize; index < Math.Min(plan.Operations.Count, (reviewPage + 1) * pageSize); ++index)
            {
                int number = index;
                var entry = plan.Operations[number];
                string label = EditLabel(entry.Kind);
                if (entry.Kind == "solid") label += $"  {Timecode(entry.Start)}  ·  {entry.Amount:0.##} s  {entry.Accent ?? "#000000"}";
                string range = entry.Cue > 0 ? $"#{entry.Cue}" : entry.End > entry.Start ? $"{Timecode(entry.Start)} – {Timecode(entry.End)}" : entry.Kind == "marker" ? Timecode(entry.Start) : "";
                var line = DS.Text($"{label}   {range}", 11, DS.SecondaryText); line.Margin = new Thickness(0, 3, 0, 2);
                var check = new CheckBox
                {
                    IsChecked = !skippedEdits.Contains(number), Content = line, Focusable = true,
                    VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 0)
                };
                check.Click += (_, _) =>
                {
                    if (check.IsChecked == true) skippedEdits.Remove(number); else skippedEdits.Add(number);
                    RefreshCount();
                };
                var row = new DockPanel();
                if (entry.End > entry.Start || entry.Cue > 0 || entry.Kind is "narrate" or "marker" or "solid")
                {
                    var locate = Tool("target", Text("在时间线上查看", "Locate on timeline"), _ =>
                    {
                        if (doc == null) return;
                        PausePlayer();
                        double at = entry.Cue > 0 && entry.Cue <= doc.Captions.Count ? doc.Captions[entry.Cue - 1].Start : entry.Start;
                        SetTime(at, true); QueueStill(true);
                    });
                    DockPanel.SetDock(locate, Dock.Right); row.Children.Add(locate);
                }
                row.Children.Add(check); summary.Children.Add(row);
                if (entry.Text is { Length: > 0 } text)
                {
                    if (entry.Kind == "graphic")
                    {
                        var style = MotionTemplate.All(English).First(a => a.Key == entry.Style);
                        string badge = string.Join("  ·  ", new[] { style.Name, entry.Badge, entry.Accent }.Where(v => !string.IsNullOrEmpty(v)));
                        var type = DS.Text(badge, 11, DS.Highlight); type.TextWrapping = TextWrapping.Wrap;
                        type.Margin = new Thickness(18, 0, 0, 2); summary.Children.Add(type);
                        if (entry.Subtitle?.Length > 0) text += "\n" + entry.Subtitle;
                    }
                    var content = DS.Text(text, 12, DS.PrimaryText);
                    content.TextWrapping = TextWrapping.Wrap;
                    content.Margin = new Thickness(18, 0, 0, 3);
                    summary.Children.Add(content);
                }
                if (entry.Captions != null || entry.Score != null)
                {
                    summary.Children.Add(DS.Disclosure(Text("查看明细", "Show details"), "", () =>
                    {
                        var lines = entry.Captions != null
                            ? entry.Captions.Select(c => $"{Timecode(c.Start)} – {Timecode(c.End)}\n{c.Text}")
                            : entry.Score!.Events.Select(e => $"{e.At:0.000} s   {e.Type}   {e.Length:0.00} s   {e.Volume:P0}   " +
                                $"{e.Pitch ?? SoundSynth.Frequency(e.Type):0.##} Hz   {Text("声像", "Pan")} {e.Pan:+0.00;-0.00;0}");
                        return new TextBox { Text = string.Join("\n\n", lines), IsReadOnly = true,
                            MaxHeight = 230, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            Background = DS.PanelSurface, Foreground = DS.PrimaryText, Padding = new Thickness(6) };
                    }));
                }
            }
            var options = new List<FrameworkElement>();
            var meter = new DockPanel();
            var all = SwiftViews.Hit(Text("全选", "Select all"), "assistant.selectAll",
                DS.Text(Text("全选", "All"), 11.5, DS.Highlight), _ => { skippedEdits.Clear(); RenderSidePanel(); });
            var clear = SwiftViews.Hit(Text("全不选", "Deselect all"), "assistant.selectNone",
                DS.Text(Text("全不选", "None"), 11.5, DS.Highlight), _ =>
                {
                    skippedEdits.UnionWith(Enumerable.Range(0, plan.Operations.Count));
                    RenderSidePanel();
                });
            all.Margin = new Thickness(6, 0, 10, 0);
            DockPanel.SetDock(clear, Dock.Right); DockPanel.SetDock(all, Dock.Right);
            meter.Children.Add(clear); meter.Children.Add(all); meter.Children.Add(chosen);
            options.Add(meter);
            options.Add(new ScrollViewer { Content = summary, MaxHeight = 186, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            if (pages > 1)
            {
                var pager = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                var prev = Tool("chevronLeft", Text("上一页", "Previous page"), _ => { --reviewPage; RenderSidePanel(); });
                var next = Tool("chevron", Text("下一页", "Next page"), _ => { ++reviewPage; RenderSidePanel(); });
                prev.IsEnabled = reviewPage > 0; next.IsEnabled = reviewPage < pages - 1;
                pager.Children.Add(prev);
                pager.Children.Add(DS.Text($" {reviewPage + 1} / {pages} ", 11, DS.SecondaryText));
                pager.Children.Add(next); options.Add(pager);
            }
            options.Add(apply);
            options.Add(DS.PillButton(Text("放弃方案", "Dismiss"), () =>
            {
                proposal = null; proposalBase = null; review = null; skippedEdits.Clear();
                assistantMessage = Text("已放弃方案，时间线没有改变。", "Dismissed without changing the timeline."); RecordTurn(); RenderSidePanel();
            }));
            body.Children.Add(DS.Section(Text("复核方案", "Review changes"), options.ToArray()));
        }
        if (proposal != null) return;
        bool compact = history?.Active.Turns.Count > 0 || assistantMessage.Length != 0;
        if (!showAssistantTools && compact)
        {
            body.Children.Add(DS.PillButton(Text("口播、校对和连接设置", "Speech & tools"),
                () => { showAssistantTools = true; RenderSidePanel(); sideScroll?.ScrollToEnd(); }, "sliders", id: "assistant.tools"));
            return;
        }
        body.Children.Add(DS.Section(Text("本机口播剪辑", "On-device speech editing"), [
            DS.Segmented([("auto", Text("自动", "Auto"), (string?)null), ("zh", Text("中文", "Chinese"), (string?)null), ("en", Text("英语", "English"), (string?)null)],
                assistantLanguage, v => { assistantLanguage = v; RenderSidePanel(); }),
            DS.ToggleRow(Text("附加英语译文", "Include English translation"), translation, v => translation = v),
            DS.BarSlider(Text("长停顿阈值", "Minimum pause"), gapThreshold, .5, 3, .1, n => $"{n:0.0} s", n => gapThreshold = n),
            DS.PillButton(Text("精简停顿并生成字幕", "Trim & caption"), () => RunSpeech(true, true), "scissors", "primary", "assistant.speechEdit"),
            DS.PillButton(Text("仅生成字幕", "Captions only"), Transcribe, "waveform"),
            DS.PillButton(Text("仅检测长停顿", "Find pauses only"), () => RunSpeech(true), "scissors"),
            DS.PillButton(Text("复核重复句和语气词", "Repeats & fillers"), () =>
            {
                provider = "local"; assistantRequest = Text("精简口播", "remove fillers"); LocalPlan();
            }, "list", id: "assistant.repeats")
        ]));
        if (provider == "local")
        {
            body.Children.Add(DS.InfoNote("shield", Text("本机指令只使用当前项目。输入“放大 1.5”“标题 你好”或“标记 开场”，按 Ctrl + Enter 复核。每行一条。",
                "Local commands use this project only. Try “zoom 1.5”, “title Hello” or “marker Intro”. Use one line per command. Ctrl + Enter to review.")));
            if (!showAssistantTools)
            {
                body.Children.Add(DS.PillButton(Text("连接外部助手或 MCP", "Connect a CLI or MCP"), () =>
                { showAssistantTools = true; RenderSidePanel(); sideScroll?.ScrollToEnd(); }, "link"));
                return;
            }
        }
        var cli = CurrentCli();
        var configure = DS.PillButton(cli == null ? Text("选择本机程序…", "Choose CLI executable…") : Path.GetFileName(cli), PickCli, "folder");
        configure.ToolTip = cli; configure.IsEnabled = provider != "local";
        body.Children.Add(DS.Section(Text("外部 AI 助手", "External assistant"), [
            DS.Segmented([("codex", "Codex", (string?)null), ("claude", "Claude", (string?)null), ("agy", "Antigravity", (string?)null)],
                provider, key => { provider = key; RenderSidePanel(); }),
            configure
        ]));
        var allowPointer = DS.ToggleRow(Text("共享录屏的光标与点击位置", "Share recorded pointer positions"), sharePointer,
            value => sharePointer = value && bridge != null);
        allowPointer.Visibility = bridge == null ? Visibility.Collapsed : Visibility.Visible;
        body.Children.Add(DS.Section("MCP", [
            DS.ToggleRow(Text("允许本机 MCP 协作", "Allow local MCP"), bridge != null, ToggleBridge),
            allowPointer,
            DS.InfoNote("shield", Text("仅当前项目。本机同用户进程可读字幕、时间线和素材编号、类型、尺寸。修改、共享画面和语音、导入与下载需逐次确认。",
                "Local processes running as you can read this project's captions, timing, asset IDs, types and dimensions. Edits, frames, speech, imports and downloads require separate approval.")),
            DS.PillButton(Text("复制 MCP 配置", "Copy MCP config"), () =>
            {
                System.Windows.Clipboard.SetText(JsonSerializer.Serialize(new { mcpServers = new { foxrec = new
                    { command = Environment.ProcessPath, args = new[] { "--mcp" } } } }, Project.Json));
                ShowToast(Text("已复制配置", "Configuration copied"));
            }, "code")
        ]));
    }

    FrameworkElement ComposePrompt()
    {
        var request = Input(assistantRequest, Text("剪辑指令", "Editing instructions"), true);
        request.TextChanged += (_, _) => assistantRequest = request.Text;
        request.BorderThickness = new Thickness(0); request.MinHeight = 42; request.MaxHeight = 76;
        request.Padding = new Thickness(4); request.Background = System.Windows.Media.Brushes.Transparent;
        request.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter && System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control))
            { AskAssistant(); e.Handled = true; }
        };
        var hint = DS.Text(Text("想怎么剪…", "Describe your edit…"), 12, DS.TertiaryText);
        hint.Margin = new Thickness(4); hint.VerticalAlignment = VerticalAlignment.Top; hint.IsHitTestVisible = false;
        var field = new Grid();
        field.Children.Add(request); field.Children.Add(hint);
        void Placeholder() => hint.Visibility = request.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        request.TextChanged += (_, _) => Placeholder(); Placeholder();
        var row = new DockPanel { Height = 32 };
        var settings = Tool("plus", Text("添加本机指令", "Insert local command"), b => Menu(b, [
            (Text("整理口播", "Edit speech"), () => SuggestLocal(Text("精简停顿并生成字幕", "speech edit"))),
            (Text("复核重复句和语气词", "Review repeats and fillers"), () => SuggestLocal(Text("精简口播", "remove fillers"))),
            (Text("步骤角标", "Step graphic"), () => SuggestLocal(Text("步骤 先听一遍原声 | 标记停顿 | 01", "step Listen first | Mark the pauses | 01"))),
            (Text("章节片头", "Chapter graphic"), () => SuggestLocal(Text("片头 从这里开始 | 录制和剪辑 | 第一章", "chapter Start here | Record and edit | CHAPTER 01"))),
            (Text("人物名条", "Lower third"), () => SuggestLocal(Text("名条 林小夏 | 视频创作者 | 主讲", "lower Alex Lin | Creator | HOST"))),
            (Text("标题", "Title"), () => SuggestLocal(Text("标题 你好", "title Hello"))),
            (Text("添加章节标记", "Add chapter marker"), () => SuggestLocal(Text("标记 第一章", "marker Chapter 1"))),
            (Text("插入两秒黑场", "Insert black for two seconds"), () => SuggestLocal(Text("黑场 2", "black 2"))),
            (Text("缓缓推进", "Slow push"), () => SuggestLocal("3d 1.4")),
            (Text("响度均衡并压低背景音", "Level voice and duck music"), () => SuggestLocal(Text("响度均衡\n压低背景音", "level\nduck"))),
            (Text("马赛克", "Pixelate"), () => SuggestLocal(Text("马赛克", "pixelate")))
        ]));
        row.Children.Add(settings);
        var send = DS.PillButton(Text("发送", "Send"), AskAssistant, variant: "primary", id: "assistant.send");
        send.ToolTip = Text("生成剪辑方案", "Suggest edits") + "  ·  Ctrl + Enter";
        DockPanel.SetDock(send, Dock.Right); row.Children.Add(send);
        string name = EngineName;
        var providerLabel = new StackPanel { Orientation = Orientation.Horizontal };
        providerLabel.Children.Add(DS.Text(name, 11.5, DS.SecondaryText));
        var dropdown = SwiftViews.Shared.Icon("chevronDown", 9, DS.TertiaryText);
        dropdown.Margin = new Thickness(5, 0, 0, 0);
        providerLabel.Children.Add(dropdown);
        var engine = SwiftViews.Hit(name, "assistant.provider", providerLabel, b =>
            Menu(b, new[] { (Text("本机指令", "Local commands"), "local"), ("Codex", "codex"), ("Claude", "claude"), ("Antigravity", "agy") }.Select(p =>
                (p.Item1, (Action)(() => { provider = p.Item2; RenderSidePanel(); })))));
        row.Children.Add(engine);
        var body = new StackPanel(); body.Children.Add(field); body.Children.Add(row);
        return new Border { Background = DS.PanelRaised, BorderBrush = DS.Hairline, BorderThickness = new Thickness(1),
            Margin = new Thickness(10, 6, 10, 10), CornerRadius = new CornerRadius(13), Padding = new Thickness(8, 6, 8, 8),
            Child = body, Effect = DS.SoftShadow(10, 3, .08) };
    }

    string? CurrentCli()
    {
        if (provider == "local") return null;
        if (cliPaths.TryGetValue(provider, out var path) && File.Exists(path)) return path;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(dir)) continue;
            string candidate = Path.Combine(dir, provider + ".exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
    void PickCli()
    {
        var d = new OpenFileDialog { Filter = "Windows executable|*.exe", FileName = provider + ".exe" };
        if (d.ShowDialog(this) == true) { cliPaths[provider] = d.FileName; RenderSidePanel(); }
    }
    async void ApplyProposal()
    {
        if (proposal == null || doc == null || operation != null) return;
        if (proposalBase == null || !proposalBase.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson)))
        {
            proposal = null;
            assistantMessage = Text("时间线已修改，请重新生成方案。", "The timeline changed. Generate a new proposal.");
            RenderSidePanel(); return;
        }
        var plan = proposal with
        {
            PartialCaptions = skippedEdits.Any(i => i < proposal.Operations.Count && proposal.Operations[i].Kind == "caption"),
            Operations = proposal.Operations.Where((_, i) => !skippedEdits.Contains(i)).ToList()
        };
        if (plan.Operations.Count == 0) { ShowToast(Text("请勾选要应用的操作。", "Choose at least one edit.")); return; }
        var next = doc.Snapshot();
        using var src = new CancellationTokenSource();
        using var batch = new Imports(next, src.Token);
        try
        {
            PausePlayer();
            if (plan.Operations.Any(o => o.Kind is "sound" or "score" or "narrate" or "graphic" or "solid"))
            {
                operation = src;
                assistantMessage = plan.Operations.Any(o => o.Kind is "graphic" or "solid") ?
                    Text("正在本机生成画面素材…", "Creating visuals locally…") : Text("正在生成本地音频…", "Creating audio locally…");
                RenderSidePanel();
                await Task.Run(() => plan.Apply(next, batch), src.Token);
                src.Token.ThrowIfCancellationRequested();
                operation = null;
            }
            else plan.Apply(next);
            next.Validate();
            var before = proposalBase!;
            long undoCount = undo.Serial;
            proposal = null; proposalBase = null; review = null; skippedEdits.Clear(); ClearSecondarySelection();
            Change(() => doc.Restore(next), retime: false);
            if (ReferenceEquals(doc.Layers, next.Layers)) batch.Commit();
            AppliedPlan(plan, before, undoCount);
        }
        catch (OperationCanceledException) { assistantMessage = Text("已取消", "Cancelled"); }
        catch (Exception ex) { assistantMessage = ex.Message; }
        finally { if (operation == src) operation = null; RenderSidePanel(); if (sideMode == "ai") sideScroll?.ScrollToEnd(); }
    }
    async void AskAssistant()
    {
        if (doc == null || operation != null) return;
        if (proposal != null) return;
        if (provider == "local") { LocalPlan(); return; }
        var cli = CurrentCli();
        if (cli == null) { PickCli(); return; }
        if (string.IsNullOrWhiteSpace(assistantRequest)) { ShowToast(Text("请填写剪辑指令。", "Enter editing instructions.")); return; }
        var context = history?.Active.Turns.TakeLast(4).ToArray() ?? [];
        if (MessageBox.Show(this, Text($"将剪辑指令、最近 {context.Length} 轮对话、时间线和字幕交给以下程序？程序可能使用在线服务。FoxRec 不会附加音视频。",
            $"Share instructions, the last {context.Length} turns, timeline and captions with the program below? It may use an online service. No audio or video is attached.") +
            "\n\n" + cli, "FoxRec", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        PausePlayer();
        var p = doc.Snapshot(); double time = seek.Value;
        using var src = operation = new CancellationTokenSource();
        appliedRevision = null; appliedUndo = null;
        proposal = null; proposalBase = JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson);
        var range = Range;
        lastEngine = EngineName; shownTurn = null; lastRequest = assistantRequest;
        assistantMessage = Text("正在生成剪辑方案…", "Generating a proposal…"); RenderSidePanel();
        try
        {
            var result = await Task.Run(() => EditPlan.Ask(cli, provider, p, assistantRequest, time, src.Token, context, range), src.Token);
            proposal = result.Operations.Count == 0 ? null : result;
            assistantMessage = result.Summary ?? ""; assistantRequest = "";
            if (proposal == null) RecordTurn();
        }
        catch (OperationCanceledException) { assistantMessage = Text("已取消", "Cancelled"); }
        catch (Exception e) { assistantMessage = e.Message; }
        finally { if (operation == src) operation = null; RenderSidePanel(); if (sideMode == "ai") sideScroll?.ScrollToEnd(); }
    }
    void Transcribe() => RunSpeech(false);
    async void RunSpeech(bool findPauses, bool withCaptions = false)
    {
        if (doc == null || operation != null) return;
        PausePlayer();
        var current = doc;
        var p = doc.Snapshot();
        using var src = operation = new CancellationTokenSource();
        appliedRevision = null; appliedUndo = null;
        proposal = null; proposalBase = JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson);
        lastEngine = Text("本机语音", "Local speech"); shownTurn = null;
        lastRequest = withCaptions ? Text("精简停顿并生成字幕", "Trim pauses and add captions") :
            findPauses ? Text("检测长停顿", "Find pauses") : Text("生成字幕", "Generate captions");
        assistantMessage = findPauses && !withCaptions ? Text("正在检测长停顿…", "Finding pauses…") : Text("正在本机识别语音…", "Transcribing locally…");
        OpenSide("ai");
        try
        {
            var mode = findPauses && !withCaptions ? "pauses" : translation ? "bilingual" : "speech";
            var segments = await Task.Run(() => Speech.Analyze(p, mode, assistantLanguage, src.Token), src.Token);
            src.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(doc, current)) return;
            if (segments.Count == 0) { assistantMessage = Text("未检测到语音，请检查音轨。", "No speech found. Check the audio tracks."); return; }
            if (findPauses)
            {
                var plan = EditPlan.SpeechEdit(doc, segments, gapThreshold, withCaptions);
                assistantMessage = plan.Operations.Count == 0 ? Text("没有需要修改的内容。", "No changes suggested.") : plan.Summary;
                if (plan.Operations.Count > 0) { plan.Validate(doc); proposal = plan; }
            }
            else
            {
                var cues = Speech.Cues(segments, doc.Length);
                if (cues.Count == 0) { assistantMessage = Text("没有识别出有效字幕。", "No captions recognized."); return; }
                operation = null; ClearSecondarySelection();
                assistantMessage = Text($"已识别 {cues.Count} 条字幕，保留手动修订。", $"Recognized {cues.Count} cues. Manual changes preserved.");
                Change(() => { doc.Captions = Subtitles.Merge(doc.Captions, cues); doc.CaptionStyle.Visible = true; });
                RecordTurn();
                captionQuery = ""; longCaptionsOnly = false;
                OpenSide("captions");
                if (doc.Captions.Count > 0) SelectCue(doc.Captions[0]);
                ShowToast(assistantMessage);
            }
        }
        catch (OperationCanceledException) { assistantMessage = Text("已取消", "Cancelled"); }
        catch (Exception e) { assistantMessage = e.Message; }
        finally { if (operation == src) operation = null; RenderSidePanel(); if (sideMode == "ai") sideScroll?.ScrollToEnd(); }
    }
}
