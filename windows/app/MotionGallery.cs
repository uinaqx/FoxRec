using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    Window BuildMotionGallery(Action<MotionTemplate?> choose)
    {
        double width = Math.Min(SystemParameters.WorkArea.Width - 24, 966);
        var panel = new DockPanel { Background = DS.PanelSurface, Margin = new Thickness(23, 16, 23, 18) };
        var win = Dialog(this, Text("动效模板", "Motion templates"), new Border { Child = panel, Background = DS.PanelSurface }, width);
        win.SizeToContent = SizeToContent.Manual;
        win.Height = Math.Min(SystemParameters.WorkArea.Height - 32, 778);
        win.ResizeMode = ResizeMode.CanResize;
        win.MinWidth = Math.Min(630, width);
        win.MinHeight = Math.Min(430, win.Height);
        var top = new DockPanel { Margin = new Thickness(3, 0, 5, 9) };
        var importer = DS.PillButton(Text("导入 HTML…", "Import HTML…"), () => { win.Close(); choose(null); }, "plus");
        DockPanel.SetDock(importer, Dock.Right); top.Children.Add(importer);
        top.Children.Add(DS.InspectorHeader(Text("动效模板", "Motion templates")));
        DockPanel.SetDock(top, Dock.Top); panel.Children.Add(top);
        var hint = DS.Text(Text("点击模板编辑文字、颜色和位置。完成后会在播放头处添加一个独立片段。",
            "Select a template to edit its text, colors and position. Apply to add a new clip at the playhead."), 12, DS.SecondaryText);
        hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new Thickness(5, 0, 4, 13);
        DockPanel.SetDock(hint, Dock.Top); panel.Children.Add(hint);
        var cards = new UniformGrid { Columns = 3, VerticalAlignment = VerticalAlignment.Top };
        win.SizeChanged += (_, _) => cards.Columns = win.ActualWidth < 830 ? 2 : win.ActualWidth >= 1170 ? 4 : 3;
        foreach (var item in MotionTemplate.All(English))
        {
            var content = new StackPanel();
            var source = new BitmapImage(new Uri($"pack://application:,,,/MotionPreview/{item.Key}-{(English ? "en" : "zh")}.png"));
            var art = new Image { Source = source, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
            var composition = new Grid();
            if (still.Source is BitmapSource frame)
                composition.Children.Add(new Image { Source = frame, Stretch = Stretch.UniformToFill,
                    Opacity = .76, Width = 448, Height = 252, ClipToBounds = true });
            composition.Children.Add(art);
            var swatch = new Border
            {
                Background = new LinearGradientBrush(Color.FromRgb(90, 111, 148), Color.FromRgb(208, 174, 136), 32), Child = new Viewbox { Child = composition, Stretch = Stretch.Uniform },
                CornerRadius = new CornerRadius(7)
            };
            swatch.SizeChanged += (_, _) => swatch.Clip = new RectangleGeometry(new Rect(swatch.RenderSize), 7, 7);
            content.Children.Add(swatch);
            var line = new DockPanel { Margin = new Thickness(3, 7, 2, 2) };
            var seconds = DS.Text($"{item.Duration:0.#} s", 11, DS.TertiaryText);
            DockPanel.SetDock(seconds, Dock.Right); line.Children.Add(seconds);
            line.Children.Add(DS.Text(item.Name, 14, DS.PrimaryText, FontWeights.SemiBold));
            content.Children.Add(line);
            var description = DS.Text(item.Detail, 11.5, DS.SecondaryText);
            description.Margin = new Thickness(3, 0, 0, 3); content.Children.Add(description);
            var tile = new Border { Child = content, Background = DS.PanelRaised, Padding = new Thickness(7), CornerRadius = new CornerRadius(12),
                BorderBrush = DS.Hairline, BorderThickness = new Thickness(1) };
            var pick = SwiftViews.Hit(item.Name, "motion.template." + item.Key, tile, _ => { win.Close(); choose(item); });
            pick.MouseEnter += (_, _) => tile.BorderBrush = DS.Highlight;
            pick.MouseLeave += (_, _) => tile.BorderBrush = DS.Hairline;
            pick.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            pick.VerticalContentAlignment = VerticalAlignment.Top;
            pick.Margin = new Thickness(5);
            cards.Children.Add(pick);
        }
        panel.Children.Add(new ScrollViewer { Content = cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        win.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) win.Close(); };
        return win;
    }

    void MotionGallery()
    {
        if (doc == null || operation != null) return;
        PausePlayer();
        bool picked = false;
        MotionTemplate? choice = null;
        BuildMotionGallery(t => { choice = t; picked = true; }).ShowDialog();
        if (!picked) return;
        if (choice != null) OpenMotionDesigner(template: choice);
        else
        {
            var file = new Microsoft.Win32.OpenFileDialog { Filter = "HTML Motion|*.html;*.htm;*.dmhtml" };
            if (file.ShowDialog(this) == true) ImportFiles([file.FileName], false);
        }
    }

    async void OpenMotionDesigner(Layer? layer = null, Point? hit = null, MotionTemplate? template = null)
    {
        if (doc is not { } original || operation != null) return;
        if (template == null && MessageBox.Show(this,
            Text("仅编辑来源可信的动效。打开编辑器会在独立的离线 Edge 或 Chrome 框架里运行此文件的脚本。继续？",
                "Edit only motion files you trust. The editor runs this file’s scripts in an offline frame in a separate Edge or Chrome process. Continue?"),
            "FoxRec", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        PausePlayer();
        using var stop = operation = new CancellationTokenSource();
        var next = original.Snapshot();
        using var batch = new Imports(next, stop.Token);
        try
        {
            ProjectAsset? asset;
            if (template != null)
            {
                asset = batch.PrepareTemplate(template);
                double start = Range?.Start ?? Math.Min(seek.Value, Math.Max(0, original.Length - .1));
                double end = Math.Min(Range?.End ?? double.MaxValue, start + asset.Duration);
                layer = new Layer { Kind = "html", AssetId = asset.Id, Start = start, End = end, Size = 1, Radius = 0,
                    AudioRole = "effect", Volume = MotionScore.DefaultVolume, BehindCamera = asset.CameraSlot?.AboveGraphics == true };
            }
            else
            {
                layer = next.Layers.Find(l => l.Id == layer?.Id);
                asset = layer == null ? null : next.AssetById(layer.AssetId);
            }
            if (layer == null || asset is not { Kind: "html" } || next.Asset(asset.File) is not string path)
                throw new InvalidDataException("Missing motion source");
            var file = new FileInfo(path);
            if (file.Length > 8 * 1024 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || !HtmlMotion.IsPage(path))
                throw new InvalidDataException("Invalid motion source");
            string source = template?.Source ?? await File.ReadAllTextAsync(path, stop.Token);
            if (doc != original || stop.IsCancellationRequested) return;
            var studio = new MotionStudio(this, next, batch, layer, asset, source, hit, stop.Token);
            if (await studio.Run() is not { } updated || doc != original) return;
            operation = null;
            ClearSecondarySelection();
            selectedLayer = layer.Id;
            focusedAsset = updated.Id;
            Change(() => original.Restore(next), retime: false);
            if (original.AssetById(updated.Id)?.Rendered != updated.Rendered) return;
            batch.Commit();
            SelectLayer(original.Layers.First(l => l.Id == layer.Id), template != null);
            if (sideMode == "media") RenderSidePanel();
            ShowToast(Text("已更新动效", "Motion updated"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
        finally { if (operation == stop) operation = null; }
    }
}
