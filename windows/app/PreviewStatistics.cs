using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

// The dispatcher writes into one bitmap. Multiple writes before the next
// rendering callback can only produce one observation. A WPF callback does
// not guarantee that DWM or the physical display presented that picture.
internal sealed class PreviewCounts
{
    long? next;
    bool pending;
    TimeSpan? lastRender;
    internal long Submitted { get; private set; }
    internal long Observed { get; private set; }
    internal long Unconfirmed => Submitted - Observed;
    internal long Skipped { get; private set; }
    internal long Held { get; private set; }

    internal void Submit(int frame)
    {
        if (next is long expected && frame > expected) Skipped += frame - expected;
        next = frame + 1L;
        ++Submitted;
        pending = true;
    }

    internal void Hold(int through)
    {
        long expected = next ?? through;
        if (through < expected) return;
        Held += through + 1 - expected;
        next = through + 1L;
    }

    internal void Observe(TimeSpan renderingTime)
    {
        if (lastRender == renderingTime) return;
        lastRender = renderingTime;
        if (!pending) return;
        pending = false;
        ++Observed;
    }
}

internal sealed partial class Editor
{
    readonly TextBlock previewReport = DS.Text("", 11.5, Brushes.White, FontWeights.Medium);
    PreviewCounts? previewCounts;
    bool showPreviewStats, observingPreview;
    long previewBegan, reportUpdated;
    int previewTarget;
    Border StatisticsPanel(bool mirror = false)
    {
        var text = mirror ? DS.Text("", 12, Brushes.White, FontWeights.Medium) : previewReport;
        var panel = new Border
        {
            Child = text, Background = SwiftViews.ColorBrush("#DA17191C"), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 7, 11, 7), Margin = new Thickness(12), IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top
        };
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
        text.LineHeight = 18;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetAutomationId(panel, "preview.statistics");
        if (mirror)
        {
            text.SetBinding(TextBlock.TextProperty, new Binding("Text") { Source = previewReport });
            panel.SetBinding(VisibilityProperty, new Binding("Visibility") { Source = previewReport.Parent });
        }
        else panel.Visibility = Visibility.Collapsed;
        return panel;
    }

    void TogglePreviewStats()
    {
        showPreviewStats = !showPreviewStats;
        ((Border)previewReport.Parent).Visibility = showPreviewStats ? Visibility.Visible : Visibility.Collapsed;
        ResetPreviewStats();
    }
    void ResetPreviewStats()
    {
        StopPreviewStats();
        previewCounts = null;
        if (showPreviewStats)
            previewReport.Text = Text("预览统计 · 等待播放", "Preview stats · Waiting for playback");
    }
    void StopPreviewStats()
    {
        if (!observingPreview) return;
        CompositionTarget.Rendering -= ObservePreview;
        observingPreview = false;
        if (showPreviewStats) RefreshPreviewStats(true);
    }
    void SubmitPreview(int number, bool holding = false)
    {
        if (!observingPreview)
        {
            previewCounts = new();
            observingPreview = true;
            previewBegan = Stopwatch.GetTimestamp();
            reportUpdated = 0;
            CompositionTarget.Rendering += ObservePreview;
        }
        if (holding) previewCounts!.Hold(number); else previewCounts!.Submit(number);
        RefreshPreviewStats(false);
    }
    void ObservePreview(object? sender, EventArgs args)
    {
        if (observingPreview && args is RenderingEventArgs tick) previewCounts?.Observe(tick.RenderingTime);
    }
    void RefreshPreviewStats(bool force)
    {
        if (previewCounts is not { } c || previewBitmap is not { } bitmap) return;
        long now = Stopwatch.GetTimestamp();
        if (!force && reportUpdated != 0 && Stopwatch.GetElapsedTime(reportUpdated, now).TotalSeconds < .5) return;
        reportUpdated = now;
        double seconds = Stopwatch.GetElapsedTime(previewBegan, now).TotalSeconds;
        string observed = seconds >= .25 ? $"{c.Observed / seconds:F1}/s" : "—";
        previewReport.Text = Text(
            $"预览  {bitmap.PixelWidth}×{bitmap.PixelHeight}  ·  目标 {previewTarget} FPS\n提交 {c.Submitted}   WPF 回调 {c.Observed}  ({observed})\n未确认 {c.Unconfirmed}   跳过 {c.Skipped}   保持 {c.Held}",
            $"Preview  {bitmap.PixelWidth}×{bitmap.PixelHeight}  ·  Target {previewTarget} FPS\nSent {c.Submitted}   WPF callbacks {c.Observed}  ({observed})\nUnconfirmed {c.Unconfirmed}   Skipped {c.Skipped}   Held {c.Held}");
    }
}
