using System;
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

// Separate from the scrolling camera script. Memo text is local to this
// profile and is never included in a project archive, caption or export.
internal sealed class FloatingMemo : Window
{
    static readonly string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoxRec", "recording-notes.txt");
    internal static FloatingMemo? Current { get; private set; }
    internal bool Excluded { get; private set; }
    internal readonly TextBox Field;
    internal static void Open(Window owner, Func<double?> mark, bool recording, Action<string> notify)
    {
        if (Current != null) { Current.Activate(); return; }
        var memo = Current = new FloatingMemo(local, mark, recording) { Owner = owner };
        memo.Closed += (_, _) => Current = null;
        memo.Show();
        if (recording && !memo.Excluded)
        {
            memo.Close();
            notify(Text("无法排除备忘录，已关闭。", "The memo could not be excluded and was closed."));
        }
    }

    internal FloatingMemo(string file, Func<double?> mark, bool recording)
    {
        Title = Text("悬浮备忘录", "Floating memo") + " · FoxRec";
        Width = 386; Height = 322; MinWidth = 312; MinHeight = 202;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true; ShowInTaskbar = false;
        Background = DS.PanelSurface; FontFamily = App.InterfaceFont;
        var body = new DockPanel { Margin = new Thickness(12, 10, 12, 10), Visibility = Visibility.Hidden };
        var footer = DS.Text(Text("仅保存在本机 · Ctrl + Enter 插入标记", "Local only · Ctrl + Enter to mark"), 11, DS.TertiaryText);
        footer.Margin = new Thickness(2, 8, 0, 0); footer.TextWrapping = TextWrapping.Wrap;
        var tools = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        DockPanel.SetDock(footer, Dock.Bottom); body.Children.Add(footer);
        DockPanel.SetDock(tools, Dock.Top); body.Children.Add(tools);
        Field = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontSize = 15, Padding = new Thickness(10), BorderThickness = new Thickness(0), Foreground = DS.PrimaryText,
            CaretBrush = DS.PrimaryText, Background = Brushes.Transparent, IsUndoEnabled = true, MaxLength = 250000
        };
        AutomationProperties.SetName(Field, Text("备忘内容", "Notes"));
        body.Children.Add(new Border { Background = DS.PanelRaised, Child = Field, CornerRadius = new CornerRadius(10),
            BorderBrush = DS.Hairline, BorderThickness = new Thickness(1) });
        Content = body;
        void Stamp()
        {
            if (mark() is not double t)
            {
                footer.Text = Text("请在有效的录制或视频位置添加标记。", "Choose an active recording or video position.");
                return;
            }
            string stamp = "[" + Editor.Timecode(t) + "] ";
            int i = Field.SelectionStart;
            if (i > 0 && Field.Text[i - 1] != '\n') stamp = Environment.NewLine + stamp;
            Field.SelectedText = stamp;
            Field.CaretIndex = i + stamp.Length;
            Field.Focus();
        }
        var stamp = DS.PillButton(Text("插入标记", "Add marker"), Stamp, "bookmark", "primary", "memo.stamp");
        tools.Children.Add(stamp);
        var size = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal };
        foreach (int step in new[] { -2, 2 })
        {
            var b = DS.PillButton(step < 0 ? "A−" : "A+", () => Field.FontSize = Math.Clamp(Field.FontSize + step, 11, 41));
            b.Margin = new Thickness(4, 0, 0, 0); size.Children.Add(b);
        }
        tools.Children.Add(size);
        bool dirty = false;
        var save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        void Save()
        {
            save.Stop();
            if (!dirty) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                Project.SaveJson(file, Field.Text);
                dirty = false;
                footer.Text = Text("已存到本机 · Ctrl + Enter 插入标记", "Saved locally · Ctrl + Enter to mark");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { footer.Text = Text("备忘录保存失败，请检查目录权限。", "Unable to save memo. Check folder access."); }
        }
        save.Tick += (_, _) => Save();
        SourceInitialized += (_, _) =>
        {
            Excluded = Desktop.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, 0x11);
            if (recording && !Excluded) return;
            if (File.Exists(file))
            {
                try
                {
                    if (new FileInfo(file).Length > 2 * 1024 * 1024) throw new IOException();
                    Field.Text = File.ReadAllText(file); Field.CaretIndex = Field.Text.Length;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    footer.Text = Text("无法读取备忘录。", "Unable to read the memo.");
                    Field.IsReadOnly = true; stamp.IsEnabled = false;
                }
            }
            Field.TextChanged += (_, _) => { dirty = true; save.Stop(); save.Start(); };
            body.Visibility = Visibility.Visible;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && stamp.IsEnabled) { Stamp(); e.Handled = true; }
        };
        Closed += (_, _) => Save();
    }
}
