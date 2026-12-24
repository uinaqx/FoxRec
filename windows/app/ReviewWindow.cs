using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    FrameworkElement? reviewDisplay;
    // Keep a single video clock, mix, decoder pool and WriteableBitmap.
    // A dedicated window only presents the image on the editor's monitor.
    void FullScreenReview()
    {
        if (doc == null || operation != null || recording) return;
        var grid = new Grid { Background = Brushes.Black };
        var view = new Image { Stretch = Stretch.Uniform };
        view.SetBinding(Image.SourceProperty, new Binding("Source") { Source = still, Mode = BindingMode.OneWay });
        grid.Children.Add(view);
        grid.Children.Add(StatisticsPanel(mirror: true));
        var popup = new Window
        {
            Owner = this, ShowInTaskbar = false, Title = Text("全屏预览", "Full-screen preview"),
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Background = Brushes.Black,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = Math.Max(320, ActualWidth * .9),
            Height = Math.Max(180, ActualHeight * .9), Content = grid, FontFamily = App.InterfaceFont
        };
        AutomationProperties.SetAutomationId(popup, "preview.fullscreen");
        var row = new DockPanel { LastChildFill = true };
        var controls = new Border { Background = DS.PanelRaised, Child = row, Padding = new Thickness(14, 8, 14, 8),
            CornerRadius = new CornerRadius(26), VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 680,
            Margin = new Thickness(18, 18, 18, 24), Effect = DS.SoftShadow() };
        grid.Children.Add(controls);
        var status = DS.Text("", 12, DS.SecondaryText);
        status.Margin = new Thickness(13, 0, 12, 0);
        var action = Tool(playing ? "pause" : "play", Text("播放或暂停", "Play or pause"), _ => Play());
        AutomationProperties.SetAutomationId(action, "preview.play");
        var close = Tool("expand", Text("退出全屏", "Exit full screen"), _ => popup.Close());
        AutomationProperties.SetAutomationId(close, "preview.exit");
        DockPanel.SetDock(close, Dock.Right); row.Children.Add(close);
        DockPanel.SetDock(status, Dock.Right); row.Children.Add(status);
        row.Children.Add(Tool("previousFrame", Text("上一帧", "Previous frame"), _ => StepFrame(-1)));
        row.Children.Add(action);
        row.Children.Add(Tool("nextFrame", Text("下一帧", "Next frame"), _ => StepFrame(1)));
        var repeat = Tool("refresh", Text("循环播放选区或当前片段", "Loop range or clip") + " · Ctrl+L", _ => ToggleLoop());
        AutomationProperties.SetAutomationId(repeat, "preview.loop.full");
        row.Children.Add(repeat);
        var scrub = new Slider { Style = (Style)FindResource("TimelineScale"), Minimum = 0, Maximum = doc.Length,
            IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        AutomationProperties.SetName(scrub, Text("预览进度", "Preview position")); row.Children.Add(scrub);
        bool updating = false, last = playing;
        double previous = -1;
        DateTime moved = DateTime.UtcNow;
        void Sync()
        {
            if (previous != seek.Value)
            {
                previous = seek.Value; updating = true;
                status.Text = Timecode(previous) + " / " + DurationText;
                scrub.Value = previous; updating = false;
            }
            if (last != playing)
            {
                last = playing;
                action.Content = views.Icon(playing ? "pause" : "play", 15.5, DS.SecondaryText);
                moved = DateTime.UtcNow;
            }
            repeat.Opacity = reviewLoop == null ? .6 : 1;
            bool hide = playing && !controls.IsMouseOver && DateTime.UtcNow - moved > TimeSpan.FromSeconds(2.2);
            controls.Visibility = hide ? Visibility.Hidden : Visibility.Visible;
            grid.Cursor = hide ? Cursors.None : Cursors.Arrow;
        }
        void Wake() { moved = DateTime.UtcNow; Sync(); }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(68) };
        timer.Tick += (_, _) => Sync();
        scrub.ValueChanged += (_, _) =>
        {
            if (updating) return;
            PausePlayer();
            SetTime(scrub.Value, true);
            RenderScrubPreview(!scrub.IsMouseCaptureWithin);
            Wake();
        };
        scrub.LostMouseCapture += (_, _) => QueueStill(true);
        popup.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.F11) popup.Close();
            else if (e.Key == Key.F && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            { if (!e.IsRepeat) TogglePreviewStats(); }
            else if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            { if (!e.IsRepeat) CopyCurrentFrame(); }
            else if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) { if (!e.IsRepeat) ToggleLoop(); }
            else if (e.Key == Key.Space) { if (!e.IsRepeat) Play(); }
            else if (e.Key is Key.Left or Key.Right) StepFrame(e.Key == Key.Left ? -1 : 1);
            else if (e.Key is Key.Home or Key.End) JumpTo(e.Key == Key.Home ? 0 : scrub.Maximum);
            else return;
            e.Handled = true;
            Wake();
        };
        popup.PreviewMouseMove += (_, _) => Wake();
        grid.MouseLeftButtonDown += (_, e) =>
        {
            if (controls.IsMouseOver) return;
            if (e.ClickCount >= 2) popup.Close(); else Play();
            e.Handled = true;
        };
        popup.Loaded += (_, _) => { popup.WindowState = WindowState.Maximized; reviewDisplay = view; Sync(); timer.Start(); };
        try { popup.ShowDialog(); }
        finally
        {
            timer.Stop();
            reviewDisplay = null;
            BindingOperations.ClearBinding(view, Image.SourceProperty);
            Focus();
        }
    }
}
