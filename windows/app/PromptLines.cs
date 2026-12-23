using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed class PromptLines : DockPanel
{
    readonly UniformGrid lines = new() { Columns = 1, Rows = 3, RenderTransformOrigin = new(.5, .5) };
    readonly TextBlock status = DS.Text("", 11, Brushes.LightGray);
    readonly TextBlock count = DS.Text("", 11, Brushes.LightGray);
    readonly Button previous, next, follow, rows;
    readonly string? mic;
    readonly DispatcherTimer resize = new() { Interval = TimeSpan.FromMilliseconds(100) };
    string draft = "";
    PromptScript? script;
    CancellationTokenSource? session;
    int start, revision;
    bool paused, enabled, failed;
    internal double PromptFont { get; private set; } = 22;
    internal int Offset => script?.Offset ?? start;
    internal int Current => script?.Position ?? 0;

    internal PromptLines(string? microphone)
    {
        mic = microphone;
        var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        Button ActionButton(string id, string name, string title, Action action)
        {
            var b = new Button { Content = name, ToolTip = title, FontSize = 12, Background = SwiftViews.ColorBrush("#3C3D40"),
                Foreground = Brushes.White, Padding = new Thickness(10, 5, 10, 5) };
            AutomationProperties.SetName(b, title);
            AutomationProperties.SetAutomationId(b, "notes." + id);
            b.Click += (_, _) => action();
            bar.Children.Add(b);
            return b;
        }
        previous = ActionButton("previous", "↑", Text("上一行", "Previous line"), () => Step(-1));
        count.Margin = new Thickness(5, 0, 5, 0);
        bar.Children.Add(count);
        next = ActionButton("next", "↓", Text("下一行", "Next line"), () => Step(1));
        rows = ActionButton("rows", RowsLabel(), Text("显示行数", "Visible lines"), () =>
        {
            lines.Rows = lines.Rows == 5 ? 1 : lines.Rows + 2;
            Update();
        });
        follow = ActionButton("follow", Text("语音跟读", "Follow voice"),
            mic == null ? Text("录制时启用麦克风后可用", "Enable the microphone for recording to use this") :
                Text("仅在本机识别本次录制的麦克风声音", "Use the microphone track from this recording on this device only"),
            () => { enabled = !enabled; Restart(); });
        follow.IsEnabled = mic != null;
        ToolTipService.SetShowOnDisabled(follow, true);
        status.TextWrapping = TextWrapping.Wrap;
        status.HorizontalAlignment = HorizontalAlignment.Center;
        SetDock(bar, Dock.Bottom); Children.Add(bar);
        SetDock(status, Dock.Bottom); Children.Add(status);
        Children.Add(lines);
        resize.Tick += (_, _) => { resize.Stop(); Reflow(); };
        SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged || !IsVisible || draft.Length == 0) return;
            resize.Stop(); resize.Start();
        };
        lines.PreviewMouseWheel += (_, e) =>
        {
            if (!e.Handled) { Step(-Math.Sign(e.Delta)); e.Handled = true; }
        };
    }

    string RowsLabel() => Text($"{lines.Rows} 行", $"{lines.Rows} lines");
    internal void Mirror(bool mirror) => lines.RenderTransform = mirror ? new ScaleTransform(-1, 1) : Transform.Identity;
    internal void Read(string text, int caret, double font)
    {
        draft = text; start = caret;
        PromptFont = font; script = null;
        Reflow();
    }
    internal void ResizeFont(double font) { PromptFont = font; if (draft.Length != 0) Reflow(); }
    async void Reflow()
    {
        if (draft.Length == 0) return;
        int at = Offset, version = ++revision;
        string text = draft;
        double capacity = ((ActualWidth > 50 ? ActualWidth : 420) - 24) / PromptFont;
        var revised = text.Length < 10000 ? new PromptScript(text, capacity, at) : await Task.Run(() => new PromptScript(text, capacity, at));
        if (version != revision) return;
        script = revised;
        Update();
    }

    internal void Home() => Step(-Current);
    internal void Step(int delta)
    {
        if (script == null) return;
        script.Seek(Current + delta);
        Update();
    }
    internal void Pause(bool value)
    {
        if (paused == value) return;
        paused = value;
        Restart();
    }
    internal void Close()
    {
        resize.Stop();
        draft = ""; enabled = false; ++revision;
        StopSession();
    }
    void StopSession()
    {
        var old = session;
        session = null;
        if (old != null) _ = old.CancelAsync();
    }
    async void Restart()
    {
        StopSession();
        failed = false;
        Update();
        if (!enabled || paused || mic == null || script == null) return;
        var language = script.Language;
        using var current = session = new CancellationTokenSource();
        try
        {
            await Task.Run(() => PromptSpeech.Follow(mic, language, (s, fresh) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (session != current) return;
                    script?.Hear(s, fresh);
                    Update();
                });
            }, current.Token));
        }
        catch (Exception) when (session != current || current.IsCancellationRequested) { }
        catch (Exception) { enabled = false; failed = true; }
        finally
        {
            if (session == current) { session = null; Update(); }
        }
    }
    void Update()
    {
        int n = script?.Lines.Count ?? 0;
        rows.Content = RowsLabel();
        count.Text = $"{Math.Min(n, Current + 1)}  /  {n}";
        previous.IsEnabled = Current > 0;
        next.IsEnabled = Current + 1 < n;
        follow.IsEnabled = mic != null && n > 0;
        follow.Content = enabled ? Text("停止跟读", "Stop following") : Text("语音跟读", "Follow voice");
        follow.Background = SwiftViews.ColorBrush(enabled ? "#23746A" : "#3C3D40");
        status.Text = failed ? Text("跟读暂不可用，可以手动翻行", "Voice unavailable. Use the arrow keys.") :
            paused && enabled ? Text("暂停录制时已停止跟读", "Voice paused with recording") :
            !enabled ? Text("方向键或滚轮翻行", "Use arrows or the wheel to move") :
            script?.OffScript == true ? Text("未匹配到稿件，可按方向键定位", "Off script. Use arrows to reposition.") :
            script?.Language == "zh" ? Text("本机跟读 · 中文", "On-device · Mandarin") : Text("本机跟读 · 英语", "On-device · English");
        lines.Children.Clear();
        for (int row = 0; row < lines.Rows; ++row)
        {
            int line = Current + row - (lines.Rows > 1 ? 1 : 0);
            bool active = line == Current;
            var text = DS.Text(line >= 0 && line < n ? script!.Lines[line].Text : "", PromptFont,
                active ? Brushes.White : Brushes.DarkGray, active ? FontWeights.SemiBold : FontWeights.Normal);
            lines.Children.Add(new Border
            {
                Background = active ? SwiftViews.ColorBrush("#FF28483F") : Brushes.Transparent, CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 2, 8, 2),
                Child = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = text }
            });
        }
    }
}
