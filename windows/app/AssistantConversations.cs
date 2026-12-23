using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    AssistantHistory? history;
    AssistantTurn? shownTurn;
    string lastEngine = "";
    bool showAssistantTools;
    string EngineName => provider switch
    {
        "codex" => "Codex", "claude" => "Claude", "agy" => "Antigravity", _ => Text("本机指令", "Local commands")
    };
    void RecordTurn(IEnumerable<Proposal>? operations = null)
    {
        if (history == null || string.IsNullOrWhiteSpace(lastRequest) || string.IsNullOrWhiteSpace(assistantMessage)) return;
        string[]? actions = operations?.GroupBy(o => o.Kind).Select(g => $"{EditLabel(g.Key)}  ·  {g.Count()}").ToArray();
        history.Add(lastRequest, assistantMessage, lastEngine, actions);
        shownTurn = history.Active.Turns.Last();
        if (history.Error != null) ShowToast(history.Error);
    }
    void SwitchThread(Action change)
    {
        if (proposal != null || operation != null) return;
        change();
        appliedRevision = null; appliedUndo = null;
        shownTurn = null; lastRequest = null; assistantRequest = assistantMessage = "";
        showAssistantTools = false;
        RenderSidePanel(); sideScroll?.ScrollToEnd();
    }

    void AssistantHeader(StackPanel body)
    {
        if (history == null) return;
        var chats = Tool("clock", Text("历史对话", "Conversations"), b =>
        {
            var choices = new List<(string, Action)>();
            foreach (var thread in history.Threads.Where(t => t.Turns.Count > 0))
            {
                string name = thread.Title;
                if (name.Length > 31) name = name[..30] + "…";
                choices.Add(($"{thread.Turns.Last().Time:MM/dd}   {name}", () => SwitchThread(() => history.Select(thread.Id))));
            }
            choices.Add((Text("新对话", "New chat"), () => SwitchThread(history.New)));
            Menu(b, choices);
        });
        AutomationProperties.SetAutomationId(chats, "assistant.history");
        var start = Tool("plus", Text("新对话", "New chat"), _ => SwitchThread(history.New));
        AutomationProperties.SetAutomationId(start, "assistant.new");
        var more = Tool("settings", Text("助手设置", "Assistant options"), b =>
        {
            var items = new List<(string, Action)>
            {
                (showAssistantTools ? Text("收起工具", "Hide tools") : Text("口播和连接设置", "Speech and connections"),
                    () => { showAssistantTools = !showAssistantTools; RenderSidePanel(); sideScroll?.ScrollToEnd(); }),
                (history.Remember ? Text("关闭并清除本机历史", "Turn off and clear local history") : Text("在本机记住对话", "Remember chats locally"),
                    () =>
                    {
                        if (history.Remember && MessageBox.Show(this, Text("删除当前项目保存在电脑上的对话记录？当前窗口仍可查看。",
                            "Delete saved chats for this project from this PC? They remain available until you close the project."),
                            "FoxRec", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                        try
                        {
                            history.SetPersistence(!history.Remember);
                            ShowToast(history.Error ?? (history.Remember ? Text("仅当前 Windows 用户可读取本机历史", "History saved for this Windows user") :
                                Text("已切换为临时对话", "Using temporary chats")));
                        }
                        catch (Exception ex) { Error(ex); }
                    })
            };
            if (history.Active.Turns.Count > 0) items.Add((Text("删除当前对话", "Delete this chat"), () =>
            {
                if (MessageBox.Show(this, Text("确认删除当前对话？时间线不会改变。", "Delete this conversation? The timeline will stay as it is."),
                    "FoxRec", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
                    SwitchThread(history.DeleteCurrent);
            }));
            Menu(b, items);
        });
        chats.IsEnabled = start.IsEnabled = more.IsEnabled = proposal == null && operation == null;
        string heading = history.Active.Title.Length > 0 ? history.Active.Title : Text("剪辑助手", "Editing assistant");
        var title = Heading(heading, chats, start, more);
        DockPanel.SetDock(title, Dock.Top); body.Children.Add(title);
        if (history.Error != null) body.Children.Add(DS.InfoNote("warning", history.Error));
        var turns = history.Active.Turns;
        foreach (var turn in turns.TakeLast(12))
        {
            if (ReferenceEquals(turn, shownTurn) && lastRequest == turn.Question && assistantMessage == turn.Reply && operation == null) continue;
            Question(body, turn.Question);
            var content = DS.Text(turn.Reply, 12, DS.PrimaryText); content.TextWrapping = TextWrapping.Wrap; content.LineHeight = 19;
            body.Children.Add(content);
            ReplyTools(body, turn);
        }
    }

    static void Question(StackPanel body, string request)
    {
        var text = DS.Text(request, 12, DS.PrimaryText);
        text.TextWrapping = TextWrapping.Wrap;
        text.LineHeight = 18;
        body.Children.Add(new Border { Background = DS.ControlWell, CornerRadius = new CornerRadius(12), Child = text,
            Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(22, 2, 0, 10), HorizontalAlignment = HorizontalAlignment.Right });
    }

    void ReplyTools(StackPanel body, AssistantTurn turn)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
        bar.Children.Add(DS.Text($"{turn.Engine}  ·  {turn.Time:HH:mm}   ", 10.5, DS.TertiaryText));
        bar.Children.Add(Tool("paste", Text("复制回答", "Copy reply"), _ =>
        {
            try { Clipboard.SetText(turn.Reply); ShowToast(Text("已复制", "Copied")); }
            catch (System.Runtime.InteropServices.ExternalException) { ShowToast(Text("剪贴板正忙", "Clipboard busy")); }
        }));
        if (operation == null && proposal == null) bar.Children.Add(Tool("refresh", Text("放回输入框", "Reuse request"), _ =>
        {
            assistantRequest = turn.Question;
            RenderSidePanel();
        }));
        body.Children.Add(bar);
        if (turn.Actions.Length == 0) return;
        var panel = new StackPanel();
        foreach (string label in turn.Actions) panel.Children.Add(DS.Text(label, 11.5, DS.SecondaryText));
        var log = new Expander
        {
            Header = DS.Text(Text("操作记录", "Edits") + $"   {turn.Actions.Length}", 11.5, DS.PrimaryText, FontWeights.Medium),
            Content = panel, Background = DS.PanelRaised, BorderBrush = DS.Hairline, BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(8, 5, 8, 8)
        };
        body.Children.Add(log);
    }

    void SuggestLocal(string request)
    {
        provider = "local"; assistantRequest = request; RenderSidePanel();
    }

    void LocalPlan()
    {
        if (doc == null || operation != null || proposal != null || string.IsNullOrWhiteSpace(assistantRequest)) return;
        string request = assistantRequest.Trim();
        string command = request.ToLowerInvariant();
        if (command is "生成字幕" or "captions" or "检测停顿" or "pauses" or "精简停顿并生成字幕" or "speech edit")
        {
            assistantRequest = "";
            RunSpeech(command is not ("生成字幕" or "captions"), command is "精简停顿并生成字幕" or "speech edit");
            return;
        }
        PausePlayer();
        appliedRevision = null; appliedUndo = null;
        lastRequest = request; lastEngine = EngineName; shownTurn = null;
        try
        {
            var result = LocalPlans.Build(doc, request, seek.Value, Range);
            result.Validate(doc);
            proposalBase = JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson);
            proposal = result.Operations.Count == 0 ? null : result;
            assistantMessage = result.Summary;
            assistantRequest = "";
            if (proposal == null) RecordTurn();
        }
        catch (Exception e) { assistantMessage = e.Message; }
        RenderSidePanel();
        sideScroll?.ScrollToEnd();
    }
}
