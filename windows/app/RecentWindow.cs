using System;
using System.Collections.Generic;
using System.IO;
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

internal sealed class RecentWindow : Window
{
    const int PageSize = 30;
    readonly RecentProjects store;
    readonly string directory;
    readonly TextBlock summary = DS.Text("", 12, DS.SecondaryText);
    readonly StackPanel list = new(), properties = new();
    readonly ScrollViewer scroll;
    readonly Border filters = new(), poster = new() { Height = 178, Background = DS.ControlWell, CornerRadius = new CornerRadius(10) };
    readonly Button before, after;
    internal readonly TextBox Search;
    internal RecentProject? Chosen { get; private set; }
    internal RecentProject? Current { get; private set; }
    internal bool HasPoster => poster.Background is ImageBrush;
    internal int Results => matches.Count;
    List<RecentProject> items = [], matches = [];
    int mode, page;
    CancellationTokenSource? scanning, decoding;
    bool closed;

    internal RecentWindow(string root, RecentProjects history)
    {
        directory = root;
        store = history;
        Title = Text("最近项目", "Recent projects");
        AutomationProperties.SetAutomationId(this, "recent.window");
        Width = Math.Min(860, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(570, SystemParameters.WorkArea.Height - 24);
        MinWidth = 635; MinHeight = 418; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false; Background = DS.PanelSurface; FontFamily = App.InterfaceFont;
        var body = new DockPanel { Margin = new Thickness(18, 14, 18, 14) };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var refresh = DS.PillButton(Text("刷新", "Refresh"), Reload, "refresh", id: "recent.refresh");
        DockPanel.SetDock(refresh, Dock.Right); top.Children.Add(refresh);
        top.Children.Add(DS.Text(Title, 21, DS.PrimaryText, FontWeights.SemiBold));
        DockPanel.SetDock(top, Dock.Top); body.Children.Add(top);
        var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        after = DS.PillButton(Text("下一页", "Next"), () => { ++page; Display(); }, id: "recent.next");
        before = DS.PillButton(Text("上一页", "Previous"), () => { --page; Display(); }, id: "recent.previous");
        foreach (var b in new[] { after, before })
        {
            b.IsEnabled = false; b.Margin = new Thickness(4, 0, 0, 0);
            DockPanel.SetDock(b, Dock.Right); bottom.Children.Add(b);
        }
        var clear = DS.PillButton(Text("清除打开记录", "Clear history"), Clear, id: "recent.clear");
        clear.Margin = new Thickness(0, 0, 10, 0); bottom.Children.Add(clear); bottom.Children.Add(summary);
        DockPanel.SetDock(bottom, Dock.Bottom); body.Children.Add(bottom);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(325) });
        var left = new DockPanel { Margin = new Thickness(0, 0, 18, 0) };
        var query = new DockPanel { Margin = new Thickness(1, 0, 0, 9) };
        var tag = DS.Text(Text("搜索", "Search"), 12, DS.SecondaryText);
        tag.Margin = new Thickness(0, 0, 9, 0);
        query.Children.Add(tag);
        Search = new TextBox { BorderThickness = new Thickness(0), Background = DS.ControlWell, Padding = new Thickness(9, 6, 9, 6),
            Foreground = DS.PrimaryText, CaretBrush = DS.PrimaryText, FontSize = 13 };
        Search.ToolTip = Text("按标题或路径搜索", "Search by title or path");
        AutomationProperties.SetName(Search, (string)Search.ToolTip);
        AutomationProperties.SetAutomationId(Search, "recent.search");
        query.Children.Add(Search);
        DockPanel.SetDock(query, Dock.Top); left.Children.Add(query);
        filters.Margin = new Thickness(0, 0, 0, 10);
        DockPanel.SetDock(filters, Dock.Top); left.Children.Add(filters);
        scroll = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        left.Children.Add(scroll);
        content.Children.Add(left);
        var side = new StackPanel();
        side.Children.Add(poster); side.Children.Add(properties);
        var right = new ScrollViewer { Content = side, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(right, 1); content.Children.Add(right);
        body.Children.Add(content); Content = body;
        Search.TextChanged += (_, _) => { page = 0; Display(); };
        Loaded += (_, _) => { Search.Focus(); Reload(); };
        Closed += (_, _) => { closed = true; scanning?.Cancel(); decoding?.Cancel(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter && Keyboard.FocusedElement == Search) Accept();
            else if (e.Key == Key.F && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Search.Focus(); Search.SelectAll(); }
            else if (e.Key is Key.Down or Key.Up && Current != null && Keyboard.FocusedElement == Search)
            {
                int i = Math.Clamp(matches.IndexOf(Current) + (e.Key == Key.Down ? 1 : -1), 0, matches.Count - 1);
                page = i / PageSize;
                Display(matches[i].File);
            }
            else return;
            e.Handled = true;
        };
    }
    async void Reload()
    {
        scanning?.Cancel();
        string? selected = Current?.File;
        using var task = scanning = new CancellationTokenSource();
        summary.Text = Text("正在读取项目…", "Reading projects…");
        try
        {
            var loaded = await Task.Run(() => store.Scan(directory, task.Token), task.Token);
            if (closed || scanning != task) return;
            items = loaded;
            Display(selected);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!closed && scanning == task) summary.Text = e.Message; }
        finally { if (scanning == task) scanning = null; }
    }
    void Clear()
    {
        if (MessageBox.Show(this, Text("清除本机的打开记录和置顶？工程和录制均会保留，录制目录中的项目仍可浏览。",
            "Clear history and pins on this PC? Project files are kept. The recordings folder is still shown."),
            Title, MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        try { store.Clear(); mode = page = 0; Reload(); }
        catch (Exception ex) { summary.Text = ex.Message; }
    }
    void Accept()
    {
        if (Current == null || closed) return;
        Chosen = Current;
        Close();
    }
    void Display(string? selected = null)
    {
        filters.Child = DS.Segmented([(0, Text("全部", "All"), (string?)null), (1, Text("置顶", "Pinned"), "bookmark"),
            (2, Text("可恢复", "Recover"), "refresh")], mode, value => { mode = value; page = 0; Display(); });
        string key = Search.Text.Trim();
        matches = items.Where(i => (mode == 0 || mode == 1 && i.Pinned || mode == 2 && i.Recoverable) && i.Matches(key)).ToList();
        int preferred = selected == null ? -1 : matches.FindIndex(i => i.File == selected);
        int pages = Math.Max(1, (matches.Count + PageSize - 1) / PageSize);
        page = Math.Clamp(preferred >= 0 ? preferred / PageSize : page, 0, pages - 1);
        before.IsEnabled = page > 0; after.IsEnabled = page + 1 < pages;
        summary.Text = Text($"{matches.Count} 个项目   ·   {page + 1} / {pages}", $"{matches.Count} projects   ·   {page + 1} / {pages}");
        list.Children.Clear(); scroll.ScrollToTop();
        Current = matches.ElementAtOrDefault(preferred >= 0 ? preferred : page * PageSize);
        foreach (var row in matches.Skip(page * PageSize).Take(PageSize))
        {
            var panel = new DockPanel();
            var icon = SwiftViews.Shared.Icon(row.Pinned ? "bookmark" : row.Recoverable ? "refresh" : "film", 16, row.Pinned ? DS.Highlight : DS.SecondaryText);
            icon.Margin = new Thickness(0, 0, 10, 0);
            panel.Children.Add(icon);
            var lines = new StackPanel();
            var title = DS.Text(row.Title, 13, DS.PrimaryText, FontWeights.SemiBold);
            title.TextTrimming = TextTrimming.CharacterEllipsis; lines.Children.Add(title);
            var detail = DS.Text($"{row.Seen.ToLocalTime():yyyy-MM-dd  HH:mm}   ·   " +
                (row.Recoverable ? Text("恢复录制", "Recover recording") : Path.GetFileName(row.File)), 11, DS.SecondaryText);
            detail.TextTrimming = TextTrimming.CharacterEllipsis; lines.Children.Add(detail);
            panel.Children.Add(lines);
            var fill = new Border { Background = row == Current ? DS.ControlWell : Brushes.Transparent,
                CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 9, 10, 9), Child = panel };
            var button = SwiftViews.Hit(row.Title, "recent.row." + list.Children.Count, fill, _ =>
            {
                foreach (Button b in list.Children) ((Border)b.Content).Background = Brushes.Transparent;
                fill.Background = DS.ControlWell; Current = row; Details();
            });
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.MouseDoubleClick += (_, e) => { e.Handled = true; Current = row; Accept(); };
            list.Children.Add(button);
            if (row == Current && preferred >= 0) button.BringIntoView();
        }
        if (Current == null) list.Children.Add(DS.InfoNote("folder", Text("没有匹配的项目。", "No projects found.")));
        Details();
    }
    void Details()
    {
        properties.Children.Clear();
        decoding?.Cancel();
        poster.Background = DS.ControlWell;
        poster.Child = SwiftViews.Shared.Icon("film", 28, DS.TertiaryText);
        if (Current is not { } item) return;
        var title = DS.Text(item.Title, 16, DS.PrimaryText, FontWeights.SemiBold);
        title.TextWrapping = TextWrapping.Wrap; title.Margin = new Thickness(0, 12, 0, 5); properties.Children.Add(title);
        if (item.Width > 0 && item.Height > 0 && item.SourceLength > 0)
            properties.Children.Add(DS.Text(Text("原始视频", "Source") + $"   {item.Width} × {item.Height}   ·   {Editor.Timecode(item.SourceLength)}", 12, DS.SecondaryText));
        var path = DS.Text(item.File, 11.5, DS.SecondaryText);
        path.Margin = new Thickness(0, 7, 0, 12); path.TextWrapping = TextWrapping.Wrap;
        if (item.Recoverable) path.Text = Path.Combine(item.Folder, "screen.mp4");
        properties.Children.Add(path);
        var actions = new WrapPanel();
        var open = DS.PillButton(item.Recoverable ? Text("恢复录制", "Recover") : Text("打开", "Open"), Accept, "film", "primary", "recent.open");
        actions.Children.Add(open);
        var pin = DS.PillButton(item.Pinned ? Text("取消置顶", "Unpin") : Text("置顶", "Pin"), () =>
        {
            if (store.Remember(item.File, !item.Pinned)) Reload();
            else summary.Text = Text("无法保存或已满 32 个置顶项目", "Unable to save or already 32 pins");
        }, "bookmark", id: "recent.pin");
        pin.Margin = new Thickness(6, 0, 6, 4); actions.Children.Add(pin);
        actions.Children.Add(DS.PillButton(Text("目录", "Folder"), () =>
        {
            if (Directory.Exists(item.Folder)) FileLocations.OpenFolder(item.Folder);
            else Reload();
        }, "folder", id: "recent.folder"));
        properties.Children.Add(actions);
        Poster(item);
    }

    async void Poster(RecentProject item)
    {
        using var request = decoding = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        try
        {
            await Task.Delay(110, request.Token);
            var bitmap = await Task.Run(() =>
            {
                string path = Path.Combine(item.Folder, "screen.mp4");
                if (!File.Exists(path) || (File.GetAttributes(path) & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0) return null;
                using var preview = new Decoder(path, Math.Min(.9, item.SourceLength * .24), 512, 288, 12, request.Token, single: true, poster: true);
                return preview.Next() ? Editor.ToPreviewImage(preview.Frame) : null;
            }, request.Token);
            if (closed || request.IsCancellationRequested || bitmap == null || Current != item || request != decoding) return;
            poster.Background = new ImageBrush(bitmap) { Stretch = Stretch.Uniform };
            poster.Child = null;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* Missing media can be repaired after opening. */ }
        finally { if (request == decoding) decoding = null; }
    }
}
