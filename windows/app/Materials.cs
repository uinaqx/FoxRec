using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

internal sealed record Material(string Name, string Label, string? Background, string? Stroke, string? Dot, double Fraction);
internal static class Materials
{
    public static bool IsFluid(string? key) => key == "auroraFluid";
    public static void Draw(SKCanvas canvas, float w, float h, Scene scene, double time)
    {
        var views = SwiftViews.Shared;
        string? key = scene.Material;
        double alpha = Math.Clamp(scene.MaterialOpacity, 0, 1), scale = Math.Clamp(scene.MaterialScale, .5, 5);
        if (key == "auroraFluid")
        {
            using var baseGradient = SKShader.CreateLinearGradient(new(0, h), new(w, 0), [new(6, 22, 51), new(4, 7, 19)], null, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = baseGradient }; canvas.DrawRect(0, 0, w, h, paint);
            (double X, double Y, double R, SKColor Color)[] phases = [(.19, .27, .56, new(20, 107, 245, 209)), (.14, .22, .42, new(20, 212, 245, 158)), (.11, .17, .32, new(230, 247, 255, 179))];
            for (int i = 0; i < phases.Length; i++)
            {
                var p = phases[i]; double phase = i * 2.18;
                var center = new SKPoint((float)(w * (.5 + .36 * Math.Cos(time * p.X + phase))), (float)(h * (.5 - .34 * Math.Sin(time * p.Y + phase * .73))));
                var c = p.Color.WithAlpha((byte)(p.Color.Alpha * alpha));
                using var shader = SKShader.CreateRadialGradient(center, (float)(Math.Min(w, h) * p.R * scale * 2.5),
                    [c, c.WithAlpha((byte)(c.Alpha * .61)), c.WithAlpha((byte)(c.Alpha * .14)), c.WithAlpha(0)], [0, .4f, .8f, 1], SKShaderTileMode.Clamp);
                paint.Shader = shader; canvas.DrawRect(0, 0, w, h, paint);
            }
            return;
        }
        bool gold = key == "cyberDriftGrid", stars = key == "starfieldDots";
        key = gold ? "obsidianGrid" : stars ? "midnightDots" : key;
        var material = views.Patterns.FirstOrDefault(p => p.Name == key);
        if (material == null) return;
        float tile = (float)(Math.Round(Math.Max(9, Math.Min(w, h) * material.Fraction * scale) * 2) / 2);
        canvas.Clear(SKColor.Parse(material.Background));
        var color = SKColor.Parse(material.Stroke ?? material.Dot!);
        float dx = (float)((time * (gold ? .1 : stars ? .07 : 0)) % 1) * tile, dy = -(float)((time * (gold ? .065 : stars ? .04 : 0)) % 1) * tile;
        using var pen = new SKPaint { Color = color.WithAlpha((byte)(color.Alpha * alpha)), StrokeWidth = Math.Max(tile * .008f, .75f), IsAntialias = true };
        if (material.Dot != null)
        {
            using var recorder = new SKPictureRecorder();
            var cell = recorder.BeginRecording(SKRect.Create(tile, tile)); cell.DrawCircle(tile / 2, tile / 2, Math.Max(tile * .026f, .8f), pen);
            using var pic = recorder.EndRecording(); using var repeat = SKShader.CreatePicture(pic, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
            using var overlay = new SKPaint { Shader = repeat }; canvas.Save(); canvas.Translate(dx, dy); canvas.DrawRect(-dx, -dy, w, h, overlay); canvas.Restore(); return;
        }
        if (key == "isometricMesh")
            for (float x = -h; x < w + h; x += tile) { canvas.DrawLine(x, 0, x + h, h, pen); canvas.DrawLine(x, h, x + h, 0, pen); }
        else
        {
            for (float x = dx - tile; x <= w + tile; x += tile) canvas.DrawLine(x, 0, x, h, pen);
            for (float y = dy; y <= h + tile; y += tile) canvas.DrawLine(0, y, w, y, pen);
        }
    }
}
internal sealed partial class Editor
{
    string materialKey = "壁纸";
    static readonly Dictionary<string, BitmapSource> materialThumbs = [];
    FrameworkElement FrameNavigation()
    {
        var navEl = DS.Segmented<string>([("背景", Text("背景", "Background"), null), ("布局", Text("布局", "Layout"), null),
            ("调色", Text("调色", "Color"), null), ("样机", Text("样机", "Mockup"), null)], frameKey, name => { frameKey = name; Inspect(); });
        navEl.Margin = new Thickness(0, 0, 0, 12);
        return navEl;
    }
    UIElement MaterialPicker(Scene scene, Action<Action> edit)
    {
        var wrap = new StackPanel();
        var navEl = DS.Segmented<string>([("壁纸", Text("壁纸", "Wall"), null), ("网格", Text("网格", "Grid"), null),
            ("动效", Text("动效", "Motion"), null), ("自定", Text("自定", "Custom"), null)], materialKey, name => { materialKey = name; Inspect(); });
        navEl.Margin = new Thickness(0, 0, 0, 10);
        wrap.Children.Add(navEl);

        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(-3, 0, -3, 0) };
        wrap.Children.Add(grid);

        void Tile(string name, ImageSource image, bool selected, bool isDynamic, Action choose)
        {
            var inner = new Grid { Height = 82 };
            inner.Children.Add(new Image { Source = image, Stretch = Stretch.UniformToFill });
            var badgeGrid = new DockPanel();
            if (isDynamic)
            {
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 4.5, Height = 4.5, Fill = Brushes.White,
                    Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(dot, Dock.Left);
                badgeGrid.Children.Add(dot);
            }
            var lbl = new TextBlock
            {
                Text = name, FontSize = 10, FontWeight = FontWeights.Medium, Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap, LineHeight = 12.5
            };
            badgeGrid.Children.Add(lbl);
            var pill = new Border
            {
                Background = SwiftViews.ColorBrush("#9C000000"), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(5, 3, 5, 3), Margin = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Child = badgeGrid
            };
            inner.Children.Add(pill);
            var clipped = new Border { CornerRadius = new CornerRadius(9), ClipToBounds = true, Child = inner };
            var frame = new Border
            {
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = selected ? DS.Accent : DS.Hairline,
                CornerRadius = new CornerRadius(10), Child = clipped
            };
            var button = SwiftViews.Hit(name, name, frame, _ => choose());
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(3);
            grid.Children.Add(button);
        }

        if (materialKey == "壁纸")
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Web", "Wallpaper");
            var files = Directory.Exists(root) ? Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(p => Path.GetExtension(p).ToLowerInvariant() is ".jpg" or ".png").OrderBy(p => p).Take(9) : [];
            foreach (string path in files)
            {
                if (!materialThumbs.TryGetValue(path, out var pic))
                {
                    try { var img = new BitmapImage(); img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.DecodePixelWidth = 180; img.UriSource = new Uri(path); img.EndInit(); img.Freeze(); pic = img; materialThumbs[path] = pic; }
                    catch (IOException) { continue; } catch (NotSupportedException) { continue; }
                }
                string asset = "wallpaper-" + Path.GetFileName(Path.GetDirectoryName(path)) + "-" + Path.GetFileName(path);
                Tile(Path.GetFileNameWithoutExtension(path), pic, scene.BackgroundImage == asset, false, () =>
                {
                    try { File.Copy(path, Path.Combine(doc!.Folder, asset), true); edit(() => { scene.BackgroundImage = asset; scene.Material = null; }); } catch (Exception ex) { Error(ex); }
                });
            }
        }
        else if (materialKey is "网格" or "动效")
        {
            bool dyn = materialKey == "动效";
            foreach (var item in dyn ? views.Dynamic : views.Patterns)
            {
                if (!materialThumbs.TryGetValue(item.Name, out var pic))
                {
                    using var bm = new SKBitmap(160, 160); using var canvas = new SKCanvas(bm);
                    Materials.Draw(canvas, 160, 160, new Scene { Material = item.Name }, 1.2);
                    using var image = SKImage.FromBitmap(bm); using var data = image.Encode(SKEncodedImageFormat.Png, 90); materialThumbs[item.Name] = pic = Bitmap(data.ToArray());
                }
                Tile(SwiftViews.Local(item.Label), pic, scene.Material == item.Name, dyn, () => edit(() => { scene.Material = item.Name; scene.BackgroundImage = null; }));
            }
            if (scene.Material != null)
            {
                var scaleSlider = DS.BarSlider(L.Text("图案大小", "Pattern scale"), scene.MaterialScale, .5, 5, .05, v => v.ToString("0.##") + "×", v => CommitScene(() => scene.MaterialScale = v), insideTile: true, onPreview: v => PreviewScene(() => scene.MaterialScale = v));
                scaleSlider.Margin = new Thickness(0, 10, 0, 8);
                wrap.Children.Add(scaleSlider);
                wrap.Children.Add(DS.BarSlider(L.Text("不透明度", "Opacity"), scene.MaterialOpacity, 0, 1, .01, v => $"{Math.Round(v * 100):0}%", v => CommitScene(() => scene.MaterialOpacity = v), insideTile: true, onPreview: v => PreviewScene(() => scene.MaterialOpacity = v)));
            }
        }
        else
        {
            var palette = new[] { "#173657", "#1F2937", "#493A75", "#437363", "#7C3AED", "#B45309", "#F1EEE8", "#16171D", "#FFFFFF" };
            foreach (string color in palette)
            {
                bool active = scene.Material == null && scene.BackgroundImage == null && string.Equals(scene.Background, color, StringComparison.OrdinalIgnoreCase);
                var swatch = new Border
                {
                    Background = SwiftViews.ColorBrush(color), Height = 36, CornerRadius = new CornerRadius(9),
                    BorderBrush = active ? DS.Accent : DS.Hairline, BorderThickness = new Thickness(active ? 2 : 1)
                };
                var button = SwiftViews.Hit(color, color, swatch, _ => edit(() => { scene.Material = null; scene.BackgroundImage = null; scene.Background = color; }));
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Margin = new Thickness(3);
                grid.Children.Add(button);
            }
        }
        return wrap;
    }
}
