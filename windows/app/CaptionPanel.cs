using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    bool longCaptionsOnly;
    string captionQuery = "";
    void CaptionPanel(StackPanel body)
    {
        if (doc == null) return;
        body.Children.Add(Heading(Text($"字幕   {doc.Captions.Count}", $"{doc.Captions.Count} {(doc.Captions.Count == 1 ? "cue" : "cues")}"),
            Tool("plus", Text("添加字幕", "Add caption"), _ => NewCaption()),
            Tool("folder", Text("导入 SRT / VTT", "Import SRT / VTT"), _ => ImportSrt()),
            Tool("download", Text("导出字幕", "Export captions"), b => Menu(b, [
                (Text("全部语言", "All languages"), () => SaveSrt("all")),
                (Text("仅原文", "Primary only"), () => SaveSrt("main")),
                (Text("仅译文", "Translation only"), () => SaveSrt("translation"))])),
            Tool("sliders", Text("字幕工具", "Caption tools"), CaptionToolsMenu)));
        var recognize = DS.PillButton(Text("本地识别字幕", "Transcribe locally"), Transcribe, "waveform", id: "captions.transcribe");
        recognize.Margin = new Thickness(0, 3, 0, 9); body.Children.Add(recognize);
        body.Children.Add(DS.Disclosure(Text("全部字幕的样式", "Caption style"), "", () => CaptionControls(doc.CaptionStyle),
            captionStyleOpen, on => captionStyleOpen = on));
        if (doc.Captions.Count == 0)
        {
            body.Children.Add(DS.InfoNote("pencil", Text("导入 SRT、WebVTT 或在播放头处添加字幕。第二行可放译文。", "Import SRT or WebVTT, or add a caption at the playhead. Use a second line for translations.")));
            body.Children.Add(DS.PillButton(Text("导入字幕…", "Import captions…"), ImportSrt, "folder"));
            body.Children.Add(DS.PillButton(Text("在此添加字幕", "Add caption here"), NewCaption, "plus"));
            return;
        }
        int longCount = doc.Captions.Count(Subtitles.NeedsReview);
        if (longCount == 0) longCaptionsOnly = false;
        if (longCount > 0)
        {
            var filter = DS.ToggleRow(Text($"复核长句 · {longCount}", $"Review long cues · {longCount}"), longCaptionsOnly, value =>
            {
                longCaptionsOnly = value;
                captionQuery = "";
                RenderSidePanel();
                sideScroll?.ScrollToTop();
            });
            filter.Margin = new Thickness(3, 0, 2, 8);
            body.Children.Add(filter);
        }
        var search = Input(captionQuery, Text("搜索字幕", "Find captions"));
        search.Background = Brushes.Transparent; search.BorderThickness = new Thickness(); search.Padding = new Thickness(2, 0, 0, 0);
        var well = new DockPanel();
        var glass = views.Icon("search", 12, DS.TertiaryText);
        glass.Margin = new Thickness(9, 0, 5, 0); well.Children.Add(glass);
        var replace = Tool("pencil", Text("查找和替换", "Find and replace"), _ => FindAndReplace(search.Text));
        DockPanel.SetDock(replace, Dock.Right); well.Children.Add(replace);
        var field = new Grid();
        var hint = DS.Text(Text("搜索字幕", "Find captions"), 11.5, DS.TertiaryText); hint.IsHitTestVisible = false;
        field.Children.Add(search); field.Children.Add(hint); well.Children.Add(field);
        body.Children.Add(new Border { Child = well, Background = DS.ControlWell, CornerRadius = new CornerRadius(6), Margin = new Thickness(0,0,0,6) });
        var list = new StackPanel();
        body.Children.Add(list);
        void ShowMatches()
        {
            list.Children.Clear();
            captionQuery = search.Text;
            hint.Visibility = captionQuery.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var matches = doc.Captions.Where(c => (!longCaptionsOnly || Subtitles.NeedsReview(c)) &&
                c.Text.Contains(captionQuery, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0)
            {
                list.Children.Add(DS.InfoNote("search", Text("没有匹配的字幕。", "No matching captions.")));
                return;
            }
            int current = Math.Max(0, Array.FindIndex(matches, c => c.Id == selectedCue));
            int page = current / 60;
            void Page()
            {
                list.Children.Clear();
                if (page > 0) list.Children.Add(DS.PillButton(Text("上一页", "Previous page"), () => { page--; Page(); sideScroll?.ScrollToTop(); }));
                foreach (var cue in matches.Skip(page * 60).Take(60))
                {
                    var stack = new StackPanel();
                    string flag = Subtitles.NeedsReview(cue) ? Text("  ·  长句", "  ·  Long") : "";
                    stack.Children.Add(DS.Text($"{Timecode(cue.Start)}   –   {Timecode(cue.End)}{flag}", 10.5, cue.Id == selectedCue ? DS.Highlight : DS.TertiaryText));
                    var line = DS.Text(cue.Text, 12.5, DS.PrimaryText);
                    line.TextWrapping = TextWrapping.Wrap; line.MaxHeight = 83;
                    line.TextTrimming = TextTrimming.CharacterEllipsis;
                    line.Margin = new Thickness(0, 4, 0, 0); stack.Children.Add(line);
                    var button = SwiftViews.Hit(cue.Text, "caption." + cue.Id, new Border
                    {
                        Background = cue.Id == selectedCue ? DS.ControlWell : Brushes.Transparent, CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(8), Child = stack
                    }, _ => SelectCue(cue));
                    button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    button.Margin = new Thickness(0, 0, 0, 3); list.Children.Add(button);
                }
                if ((page + 1) * 60 < matches.Length) list.Children.Add(DS.PillButton(Text("下一页", "Next page"), () => { page++; Page(); sideScroll?.ScrollToTop(); }));
            }
            Page();
        }
        search.TextChanged += (_, _) => ShowMatches();
        ShowMatches();
    }

    void ImportSrt()
    {
        if (doc == null) return;
        var pick = new OpenFileDialog { Filter = "SubRip / WebVTT|*.srt;*.vtt|SubRip|*.srt|WebVTT|*.vtt" };
        if (pick.ShowDialog(this) == true) LoadSrt(pick.FileName);
    }

    void LoadSrt(string path)
    {
        if (doc == null || operation != null) return;
        try
        {
            var incoming = Subtitles.Read(path, doc.Length);
            if (doc.Captions.Count > 0 && MessageBox.Show(this,
                Text("替换现有字幕？可用 Ctrl+Z 撤销。", "Replace existing captions? Ctrl+Z restores them."),
                "FoxRec", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            ClearSecondarySelection();
            captionQuery = ""; longCaptionsOnly = false;
            selectedCue = incoming[0].Id;
            Change(() => { doc.Captions = incoming; doc.CaptionStyle.Visible = true; });
            OpenSide("captions"); SelectCue(incoming[0]);
        }
        catch (Exception e) { Error(e); }
    }
    void SaveSrt(string language)
    {
        if (doc == null || doc.Captions.Count == 0) { ShowToast(Text("还没有字幕。", "No captions yet.")); return; }
        if (language == "translation" && !doc.Captions.Any(c => c.Text.Trim().Contains('\n')))
        { ShowToast(Text("还没有译文。", "No translations yet.")); return; }
        var save = new SaveFileDialog { Filter = "SubRip (*.srt)|*.srt|WebVTT (*.vtt)|*.vtt",
            FileName = SanitizeFileName(doc.DisplayTitle) + (language == "all" ? "" : "-" + language), AddExtension = true, InitialDirectory = SettingsStore.ExportFolder };
        if (save.ShowDialog(this) != true) return;
        try
        {
            bool vtt = Path.GetExtension(save.FileName).Equals(".vtt", StringComparison.OrdinalIgnoreCase);
            Project.SaveJson(save.FileName, Subtitles.Format(doc.Captions, vtt, language));
            ShowToast(Text("已导出字幕", "Captions exported"));
        }
        catch (Exception e) { Error(e); }
    }
    void SelectCue(Caption cue, bool seekTo = true)
    {
        PausePlayer(); ClearSecondarySelection(); selectedCue = cue.Id;
        if (seekTo)
        {
            double intro = doc?.CaptionStyle.Entrance switch { "typewriter" => 1.2, "rise" or "fade" or "pop" => .28, _ => 0 };
            SetTime(cue.Start + Math.Min(intro, (cue.End - cue.Start) / 2), true);
        }
        RefreshClipSelectionVisuals(); Inspect(); DrawLanes(); QueueStill(true);
        if (sideMode == "captions") RenderSidePanel();
    }
    void NewCaption()
    {
        if (doc == null || operation != null) return;
        double start = future ?? Math.Min(seek.Value, Math.Max(0, doc.Length - .1));
        double end = future != null ? start + 2.5 : Math.Min(doc.Length, start + 2.5);
        if (Range is { } r) { start = r.Start; end = r.End; }
        else
        {
            var next = doc.Captions.Find(c => c.Start > start + .05);
            if (next != null) end = Math.Min(end, next.Start);
        }
        EditCaption(new(start, end, ""), true);
    }
    void EditCaption(Caption cue, bool adding)
    {
        if (doc == null || operation != null) return;
        PausePlayer();
        var panel = new StackPanel { Margin = new Thickness(20) };
        var win = Dialog(this, Text("编辑字幕", "Edit caption"), panel, 440);
        var text = Input(cue.Text, Text("字幕内容", "Caption text"), true);
        text.FontSize = 16;
        panel.Children.Add(DS.Section(Text("字幕内容 · 第二行可放译文", "Caption · translation on the second line"), [text], false));
        var start = Input(Subtitles.Timestamp(cue.Start), Text("开始", "Start"));
        var end = Input(Subtitles.Timestamp(cue.End), Text("结束", "End"));
        var times = new Grid();
        times.ColumnDefinitions.Add(new()); times.ColumnDefinitions.Add(new());
        start.Margin = new Thickness(0, 0, 5, 0); end.Margin = new Thickness(5, 0, 0, 0);
        Grid.SetColumn(end, 1); times.Children.Add(start); times.Children.Add(end);
        panel.Children.Add(DS.Section(Text("开始与结束时间", "Start and end"), [times], false));
        var feedback = DS.Text("", 11, DS.DestructiveInk);
        panel.Children.Add(feedback);
        var save = DS.PillButton(Text("应用", "Apply"), () =>
        {
            if (!Subtitles.TryTime(start.Text, out double a) || !Subtitles.TryTime(end.Text, out double b) ||
                b <= a || b > 1e7 || string.IsNullOrWhiteSpace(text.Text))
            { feedback.Text = Text("请填写内容，并检查起止时间。", "Enter caption text and valid times."); return; }
            double oldLength = doc.Length;
            var updated = cue with { Text = text.Text.Trim().ReplaceLineEndings("\n"), Start = a, End = b, Edited = true };
            ClearSecondarySelection(); selectedCue = updated.Id;
            Change(() =>
            {
                if (!adding) doc.Captions.RemoveAll(c => c.Id == cue.Id);
                doc.ExtendTo(b);
                doc.Captions.Add(updated); doc.Captions.Sort((x, y) => x.Start.CompareTo(y.Start));
                doc.CaptionStyle.Visible = true;
            }, retime: false);
            KeepTimeScale(oldLength);
            win.DialogResult = true; OpenSide("captions"); SelectCue(updated);
        }, "check", "primary", "caption.apply");
        panel.Children.Add(save);
        win.Loaded += (_, _) => { text.Focus(); text.SelectAll(); };
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) win.Close();
            if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        win.ShowDialog();
    }

    void JoinNextCaption(Caption cue)
    {
        if (doc == null || operation != null) return;
        int i = doc.Captions.IndexOf(cue);
        if (i < 0 || i + 1 >= doc.Captions.Count) return;
        var merged = Subtitles.Join(cue, doc.Captions[i + 1]);
        Change(() =>
        {
            doc.Captions[i] = merged;
            doc.Captions.RemoveAt(i + 1);
        });
        SelectCue(merged, seekTo: false);
    }

    void InspectCaption(Caption cue)
    {
        if (doc == null) return;
        var s = doc.CaptionStyle;
        InspectorBackButton();
        inspector.Children.Add(DS.InspectorHeader(Text("字幕", "Captions"), Text("所选字幕", "Selected cue")));
        var label = DS.Text(cue.Text, 14, DS.PrimaryText, FontWeights.Medium); label.TextWrapping = TextWrapping.Wrap;
        var actions = new System.Collections.Generic.List<FrameworkElement>
        {
            label, DS.PillButton(Text("编辑内容和时间", "Edit caption and timing"), () => EditCaption(cue, false), "pencil"),
            DS.PillButton(Text("在播放头处分句", "Split at playhead"), () =>
            {
                if (seek.Value - cue.Start < .03 || cue.End - seek.Value < .03)
                    ShowToast(Text("把播放头移到这条字幕中间，再按 S。", "Place the playhead inside this caption and press S."));
                else SplitSelection();
            }, "scissors", id: "caption.split")
        };
        if (doc.Captions.LastOrDefault() != cue)
            actions.Add(DS.PillButton(Text("与下一句合并", "Merge with next"), () => JoinNextCaption(cue), "plus", id: "caption.join"));
        inspector.Children.Add(DS.Section($"{Timecode(cue.Start)} – {Timecode(cue.End)}", actions.ToArray()));
        inspector.Children.Add(DS.Section(Text("全部字幕样式", "Caption style"), [CaptionControls(s)]));
        var speak = DS.PillButton(Text("用此字幕配音…", "Narrate this caption…"), () => SoundDialog(true), "microphone");
        speak.Margin = new Thickness(0, 0, 0, 7); inspector.Children.Add(speak);
        inspector.Children.Add(DS.PillButton(Text("删除字幕", "Delete caption"), Delete, "trash", "destructive"));
    }

    static FrameworkElement ColorChoices(string name, string color, Action<string> set, bool includeBlack = false)
    {
        var row = new WrapPanel();
        var label = DS.Text(name, 11, DS.SecondaryText);
        label.Margin = new Thickness(0, 0, 9, 0); row.Children.Add(label);
        foreach (var value in new[] { "#FFFFFF", "#FFE480", "#8CE7FF", "#A8F4C2", "#FFAB98", includeBlack ? "#000000" : "#242424" })
        {
            var chip = new Border
            {
                Width = 23, Height = 23, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(color == value ? 2 : 1),
                BorderBrush = color == value ? DS.Highlight : DS.Hairline, Background = SwiftViews.ColorBrush(value)
            };
            var b = SwiftViews.Hit(name + " " + value, "color." + name + "." + value, chip, _ => set(value));
            b.Margin = new Thickness(0, 0, 4, 0);
            row.Children.Add(b);
        }
        return row;
    }
}
