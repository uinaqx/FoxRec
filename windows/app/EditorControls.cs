using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PathShape = System.Windows.Shapes.Path;

namespace DogSC;

// Soft Silver / Graphite control library mirroring DogSC's original SwiftUI components
// (EditorDesignTokens, EditorBarSlider, EditorInspectorKnobs, EditorZoomEnvelope, ZoomFocusMap).
internal static class DS
{
    public static readonly Brush PrimaryText = Appearance.Pair("#1C1C1B", "#ECECE9");
    public static readonly Brush SecondaryText = Appearance.Pair("#65645F", "#B3B2AE");
    public static readonly Brush TertiaryText = Appearance.Pair("#787771", "#ABA9A4");
    public static readonly Brush Accent = Appearance.Pair("#1C1C1B", "#ECECE9");
    public static readonly Brush Highlight = Appearance.Pair("#C4633F", "#DA7A52");
    public static readonly Brush OnAccent = Appearance.Pair("#FAFAF9", "#1B1B1A");
    public static readonly Brush PanelSurface = Appearance.Pair("#FAFAF9", "#232322");
    public static readonly Brush PanelRaised = Appearance.Pair("#FFFFFF", "#30302E");
    public static readonly Brush CardFill = Appearance.Pair("#0A1C1C1B", "#10FFFFFF");
    public static readonly Brush ControlWell = Appearance.Pair("#0D1C1C1B", "#15FFFFFF");
    public static readonly Brush Hairline = Appearance.Pair("#151C1C1B", "#22FFFFFF");
    public static readonly Brush HoverWash = Appearance.Pair("#0F000000", "#19FFFFFF");
    public static readonly Brush Recording = SwiftViews.ColorBrush("#FF453B");
    public static readonly Brush DestructiveBg = SwiftViews.ColorBrush("#16FF453B");
    public static readonly Brush DestructiveInk = Appearance.Pair("#D93025", "#FF8B83");
    public static readonly Brush LimeFill = Appearance.Pair("#E9EDE3", "#333B29");
    public static readonly Brush LimeBorder = SwiftViews.ColorBrush("#95A47C");
    public static readonly Brush LimeInk = Appearance.Pair("#42572C", "#CEE7AF");
    public static readonly Brush AmberFill = Appearance.Pair("#F3ECE2", "#403526");
    public static readonly Brush AmberBorder = SwiftViews.ColorBrush("#B89765");
    public static readonly Brush AmberInk = Appearance.Pair("#3A2800", "#EAD6B6");
    public static readonly Brush CoralFill = Appearance.Pair("#FFE0D4", "#49312B");
    public static readonly Brush CoralBorder = SwiftViews.ColorBrush("#DD5420");
    public static readonly Brush CoralInk = Appearance.Pair("#3D1200", "#FFC5B0");
    public static readonly Brush TealFill = Appearance.Pair("#E3EFEB", "#253936");
    public static readonly Brush TealBorder = SwiftViews.ColorBrush("#6F9D8C");
    public static readonly Brush TealInk = Appearance.Pair("#00352D", "#BDE8DE");

    public static DropShadowEffect SoftShadow(double blur = 12, double depth = 4, double opacity = .10) => new()
    {
        Color = Color.FromRgb(26, 31, 46), BlurRadius = blur, ShadowDepth = depth, Direction = 270, Opacity = opacity
    };

    public static TextBlock Text(string text, double size = 12, Brush? fg = null, FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = fg ?? PrimaryText, FontWeight = weight ?? FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center
    };

    public static FrameworkElement InspectorHeader(string title, string? scope = null)
    {
        var dock = new DockPanel { Margin = new Thickness(4, 2, 4, 10) };
        if (!string.IsNullOrEmpty(scope))
        {
            var badge = new Border
            {
                Background = ControlWell, CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(8, 0, 0, 3),
                Child = Text(scope, 11.5, SecondaryText, FontWeights.Medium)
            };
            DockPanel.SetDock(badge, Dock.Right);
            dock.Children.Add(badge);
        }
        var heading = Text(title, 21, PrimaryText, FontWeights.SemiBold);
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        dock.Children.Add(heading);
        return dock;
    }

    public static StackPanel Section(string? title, UIElement[] items, bool boxed = true, string? icon = null)
    {
        var outer = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (!string.IsNullOrEmpty(title))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 6) };
            if (icon != null)
            {
                var glyph = SwiftViews.Shared.Icon(icon, 12, TertiaryText);
                glyph.Margin = new Thickness(0, 0, 5, 0);
                row.Children.Add(glyph);
            }
            row.Children.Add(Text(title, 12, TertiaryText, FontWeights.Medium));
            outer.Children.Add(row);
        }
        var body = new StackPanel();
        for (int i = 0; i < items.Length; i++)
        {
            if (i > 0 && items[i] is FrameworkElement fe) fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top + 8, fe.Margin.Right, fe.Margin.Bottom);
            body.Children.Add(items[i]);
        }
        if (boxed)
        {
            outer.Children.Add(new Border
            {
                Background = CardFill, CornerRadius = new CornerRadius(16),
                Padding = new Thickness(12, 11, 12, 11), Child = body
            });
        }
        else outer.Children.Add(body);
        return outer;
    }

    public static FrameworkElement Disclosure(string title, string detail, Func<UIElement> buildBody, bool initiallyOpen = false, Action<bool>? expanded = null)
    {
        bool open = initiallyOpen;
        var container = new StackPanel();
        var chevron = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        var bodyHost = new Border { Margin = new Thickness(0, 10, 0, 0), Visibility = open ? Visibility.Visible : Visibility.Collapsed };
        if (open) bodyHost.Child = buildBody();
        void UpdateChevron() => chevron.Content = SwiftViews.Shared.Icon(open ? "chevronDown" : "chevron", 11, TertiaryText);
        UpdateChevron();
        var headerRow = new DockPanel();
        DockPanel.SetDock(chevron, Dock.Right);
        headerRow.Children.Add(chevron);
        var texts = new StackPanel();
        texts.Children.Add(Text(title, 13, PrimaryText, FontWeights.Medium));
        if (!string.IsNullOrEmpty(detail)) texts.Children.Add(Text(detail, 11, TertiaryText));
        headerRow.Children.Add(texts);
        var btn = SwiftViews.Hit(title, "disclosure." + title, headerRow, _ =>
        {
            open = !open;
            expanded?.Invoke(open);
            if (open && bodyHost.Child == null) bodyHost.Child = buildBody();
            bodyHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            UpdateChevron();
        });
        btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        container.Children.Add(btn);
        container.Children.Add(bodyHost);
        return new Border
        {
            Background = CardFill, CornerRadius = new CornerRadius(16),
            Padding = new Thickness(13, 10, 13, 10), Margin = new Thickness(0, 0, 0, 12), Child = container
        };
    }

    public static FrameworkElement InfoNote(string icon, string text)
    {
        var row = new DockPanel();
        var glyph = SwiftViews.Shared.Icon(icon, 14, TertiaryText);
        glyph.Margin = new Thickness(0, 1, 8, 0);
        DockPanel.SetDock(glyph, Dock.Left);
        row.Children.Add(glyph);
        var tb = Text(text, 11.5, SecondaryText);
        tb.TextWrapping = TextWrapping.Wrap;
        row.Children.Add(tb);
        return new Border
        {
            Background = CardFill, CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 10), Child = row
        };
    }

    public static Button PillButton(string label, Action onClick, string? icon = null, string variant = "quiet", string? id = null)
    {
        Brush bg = variant switch { "export" => Highlight, "primary" => Accent, "destructive" => DestructiveBg, _ => PanelSurface };
        Brush fg = variant switch { "export" => Brushes.White, "primary" => OnAccent, "destructive" => DestructiveInk, _ => PrimaryText };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (icon != null)
        {
            var g = SwiftViews.Shared.Icon(icon, 14, fg);
            g.Margin = new Thickness(0, 0, 6, 0);
            row.Children.Add(g);
        }
        row.Children.Add(Text(label, 12.5, fg, FontWeights.Medium));
        var shell = new Border
        {
            Background = bg, CornerRadius = new CornerRadius(16), Height = 32,
            Padding = new Thickness(12, 0, 12, 0), BorderBrush = variant == "quiet" ? Hairline : Brushes.Transparent,
            BorderThickness = new Thickness(variant == "quiet" ? 0.75 : 0),
            // Keep the full translated label and icon inside a narrow inspector.
            Child = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = row }
        };
        var btn = SwiftViews.Hit(label, id ?? label, shell, _ => onClick());
        btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return btn;
    }

    public static FrameworkElement Segmented<T>(IReadOnlyList<(T Value, string Label, string? Icon)> options, T selected,
        Action<T> onSelect, bool insideTile = false, bool? timelineIcons = null) where T : notnull
    {
        var grid = new Grid();
        for (int i = 0; i < options.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var opt = options[i];
            bool symbol = timelineIcons == true && opt.Icon != null;
            bool active = EqualityComparer<T>.Default.Equals(opt.Value, selected);
            var fg = active ? PrimaryText : SecondaryText;
            var inner = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (opt.Icon != null)
            {
                var glyph = SwiftViews.Shared.Icon(opt.Icon, timelineIcons.HasValue ? 16 : 14, fg);
                glyph.Margin = new Thickness(0, 0, symbol ? 0 : timelineIcons.HasValue ? 6 : 5, 0);
                inner.Children.Add(glyph);
            }
            if (!symbol) inner.Children.Add(Text(opt.Label, timelineIcons.HasValue ? 13 : 12.5, fg,
                active ? FontWeights.SemiBold : FontWeights.Normal));
            double padding = symbol ? 6 : timelineIcons.HasValue ? 10 : 5;
            var pill = new Border
            {
                Background = active ? PanelRaised : Brushes.Transparent,
                Effect = active ? SoftShadow(4, 1, .10) : null,
                CornerRadius = new CornerRadius(6), Height = 28,
                Padding = new Thickness(padding, 0, padding, 0), Child = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = inner }
            };
            var btn = SwiftViews.Hit(opt.Label, opt.Label, pill, _ => { if (!active) onSelect(opt.Value); });
            if (timelineIcons.HasValue) btn.MinWidth = 28;
            btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(btn, i);
            grid.Children.Add(btn);
        }
        return new Border
        {
            Background = ControlWell,
            CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Child = grid
        };
    }

    static readonly Brush ToggleOff = Appearance.Pair("#22000000", "#45FFFFFF");
    public static FrameworkElement ToggleRow(string title, bool value, Action<bool> onChanged)
    {
        var dock = new DockPanel { MinHeight = 30 };
        var check = new CheckBox
        {
            IsChecked = value, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
            Foreground = PrimaryText, Background = ToggleOff, BorderBrush = OnAccent,
            Focusable = true, Margin = new Thickness(0)
        };
        AutomationProperties.SetName(check, title);
        check.Style = ToggleSwitchStyle();
        check.Click += (_, _) => onChanged(check.IsChecked == true);
        DockPanel.SetDock(check, Dock.Right);
        dock.Children.Add(check);
        var lbl = Text(title, 13, PrimaryText, FontWeights.Normal);
        lbl.TextWrapping = TextWrapping.Wrap;
        lbl.Cursor = Cursors.Hand;
        lbl.MouseLeftButtonUp += (_, e) => { check.IsChecked = !(check.IsChecked == true); onChanged(check.IsChecked == true); e.Handled = true; };
        dock.Children.Add(lbl);
        return dock;
    }

    static Style? cachedToggleStyle;
    public static Style ToggleSwitchStyle()
    {
        if (cachedToggleStyle != null) return cachedToggleStyle;
        const string xaml = """
<Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="CheckBox">
  <Setter Property="Width" Value="38"/>
  <Setter Property="Height" Value="22"/>
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="CheckBox">
        <Border x:Name="track" Width="38" Height="22" CornerRadius="11" Background="{TemplateBinding Background}">
          <Border x:Name="thumb" Width="18" Height="18" CornerRadius="9" Background="White" HorizontalAlignment="Left" Margin="2,0,2,0"/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property="IsChecked" Value="True">
            <Setter TargetName="track" Property="Background" Value="{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}"/>
            <Setter TargetName="thumb" Property="Background" Value="{Binding BorderBrush, RelativeSource={RelativeSource TemplatedParent}}"/>
            <Setter TargetName="thumb" Property="HorizontalAlignment" Value="Right"/>
          </Trigger>
          <Trigger Property="IsEnabled" Value="False">
            <Setter TargetName="track" Property="Opacity" Value="0.4"/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>
""";
        cachedToggleStyle = (Style)System.Windows.Markup.XamlReader.Parse(xaml);
        return cachedToggleStyle;
    }

    // EditorBarSlider: 30px recessed capsule track with solid graphite extent bar, end grips, centered readout,
    // click-jump, smooth drag (Shift=fine), arrow keys, and double-click exact numeric entry.
    public static FrameworkElement BarSlider(string title, double value, double min, double max, double step,
        Func<double, string> format, Action<double> onCommit, bool insideTile = true, bool showTitle = true, Action<double>? onPreview = null)
    {
        var stack = new StackPanel();
        if (showTitle)
        {
            var lbl = Text(title, 12, SecondaryText);
            lbl.Margin = new Thickness(2, 0, 0, 5);
            stack.Children.Add(lbl);
        }
        double current = Math.Clamp(value, min, max);
        const double trackH = 30, barH = 24, inset = 3, minBar = 28;
        var track = new Border
        {
            Height = trackH, CornerRadius = new CornerRadius(trackH / 2),
            Background = insideTile ? PanelSurface : ControlWell,
            BorderBrush = Hairline, BorderThickness = new Thickness(0.5),
            Cursor = Cursors.SizeWE, Focusable = true, ClipToBounds = true
        };
        AutomationProperties.SetName(track, title);
        var canvas = new Canvas { Height = trackH };
        var bar = new Border { Height = barH, CornerRadius = new CornerRadius(barH / 2), Background = Accent };
        var leftGrip = new Border { Width = 2.2, Height = 9, CornerRadius = new CornerRadius(1.1), Background = SwiftViews.ColorBrush("#6BFFFFFF"), IsHitTestVisible = false };
        var rightGrip = new Border { Width = 2.2, Height = 9, CornerRadius = new CornerRadius(1.1), Background = SwiftViews.ColorBrush("#6BFFFFFF"), IsHitTestVisible = false };
        var valueText = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, IsHitTestVisible = false };
        var editBox = new TextBox
        {
            Width = 86, Height = 22, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed, BorderBrush = Accent, BorderThickness = new Thickness(1.2)
        };
        canvas.Children.Add(bar);
        canvas.Children.Add(leftGrip);
        canvas.Children.Add(rightGrip);
        canvas.Children.Add(valueText);
        canvas.Children.Add(editBox);
        track.Child = canvas;

        double Snap(double v) => step > 0 ? Math.Clamp(Math.Round((v - min) / step) * step + min, min, max) : Math.Clamp(v, min, max);
        void Layout()
        {
            double w = canvas.ActualWidth;
            if (w <= 0) return;
            double travel = Math.Max(w - inset * 2 - minBar, 1);
            double frac = max > min ? Math.Clamp((current - min) / (max - min), 0, 1) : 0;
            double bw = minBar + frac * travel;
            bar.Width = bw;
            Canvas.SetLeft(bar, inset); Canvas.SetTop(bar, inset);
            Canvas.SetLeft(leftGrip, inset + 7); Canvas.SetTop(leftGrip, (trackH - 9) / 2);
            Canvas.SetLeft(rightGrip, inset + bw - 9.2); Canvas.SetTop(rightGrip, (trackH - 9) / 2);
            string txt = format(current);
            valueText.Text = txt;
            valueText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double tw = valueText.DesiredSize.Width, th = valueText.DesiredSize.Height;
            bool fits = bw >= tw + 28;
            valueText.Foreground = fits ? OnAccent : PrimaryText;
            Canvas.SetLeft(valueText, fits ? inset + (bw - tw) / 2 : Math.Min(w - tw - 8, inset + bw + 8));
            Canvas.SetTop(valueText, (trackH - th) / 2);
            Canvas.SetLeft(editBox, (w - editBox.Width) / 2); Canvas.SetTop(editBox, (trackH - editBox.Height) / 2);
        }
        canvas.SizeChanged += (_, _) => Layout();

        bool dragging = false, previewed = false; double dragStartX = 0, dragStartFrac = 0; bool grabbedInBar = false;
        long lastPreviewMs = 0;
        void EmitPreview()
        {
            InspectorValue.Display(track, title, format(current));
            if (onPreview == null) return;
            long now = Environment.TickCount64;
            if (now - lastPreviewMs >= 28) { lastPreviewMs = now; previewed = true; onPreview(current); }
        }
        void CommitIfChanged()
        {
            InspectorValue.Display(track, title, format(current), true);
            if (previewed || Math.Abs(current - value) > 1e-6) { previewed = false; value = current; onCommit(current); }
        }
        InspectorValue.Capture(track, () =>
        {
            if (!dragging) return;
            dragging = false; current = value; Layout();
            InspectorValue.Cancel(track, previewed ? () => onPreview?.Invoke(value) : null);
            previewed = false;
        });
        void OpenExactEdit()
        {
            editBox.Text = InspectorValue.Input(current, format);
            valueText.Visibility = Visibility.Collapsed;
            editBox.Visibility = Visibility.Visible;
            editBox.Focus(); editBox.SelectAll();
        }
        void CloseExactEdit(bool save)
        {
            if (editBox.Visibility != Visibility.Visible) return;
            editBox.Visibility = Visibility.Collapsed;
            valueText.Visibility = Visibility.Visible;
            if (save && InspectorValue.TryParse(editBox.Text, format, out double parsed))
            {
                current = Snap(parsed);
                CommitIfChanged();
            }
            Layout();
        }
        AutomationProperties.SetName(editBox, title);
        editBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CloseExactEdit(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { CloseExactEdit(false); e.Handled = true; }
        };
        editBox.LostFocus += (_, _) => CloseExactEdit(true);

        track.MouseLeftButtonDown += (_, e) =>
        {
            if (editBox.Visibility == Visibility.Visible) return;
            if (e.ClickCount >= 2) { OpenExactEdit(); e.Handled = true; return; }
            track.Focus(); if (!track.CaptureMouse()) return;
            dragging = true;
            InspectorValue.Display(track, title, format(current));
            var pt = e.GetPosition(canvas);
            double w = canvas.ActualWidth, travel = Math.Max(w - inset * 2 - minBar, 1);
            double frac = max > min ? (current - min) / (max - min) : 0;
            double bw = minBar + frac * travel;
            dragStartX = pt.X; dragStartFrac = frac; grabbedInBar = pt.X <= inset + bw;
            if (!grabbedInBar)
            {
                double f = Math.Clamp((pt.X - inset - minBar) / travel, 0, 1);
                current = Snap(min + f * (max - min));
                Layout(); EmitPreview();
            }
            e.Handled = true;
        };
        track.MouseMove += (_, e) =>
        {
            if (!dragging) return;
            double w = canvas.ActualWidth, travel = Math.Max(w - inset * 2 - minBar, 1);
            var pt = e.GetPosition(canvas);
            double f;
            if (grabbedInBar)
            {
                double fine = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.2 : 1.0;
                f = Math.Clamp(dragStartFrac + (pt.X - dragStartX) / travel * fine, 0, 1);
            }
            else f = Math.Clamp((pt.X - inset - minBar) / travel, 0, 1);
            current = Snap(min + f * (max - min));
            Layout(); EmitPreview();
        };
        track.MouseLeftButtonUp += (_, _) =>
        {
            if (!dragging) return;
            dragging = false; track.ReleaseMouseCapture(); CommitIfChanged();
        };
        track.KeyDown += (_, e) =>
        {
            if (editBox.Visibility == Visibility.Visible) return;
            int dir = e.Key is Key.Right or Key.Up ? 1 : e.Key is Key.Left or Key.Down ? -1 : 0;
            if (dir != 0)
            {
                double delta = (step > 0 ? step : (max - min) * .02) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1) * dir;
                current = Snap(current + delta); Layout(); CommitIfChanged(); e.Handled = true;
            }
            else if (e.Key == Key.Enter) { OpenExactEdit(); e.Handled = true; }
        };
        stack.Children.Add(track);
        return stack;
    }

    // EditorTransactionalKnob: 270-degree circular arc, raised white dial with rotating indicator notch,
    // clickable readout underneath, label below. Supports vertical/circular drag, wheel, Shift fine-tune, arrow keys.
    public static FrameworkElement DialKnob(string title, double value, double min, double max, double step,
        Func<double, string> format, Action<double> onCommit, double diameter = 44, Action<double>? onPreview = null)
    {
        double current = Math.Clamp(value, min, max);
        double Snap(double v) => step > 0 ? Math.Clamp(Math.Round((v - min) / step) * step + min, min, max) : Math.Clamp(v, min, max);
        double box = diameter + 14;

        var dialCanvas = new Canvas { Width = box, Height = box, Background = Brushes.Transparent, Cursor = Cursors.SizeNS, Focusable = true };
        AutomationProperties.SetName(dialCanvas, title);
        var trackArc = new PathShape { Stroke = SwiftViews.ColorBrush("#1A000000"), StrokeThickness = 3.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        var valueArc = new PathShape { Stroke = Accent, StrokeThickness = 3.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        var face = new Border
        {
            Width = diameter, Height = diameter, CornerRadius = new CornerRadius(diameter / 2),
            Background = PanelSurface, BorderBrush = SwiftViews.ColorBrush("#18000000"), BorderThickness = new Thickness(0.75),
            Effect = SoftShadow(6, 1.5, .10), IsHitTestVisible = false
        };
        Canvas.SetLeft(face, (box - diameter) / 2); Canvas.SetTop(face, (box - diameter) / 2);
        var notch = new Border
        {
            Width = 2.6, Height = diameter * 0.23, CornerRadius = new CornerRadius(1.3),
            Background = Accent, IsHitTestVisible = false
        };
        var notchRotate = new RotateTransform(0, 1.3, diameter / 2 - 4.5);
        notch.RenderTransform = notchRotate;
        Canvas.SetLeft(notch, box / 2 - 1.3); Canvas.SetTop(notch, (box - diameter) / 2 + 4.5);
        dialCanvas.Children.Add(trackArc);
        dialCanvas.Children.Add(valueArc);
        dialCanvas.Children.Add(face);
        dialCanvas.Children.Add(notch);

        var readout = Text(format(current), 12, PrimaryText, FontWeights.SemiBold);
        readout.HorizontalAlignment = HorizontalAlignment.Center;
        var label = Text(title, 11.5, SecondaryText);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Margin = new Thickness(0, 2, 0, 0);

        static Geometry ArcGeom(double cx, double cy, double r, double startDeg, double sweepDeg)
        {
            if (sweepDeg <= 0.4) return Geometry.Empty;
            double a0 = startDeg * Math.PI / 180.0, a1 = (startDeg + sweepDeg) * Math.PI / 180.0;
            var p0 = new Point(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0));
            var p1 = new Point(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1));
            var fig = new PathFigure { StartPoint = p0, IsClosed = false };
            fig.Segments.Add(new ArcSegment(p1, new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true));
            return new PathGeometry([fig]);
        }

        void Render()
        {
            double frac = max > min ? Math.Clamp((current - min) / (max - min), 0, 1) : 0;
            double cx = box / 2, cy = box / 2, r = diameter / 2 + 5;
            trackArc.Data = ArcGeom(cx, cy, r, 135, 270);
            valueArc.Data = ArcGeom(cx, cy, r, 135, 270 * frac);
            notchRotate.Angle = -135 + 270 * frac;
            readout.Text = format(current);
        }
        Render();

        bool dragging = false, previewed = false; double startY = 0, startFrac = 0; long lastPreviewMs = 0;
        void Commit()
        {
            InspectorValue.Display(dialCanvas, title, format(current), true);
            if (previewed || Math.Abs(current - value) > 1e-6) { previewed = false; value = current; onCommit(current); }
        }
        InspectorValue.Capture(dialCanvas, () =>
        {
            if (!dragging) return;
            dragging = false; current = value; Render();
            InspectorValue.Cancel(dialCanvas, previewed ? () => onPreview?.Invoke(value) : null);
            previewed = false;
        });
        var field = new TextBox { Width = Math.Max(46, box), FontSize = 12, Foreground = PrimaryText, CaretBrush = PrimaryText,
            HorizontalContentAlignment = HorizontalAlignment.Center, Background = PanelRaised, BorderBrush = Highlight,
            Visibility = Visibility.Collapsed, MaxLength = 32 };
        AutomationProperties.SetName(field, title);
        void BeginEntry()
        {
            field.Text = InspectorValue.Input(current, format);
            readout.Visibility = Visibility.Collapsed; field.Visibility = Visibility.Visible;
            field.Focus(); field.SelectAll();
        }
        void EndEntry(bool save)
        {
            if (field.Visibility != Visibility.Visible) return;
            field.Visibility = Visibility.Collapsed; readout.Visibility = Visibility.Visible;
            if (!save || !InspectorValue.TryParse(field.Text, format, out double parsed)) return;
            current = Snap(parsed); Render(); Commit();
        }
        readout.Cursor = Cursors.IBeam;
        readout.MouseLeftButtonDown += (_, e) => { BeginEntry(); e.Handled = true; };
        field.LostFocus += (_, _) => EndEntry(true);
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true; EndEntry(e.Key == Key.Enter);
        };
        dialCanvas.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2) { BeginEntry(); e.Handled = true; return; }
            dialCanvas.Focus(); if (!dialCanvas.CaptureMouse()) return;
            dragging = true;
            InspectorValue.Display(dialCanvas, title, format(current));
            startY = e.GetPosition(dialCanvas).Y;
            startFrac = max > min ? (current - min) / (max - min) : 0;
            e.Handled = true;
        };
        dialCanvas.MouseMove += (_, e) =>
        {
            if (!dragging) return;
            double dy = startY - e.GetPosition(dialCanvas).Y;
            double scale = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.002 : 0.007;
            current = Snap(min + Math.Clamp(startFrac + dy * scale, 0, 1) * (max - min));
            Render();
            InspectorValue.Display(dialCanvas, title, format(current));
            if (onPreview != null && Environment.TickCount64 - lastPreviewMs >= 28) { lastPreviewMs = Environment.TickCount64; previewed = true; onPreview(current); }
        };
        dialCanvas.MouseLeftButtonUp += (_, _) =>
        {
            if (!dragging) return;
            dragging = false; dialCanvas.ReleaseMouseCapture(); Commit();
        };
        dialCanvas.MouseWheel += (_, e) =>
        {
            double frac = max > min ? (current - min) / (max - min) : 0;
            double delta = (e.Delta > 0 ? 1 : -1) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.01 : 0.04);
            current = Snap(min + Math.Clamp(frac + delta, 0, 1) * (max - min));
            Render(); Commit(); e.Handled = true;
        };
        dialCanvas.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { BeginEntry(); e.Handled = true; return; }
            int dir = e.Key is Key.Right or Key.Up ? 1 : e.Key is Key.Left or Key.Down ? -1 : 0;
            if (dir == 0) return;
            current = Snap(current + dir * (step > 0 ? step : (max - min) * .03) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1));
            Render(); Commit(); e.Handled = true;
        };

        var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        col.Children.Add(dialCanvas);
        col.Children.Add(readout);
        col.Children.Add(field);
        col.Children.Add(label);
        return col;
    }

    public static Grid KnobRow(params FrameworkElement[] knobs)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 2) };
        for (int i = 0; i < knobs.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(knobs[i], i);
            g.Children.Add(knobs[i]);
        }
        return g;
    }

    // ZoomFocusMap: preview thumbnail + dashed safe-area rectangle + draggable white/ink puck + X/Y readouts + center reset button.
    public static FrameworkElement ZoomFocusMap(ImageSource? preview, double focusX, double focusY,
        Action<double, double> onCommit, out Image previewTarget, Action<double, double>? onPreview = null)
    {
        double fx = Math.Clamp(focusX, 0, 1), fy = Math.Clamp(focusY, 0, 1);
        var stack = new StackPanel();
        var mapFrame = new Border
        {
            Height = 132, CornerRadius = new CornerRadius(14), Background = ControlWell,
            ClipToBounds = true, Cursor = Cursors.Cross, Margin = new Thickness(0, 0, 0, 6)
        };
        var layer = new Grid();
        var img = new Image { Source = preview, Stretch = Stretch.Uniform, Margin = new Thickness(6), IsHitTestVisible = false };
        previewTarget = img;
        layer.Children.Add(img);
        var overlay = new Canvas { IsHitTestVisible = false };
        var guide = new Rectangle { Stroke = SwiftViews.ColorBrush("#AAFFFFFF"), StrokeThickness = 0.85, StrokeDashArray = [4, 4], RadiusX = 6, RadiusY = 6 };
        var hLine = new Line { Stroke = Accent, StrokeThickness = 0.8, StrokeDashArray = [3, 3], Opacity = 0 };
        var vLine = new Line { Stroke = Accent, StrokeThickness = 0.8, StrokeDashArray = [3, 3], Opacity = 0 };
        var puck = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Brushes.White,
            BorderBrush = SwiftViews.ColorBrush("#22000000"), BorderThickness = new Thickness(0.75),
            Effect = SoftShadow(6, 2, .25),
            Child = new Ellipse { Width = 8, Height = 8, Fill = Accent }
        };
        overlay.Children.Add(guide);
        overlay.Children.Add(hLine);
        overlay.Children.Add(vLine);
        overlay.Children.Add(puck);
        layer.Children.Add(overlay);
        mapFrame.Child = layer;

        var xVal = Text($"{Math.Round(fx * 100):0}%", 12, PrimaryText, FontWeights.SemiBold);
        var yVal = Text($"{Math.Round(fy * 100):0}%", 12, PrimaryText, FontWeights.SemiBold);

        Rect MapRect()
        {
            double w = overlay.ActualWidth, h = overlay.ActualHeight;
            if (w <= 16 || h <= 16) return new Rect(6, 6, Math.Max(1, w - 12), Math.Max(1, h - 12));
            if (img.Source is { Width: > 0, Height: > 0 } image)
            {
                double scale = Math.Min((w - 12) / image.Width, (h - 12) / image.Height);
                double mw = scale * image.Width, mh = scale * image.Height;
                return new Rect((w - mw) / 2, (h - mh) / 2, mw, mh);
            }
            return new Rect(6, 6, w - 12, h - 12);
        }
        void UpdateVisual(bool active)
        {
            var r = MapRect();
            double px = r.X + fx * r.Width, py = r.Y + fy * r.Height;
            double gi = 0.12;
            Canvas.SetLeft(guide, r.X + r.Width * gi); Canvas.SetTop(guide, r.Y + r.Height * gi);
            guide.Width = Math.Max(1, r.Width * (1 - gi * 2)); guide.Height = Math.Max(1, r.Height * (1 - gi * 2));
            Canvas.SetLeft(puck, px - 11); Canvas.SetTop(puck, py - 11);
            hLine.X1 = r.Left; hLine.X2 = r.Right; hLine.Y1 = hLine.Y2 = py;
            vLine.Y1 = r.Top; vLine.Y2 = r.Bottom; vLine.X1 = vLine.X2 = px;
            hLine.Opacity = vLine.Opacity = active ? 0.65 : 0;
            xVal.Text = $"{Math.Round(fx * 100):0}%";
            yVal.Text = $"{Math.Round(fy * 100):0}%";
        }
        overlay.SizeChanged += (_, _) => UpdateVisual(false);
        img.SizeChanged += (_, _) => UpdateVisual(false);

        bool dragging = false; long lastPreviewMs = 0;
        void Pick(Point pt)
        {
            var r = MapRect();
            fx = Math.Clamp((pt.X - r.X) / Math.Max(r.Width, 1), 0, 1);
            fy = Math.Clamp((pt.Y - r.Y) / Math.Max(r.Height, 1), 0, 1);
            UpdateVisual(true);
            InspectorValue.Display(mapFrame, L.Text("焦点", "Focus"), $"{xVal.Text}  ·  {yVal.Text}");
            if (onPreview != null && Environment.TickCount64 - lastPreviewMs >= 28) { lastPreviewMs = Environment.TickCount64; onPreview(Math.Round(fx, 3), Math.Round(fy, 3)); }
        }
        mapFrame.Focusable = true;
        mapFrame.MouseLeftButtonDown += (_, e) =>
        {
            mapFrame.Focus();
            if (!mapFrame.CaptureMouse()) return;
            dragging = true; Pick(e.GetPosition(overlay)); e.Handled = true;
        };
        InspectorValue.Capture(mapFrame, () =>
        {
            if (!dragging) return;
            dragging = false; fx = focusX; fy = focusY; UpdateVisual(false);
            InspectorValue.Cancel(mapFrame);
        });
        mapFrame.MouseMove += (_, e) => { if (dragging) Pick(e.GetPosition(overlay)); };
        mapFrame.MouseLeftButtonUp += (_, _) =>
        {
            if (!dragging) return;
            dragging = false; mapFrame.ReleaseMouseCapture(); UpdateVisual(false);
            InspectorValue.Display(mapFrame, L.Text("焦点", "Focus"), $"{xVal.Text}  ·  {yVal.Text}", true);
            focusX = fx; focusY = fy;
            onCommit(Math.Round(fx, 3), Math.Round(fy, 3));
        };

        var coords = new Grid { Margin = new Thickness(2, 0, 2, 8) };
        coords.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        coords.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        coords.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var xRow = new StackPanel { Orientation = Orientation.Horizontal };
        xRow.Children.Add(Text("X", 11.5, TertiaryText, FontWeights.Medium));
        xVal.Margin = new Thickness(8, 0, 0, 0);
        xRow.Children.Add(xVal);
        var yRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 10, 0) };
        yRow.Children.Add(Text("Y", 11.5, TertiaryText, FontWeights.Medium));
        yVal.Margin = new Thickness(8, 0, 0, 0);
        yRow.Children.Add(yVal);
        var centerBtn = SwiftViews.Hit(L.Text("焦点居中", "Center focus"), "zoom.focus.center",
            new Border { Width = 28, Height = 26, CornerRadius = new CornerRadius(8), Background = ControlWell, Child = SwiftViews.Shared.Icon("target", 14, SecondaryText) },
            _ => { fx = .5; fy = .5; UpdateVisual(false); onCommit(.5, .5); });
        centerBtn.IsEnabled = Math.Abs(fx - .5) > .005 || Math.Abs(fy - .5) > .005;
        Grid.SetColumn(xRow, 0); Grid.SetColumn(yRow, 1); Grid.SetColumn(centerBtn, 2);
        coords.Children.Add(xRow); coords.Children.Add(yRow); coords.Children.Add(centerBtn);

        stack.Children.Add(mapFrame);
        stack.Children.Add(coords);
        return stack;
    }

    // EditorZoomEnvelope: interactive log-scale 1x..6x magnification envelope with dashed horizontal rules,
    // shaded fill, playhead line + dot, enter/hold/exit labels, and draggable control nodes.
    public static FrameworkElement ZoomEnvelope(double zoom, double enterDur, double exitDur, double spanDur, double relativeTime,
        Action<double, double, double> onCommit)
    {
        double curZoom = Math.Clamp(zoom, 1, 6);
        double curEnter = Math.Clamp(enterDur, 0, Math.Max(0, Math.Min(3, spanDur)));
        double curExit = Math.Clamp(exitDur, 0, Math.Max(0, Math.Min(3, spanDur)));
        double total = Math.Max(spanDur, 0.2);
        const double h = 146, padL = 10, padR = 10, padT = 14, padB = 22, maxS = 6.0;

        var canvas = new Canvas { Height = h, Background = Brushes.Transparent, ClipToBounds = true };
        double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
        double MagAt(double t)
        {
            double inP = curEnter > .001 ? Smooth(t / curEnter) : 1;
            double outP = curExit > .001 ? Smooth((total - t) / curExit) : 1;
            return 1 + (curZoom - 1) * Math.Min(inP, outP);
        }
        Rect Plot() => new(padL, padT, Math.Max(1, canvas.ActualWidth - padL - padR), Math.Max(1, h - padT - padB));
        double XOf(double t, Rect p) => p.Left + Math.Clamp(t / total, 0, 1) * p.Width;
        double YOf(double m, Rect p) => p.Bottom - Math.Log(Math.Clamp(m, 1, maxS)) / Math.Log(maxS) * p.Height;

        int activeNode = -1; // 0 = enterEnd, 1 = holdEnd, 2 = exitEnd
        void Draw()
        {
            canvas.Children.Clear();
            var p = Plot();
            foreach (int level in new[] { 1, 2, 3, 4, 6 })
            {
                double y = YOf(level, p);
                var rule = new Line
                {
                    X1 = p.Left, X2 = p.Right, Y1 = y, Y2 = y,
                    Stroke = SwiftViews.ColorBrush(level == 1 ? "#28000000" : "#151C1C1B"),
                    StrokeThickness = 0.75, StrokeDashArray = level == 1 ? null : [2, 4]
                };
                canvas.Children.Add(rule);
                var lbl = Text($"{level}×", 9.5, TertiaryText, FontWeights.Medium);
                lbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(lbl, p.Right - lbl.DesiredSize.Width - 2);
                Canvas.SetTop(lbl, y - lbl.DesiredSize.Height - 1);
                canvas.Children.Add(lbl);
            }
            const int steps = 64;
            var curveFig = new PathFigure { StartPoint = new Point(XOf(0, p), YOf(MagAt(0), p)) };
            var areaFig = new PathFigure { StartPoint = new Point(XOf(0, p), p.Bottom), IsClosed = true };
            areaFig.Segments.Add(new LineSegment(new Point(XOf(0, p), YOf(MagAt(0), p)), true));
            for (int i = 1; i <= steps; i++)
            {
                double t = total * i / steps;
                var pt = new Point(XOf(t, p), YOf(MagAt(t), p));
                curveFig.Segments.Add(new LineSegment(pt, true));
                areaFig.Segments.Add(new LineSegment(pt, true));
            }
            areaFig.Segments.Add(new LineSegment(new Point(p.Right, p.Bottom), true));
            canvas.Children.Add(new PathShape { Data = new PathGeometry([areaFig]), Fill = SwiftViews.ColorBrush("#161F1F1F") });
            canvas.Children.Add(new PathShape { Data = new PathGeometry([curveFig]), Stroke = Accent, StrokeThickness = 2.4, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });

            if (relativeTime >= 0 && relativeTime <= total)
            {
                double px = XOf(relativeTime, p), py = YOf(MagAt(relativeTime), p);
                canvas.Children.Add(new Line { X1 = px, X2 = px, Y1 = p.Top - 4, Y2 = p.Bottom, Stroke = SwiftViews.ColorBrush("#771F1F1F"), StrokeThickness = 1, StrokeDashArray = [3, 3] });
                var dot = new Ellipse { Width = 9, Height = 9, Fill = Brushes.White, Stroke = Accent, StrokeThickness = 2.2 };
                Canvas.SetLeft(dot, px - 4.5); Canvas.SetTop(dot, py - 4.5);
                canvas.Children.Add(dot);
            }

            Point[] nodes =
            [
                new Point(XOf(curEnter, p), YOf(MagAt(curEnter), p)),
                new Point(XOf(Math.Max(curEnter, total - curExit), p), YOf(MagAt(Math.Max(curEnter, total - curExit)), p)),
                new Point(XOf(total, p), YOf(1, p))
            ];
            for (int i = 0; i < nodes.Length; i++)
            {
                double r = activeNode == i ? 7 : 5.5;
                var el = new Ellipse { Width = r * 2, Height = r * 2, Fill = PanelSurface, Stroke = Accent, StrokeThickness = 2.5 };
                Canvas.SetLeft(el, nodes[i].X - r); Canvas.SetTop(el, nodes[i].Y - r);
                canvas.Children.Add(el);
            }

            (string Name, double A, double B)[] phases =
            [
                (L.Text("进入", "In"), XOf(0, p), XOf(curEnter, p)),
                (L.Text("保持", "Hold"), XOf(curEnter, p), XOf(Math.Max(curEnter, total - curExit), p)),
                (L.Text("退出", "Out"), XOf(Math.Max(curEnter, total - curExit), p), XOf(total, p))
            ];
            foreach (var ph in phases)
            {
                if (ph.B - ph.A < 26) continue;
                var lbl = Text(ph.Name, 10, TertiaryText, FontWeights.Medium);
                lbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(lbl, (ph.A + ph.B - lbl.DesiredSize.Width) / 2);
                Canvas.SetTop(lbl, p.Bottom + 5);
                canvas.Children.Add(lbl);
            }
        }
        canvas.SizeChanged += (_, _) => Draw();

        canvas.MouseLeftButtonDown += (_, e) =>
        {
            var p = Plot(); var pt = e.GetPosition(canvas);
            Point[] nodes =
            [
                new Point(XOf(curEnter, p), YOf(MagAt(curEnter), p)),
                new Point(XOf(Math.Max(curEnter, total - curExit), p), YOf(MagAt(Math.Max(curEnter, total - curExit)), p)),
                new Point(XOf(total, p), YOf(1, p))
            ];
            double best = 24; activeNode = -1;
            for (int i = 0; i < 2; i++)
            {
                double d = hypot_dist(pt, nodes[i]);
                if (d < best) { best = d; activeNode = i; }
            }
            if (activeNode >= 0)
            {
                canvas.Focusable = true; canvas.Focus();
                if (!canvas.CaptureMouse()) activeNode = -1;
                Draw(); e.Handled = true;
            }
        };
        InspectorValue.Capture(canvas, () =>
        {
            if (activeNode < 0) return;
            activeNode = -1; curEnter = enterDur; curExit = exitDur; curZoom = zoom; Draw();
            InspectorValue.Cancel(canvas);
        });
        canvas.MouseMove += (_, e) =>
        {
            if (activeNode < 0) return;
            var p = Plot(); var pt = e.GetPosition(canvas);
            double t = Math.Clamp((pt.X - p.Left) / p.Width, 0, 1) * total;
            double m = Math.Clamp(Math.Exp(Math.Clamp((p.Bottom - pt.Y) / p.Height, 0, 1) * Math.Log(maxS)), 1.05, maxS);
            if (activeNode == 0) { curEnter = Math.Round(Math.Clamp(t, 0, Math.Min(3, total)), 2); curZoom = Math.Round(m, 2); }
            else if (activeNode == 1) { curExit = Math.Round(Math.Clamp(total - t, 0, Math.Min(3, total)), 2); curZoom = Math.Round(m, 2); }
            InspectorValue.Display(canvas, activeNode == 0 ? L.Text("进入", "Enter") : L.Text("退出", "Exit"),
                $"{(activeNode == 0 ? curEnter : curExit):0.##}s  ·  {curZoom:0.##}×");
            Draw();
        };
        canvas.MouseLeftButtonUp += (_, _) =>
        {
            if (activeNode < 0) return;
            InspectorValue.Display(canvas, activeNode == 0 ? L.Text("进入", "Enter") : L.Text("退出", "Exit"),
                $"{(activeNode == 0 ? curEnter : curExit):0.##}s  ·  {curZoom:0.##}×", true);
            activeNode = -1; canvas.ReleaseMouseCapture(); Draw();
            zoom = curZoom; enterDur = curEnter; exitDur = curExit;
            onCommit(curZoom, curEnter, curExit);
        };
        return canvas;
    }

    // Interactive 2D 3D-Tilt Pad for Screen 3D mode.
    public static FrameworkElement TiltPad(double tiltX, double tiltY, Action<double, double> onCommit, Action<double, double>? onPreview = null)
    {
        double tx = Math.Clamp(tiltX, -35, 35), ty = Math.Clamp(tiltY, -25, 25);
        var box = new Border
        {
            Height = 112, CornerRadius = new CornerRadius(12), Background = PanelSurface,
            BorderBrush = Hairline, BorderThickness = new Thickness(0.75), Cursor = Cursors.Cross, ClipToBounds = true
        };
        var canvas = new Canvas();
        box.Child = canvas;
        var readout = Text($"X {tx:0}° · Y {ty:0}°", 11, SecondaryText, FontWeights.Medium);
        readout.HorizontalAlignment = HorizontalAlignment.Right;
        readout.Margin = new Thickness(0, 4, 2, 0);

        void Draw()
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth, h = canvas.ActualHeight;
            if (w <= 0 || h <= 0) return;
            canvas.Children.Add(new Line { X1 = w / 2, X2 = w / 2, Y1 = 8, Y2 = h - 8, Stroke = Hairline, StrokeThickness = 1, StrokeDashArray = [3, 3] });
            canvas.Children.Add(new Line { X1 = 8, X2 = w - 8, Y1 = h / 2, Y2 = h / 2, Stroke = Hairline, StrokeThickness = 1, StrokeDashArray = [3, 3] });
            double px = w / 2 + (tx / 35.0) * (w / 2 - 14);
            double py = h / 2 + (ty / 25.0) * (h / 2 - 14);
            var puck = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Accent,
                BorderBrush = Brushes.White, BorderThickness = new Thickness(2), Effect = SoftShadow(4, 1, .2)
            };
            Canvas.SetLeft(puck, px - 9); Canvas.SetTop(puck, py - 9);
            canvas.Children.Add(puck);
            readout.Text = $"X {tx:0}° · Y {ty:0}°";
        }
        canvas.SizeChanged += (_, _) => Draw();
        bool drag = false; long lastPreviewMs = 0;
        void Move(Point pt)
        {
            double w = Math.Max(28, canvas.ActualWidth), h = Math.Max(28, canvas.ActualHeight);
            tx = Math.Round(Math.Clamp((pt.X - w / 2) / (w / 2 - 14), -1, 1) * 35);
            ty = Math.Round(Math.Clamp((pt.Y - h / 2) / (h / 2 - 14), -1, 1) * 25);
            Draw();
            InspectorValue.Display(box, L.Text("倾斜", "Tilt"), readout.Text);
            if (onPreview != null && Environment.TickCount64 - lastPreviewMs >= 28) { lastPreviewMs = Environment.TickCount64; onPreview(tx, ty); }
        }
        box.Focusable = true;
        box.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2) { tiltX = tiltY = tx = ty = 0; Draw(); onCommit(0, 0); return; }
            box.Focus();
            if (!box.CaptureMouse()) return;
            drag = true; Move(e.GetPosition(canvas));
        };
        InspectorValue.Capture(box, () =>
        {
            if (!drag) return;
            drag = false; tx = tiltX; ty = tiltY; Draw(); InspectorValue.Cancel(box);
        });
        box.MouseMove += (_, e) => { if (drag) Move(e.GetPosition(canvas)); };
        box.MouseLeftButtonUp += (_, _) =>
        {
            if (!drag) return;
            drag = false; box.ReleaseMouseCapture();
            InspectorValue.Display(box, L.Text("倾斜", "Tilt"), readout.Text, true);
            tiltX = tx; tiltY = ty; onCommit(tx, ty);
        };

        var col = new StackPanel();
        col.Children.Add(box);
        col.Children.Add(readout);
        return col;
    }

    // EditorMixerStrip: vertical 14-segment meter + vertical fader cap + percentage + mute capsule.
    public static FrameworkElement MixerStrip(string title, string icon, bool available, double volume, bool muted, Action<double> onVolume, Action<bool> onMute)
    {
        var card = new Border
        {
            Background = PanelSurface, CornerRadius = new CornerRadius(14), Padding = new Thickness(11),
            BorderBrush = Hairline, BorderThickness = new Thickness(available ? 0.5 : 1), Opacity = muted ? 0.72 : 1
        };
        var col = new StackPanel();
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var glyph = SwiftViews.Shared.Icon(icon, 14, !available || muted ? TertiaryText : PrimaryText);
        glyph.Margin = new Thickness(0, 0, 6, 0);
        header.Children.Add(glyph);
        header.Children.Add(Text(title, 12.5, available ? PrimaryText : SecondaryText, FontWeights.Medium));
        col.Children.Add(new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = header,
            HorizontalAlignment = HorizontalAlignment.Left, ToolTip = title });

        if (!available)
        {
            var empty = Text(L.Text("未录制", "Not recorded"), 11.5, TertiaryText);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Margin = new Thickness(0, 56, 0, 56);
            col.Children.Add(empty);
            card.Child = col;
            return card;
        }

        double cur = Math.Clamp(volume, 0, 1);
        const double faderH = 124, capH = 26, segs = 12;
        var meter = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var segBorders = new List<Border>();
        for (int i = (int)segs - 1; i >= 0; i--)
        {
            var seg = new Border { Width = 7, Height = 5.5, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 1.5, 0, 1.5) };
            segBorders.Add(seg); meter.Children.Add(seg);
        }
        var faderCanvas = new Canvas { Width = 38, Height = faderH, Background = Brushes.Transparent, Cursor = Cursors.SizeNS };
        var rail = new Border { Width = 4.5, Height = faderH - 10, CornerRadius = new CornerRadius(2.2), Background = ControlWell };
        Canvas.SetLeft(rail, 16.75); Canvas.SetTop(rail, 5);
        var fill = new Border { Width = 4.5, CornerRadius = new CornerRadius(2.2), Background = Accent };
        Canvas.SetLeft(fill, 16.75);
        var cap = new Border
        {
            Width = 34, Height = capH, CornerRadius = new CornerRadius(8), Background = Brushes.White,
            BorderBrush = SwiftViews.ColorBrush("#18000000"), BorderThickness = new Thickness(0.75),
            Effect = SoftShadow(5, 1.5, .14),
            Child = new Border { Height = 2.2, Margin = new Thickness(7, 0, 7, 0), CornerRadius = new CornerRadius(1.1), Background = Accent }
        };
        Canvas.SetLeft(cap, 2);
        faderCanvas.Children.Add(rail); faderCanvas.Children.Add(fill); faderCanvas.Children.Add(cap);
        var pct = Text($"{Math.Round(cur * 100):0}%", 12, PrimaryText, FontWeights.SemiBold);
        pct.HorizontalAlignment = HorizontalAlignment.Center;
        pct.Margin = new Thickness(0, 8, 0, 8);

        void Render()
        {
            double travel = faderH - capH;
            double top = (1 - cur) * travel;
            Canvas.SetTop(cap, top);
            double fillH = Math.Max(0, cur * travel + capH / 2 - 5);
            fill.Height = fillH;
            Canvas.SetTop(fill, faderH - 5 - fillH);
            fill.Opacity = muted ? 0.25 : 1;
            for (int idx = 0; idx < segBorders.Count; idx++)
            {
                int levelIdx = (int)segs - 1 - idx;
                bool lit = !muted && (levelIdx + 1) / segs <= cur + 0.001;
                segBorders[idx].Background = lit ? Accent : ControlWell;
            }
            pct.Text = $"{Math.Round(cur * 100):0}%";
        }
        Render();

        bool drag = false;
        void UpdateY(double y)
        {
            double travel = faderH - capH;
            cur = Math.Round(Math.Clamp(1 - (y - capH / 2) / travel, 0, 1), 2);
            Render();
        }
        faderCanvas.MouseLeftButtonDown += (_, e) => { if (muted) return; drag = true; faderCanvas.CaptureMouse(); UpdateY(e.GetPosition(faderCanvas).Y); };
        faderCanvas.MouseMove += (_, e) => { if (drag) UpdateY(e.GetPosition(faderCanvas).Y); };
        faderCanvas.MouseLeftButtonUp += (_, _) => { if (!drag) return; drag = false; faderCanvas.ReleaseMouseCapture(); onVolume(cur); };

        var body = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        body.Children.Add(meter); body.Children.Add(faderCanvas);
        col.Children.Add(body);
        col.Children.Add(pct);
        var muteBtn = PillButton(muted ? L.Text("已静音", "Muted") : L.Text("静音", "Mute"), () => onMute(!muted), variant: muted ? "primary" : "quiet");
        col.Children.Add(muteBtn);
        card.Child = col;
        return card;
    }

    static double hypot_dist(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
