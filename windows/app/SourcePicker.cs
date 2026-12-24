using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Markup;
using static DogSC.L;

namespace DogSC;

internal sealed class WindowThumbnail : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Settings
    {
        public uint Flags;
        public Desktop.Rect Destination, Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }
    [DllImport("dwmapi")] static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);
    [DllImport("dwmapi")] static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
    [DllImport("dwmapi")] static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref Settings settings);
    IntPtr current;
    public void Dispose()
    {
        if (current != IntPtr.Zero) DwmUnregisterThumbnail(current);
        current = IntPtr.Zero;
    }
    public bool Show(Window owner, FrameworkElement host, Desktop.Source source)
    {
        Dispose();
        if (!owner.IsLoaded || host.ActualWidth < 1 || host.ActualHeight < 1) return false;
        var hwnd = new WindowInteropHelper(owner).Handle;
        if (DwmRegisterThumbnail(hwnd, source.Handle, out current) != 0) { current = IntPtr.Zero; return false; }
        double w = Math.Max(1, source.Bounds.R - source.Bounds.L), h = Math.Max(1, source.Bounds.B - source.Bounds.T);
        var factor = VisualTreeHelper.GetDpi(host);
        var origin = host.TranslatePoint(new Point(), owner);
        double scale = Math.Min(host.ActualWidth / w, host.ActualHeight / h);
        double x = origin.X + (host.ActualWidth - w * scale) / 2;
        double y = origin.Y + (host.ActualHeight - h * scale) / 2;
        var settings = new Settings
        {
            Flags = 1 | 4 | 8, Visible = 1, Opacity = 255,
            Destination = new Desktop.Rect
            {
                L = (int)Math.Round(x * factor.DpiScaleX), T = (int)Math.Round(y * factor.DpiScaleY),
                R = (int)Math.Round((x + w * scale) * factor.DpiScaleX), B = (int)Math.Round((y + h * scale) * factor.DpiScaleY)
            }
        };
        if (DwmUpdateThumbnailProperties(current, ref settings) == 0) return true;
        Dispose(); return false;
    }
}

internal sealed partial class Editor
{
    Desktop.Source? PickSource(Window owner, string mode, int fps, int mask = 0)
    {
        bool windows = mode is "window" or "mirror";
        var panel = new StackPanel { Margin = new Thickness(18, 16, 18, 18), Background = DS.PanelSurface };
        var dialog = Dialog(owner, Text("录制来源", "Capture source"), panel, Math.Min(690, SystemParameters.WorkArea.Width - 24));
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var refresh = Tool("refresh", Text("刷新列表", "Refresh list"), _ => { });
        panel.Children.Add(Heading(mode switch
        {
            "window" => Text("选择要录制的窗口", "Choose a window"),
            "mirror" => Text("选择手机或平板的投屏窗口", "Choose a mirrored phone or tablet window"),
            "area" => Text("选择区域所在的显示器", "Choose a display for the region"),
            _ => Text("选择要录制的显示器", "Choose a display")
        }, refresh));
        if (mode == "mirror")
            panel.Children.Add(DS.InfoNote("portrait", Text(
                "先用投屏软件在电脑上显示设备画面，再选择相应窗口。如使用 USB 视频采集卡，请在「仅摄像头」中选择设备。",
                "Mirror the device to an app on this PC, then choose its window. For a USB capture card, use Camera only and select the card.")));
        var filter = Input("", Text("按窗口标题搜索", "Search window titles"));
        if (windows)
        {
            var container = new Grid { Margin = new Thickness(0, 6, 0, 8) };
            var hint = DS.Text(Text("按窗口标题搜索", "Search window titles"), 12, DS.TertiaryText);
            hint.IsHitTestVisible = false; hint.Margin = new Thickness(10, 0, 0, 0);
            filter.TextChanged += (_, _) => hint.Visibility = filter.Text.Length < 1 ? Visibility.Visible : Visibility.Hidden;
            container.Children.Add(filter); container.Children.Add(hint); panel.Children.Add(container);
        }
        var list = new ListBox
        {
            BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Foreground = DS.PrimaryText, FontSize = 12.5, Margin = new Thickness(4, 6, 4, 6)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type ListBoxItem}">
                <Border Background="{TemplateBinding Background}" Padding="{TemplateBinding Padding}" CornerRadius="7" Margin="1,1">
                    <TextBlock Text="{Binding Name}" ToolTip="{Binding Name}" Foreground="{TemplateBinding Foreground}"
                               TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
                </Border>
            </ControlTemplate>
            """)));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 8, 6, 8)));
        // WPF freezes Freezables in a sealed Style. Keep the shared theme brushes live
        // for the next dialog and any already open editor windows.
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, DS.PrimaryText.CloneCurrentValue()));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, DS.ControlWell.CloneCurrentValue())); itemStyle.Triggers.Add(hover);
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, DS.PrimaryText.CloneCurrentValue()));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, DS.PanelSurface.CloneCurrentValue())); itemStyle.Triggers.Add(selected);
        list.ItemContainerStyle = itemStyle;
        AutomationProperties.SetAutomationId(list, "recorder.targets");
        var body = new Grid { Height = Math.Clamp(SystemParameters.WorkArea.Height - 322, 130, 238), Margin = new Thickness(0, 2, 0, 12) };
        body.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new() { Width = new GridLength(1.16, GridUnitType.Star) });
        body.Children.Add(new Border { Background = DS.CardFill, CornerRadius = new CornerRadius(12), Child = list });
        var preview = new Grid { ClipToBounds = true };
        var well = new Border { Background = DS.ControlWell, CornerRadius = new CornerRadius(12), Padding = new Thickness(10),
            Margin = new Thickness(12, 0, 0, 0), Child = preview };
        Grid.SetColumn(well, 1); body.Children.Add(well); panel.Children.Add(body);
        var estimate = DS.Text("", 12, DS.SecondaryText);
        estimate.TextWrapping = TextWrapping.Wrap;
        estimate.Margin = new Thickness(2, 0, 2, 12);
        panel.Children.Add(estimate);
        var footer = new DockPanel { LastChildFill = false };
        var confirm = DS.PillButton(mode == "area" ? Text("框选区域", "Select area") : Text("开始录制", "Start recording"),
            () => { if (list.SelectedItem != null) dialog.DialogResult = true; }, "record", "primary", "recorder.confirm");
        confirm.IsDefault = true;
        var cancel = DS.PillButton(Text("取消", "Cancel"), () => dialog.DialogResult = false, id: "recorder.cancel");
        cancel.IsCancel = true; cancel.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(cancel, Dock.Right); DockPanel.SetDock(confirm, Dock.Right);
        footer.Children.Add(confirm); footer.Children.Add(cancel); panel.Children.Add(footer);
        using var thumbnail = new WindowThumbnail();
        var sources = new List<Desktop.Source>();
        var screens = new List<Desktop.Rect>();
        long? free = null;
        estimate.ToolTip = Text("包含所选音轨和摄像头。按首选相机分辨率估算，自动为 1080p。实际用量取决于画面、编码和设备。",
            "Includes enabled audio and camera at the preferred size (Auto estimates 1080p). Actual use depends on motion, codec and device.");
        AutomationProperties.SetAutomationId(estimate, "recorder.estimate");

        void Present()
        {
            thumbnail.Dispose();
            preview.Children.Clear();
            confirm.IsEnabled = list.SelectedItem != null;
            if (list.SelectedItem is not Desktop.Source item)
            {
                estimate.Foreground = DS.SecondaryText;
                estimate.Text = Text("没有符合条件的来源。请还原最小化的窗口，再刷新列表。", "No matching sources. Restore minimized windows and refresh the list.");
                return;
            }
            var b = item.Bounds;
            string codec = SettingsStore.CaptureHevc ? "HEVC" : "H.264";
            long rate = CaptureDevices.BytesPerMinute(b.R - b.L, b.B - b.T, fps, windows, mask);
            estimate.Foreground = free < rate + 64L * 1024 * 1024 ? DS.DestructiveInk : DS.SecondaryText;
            estimate.Text = (!windows && SettingsStore.CompatibilityCapture ? Text("兼容模式 · ", "Compatibility · ") : "") +
                $"{CaptureDevices.ScreenLabel(b.R - b.L, b.B - b.T)}   ·   {fps} FPS   ·   {codec}\n" + CaptureDevices.Capacity(rate, free);
            if (windows)
            {
                if (screens.Count != 0 && !Desktop.FullyOnScreen(b, screens))
                {
                    estimate.Foreground = DS.DestructiveInk;
                    estimate.Text += Text("\n窗口超出屏幕的部分可能录成黑色。建议移回屏幕内，再刷新列表。",
                        "\nOff-screen areas may appear black. Move the window fully on screen and refresh.");
                }
                if (!thumbnail.Show(dialog, preview, item))
                {
                    var label = DS.Text(item.Name, 12, DS.SecondaryText);
                    label.TextAlignment = TextAlignment.Center; label.TextWrapping = TextWrapping.Wrap;
                    preview.Children.Add(label);
                }
                return;
            }
            var map = new Canvas();
            int left = sources.Min(s => s.Bounds.L), top = sources.Min(s => s.Bounds.T);
            map.Width = sources.Max(s => s.Bounds.R) - left;
            map.Height = sources.Max(s => s.Bounds.B) - top;
            foreach (var display in sources)
            {
                var r = display.Bounds;
                bool current = display.Handle == item.Handle;
                var tile = new Border
                {
                    Background = current ? DS.Highlight : DS.PanelRaised,
                    Width = Math.Max(1, r.R - r.L - 16), Height = Math.Max(1, r.B - r.T - 16),
                    CornerRadius = new CornerRadius(28), ToolTip = display.Name, Cursor = Cursors.Hand
                };
                var number = DS.Text((sources.IndexOf(display) + 1).ToString(), tile.Height * .28, current ? Brushes.White : DS.SecondaryText, FontWeights.SemiBold);
                number.HorizontalAlignment = HorizontalAlignment.Center;
                tile.Child = number;
                tile.MouseLeftButtonUp += (_, _) => list.SelectedItem = display;
                Canvas.SetLeft(tile, r.L - left + 8); Canvas.SetTop(tile, r.T - top + 8);
                map.Children.Add(tile);
            }
            preview.Children.Add(new Viewbox { Child = map, Margin = new Thickness(12), Stretch = Stretch.Uniform });
        }
        void ApplyFilter()
        {
            var previous = (list.SelectedItem as Desktop.Source)?.Handle;
            var choices = sources.Where(s => s.Name.Contains(filter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
            list.ItemsSource = choices;
            list.SelectedItem = choices.FirstOrDefault(s => s.Handle == previous) ?? choices.FirstOrDefault();
            Present();
        }
        void RefreshList()
        {
            var layout = Desktop.Sources();
            screens = layout.Where(s => s.Kind == "monitor").Select(s => s.Bounds).ToList();
            sources = layout.Where(s => s.Kind == (windows ? "window" : "monitor")).ToList();
            free = CaptureDevices.AvailableStorage();
            ApplyFilter();
        }
        refresh.Click += (_, _) => RefreshList();
        filter.TextChanged += (_, _) => ApplyFilter();
        list.SelectionChanged += (_, _) => Present();
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) dialog.DialogResult = true; };
        dialog.Loaded += (_, _) => { Present(); if (windows) filter.Focus(); };
        dialog.LocationChanged += (_, _) => { if (dialog.IsLoaded && windows) Present(); };
        dialog.DpiChanged += (_, _) => dialog.Dispatcher.BeginInvoke((Action)Present);
        dialog.Closed += (_, _) => thumbnail.Dispose();
        RefreshList();
        return dialog.ShowDialog() == true ? list.SelectedItem as Desktop.Source : null;
    }
}
