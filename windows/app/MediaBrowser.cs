using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    readonly HashSet<Guid> chosenAssets = [];
    readonly Dictionary<Guid, Border> assetFrames = [];
    readonly List<Guid> visibleAssets = [];
    Guid? selectionAnchor;
    bool mediaList = SettingsStore.MediaList;
    void RevealMedia()
    {
        RenderSidePanel();
        if (mediaTiles != null) SurfaceMotion.Reveal(mediaTiles);
    }
    double tileSize = SettingsStore.MediaSize;
    WrapPanel? mediaTiles;
    MediaPlayer? audition;
    string? auditioning;
    (string Original, string Shelved)? removedFavorite;

    void StopAudition()
    {
        CloseSourcePreview();
        var player = audition; audition = null; auditioning = null;
        player?.Close();
    }

    void Audition(string file)
    {
        bool same = file == auditioning;
        StopAudition();
        if (same) return;
        PausePlayer(); auditioning = file;
        var player = audition = new MediaPlayer { Volume = .85 };
        player.MediaEnded += (_, _) => { if (player == audition) StopAudition(); };
        player.MediaFailed += (_, _) =>
        {
            if (player != audition) return;
            StopAudition();
            ShowToast(Text("试听失败，请检查音频设备和文件格式。", "Could not preview audio. Check the audio device and format."));
        };
        try { player.Open(new Uri(file)); player.Play(); }
        catch (Exception e) { StopAudition(); ShowToast(e.Message); }
    }

    static bool AssetUsed(Project d, ProjectAsset asset) =>
        d.Layers.Any(l => l.AssetId == asset.Id) ||
        d.Assets.Any(a => a.ElementEdits?.Values.Any(e => e.ImageId == asset.Id) == true) ||
        d.Clips.Select(c => c.Scene).Concat(d.Effects.Select(e => e.Scene))
            .Any(s => s.BackgroundImage == asset.File || s.Sticker == asset.File);

    void SetInBin(IEnumerable<Guid> keys, bool show)
    {
        if (doc is not { } d || operation != null) return;
        var ids = keys.ToHashSet();
        if (ids.Count == 0) return;
        StopAudition(); chosenAssets.Clear(); selectionAnchor = null; focusedAsset = null;
        // Retain project-owned files and references. Hiding a card is an
        // undoable catalog edit, and never invalidates an existing layer.
        Change(() =>
        {
            for (int i = 0; i < d.Assets.Count; i++)
                if (ids.Contains(d.Assets[i].Id)) d.Assets[i] = d.Assets[i] with { InBin = show };
        }, retime: false);
        ShowToast(show ? Text("素材已恢复", "Media restored") :
            Text($"已从素材箱移除 {ids.Count} 项，按 Ctrl+Z 撤销", $"Removed {ids.Count} from the bin. Ctrl+Z to undo."));
    }

    void RenameMedia(string current, Action<string> apply, bool keepExtension)
    {
        string extension = keepExtension ? Path.GetExtension(current) : "";
        string title = Text("重命名素材", "Rename media");
        var panel = new StackPanel { Margin = new Thickness(18) };
        var dialog = Dialog(this, title, panel, 390);
        var field = Input(current[..(current.Length - extension.Length)], title);
        var save = DS.PillButton(Text("完成", "Done"), () =>
        {
            if (string.IsNullOrWhiteSpace(field.Text)) return;
            string name = SanitizeFileName(field.Text) + extension;
            if (name != current) Change(() => apply(name), retime: false);
            dialog.DialogResult = true;
        }, "check", "primary");
        save.IsDefault = true; save.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(field); panel.Children.Add(save);
        dialog.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        dialog.ShowDialog();
    }

    void ShelveFavorite(string path)
    {
        StopAudition();
        try
        {
            if (Path.GetDirectoryName(path) != Imports.Library || !File.Exists(path)) return;
            string stash = Path.Combine(Imports.Library, "Removed", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stash);
            string destination = Path.Combine(stash, Path.GetFileName(path));
            File.Move(path, destination);
            removedFavorite = (path, destination);
            RenderSidePanel();
        }
        catch (IOException e) { ShowToast(e.Message); }
        catch (UnauthorizedAccessException e) { ShowToast(e.Message); }
    }

    void RestoreFavorite()
    {
        if (removedFavorite is not { } item) return;
        try
        {
            File.Move(item.Shelved, item.Original);
            removedFavorite = null; RenderSidePanel();
        }
        catch (IOException e) { ShowToast(e.Message); }
        catch (UnauthorizedAccessException e) { ShowToast(e.Message); }
    }

    // All cards use the same measured content width, even after the vertical
    // scrollbar appears or the user narrows the side column.
    void SizeMediaTiles()
    {
        if (mediaTiles is not { ActualWidth: > 0 } panel) return;
        int columns = mediaList ? 1 : Math.Max(1, (int)Math.Floor(panel.ActualWidth / tileSize));
        panel.ItemWidth = Math.Floor(panel.ActualWidth / columns);
    }

    FrameworkElement BrowserTools()
    {
        var row = new DockPanel { Margin = new Thickness(10, 3, 8, 4) };
        var more = Tool("sliders", Text("素材箱管理", "Manage media"), b =>
        {
            var items = new List<(string, Action)>();
            if (doc is { } d && !library)
            {
                var assets = d.Assets.Where(a => !a.RecordingId.HasValue).ToList();
                if (chosenAssets.Count != 0) items.Add((Text("移除所选素材", "Remove selected"), () => SetInBin(chosenAssets, false)));
                items.Add((Text("移除未使用的素材", "Remove unused"), () =>
                    SetInBin(assets.Where(a => a.InBin && !AssetUsed(d, a)).Select(a => a.Id), false)));
                items.Add((Text("移除全部素材…", "Clear media bin…"), () =>
                {
                    if (MessageBox.Show(this, Text("只从素材箱移除，不删除原文件，也不影响时间线。", "Remove the cards and keep the files and timeline intact?"),
                            "FoxRec", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                        SetInBin(assets.Where(a => a.InBin).Select(a => a.Id), false);
                }));
                if (assets.Any(a => !a.InBin))
                    items.Add((Text("恢复已移除素材", "Restore hidden media"), () => SetInBin(assets.Where(a => !a.InBin).Select(a => a.Id), true)));
            }
            if (removedFavorite != null) items.Add((Text("撤销移出素材库", "Undo library removal"), RestoreFavorite));
            items.Add((Text("在资源管理器中打开素材库", "Open library in Explorer"), () => FileLocations.OpenFolder(Imports.Library)));
            Menu(b, items);
        });
        DockPanel.SetDock(more, Dock.Right); row.Children.Add(more);
        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (list, symbol, name) in new[] { (false, "grid", Text("网格", "Grid")), (true, "list", Text("列表", "List")) })
        {
            var button = Tool(symbol, name, _ =>
            {
                mediaList = list; SettingsStore.MediaList = list; RevealMedia();
            });
            AutomationProperties.SetAutomationId(button, "media.view." + symbol);
            if (list == mediaList) button.Background = DS.ControlWell;
            modes.Children.Add(button);
        }
        DockPanel.SetDock(modes, Dock.Left); row.Children.Add(modes);
        if (!mediaList)
        {
            var scale = new Slider { Minimum = 70, Maximum = 160, Value = tileSize, Style = (Style)FindResource("TimelineScale"),
                Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = Text("缩略图大小", "Thumbnail size") };
            AutomationProperties.SetAutomationId(scale, "media.size");
            scale.ValueChanged += (_, _) => { tileSize = Math.Round(scale.Value); SizeMediaTiles(); };
            scale.PreviewMouseLeftButtonUp += (_, _) => SettingsStore.MediaSize = (int)tileSize;
            scale.LostKeyboardFocus += (_, _) => SettingsStore.MediaSize = (int)tileSize;
            row.Children.Add(scale);
        }
        return new Border { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = DS.Hairline, Child = row };
    }

    void MarkAsset(Guid id)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && selectionAnchor is Guid anchor &&
            visibleAssets.IndexOf(anchor) is int start && start >= 0)
        {
            int end = visibleAssets.IndexOf(id);
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) chosenAssets.Clear();
            foreach (var key in visibleAssets.Skip(Math.Min(start, end)).Take(Math.Abs(end - start) + 1)) chosenAssets.Add(key);
        }
        else
        {
            if (!chosenAssets.Add(id)) chosenAssets.Remove(id);
            selectionAnchor = id;
        }
        foreach (var (key, border) in assetFrames)
            border.BorderBrush = chosenAssets.Contains(key) ? DS.Highlight : Brushes.Transparent;
    }

    FrameworkElement BrowserCard(string title, string detail, string id, Border art, Action activate,
        Func<List<(string, Action)>> menu, Guid? key = null, string? drag = null, Guid? dragId = null,
        string? listen = null, Action? favorite = null, string? libraryPath = null, string? help = null, bool missing = false,
        Action? monitor = null)
    {
        var label = DS.Text(title, 11.5, DS.PrimaryText, FontWeights.Medium);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        var hint = DS.Text(detail, 10.5, missing ? DS.DestructiveInk : DS.TertiaryText);
        hint.TextTrimming = TextTrimming.CharacterEllipsis;
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(label);
        var inner = new DockPanel { LastChildFill = true };
        if (mediaList)
        {
            info.Children.Add(hint);
            art.Width = 58; art.Height = 38; art.Margin = new Thickness(0, 0, 7, 0);
            info.Margin = new Thickness(0, 0, 22, 0);
        }
        else
        {
            art.Width = double.NaN; art.Height = double.NaN;
            art.Margin = new Thickness();
            var cover = new Grid { Height = Math.Clamp(tileSize * .6, 46, 94), Margin = new Thickness(0, 0, 0, 4) };
            cover.Children.Add(art);
            if (!string.IsNullOrWhiteSpace(detail))
            {
                hint.Foreground = Brushes.White; hint.FontSize = 9.5;
                cover.Children.Add(new Border { CornerRadius = new CornerRadius(4),
                    Background = SwiftViews.ColorBrush(missing ? "#CEAB3D30" : "#AA17171A"), Child = hint,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                    Padding = new Thickness(4, 1, 4, 1), Margin = new Thickness(4) });
            }
            DockPanel.SetDock(cover, Dock.Top); inner.Children.Add(cover);
        }
        if (mediaList) inner.Children.Add(art);
        inner.Children.Add(info);
        var frame = new Border { Child = inner, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5),
            Background = key.HasValue && focusedAsset == key ? DS.ControlWell : Brushes.Transparent, Padding = new Thickness(3),
            BorderBrush = key.HasValue && chosenAssets.Contains(key.Value) ? DS.Highlight : Brushes.Transparent };
        if (key.HasValue) { assetFrames[key.Value] = frame; visibleAssets.Add(key.Value); }
        var tile = SwiftViews.Hit(title, id, frame, _ =>
        {
            if (key.HasValue && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
            { MarkAsset(key.Value); return; }
            StopAudition(); activate();
        });
        tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        tile.ToolTip = help ?? title;
        if (drag != null && dragId.HasValue) MakeDraggable(tile, drag, dragId.Value);
        if (libraryPath != null)
        {
            Point? start = null;
            tile.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(tile);
            tile.PreviewMouseLeftButtonUp += (_, _) => start = null;
            tile.PreviewMouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || start is not Point first || (first - e.GetPosition(tile)).Length < 6) return;
                start = null; tile.ReleaseMouseCapture();
                DragDrop.DoDragDrop(tile, new DataObject(DataFormats.FileDrop, new string[] { libraryPath }), DragDropEffects.Copy);
            };
        }
        var root = new Grid { Margin = new Thickness(0, 1, 0, 3), Background = Brushes.Transparent };
        root.Children.Add(tile);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = mediaList ? VerticalAlignment.Center : VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = mediaList ? new Thickness(0,0,4,0) : new Thickness(7) };
        void Command(string symbol, string tooltip, Action<Button> callback, bool always = false)
        {
            var command = SwiftViews.Hit(tooltip, id + "." + symbol, new Border
            {
                Background = SwiftViews.ColorBrush("#BA1E1E1E"), CornerRadius = new CornerRadius(6),
                Height = 20, Width = 20, Child = views.Icon(symbol, 12, Brushes.White)
            }, callback);
            command.Margin = new Thickness(2, 0, 0, 0);
            if (!always)
            {
                void Show() => command.Visibility = root.IsMouseOver || root.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Collapsed;
                root.MouseEnter += (_, _) => Show(); root.MouseLeave += (_, _) => Show();
                root.IsKeyboardFocusWithinChanged += (_, _) => Show();
                Show();
            }
            tools.Children.Add(command);
        }
        string preview = Text("在画布预览", "Preview on canvas");
        if (monitor != null) Command("eye", preview, _ => monitor());
        if (listen != null) Command("play", Text("试听或停止", "Play or stop audio"), _ => Audition(listen));
        if (favorite != null) Command("bookmark", Text("收藏到素材库", "Save to library"), _ => favorite());
        void Options(Button anchor)
        {
            var options = menu();
            if (monitor != null) options.Insert(0, (preview, monitor));
            Menu(anchor, options);
        }
        Command("chevronDown", Text("素材操作", "Media options"), Options, true);
        var fit = new Viewbox { Child = tools, StretchDirection = StretchDirection.DownOnly,
            VerticalAlignment = tools.VerticalAlignment, HorizontalAlignment = HorizontalAlignment.Right };
        root.Children.Add(fit);
        tile.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; Options(tile); };
        return root;
    }
}
