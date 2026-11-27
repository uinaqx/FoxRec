using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DogSC;

internal static class SnapshotRunner
{
    public static int Run(string projectPath, string outDir)
    {
        Directory.CreateDirectory(outDir);
        int exitCode = 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        L.Init();
        var dict = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse("""
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
<Style x:Key="SourceButton" TargetType="Button"><Setter Property="Background" Value="Transparent"/><Setter Property="BorderThickness" Value="0"/><Setter Property="Padding" Value="0"/><Setter Property="Margin" Value="0"/><Setter Property="HorizontalContentAlignment" Value="Center"/><Setter Property="VerticalContentAlignment" Value="Center"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border x:Name="hit" CornerRadius="16" Background="{TemplateBinding Background}"><ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/></Border></ControlTemplate></Setter.Value></Setter></Style>
</ResourceDictionary>
""");
        app.Resources = dict;
        var fontDir = Path.Combine(AppContext.BaseDirectory, "Fonts");
        if (Directory.Exists(fontDir))
        {
            var families = Fonts.GetFontFamilies(new Uri(fontDir + Path.DirectorySeparatorChar));
            var chosen = families.FirstOrDefault(f => f.Source.Contains("55", StringComparison.OrdinalIgnoreCase)) ?? families.FirstOrDefault();
            if (chosen != null) typeof(App).GetProperty("InterfaceFont", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)?.SetValue(null, chosen);
        }

        void RenderVisual(FrameworkElement root, int width, int height, double dpi, string file)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            int pxW = Math.Max(1, (int)Math.Round(width * dpi / 96.0));
            int pxH = Math.Max(1, (int)Math.Round(height * dpi / 96.0));
            var rtb = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(outDir, file));
            enc.Save(fs);
        }

        app.Startup += async (_, _) =>
        {
            try
            {
                var ed = new Editor(null) { Width = 1280, Height = 760, Left = -4000, Top = -4000 };
                ed.Show();
                ed.Open(Path.GetFullPath(projectPath));
                await Task.Delay(1600);

                var setMat = typeof(Editor).GetField("materialKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var setTab = typeof(Editor).GetField("tabKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var setFrame = typeof(Editor).GetField("frameKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var setTime = typeof(Editor).GetMethod("SetTime", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var queueStill = typeof(Editor).GetMethod("QueueStill", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var inspect = typeof(Editor).GetMethod("Inspect", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var drawLanes = typeof(Editor).GetMethod("DrawLanes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var inspectorHost = (System.Windows.Controls.DockPanel)typeof(Editor).GetField("inspectorHost", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(ed)!;

                setTime?.Invoke(ed, [1.65, true]);
                queueStill?.Invoke(ed, [true]);
                await Task.Delay(500);

                setMat?.SetValue(ed, "动效");
                inspect?.Invoke(ed, [false]);
                await Task.Delay(350);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-background.png");

                setFrame?.SetValue(ed, "布局");
                inspect?.Invoke(ed, [false]);
                await Task.Delay(250);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-layout.png");

                setTab?.SetValue(ed, "运镜");
                inspect?.Invoke(ed, [false]);
                drawLanes?.Invoke(ed, null);
                await Task.Delay(250);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-motion.png");
                if (inspectorHost.Children.OfType<System.Windows.Controls.ScrollViewer>().FirstOrDefault() is { } sv)
                {
                    sv.ScrollToVerticalOffset(240);
                    await Task.Delay(150);
                    RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-motion-curve.png");
                    sv.ScrollToVerticalOffset(0);
                }

                setTab?.SetValue(ed, "声音");
                inspect?.Invoke(ed, [false]);
                await Task.Delay(200);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-audio.png");

                setTab?.SetValue(ed, "光标");
                inspect?.Invoke(ed, [false]);
                await Task.Delay(200);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-cursor.png");

                setTab?.SetValue(ed, "开场");
                inspect?.Invoke(ed, [false]);
                await Task.Delay(200);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-opening.png");

                ed.Width = 840; ed.Height = 600;
                await Task.Delay(250);
                RenderVisual((FrameworkElement)ed.Content, 840, 600, 192, "snap-editor-small-200dpi.png");

                var island = new RecorderIsland((_, _, _, _) => false, _ => false, () => { }, () => { }) { Left = -4000, Top = -4000 };
                island.Show();
                await Task.Delay(200);
                RenderVisual((FrameworkElement)island.Content, (int)Math.Ceiling(island.ActualWidth), (int)Math.Ceiling(island.ActualHeight), 144, "snap-recorder-island.png");
                island.Close();

                var sw = new SettingsWindow(null, () => { }, () => { }) { Left = -4000, Top = -4000 };
                sw.Show();
                await Task.Delay(200);
                RenderVisual((FrameworkElement)sw.Content, (int)Math.Ceiling(sw.ActualWidth), (int)Math.Ceiling(sw.ActualHeight), 144, "snap-settings.png");
                sw.Close();

                ed.Close();
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(outDir, "error.txt"), ex.ToString());
                exitCode = 1;
            }
            finally { app.Shutdown(exitCode); }
        };

        return app.Run();
    }
}
