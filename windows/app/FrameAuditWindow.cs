using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    void InspectOtherVideo()
    {
        if (operation != null) return;
        PausePlayer();
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = Text("逐帧检查视频", "Inspect decoded frames"),
            Filter = "MP4 / MOV|*.mp4;*.mov;*.m4v",
            Multiselect = false
        };
        if (picker.ShowDialog(this) == true) FrameAuditWindow(picker.FileName, null).ShowDialog();
    }

    void InspectSourceFrames(Guid id)
    {
        if (doc == null || operation != null) return;
        PausePlayer();
        FrameAuditWindow(Path.Combine(doc.SourceFolder(id), "screen.mp4"), id).ShowDialog();
    }

    Window FrameAuditWindow(string path, Guid? source)
    {
        Project? current = doc;
        var cancel = new CancellationTokenSource();
        var token = cancel.Token;
        var root = new DockPanel { Margin = new Thickness(18) };
        var name = source.HasValue && current != null ? ProjectRecordings(current).FirstOrDefault(x => x.Id == source.Value)?.Name : null;
        var title = DS.Text(string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name, 15, DS.PrimaryText, FontWeights.SemiBold);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var rows = new StackPanel();
        var scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        root.Children.Add(scroll);
        var dialog = Dialog(this, Text("逐帧检查", "Frame inspection"), root, Math.Min(516, SystemParameters.WorkArea.Width - 24));
        dialog.SizeToContent = SizeToContent.Manual;
        dialog.Height = Math.Min(612, SystemParameters.WorkArea.Height - 24);
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(); } };
        var status = DS.Text(Text("正在读取视频…", "Reading video…"), 14, DS.PrimaryText);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(0, 12, 0, 8);
        var activity = new ProgressBar { IsIndeterminate = true, Height = 5, Margin = new Thickness(0, 6, 0, 12) };
        rows.Children.Add(status);
        rows.Children.Add(activity);
        rows.Children.Add(DS.InfoNote("info", Text("在本机解码视频的第一条画面轨，逐帧比较原始像素和时间戳。长视频可能需要几分钟。按 Esc 可取消。",
            "Decoding the first video track locally and checking pixels and timestamps. Long videos can take several minutes. Press Esc to cancel.")));
        var stop = DS.PillButton(Text("取消", "Cancel"), dialog.Close, variant: "primary", id: "audit.cancel");
        stop.Width = 100;
        stop.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(stop);

        bool started = false;
        dialog.Closed += (_, _) => { cancel.Cancel(); cancel.Dispose(); };
        dialog.ContentRendered += async (_, _) =>
        {
            if (started || token.IsCancellationRequested) return;
            started = true;
            void Progress(long frames, double time) => _ = Dispatcher.InvokeAsync(() =>
            {
                if (!token.IsCancellationRequested)
                    status.Text = Text($"已检查 {frames:N0} 帧  ·  {FrameAudit.Clock(time)}",
                        $"Inspected {frames:N0} frames  ·  {FrameAudit.Clock(time)}");
            });
            FrameAudit? report = null;
            try { report = await Task.Run(() => FrameAudit.Inspect(path, token, Progress), token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception e) when (e is not OutOfMemoryException) { }
            if (token.IsCancellationRequested) return;

            rows.Children.Clear();
            footer.Children.Clear();
            var close = DS.PillButton(Text("关闭", "Close"), dialog.Close, variant: "primary", id: "audit.close");
            close.Width = 100;
            DockPanel.SetDock(close, Dock.Right);
            footer.Children.Add(close);
            if (report == null)
            {
                close.HorizontalAlignment = HorizontalAlignment.Right;
                rows.Children.Add(DS.InfoNote("info", Text("未能完成逐帧检查。请确认视频可读取、时间戳连续递增，并在文件写入完成后重试。",
                    "Inspection could not finish. Verify that the video is readable, timestamps increase and writing has finished.")));
                return;
            }

            var copy = DS.PillButton(Text("复制检查结果", "Copy report"), () =>
            {
                try
                {
                    Clipboard.SetText(report.Diagnostics);
                    dialog.Close();
                    ShowToast(Text("检查结果已复制", "Report copied"));
                }
                catch (Exception e) { Error(e); }
            }, "paste", id: "audit.copy");
            copy.HorizontalAlignment = HorizontalAlignment.Left;
            footer.Children.Add(copy);

            UIElement Link(FrameworkElement line, TextBlock trigger, string id, double start, double end)
            {
                var time = FrameAudit.Clock(start);
                line.ToolTip = $"{time} – {FrameAudit.Clock(end)}";
                if (current == null || !source.HasValue ||
                    CadenceSpan.SourceToEdit(current, source.Value, start, end) is not { } t) return line;
                trigger.Foreground = DS.Highlight;
                var button = SwiftViews.Hit(Text($"定位 {time}", $"Go to {time}"), id, line, _ =>
                {
                    dialog.Close();
                    if (current == doc) JumpTo(t);
                });
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                return button;
            }
            var summary = DS.Text(report.Summary, 13, DS.PrimaryText, FontWeights.Medium);
            summary.TextWrapping = TextWrapping.Wrap;
            summary.LineHeight = 23;
            rows.Children.Add(DS.Section(Text("解码结果", "Decoded frames"), [summary]));
            if (report.Distribution.Length > 0)
            {
                var bars = new UIElement[report.Distribution.Length];
                for (int i = 0; i < bars.Length; ++i)
                {
                    var band = report.Distribution[i];
                    var row = new DockPanel { MinHeight = 28 };
                    var label = DS.Text($"{band.Label} ms", 12, DS.PrimaryText, FontWeights.Medium);
                    label.VerticalAlignment = VerticalAlignment.Center;
                    label.Width = 94;
                    row.Children.Add(label);
                    var share = band.Count / (double)(report.Frames - 1);
                    var number = DS.Text($"{band.Count:N0}   ·   {share:P1}", 12, DS.SecondaryText);
                    number.VerticalAlignment = VerticalAlignment.Center;
                    number.TextAlignment = TextAlignment.Right;
                    number.Width = 148;
                    DockPanel.SetDock(number, Dock.Right);
                    row.Children.Add(number);
                    var track = new Grid { Height = 7, VerticalAlignment = VerticalAlignment.Center };
                    track.ColumnDefinitions.Add(new() { Width = new GridLength(share, GridUnitType.Star), MinWidth = 2 });
                    track.ColumnDefinitions.Add(new() { Width = new GridLength(1 - share, GridUnitType.Star) });
                    var well = new Border { Background = DS.ControlWell, CornerRadius = new CornerRadius(4) };
                    Grid.SetColumnSpan(well, 2);
                    track.Children.Add(well);
                    track.Children.Add(new Border { Background = DS.Highlight, CornerRadius = new CornerRadius(4) });
                    row.Children.Add(track);
                    bars[i] = Link(row, label, $"audit.interval.{i}", band.First, band.End);
                }
                rows.Children.Add(DS.Section(Text("帧间隔分布", "Frame intervals"), bars));
            }
            // Six identical entries carry no useful information for a CFR
            // video with no adjacent repeats. The interval bar is clickable.
            if (report.Longest.Length > 0 && (report.Repeats > 0 || report.Frames == 1 ||
                report.Distribution.Length > 1 || report.MaximumMs > report.MedianMs + .1))
            {
                var holds = new UIElement[report.Longest.Length];
                for (int i = 0; i < report.Longest.Length; ++i)
                {
                    var hold = report.Longest[i];
                    var line = new DockPanel { MinHeight = 32, LastChildFill = true };
                    var time = FrameAudit.Clock(hold.Start);
                    var count = Text($"{hold.Frames:N0} 帧", hold.Frames == 1 ? "1 frame" : $"{hold.Frames:N0} frames");
                    var stat = DS.Text($"{hold.Length * 1000:0.#} ms   ·   {count}", 12, DS.SecondaryText);
                    stat.VerticalAlignment = VerticalAlignment.Center;
                    DockPanel.SetDock(stat, Dock.Right); line.Children.Add(stat);
                    var trigger = DS.Text(time, 12.5, DS.PrimaryText, FontWeights.Medium);
                    trigger.VerticalAlignment = VerticalAlignment.Center;
                    line.Children.Add(trigger);
                    holds[i] = Link(line, trigger, $"audit.jump.{i}", hold.Start, hold.End);
                }
                rows.Children.Add(DS.Section(Text("停留最久的画面", "Longest unchanged pictures"), holds));
            }
            rows.Children.Add(DS.InfoNote("info", Text("相邻重复只计算解码像素完全相同的帧。静止桌面、定格和可变帧率都可能让画面停留。请结合录制详情判断是否漏采。",
                "Only identical adjacent decoded frames count as repeats. A static scene, freeze or variable frame rate can hold a picture. Review recording details for missed samples.")));
            if (source.HasValue)
            {
                var tip = DS.Text(Text("点击高亮的间隔可定位到该组第一次出现的位置。", "Click a highlighted interval to jump to its first occurrence."), 12, DS.SecondaryText);
                tip.TextWrapping = TextWrapping.Wrap;
                rows.Children.Add(tip);
            }
            dialog.UpdateLayout();
            if (scroll.ExtentHeight < scroll.ViewportHeight - 16)
                dialog.Height -= scroll.ViewportHeight - scroll.ExtentHeight - 12;
        };
        return dialog;
    }
}
