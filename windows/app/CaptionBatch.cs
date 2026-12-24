using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    void CaptionToolsMenu(Button button) => Menu(button, [
        (Text("查找和替换…", "Find and replace…"), () => FindAndReplace(captionQuery)),
        (Text("整理字幕…", "Clean up captions…"), () => FindAndReplace("", cleanup: true)),
        (Text("按本机语音对齐…", "Align to speech…"), AlignCaptions),
        (Text("用 AI 编辑字幕", "Edit with AI"), () => OpenSide("ai"))
    ]);

    async void AlignCaptions()
    {
        if (doc == null || operation != null || doc.Captions.Count == 0) return;
        PausePlayer();
        var current = doc;
        var snapshot = current.Snapshot();
        using var source = operation = new CancellationTokenSource();
        var body = new StackPanel { Margin = new Thickness(20) };
        var dialog = Dialog(this, Text("对齐语音", "Align to speech"), body, 380);
        body.Children.Add(DS.InfoNote("waveform", Text("正在本机检测人声。仅收紧句首句尾的短暂静音，保留原文和译文。",
            "Detecting speech locally. Only short quiet edges will be trimmed. Both languages are preserved.")));
        body.Children.Add(DS.PillButton(Text("取消", "Cancel"), dialog.Close, "close"));
        dialog.Closed += (_, _) => source.Cancel();
        dialog.Show();
        try
        {
            var result = await Task.Run(() => Subtitles.AlignToSpeech(snapshot.Captions,
                Speech.Analyze(snapshot, "pauses", "auto", source.Token)), source.Token);
            source.Token.ThrowIfCancellationRequested();
            operation = null;
            dialog.Close();
            if (doc != current || !result.Select(c => c.Id).SequenceEqual(current.Captions.Select(c => c.Id))) return;
            int changed = current.Captions.Zip(result).Count(p => p.First != p.Second);
            if (changed == 0) { ShowToast(Text("未找到需要调整的短静音。", "No short quiet edges to adjust.")); return; }
            if (MessageBox.Show(this, Text($"仅调整 {changed} 条字幕的起止时间，保留文字。可用 Ctrl+Z 撤销。", $"Adjust timing on {changed} cues and keep the text? Ctrl+Z restores them."),
                "FoxRec", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            ApplyCaptions(result, changed);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!source.IsCancellationRequested) Error(e); }
        finally { if (dialog.IsVisible) dialog.Close(); if (operation == source) operation = null; }
    }

    void ApplyCaptions(List<Caption> items, int count)
    {
        if (doc == null || operation != null) return;
        captionQuery = "";
        Change(() => doc.Captions = items.OrderBy(c => c.Start).ToList(), retime: false);
        ShowToast(Text($"已更新 {count} 条字幕 · Ctrl+Z 撤销", $"Updated {count} captions · Ctrl+Z to undo"));
    }

    void FindAndReplace(string query, bool cleanup = false)
    {
        if (doc == null || operation != null || doc.Captions.Count == 0) return;
        PausePlayer();
        var source = doc;
        var body = new StackPanel { Margin = new Thickness(20) };
        var dialog = Dialog(this, cleanup ? Text("整理字幕", "Clean up captions") : Text("查找和替换", "Find and replace"), body, 450);
        var find = Input(query, Text("查找", "Find"));
        var replace = Input("", Text("替换为", "Replace with"));
        find.MaxLength = replace.MaxLength = 512;
        AutomationProperties.SetAutomationId(find, "caption.find");
        AutomationProperties.SetAutomationId(replace, "caption.replace");
        bool exactCase = false;
        var sample = DS.Text("", 12.5, DS.PrimaryText);
        sample.TextWrapping = TextWrapping.Wrap; sample.MaxHeight = 115; sample.TextTrimming = TextTrimming.CharacterEllipsis;
        var count = DS.Text("", 12, DS.SecondaryText);
        var selector = new Border { Margin = new Thickness(0, 0, 0, 10) };
        string language = "all";
        List<Caption> next = [];
        int changes = 0;
        var apply = DS.PillButton(Text("应用更改", "Apply changes"), () =>
        {
            if (changes == 0 || source != doc) return;
            dialog.DialogResult = true;
            ApplyCaptions(next, changes);
        }, "check", "primary", "caption.batch.apply");
        void Review()
        {
            string needle = find.Text;
            string replacement = replace.Text;
            bool tooLong = false;
            string Edit(string value)
            {
                if (cleanup) return Subtitles.CleanLine(value);
                if (needle.Length == 0) return value;
                var comparison = exactCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                int growth = replacement.Length - needle.Length;
                if (growth > 0)
                {
                    long size = value.Length;
                    for (int i = 0; (i = value.IndexOf(needle, i, comparison)) >= 0; i += needle.Length)
                        if ((size += growth) > 65536) { tooLong = true; return value; }
                }
                return value.Replace(needle, replacement, comparison);
            }
            changes = 0;
            sample.Text = "";
            next = new List<Caption>(source.Captions.Count);
            long totalLength = 0;
            foreach (var cue in source.Captions)
            {
                var updated = Subtitles.Revise(cue, Edit, language);
                if (tooLong || (totalLength += updated.Text.Length) > 32_000_000 || updated.Text.Length > 65536)
                {
                    count.Text = Text("替换结果过长，请缩短内容。", "Result is too long. Use a shorter replacement.");
                    apply.IsEnabled = false;
                    changes = 0;
                    return;
                }
                next.Add(updated);
                if (updated == cue) continue;
                if (changes++ == 0) sample.Text = $"{Timecode(cue.Start)}   {cue.Text}\n→   {updated.Text}";
            }
            count.Text = Text($"{changes} 条将更改，起止时间保持不变", $"{changes} cues will change. Timing is preserved.");
            apply.IsEnabled = changes > 0;
        }
        void Languages() => selector.Child = DS.Segmented([("all", Text("全部", "Both"), (string?)null),
            ("main", Text("仅原文", "Primary"), (string?)null), ("translation", Text("仅译文", "Translation"), (string?)null)],
            language, value => { language = value; Languages(); Review(); });
        Languages();
        body.Children.Add(selector);
        if (cleanup) body.Children.Add(DS.InfoNote("pencil", Text("清理中文口头语、重复空格、逗号和句尾标点。整句清空的改动会跳过。",
            "Trim Chinese fillers, excess spaces, commas and final punctuation. Emptying a whole cue is skipped.")));
        else
        {
            body.Children.Add(DS.Section(Text("查找", "Find"), [find], false));
            body.Children.Add(DS.Section(Text("替换为", "Replace with"), [replace,
                DS.ToggleRow(Text("区分大小写", "Match case"), false, on => { exactCase = on; Review(); })], false));
            var throttle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            throttle.Tick += (_, _) => { throttle.Stop(); Review(); };
            void Defer(object sender, TextChangedEventArgs e) { apply.IsEnabled = false; throttle.Stop(); throttle.Start(); }
            find.TextChanged += Defer; replace.TextChanged += Defer;
            dialog.Closed += (_, _) => throttle.Stop();
        }
        body.Children.Add(DS.Section(Text("改动预览", "Preview"), [count, sample]));
        body.Children.Add(apply);
        dialog.Loaded += (_, _) => { if (!cleanup) { find.Focus(); find.SelectAll(); } };
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        Review();
        dialog.ShowDialog();
    }
}
