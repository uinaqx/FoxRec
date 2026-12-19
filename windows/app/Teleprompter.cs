using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

// Keep the note in the local user profile. It never goes in the project,
// source archive, error log or rendered composition.
internal sealed class Teleprompter : Window
{
    static readonly string memo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "memo.txt");
    public bool Excluded { get; private set; }
    public Teleprompter()
    {
        Title = Text("悬浮提词器", "Floating notes");
        Topmost = true;
        Width = 480; Height = 300; MinHeight = 220; MinWidth = 438;
        FontFamily = App.InterfaceFont;
        Background = SwiftViews.ColorBrush("#212121");
        var root = new DockPanel { Margin = new Thickness(12), Visibility = Visibility.Hidden };
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var editor = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 22, Padding = new Thickness(10),
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Brushes.White, CaretBrush = Brushes.White,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetName(editor, Text("提词内容", "Script"));
        var speed = new Slider { Style = (Style)Application.Current.FindResource("TimelineScale"), Minimum = 8, Maximum = 125, Value = 32, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
        AutomationProperties.SetName(speed, Text("滚动速度", "Scroll speed"));
        var label = DS.Text("", 11, Brushes.White);
        label.MinWidth = 62;
        void Speed() => label.Text = $"{speed.Value:0} px/s";
        Speed();
        speed.ValueChanged += (_, _) => Speed();
        var reading = new Grid { Visibility = Visibility.Collapsed };
        var text = DS.Text("", editor.FontSize, Brushes.White);
        text.TextWrapping = TextWrapping.Wrap;
        text.LineHeight = editor.FontSize * 1.55;
        text.VerticalAlignment = VerticalAlignment.Top;
        var scroll = new ScrollViewer { Content = text, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var guide = new Border
        {
            Background = SwiftViews.ColorBrush("#25FFFFFF"), CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center, Height = text.LineHeight
        };
        scroll.SizeChanged += (_, _) =>
        {
            double margin = Math.Max(0, (scroll.ActualHeight - text.LineHeight) / 2);
            text.Margin = new Thickness(10, margin, 10, margin);
        };
        reading.Children.Add(guide);
        reading.Children.Add(scroll);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        var watch = new Stopwatch();
        double offset = 0;
        var play = DS.PillButton(Text("开始", "Play"), () => { }, "play", id: "notes.play");
        var pause = DS.PillButton(Text("暂停", "Pause"), () => { }, "pause", id: "notes.pause");
        pause.Visibility = Visibility.Collapsed;
        void Pause()
        {
            timer.Stop();
            watch.Reset();
            play.Visibility = Visibility.Visible;
            pause.Visibility = Visibility.Collapsed;
        }
        void Play()
        {
            if (string.IsNullOrWhiteSpace(editor.Text)) { editor.Focus(); return; }
            if (editor.IsVisible) { text.Text = editor.Text; offset = 0; }
            else offset = scroll.VerticalOffset >= scroll.ScrollableHeight ? 0 : scroll.VerticalOffset;
            editor.Visibility = Visibility.Collapsed;
            reading.Visibility = Visibility.Visible;
            scroll.ScrollToVerticalOffset(offset);
            pause.Visibility = Visibility.Visible;
            play.Visibility = Visibility.Collapsed;
            watch.Restart();
            timer.Start();
        }
        play.Click += (_, _) => Play();
        pause.Click += (_, _) => Pause();
        timer.Tick += (_, _) =>
        {
            offset += watch.Elapsed.TotalSeconds * speed.Value;
            watch.Restart();
            scroll.ScrollToVerticalOffset(offset);
            if (offset >= scroll.ScrollableHeight) Pause();
        };
        scroll.PreviewMouseWheel += (_, _) => Pause();
        var edit = DS.PillButton(Text("编辑", "Edit"), () =>
        {
            Pause();
            reading.Visibility = Visibility.Collapsed;
            editor.Visibility = Visibility.Visible;
            editor.Focus();
        }, "pencil", id: "notes.edit");
        var clear = DS.PillButton(Text("清空", "Clear"), () =>
        {
            if (MessageBox.Show(this, Text("清空提词器内容？", "Clear the script?"), "FoxRec", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            Pause();
            reading.Visibility = Visibility.Collapsed;
            editor.Visibility = Visibility.Visible;
            editor.Clear();
            editor.Focus();
        }, "trash", id: "notes.clear");
        foreach (var control in new[] { play, pause, edit, clear }) { control.Margin = new Thickness(0, 0, 4, 0); toolbar.Children.Add(control); }
        DockPanel.SetDock(label, Dock.Right);
        toolbar.Children.Add(label);
        toolbar.Children.Add(speed);
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
        var body = new Grid();
        body.Children.Add(editor); body.Children.Add(reading); root.Children.Add(body);
        Content = root;
        var save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        bool changed = false;
        void Save()
        {
            save.Stop();
            if (!changed) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(memo)!);
                File.WriteAllText(memo + ".tmp", editor.Text);
                File.Move(memo + ".tmp", memo, true); changed = false;
            }
            catch (Exception) { Title = Text("提词内容未能保存", "Script could not be saved"); }
        }
        save.Tick += (_, _) => Save();
        SourceInitialized += (_, _) =>
        {
            Excluded = Desktop.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, 0x11);
            if (!Excluded) return;
            try { if (File.Exists(memo)) editor.Text = File.ReadAllText(memo); } catch (IOException) { }
            editor.TextChanged += (_, _) => { changed = true; save.Stop(); save.Start(); };
            root.Visibility = Visibility.Visible;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Space && reading.IsVisible) { if (timer.IsEnabled) Pause(); else Play(); e.Handled = true; }
        };
        Closed += (_, _) => { Pause(); Save(); };
    }
}
