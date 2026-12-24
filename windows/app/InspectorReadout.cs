using System;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DogSC;

internal static class InspectorValue
{
    // Displayed percent and millisecond units can differ from the stored
    // values. Knobs for padding, for example, already use an integer percent.
    static double Factor(Func<double, string> format)
    {
        string unit = format(1).Trim().Replace(" ", "").Replace("％", "%");
        if (unit.EndsWith('%') && double.TryParse(unit[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n == 100)
            return 100;
        if (unit.EndsWith("ms", StringComparison.OrdinalIgnoreCase) &&
            double.TryParse(unit[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms == 1000) return 1000;
        return 1;
    }

    internal static string Input(double current, Func<double, string> format) =>
        (current * Factor(format)).ToString("0.######", CultureInfo.InvariantCulture);

    internal static bool TryParse(string text, Func<double, string> format, out double value)
    {
        string normalized = text.Trim().ToLowerInvariant().Replace('，', '.').Replace(',', '.').Replace('−', '-');
        double divisor = Factor(format);
        foreach (string token in new[] { "毫秒", "ms", "px", "像素", "%", "％", "×", "x", "倍", "°", "度", "秒", "s", "db" })
        {
            if (!normalized.EndsWith(token, StringComparison.Ordinal)) continue;
            normalized = normalized[..^token.Length].TrimEnd();
            if (token is "ms" or "毫秒" && format(1).EndsWith('s')) divisor = 1000;
            else if (token is "s" or "秒") divisor = 1;
            break;
        }
        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
            return false;
        value /= divisor;
        return true;
    }

    internal static void Display(FrameworkElement control, string label, string text, bool release = false)
    {
        AutomationProperties.SetItemStatus(control, text);
        if (Window.GetWindow(control) is Editor editor)
            editor.ShowInspectorValue(control, label, text, release);
    }

    internal static void Cancel(FrameworkElement control, Action? reset = null)
    {
        if (Window.GetWindow(control) is Editor editor && editor.CancelValueGesture()) return;
        reset?.Invoke();
    }

    internal static void Capture(FrameworkElement control, Action cancel)
    {
        control.LostMouseCapture += (_, _) => { if (!control.IsMouseCaptured) cancel(); };
        control.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !control.IsMouseCaptured) return;
            e.Handled = true;
            control.ReleaseMouseCapture();
        };
    }
}

internal sealed partial class Editor
{
    readonly DispatcherTimer valueTimer = new(DispatcherPriority.Background);
    readonly TextBlock parameterName = DS.Text("", 12, SwiftViews.ColorBrush("#BFFFFFFF"), FontWeights.Medium);
    readonly TextBlock parameterValue = DS.Text("", 12, Brushes.White, FontWeights.SemiBold);
    readonly Border parameterPill = new()
    {
        Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 12, 0, 0), Background = SwiftViews.ColorBrush("#DC191919"),
        CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 0, 10, 0), Height = 28,
        IsHitTestVisible = false, Focusable = false
    };
    void PrepareValuePill(Grid monitor)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        parameterValue.Margin = new Thickness(8, 0, 0, 0);
        Typography.SetNumeralAlignment(parameterValue, FontNumeralAlignment.Tabular);
        content.Children.Add(parameterName); content.Children.Add(parameterValue);
        parameterPill.Child = content;
        AutomationProperties.SetIsOffscreenBehavior(parameterPill, IsOffscreenBehavior.Offscreen);
        monitor.Children.Add(parameterPill);
        valueTimer.Tick += (_, _) => HideInspectorValue();
        Deactivated += (_, _) => HideInspectorValue();
        Closed += (_, _) => valueTimer.Stop();
    }
    void HideInspectorValue()
    {
        valueTimer.Stop();
        parameterPill.Visibility = Visibility.Collapsed;
    }
    internal void ShowInspectorValue(FrameworkElement control, string label, string value, bool release)
    {
        if (!inspector.IsAncestorOf(control) || doc == null) return;
        toastTimer.Stop(); toastBorder.Visibility = Visibility.Collapsed;
        parameterName.Text = label;
        parameterValue.Text = value;
        parameterPill.Visibility = Visibility.Visible;
        valueTimer.Stop();
        valueTimer.Interval = TimeSpan.FromMilliseconds(release ? 900 : 1600);
        valueTimer.Start();
    }
    internal bool CancelValueGesture()
    {
        HideInspectorValue();
        if (doc == null || pendingUndo == null) return false;
        var original = JsonSerializer.Deserialize<Project>(pendingUndo, FastUndoJson)!;
        pendingUndo = null; pendingStyle = default;
        doc.Restore(original);
        if (createdEffectInGesture) selectedEffect = null;
        createdEffectInGesture = false;
        RefreshClipSelectionVisuals();
        Inspect(preserveScroll: true);
        DrawLanes();
        QueueStill(true);
        return true;
    }
}
