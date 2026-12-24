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
    static readonly string defaultScript = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "memo.txt");
    public bool Excluded { get; private set; }
    bool recordingPaused;
    internal readonly PromptLines Lines;
    internal readonly TextBox Field;
    internal void RecordingPause(bool value) { recordingPaused = value; Lines.Pause(value); }
    public Teleprompter(bool capture = true, string? microphone = null, string? scriptPath = null)
    {
        var memo = scriptPath ?? defaultScript;
        Lines = new PromptLines(capture ? microphone : null) { Visibility = Visibility.Collapsed };
        Title = Text("悬浮提词器", "Teleprompter");
        ShowInTaskbar = false;
        Topmost = true;
        Width = 560; Height = 385; MinHeight = 298; MinWidth = 472;
        FontFamily = App.InterfaceFont;
        Background = SwiftViews.ColorBrush("#212121");
        var root = new DockPanel { Margin = new Thickness(12), Visibility = Visibility.Hidden };
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var editor = Field = new TextBox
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
        void SetFont(double value)
        {
            text.FontSize = editor.FontSize = Math.Clamp(value, 14, 74);
            text.LineHeight = text.FontSize * 1.55; guide.Height = text.LineHeight;
            if (Lines.PromptFont != text.FontSize) Lines.ResizeFont(text.FontSize);
            double margin = Math.Max(0, (scroll.ActualHeight - text.LineHeight) / 2);
            text.Margin = new Thickness(10, margin, 10, margin);
        }
        scroll.SizeChanged += (_, _) => SetFont(text.FontSize);
        var appearance = new DockPanel { Margin = new Thickness(0, 9, 0, 0) };
        var size = DS.Text("", 11, Brushes.White); size.Margin = new Thickness(10, 0, 0, 0);
        var smaller = DS.PillButton("A−", () => SetFont(text.FontSize - 2), id: "notes.smaller");
        var bigger = DS.PillButton("A+", () => SetFont(text.FontSize + 2), id: "notes.larger");
        var mirror = DS.PillButton(Text("水平镜像", "Mirror"), () =>
        {
            bool reverse = text.RenderTransform is not ScaleTransform;
            text.RenderTransformOrigin = new Point(.5, .5);
            text.RenderTransform = reverse ? new ScaleTransform(-1, 1) : Transform.Identity;
            Lines.Mirror(reverse);
            size.Text = reverse ? Text("朗读时镜像", "Mirrored when reading") : "";
        }, "swap", id: "notes.mirror");
        var beginning = DS.PillButton(Text("回到开头", "Start over"), () => { }, "previousFrame", id: "notes.home");
        foreach (var b in new[] { smaller, bigger, mirror, beginning })
        { b.Margin = new Thickness(0, 0, 4, 0); appearance.Children.Add(b); }
        appearance.Children.Add(size);
        DockPanel.SetDock(appearance, Dock.Bottom); root.Children.Add(appearance);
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
            if (Lines.IsVisible) LeaveLines();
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
        beginning.Click += (_, _) =>
        {
            Pause(); Lines.Home(); offset = 0; scroll.ScrollToTop(); editor.ScrollToHome(); editor.CaretIndex = 0;
        };
        play.Click += (_, _) => Play();
        pause.Click += (_, _) => Pause();
        timer.Tick += (_, _) =>
        {
            if (recordingPaused) { watch.Restart(); return; }
            offset += watch.Elapsed.TotalSeconds * speed.Value;
            watch.Restart();
            scroll.ScrollToVerticalOffset(offset);
            if (offset >= scroll.ScrollableHeight) Pause();
        };
        scroll.PreviewMouseWheel += (_, _) => Pause();
        PreviewMouseWheel += (_, e) =>
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            SetFont(text.FontSize + Math.Sign(e.Delta) * 2);
            e.Handled = true;
        };
        void LeaveLines()
        {
            if (!Lines.IsVisible) return;
            int caret = Lines.Offset;
            Lines.Close();
            Lines.Visibility = Visibility.Collapsed;
            editor.Visibility = Visibility.Visible;
            editor.CaretIndex = Math.Clamp(caret, 0, editor.Text.Length);
            speed.Visibility = label.Visibility = Visibility.Visible;
        }
        var lineMode = DS.PillButton(Text("从光标读", "Read here"), () =>
        {
            if (string.IsNullOrWhiteSpace(editor.Text)) { editor.Focus(); return; }
            if (Lines.IsVisible) return;
            Pause();
            int caret = editor.CaretIndex;
            reading.Visibility = editor.Visibility = speed.Visibility = label.Visibility = Visibility.Collapsed;
            Lines.Visibility = Visibility.Visible;
            Lines.Read(editor.Text, caret, editor.FontSize);
        }, "list", id: "notes.lines");
        Lines.IsVisibleChanged += (_, _) => lineMode.Visibility = Lines.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        play.ToolTip = Text("从头开始定速滚动", "Scroll the script at the selected speed");
        lineMode.ToolTip = Text("从编辑光标所在行开始，支持逐行阅读和本机跟读", "Read from the caret using manual cues or on-device speech");
        var edit = DS.PillButton(Text("编辑", "Edit"), () =>
        {
            Pause(); LeaveLines();
            reading.Visibility = Visibility.Collapsed;
            editor.Visibility = Visibility.Visible;
            editor.Focus();
        }, "pencil", id: "notes.edit");
        var clear = DS.PillButton(Text("清空", "Clear"), () =>
        {
            if (MessageBox.Show(this, Text("清空提词器内容？", "Clear the script?"), "FoxRec", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            Pause(); LeaveLines();
            reading.Visibility = Visibility.Collapsed;
            editor.Visibility = Visibility.Visible;
            editor.Clear();
            editor.Focus();
        }, "trash", id: "notes.clear");
        foreach (var control in new[] { play, pause, lineMode, edit, clear }) { control.Margin = new Thickness(0, 0, 4, 0); toolbar.Children.Add(control); }
        DockPanel.SetDock(label, Dock.Right);
        toolbar.Children.Add(label);
        toolbar.Children.Add(speed);
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
        var body = new Grid();
        body.Children.Add(editor); body.Children.Add(reading); body.Children.Add(Lines); root.Children.Add(body);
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
                Project.SaveJson(memo, editor.Text); changed = false;
            }
            catch (Exception) { Title = Text("提词内容未能保存", "Script could not be saved"); }
        }
        save.Tick += (_, _) => Save();
        SourceInitialized += (_, _) =>
        {
            Excluded = Desktop.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, 0x11);
            if (capture && !Excluded) return;
            try { if (File.Exists(memo) && new FileInfo(memo).Length < 4 * 1024 * 1024) editor.Text = File.ReadAllText(memo); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Title = Text("无法读取提词稿", "Could not open the script"); }
            editor.TextChanged += (_, _) => { changed = true; save.Stop(); save.Start(); };
            root.Visibility = Visibility.Visible;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (Lines.IsVisible && e.Key is Key.Home or Key.Up or Key.Down or Key.Space or Key.PageUp or Key.PageDown)
            {
                if (e.Key == Key.Home) Lines.Home();
                else Lines.Step(e.Key is Key.Up or Key.PageUp ? -1 : 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Space && reading.IsVisible) { if (timer.IsEnabled) Pause(); else Play(); e.Handled = true; }
        };
        Closed += (_, _) => { Pause(); Lines.Close(); Save(); };
    }
}
