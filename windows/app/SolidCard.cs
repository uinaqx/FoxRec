using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal static class SolidCard
{
    internal static bool Valid(double duration, string? color) =>
        duration is >= .05 and <= 3600 && color is { Length: 7 } && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit);
}

internal sealed partial class Editor
{
    async Task InsertSolid(double seconds = 2, string color = "#000000")
    {
        if (doc is not { } project || operation != null) return;
        PausePlayer();
        double at = CursorTime;
        var next = project.Snapshot();
        using var cancel = operation = new CancellationTokenSource();
        using var files = new Imports(next, cancel.Token);
        try
        {
            int selected = await Task.Run(() =>
            {
                next.ExtendTo(at);
                int i = files.InsertSolid(at, seconds, color);
                next.Validate();
                return i;
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (doc != project) return;
            operation = null;
            double previous = project.Length;
            ClearSecondarySelection();
            Change(() => project.Restore(next), selected, retime: false);
            if (at > previous) KeepTimeScale(previous);
            if (ReferenceEquals(project.Clips, next.Clips)) files.Commit();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
        finally { if (operation == cancel) operation = null; }
    }

    void SolidDialog()
    {
        if (doc == null || operation != null) return;
        PausePlayer();
        var panel = new StackPanel { Margin = new Thickness(20) };
        var win = Dialog(this, Text("插入色卡", "Insert colour card"), panel, 380);
        AutomationProperties.SetAutomationId(win, "solid.dialog");
        var preview = new Border { Height = 92, CornerRadius = new CornerRadius(10), BorderBrush = DS.Hairline,
            BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(preview);
        var hex = Input("#000000", Text("颜色代码", "Hex colour"));
        var duration = Input("2", Text("时长（秒）", "Seconds"));
        AutomationProperties.SetAutomationId(hex, "solid.hex");
        AutomationProperties.SetAutomationId(duration, "solid.duration");
        hex.MaxLength = 7;
        var palette = new ContentControl();
        panel.Children.Add(palette);
        var fields = new Grid { Margin = new Thickness(0, 14, 0, 14) };
        fields.ColumnDefinitions.Add(new());
        fields.ColumnDefinitions.Add(new() { Width = new GridLength(12) });
        fields.ColumnDefinitions.Add(new());
        void Field(string label, TextBox input, int column)
        {
            var row = new StackPanel();
            row.Children.Add(DS.Text(label, 12, DS.SecondaryText));
            input.Margin = new Thickness(0, 5, 0, 0);
            row.Children.Add(input);
            Grid.SetColumn(row, column); fields.Children.Add(row);
        }
        Field(Text("颜色代码", "Hex colour"), hex, 0);
        Field(Text("时长（秒）", "Seconds"), duration, 2);
        panel.Children.Add(fields);
        var help = DS.Text("", 12, DS.SecondaryText);
        help.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(help);
        var insert = DS.PillButton(Text("在播放头插入", "Insert at playhead"), () => win.DialogResult = true,
            "plus", "primary", id: "solid.insert");
        insert.Margin = new Thickness(0, 12, 0, 0);
        insert.IsDefault = true;
        panel.Children.Add(insert);
        double seconds = 2;
        string color = "";
        void RefreshCard()
        {
            var candidate = hex.Text.Trim().ToUpperInvariant();
            if (!candidate.StartsWith('#')) candidate = "#" + candidate;
            bool valid = SolidCard.Valid(1, candidate);
            if (candidate != color)
            {
                color = candidate;
                preview.Background = valid ? SwiftViews.ColorBrush(color) : Brushes.Transparent;
                palette.Content = ColorChoices(Text("颜色", "Colour"), color, v => hex.Text = v, true);
            }
            insert.IsEnabled = valid && double.TryParse(duration.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out seconds) && SolidCard.Valid(seconds, color);
            help.Foreground = insert.IsEnabled ? DS.SecondaryText : DS.DestructiveInk;
            help.Text = insert.IsEnabled
                ? Text($"从 {Timecode(CursorTime)} 开始，时长 {seconds:0.##} 秒，优先填入空白。",
                    $"Start at {Timecode(CursorTime)} for {seconds:0.##} s. Fills available space first.")
                : Text("请输入 6 位十六进制颜色和 0.05 至 3600 秒的时长。", "Enter a six-digit hex colour and 0.05 to 3600 seconds.");
        }
        duration.TextChanged += (_, _) => RefreshCard();
        hex.TextChanged += (_, _) => RefreshCard();
        win.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        RefreshCard();
        if (win.ShowDialog() == true) _ = InsertSolid(seconds, color);
    }
}
