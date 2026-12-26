using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    string? wallpaperGroup;
    int wallpaperPage;
    (string Path, string Asset)? lastWallpaper;

    FrameworkElement WallpaperShelf(Scene scene, Action<Action> edit)
    {
        var project = doc;
        var shelf = new StackPanel();
        var albums = new Grid { Height = 124 };
        var heading = DS.Text("", 12, DS.SecondaryText, FontWeights.Medium);
        heading.Margin = new Thickness(1, 9, 0, 5);
        var items = new UniformGrid { Columns = 3, Margin = new Thickness(-3, 0, -3, 0) };
        var pages = new DockPanel();
        shelf.Children.Add(albums); shelf.Children.Add(heading);
        shelf.Children.Add(items); shelf.Children.Add(pages);
        AutomationProperties.SetAutomationId(shelf, "background.wallpapers");
        CancellationTokenSource? loading = null;
        shelf.Unloaded += (_, _) => { loading?.Cancel(); loading?.Dispose(); loading = null; };
        var studio = new WallpaperLibrary.Group(Text("渐变", "Gradients"), Wallpaper.Studio);

        async void Load(Wallpaper item, Image view, CancellationToken ct)
        {
            try
            {
                var thumb = await WallpaperLibrary.Thumb(item, ct);
                if (!ct.IsCancellationRequested) view.Source = thumb;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }

        async void Choose(Wallpaper wallpaper, Button button)
        {
            if (project == null || project != doc || operation != null || !button.IsEnabled) return;
            button.IsEnabled = false;
            try
            {
                string? asset = null;
                if (wallpaper.File is string file)
                {
                    asset = await Task.Run(() => WallpaperLibrary.Import(project.Folder, file));
                    if (project != doc || !button.IsLoaded || operation != null) return;
                    lastWallpaper = (file, asset);
                }
                edit(() =>
                {
                    scene.Material = asset == null ? wallpaper.Key : null;
                    scene.BackgroundImage = asset;
                });
            }
            catch (Exception e) { Error(e); }
            finally { button.IsEnabled = true; }
        }

        MouseEventHandler? leave = null;
        void Populate(WallpaperLibrary.Group[] groups, bool reveal)
        {
            loading?.Cancel(); loading?.Dispose();
            loading = new();
            var token = loading.Token;
            int selected = Math.Max(0, Array.FindIndex(groups, g => g.Name == wallpaperGroup));
            var current = groups[selected];
            albums.Children.Clear(); albums.ColumnDefinitions.Clear();
            items.Children.Clear(); pages.Children.Clear();
            void Open(int index)
            {
                for (int i = 0; i < albums.ColumnDefinitions.Count; ++i)
                {
                    double weight = index == i ? 5 : index < 0 && i == selected ? 3.4 : 1;
                    albums.ColumnDefinitions[i].Width = new GridLength(weight, GridUnitType.Star);
                }
            }

            for (int i = 0; i < groups.Length; ++i)
            {
                int index = i;
                var album = groups[i];
                var cover = new Image { Stretch = Stretch.UniformToFill };
                var tag = DS.Text(album.Name, 11, Brushes.White, FontWeights.SemiBold);
                tag.TextTrimming = TextTrimming.CharacterEllipsis;
                var badge = new Border { Child = tag, Padding = new Thickness(5, 3, 5, 3), CornerRadius = new CornerRadius(6),
                    Background = SwiftViews.ColorBrush("#AE121416"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4) };
                var panel = new Grid { ClipToBounds = true };
                panel.Children.Add(cover); panel.Children.Add(badge);
                panel.SizeChanged += (_, _) =>
                {
                    panel.Clip = new RectangleGeometry(new Rect(panel.RenderSize), 9, 9);
                    badge.Visibility = panel.ActualWidth > 46 ? Visibility.Visible : Visibility.Collapsed;
                };
                var edge = new Border { Child = panel, Margin = new Thickness(2, 0, 2, 0), CornerRadius = new CornerRadius(10),
                    Background = DS.ControlWell, BorderThickness = new Thickness(1.5), BorderBrush = selected == i ? DS.Highlight : Brushes.Transparent };
                var button = SwiftViews.Hit(album.Name, "wallpaper.group." + i, edge, _ =>
                {
                    wallpaperGroup = album.Name; wallpaperPage = 0; Populate(groups, true);
                });
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch; button.VerticalContentAlignment = VerticalAlignment.Stretch;
                button.MouseEnter += (_, _) => Open(index);
                button.GotKeyboardFocus += (_, _) => Open(index);
                button.LostKeyboardFocus += (_, _) => Open(-1);
                Grid.SetColumn(button, i); albums.ColumnDefinitions.Add(new ColumnDefinition());
                albums.Children.Add(button);
                Load(album.Items[0], cover, token);
            }
            if (leave != null) albums.MouseLeave -= leave;
            leave = (_, _) => Open(-1);
            albums.MouseLeave += leave;
            Open(-1);
            // With no system library the redundant single cover is omitted.
            albums.Visibility = groups.Length <= 1 ? Visibility.Collapsed : Visibility.Visible;
            heading.Text = $"{current.Name}  ·  {current.Items.Length}";
            const int pageSize = 12;
            int lastPage = (current.Items.Length - 1) / pageSize;
            int page = wallpaperPage = Math.Clamp(wallpaperPage, 0, lastPage);
            foreach (var item in current.Items.Skip(page * pageSize).Take(pageSize))
            {
                bool active = item.File == null ? scene.Material == item.Key : lastWallpaper is { } last &&
                    last.Path == item.File && last.Asset == scene.BackgroundImage;
                var view = new Image { Stretch = Stretch.UniformToFill };
                var panel = new Grid { Height = 76, ClipToBounds = true };
                panel.SizeChanged += (_, _) => panel.Clip = new RectangleGeometry(new Rect(panel.RenderSize), 8, 8);
                panel.Children.Add(view);
                var name = DS.Text(item.Name, 10.5, Brushes.White);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                panel.Children.Add(new Border { Background = SwiftViews.ColorBrush("#A5000000"), CornerRadius = new CornerRadius(6),
                    Child = name, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(4), Padding = new Thickness(5, 2, 5, 2) });
                var frame = new Border { Child = panel, Background = DS.ControlWell, CornerRadius = new CornerRadius(9), Margin = new Thickness(3),
                    BorderThickness = new Thickness(2), BorderBrush = active ? DS.Highlight : Brushes.Transparent };
                var button = SwiftViews.Hit(item.Name, item.File == null ? item.Key : "wallpaper.item." + items.Children.Count,
                    frame, b => Choose(item, b));
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                items.Children.Add(button);
                Load(item, view, token);
            }
            if (lastPage > 0)
            {
                var prev = Tool("chevronLeft", Text("上一页", "Previous page"), _ => { wallpaperPage--; Populate(groups, true); });
                var next = Tool("chevron", Text("下一页", "Next page"), _ => { wallpaperPage++; Populate(groups, true); });
                prev.IsEnabled = page > 0; next.IsEnabled = page < lastPage;
                DockPanel.SetDock(prev, Dock.Left); DockPanel.SetDock(next, Dock.Right);
                pages.Children.Add(prev); pages.Children.Add(next);
                var count = DS.Text($"{page + 1} / {lastPage + 1}", 12, DS.SecondaryText);
                count.HorizontalAlignment = HorizontalAlignment.Center; pages.Children.Add(count);
            }
            if (reveal) SurfaceMotion.Reveal(items);
        }
        shelf.Loaded += async (_, _) =>
        {
            var catalog = WallpaperLibrary.Windows.Value;
            if (!catalog.IsCompletedSuccessfully) Populate([studio], false);
            var active = loading;
            var system = await catalog;
            if (shelf.IsLoaded && active == loading)
                Populate([studio, .. system], false);
        };
        return shelf;
    }
}
