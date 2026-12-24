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
    // Rendering just Window.Content omits the native window background.
    // Keep only intentionally transparent overlays (e.g. the recording bar)
    // transparent when viewed on a different desktop theme.
    internal static void RenderContent(RenderTargetBitmap bitmap, FrameworkElement root)
    {
        if (Window.GetWindow(root) is { AllowsTransparency: false, Background: { } background } window &&
            ReferenceEquals(window.Content, root))
        {
            var surface = new DrawingVisual();
            using (var dc = surface.RenderOpen())
                dc.DrawRectangle(background, null, new Rect(0, 0, bitmap.Width, bitmap.Height));
            bitmap.Render(surface);
        }
        bitmap.Render(root);
    }

    public static int Run(string projectPath, string outDir)
    {
        Directory.CreateDirectory(outDir);
        int exitCode = 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        App.LoadResources(app);

        void RenderVisual(FrameworkElement root, int width, int height, double dpi, string file)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            int pxW = Math.Max(1, (int)Math.Round((root.ActualWidth + root.Margin.Left + root.Margin.Right) * dpi / 96.0));
            int pxH = Math.Max(1, (int)Math.Round((root.ActualHeight + root.Margin.Top + root.Margin.Bottom) * dpi / 96.0));
            var rtb = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
            RenderContent(rtb, root);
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

                var current = (Project)typeof(Editor).GetField("doc", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(ed)!;
                double sampleTime = current.Captions.FirstOrDefault() is { } cue ? (cue.Start + cue.End) * .5 : Math.Min(1.65, current.Length * .5);
                setTime?.Invoke(ed, [sampleTime, true]);
                queueStill?.Invoke(ed, [true]);
                var stillJob = typeof(Editor).GetField("stillTask", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                for (int i = 0; i < 120 && stillJob.GetValue(ed) != null; ++i) await Task.Delay(100);
                await Task.Delay(350);

                ed.Width = 1600; ed.Height = 950;
                await Task.Delay(600);
                RenderVisual((FrameworkElement)ed.Content, 1600, 950, 96, "snap-editor-wide.png");
                ed.Width = 1280; ed.Height = 760;
                await Task.Delay(250);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-overview.png");
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var side = typeof(Editor).GetMethod("OpenSide", flags)!;
                Appearance.Apply("dark");
                await Task.Delay(200);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-dark.png");
                Appearance.Apply("light");
                side.Invoke(ed, ["captions"]);
                await Task.Delay(200);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-captions.png");
                side.Invoke(ed, ["ai"]);
                await Task.Delay(200);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-assistant.png");
                await ed.ShowExampleReview(sampleTime);
                await Task.Delay(200);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-share.png");
                ed.ClearExampleReview();
                side.Invoke(ed, ["media"]);
                typeof(Editor).GetField("sidebarOpen", flags)!.SetValue(ed, null);
                typeof(Editor).GetField("overview", flags)!.SetValue(ed, false);
                setMat?.SetValue(ed, "动效");
                inspect?.Invoke(ed, [false]);
                await Task.Delay(350);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-background.png");

                setFrame?.SetValue(ed, "布局");
                inspect?.Invoke(ed, [false]);
                await Task.Delay(250);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-layout.png");

                setTab?.SetValue(ed, "运镜");
                int showing = current.Clips.FindLastIndex(c => !c.Scene.ScreenHidden && !c.Scene.PushIn);
                if (showing >= 0)
                {
                    double at = current.Begin(showing) + current.Clips[showing].Length * .6;
                    setTime?.Invoke(ed, [at, true]);
                    queueStill?.Invoke(ed, [true]);
                    for (int i = 0; i < 120 && stillJob.GetValue(ed) != null; ++i) await Task.Delay(100);
                }
                inspect?.Invoke(ed, [false]);
                drawLanes?.Invoke(ed, null);
                await Task.Delay(250);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-motion.png");
                if (inspectorHost.Children.OfType<System.Windows.Controls.ScrollViewer>().FirstOrDefault() is { } sv)
                {
                    sv.ScrollToVerticalOffset(416);
                    await Task.Delay(150);
                    RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-motion-curve.png");
                    sv.ScrollToVerticalOffset(0);
                }

                if (showing >= 0)
                {
                    var style = current.Clips[showing].Scene;
                    var priorColor = style.Grade;
                    style.Grade = ColorGrade.Cool;
                    setTab?.SetValue(ed, "画面");
                    setFrame?.SetValue(ed, "调色");
                    inspect?.Invoke(ed, [false]);
                    queueStill?.Invoke(ed, [true]);
                    for (int i = 0; i < 120 && stillJob.GetValue(ed) != null; ++i) await Task.Delay(100);
                    await Task.Delay(200);
                    RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-color.png");
                    style.Grade = priorColor;
                }
                setTime?.Invoke(ed, [sampleTime, true]);
                queueStill?.Invoke(ed, [true]);
                for (int i = 0; i < 120 && stillJob.GetValue(ed) != null; ++i) await Task.Delay(100);
                setTab?.SetValue(ed, "声音");
                inspect?.Invoke(ed, [false]);
                await Task.Delay(200);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-audio.png");

                setTab?.SetValue(ed, "光标");
                inspect?.Invoke(ed, [false]);
                await Task.Delay(200);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-cursor.png");

                setTab?.SetValue(ed, "开场");
                var previousOpening = current.Opening;
                current.Opening = new OpeningSequence { Enabled = true };
                inspect?.Invoke(ed, [false]);
                await Task.Delay(200);
                RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-opening.png");

                current.Opening = previousOpening;
                ed.Width = 840; ed.Height = 600;
                await Task.Delay(250);
                RenderVisual((FrameworkElement)ed.Content, 840, 600, 192, "snap-editor-small-200dpi.png");

                if (current.Layers.FirstOrDefault(layer => layer.Kind == "image") is { } sticker)
                {
                    ed.Width = 1280; ed.Height = 760;
                    typeof(Editor).GetMethod("SelectLayer", flags)!.Invoke(ed, [sticker, true]);
                    for (int i = 0; i < 120 && stillJob.GetValue(ed) != null; ++i) await Task.Delay(100);
                    await Task.Delay(250);
                    if (RecorderIsland.FindButton(ed, "canvas.quick.background") is not { IsVisible: true })
                        throw new InvalidOperationException("No quick controls for the selected sticker.");
                    RenderVisual((FrameworkElement)ed.Content, 1280, 760, 96, "snap-editor-sticker.png");
                }

                var sounds = new SoundPalette();
                sounds.AddPart();
                var soundCard = new System.Windows.Controls.Border { Child = sounds, Padding = new Thickness(16), Background = DS.PanelSurface };
                soundCard.Measure(new Size(420, double.PositiveInfinity));
                RenderVisual(soundCard, 420, (int)Math.Ceiling(soundCard.DesiredSize.Height), 144, "snap-sound.png");

                var island = new RecorderIsland((_, _, _, _) => false, _ => false, () => { }, () => { }) { Left = -4000, Top = -4000 };
                island.Show();
                await Task.Delay(200);
                RenderVisual((FrameworkElement)island.Content, (int)Math.Ceiling(island.ActualWidth), (int)Math.Ceiling(island.ActualHeight), 144, "snap-recorder-island.png");
                RenderVisual((FrameworkElement)island.Content, (int)Math.Ceiling(island.ActualWidth), (int)Math.Ceiling(island.ActualHeight), 384, "snap-toolbar.png");
                typeof(RecorderIsland).GetField("mode", flags)!.SetValue(island, "camera");
                island.RefreshFromSettings();
                await Task.Delay(250);
                RenderVisual((FrameworkElement)island.Content, (int)Math.Ceiling(island.ActualWidth), (int)Math.Ceiling(island.ActualHeight), 144, "snap-recorder-camera.png");
                typeof(RecorderIsland).GetField("mode", flags)!.SetValue(island, "mirror");
                island.RefreshFromSettings();
                await Task.Delay(250);
                RenderVisual((FrameworkElement)island.Content, (int)Math.Ceiling(island.ActualWidth), (int)Math.Ceiling(island.ActualHeight), 144, "snap-recorder-mirror.png");
                island.Close();

                var studio = new CameraStudio(false, 30, exampleOnly: true) { Left = -4000, Top = -4000 };
                studio.Show();
                if (Editor.ExamplePath() != null)
                {
                    studio.PlayExample();
                    for (int i = 0; i < 180 && !studio.HasFrame && studio.IsRehearsing; ++i) await Task.Delay(75);
                    if (!studio.HasFrame) throw new InvalidOperationException("The bundled camera preview did not reach WPF.");
                }
                await Task.Delay(180);
                RenderVisual((FrameworkElement)studio.Content, (int)Math.Ceiling(studio.ActualWidth), (int)Math.Ceiling(studio.ActualHeight), 144, "snap-studio.png");
                studio.Close();
                for (int i = 0; i < 140 && studio.IsVisible; ++i) await Task.Delay(60);
                if (studio.IsVisible) throw new TimeoutException("Camera preview did not close.");

                // Synthetic draft only. Do not load a personal prompter script into the QA archive.
                var sampleScript = Path.Combine(outDir, "script-" + Guid.NewGuid().ToString("N") + ".txt");
                var prompter = new Teleprompter(capture: false, scriptPath: sampleScript) { Left = -4000, Top = -4000 };
                prompter.Show();
                prompter.Field.Text = L.Text("欢迎使用 FoxRec。\r\n现在开始录制第一段。\r\n然后剪掉停顿并添加字幕。",
                    "Welcome to FoxRec.\r\nNow record the first take.\r\nTrim pauses and add captions.");
                prompter.Field.CaretIndex = prompter.Field.Text.IndexOf('\n') + 1;
                prompter.UpdateLayout();
                RecorderIsland.FindButton(prompter, "notes.lines")!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                await Task.Delay(200);
                RenderVisual((FrameworkElement)prompter.Content, (int)Math.Ceiling(prompter.ActualWidth), (int)Math.Ceiling(prompter.ActualHeight), 144, "snap-prompter.png");
                prompter.Close();
                File.Delete(sampleScript);

                var receipt = new RecordingCompletion(current, "", () => { }) { Left = -4000, Top = -4000 };
                receipt.Show();
                for (int i = 0; i < 140 && !receipt.HasPreview; ++i) await Task.Delay(80);
                if (!receipt.HasPreview) throw new InvalidOperationException("Missing completion preview.");
                await Task.Delay(200);
                RenderVisual((FrameworkElement)receipt.Content, (int)Math.Ceiling(receipt.ActualWidth), (int)Math.Ceiling(receipt.ActualHeight), 144, "snap-completion.png");
                receipt.Close();

                var sw = new SettingsWindow(null, () => { }, () => { }) { Left = -4000, Top = -4000 };
                sw.Show();
                await Task.Delay(200);
                RenderVisual((FrameworkElement)sw.Content, (int)Math.Ceiling(sw.ActualWidth), (int)Math.Ceiling(sw.ActualHeight), 144, "snap-settings.png");
                typeof(SettingsWindow).GetField("section", flags)!.SetValue(sw, "recording");
                typeof(SettingsWindow).GetMethod("Render", flags | System.Reflection.BindingFlags.DeclaredOnly)!.Invoke(sw, null);
                await Task.Delay(500);
                RenderVisual((FrameworkElement)sw.Content, (int)Math.Ceiling(sw.ActualWidth), (int)Math.Ceiling(sw.ActualHeight), 144, "snap-settings-recording.png");
                sw.Close();

                await ed.CaptureNewControls(outDir);
                File.WriteAllText(Path.Combine(outDir, "locale.txt"), L.English ? "en" : "zh");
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

internal sealed partial class Editor
{
    // Generate both language variants from the same included example.
    // No settings, media, sync points or edits are written to that project.
    internal async Task CaptureNewControls(string folder)
    {
        if (doc is not { } original) throw new InvalidOperationException("Missing sample");
        var example = doc = original.Snapshot();
        try
        {
            Width = 1400; Height = 872;
            int index = Math.Max(0, example.Clips.FindIndex(c => !c.Scene.ScreenHidden));
            var clip = example.Clips[index];
            SetTime(example.Begin(index) + clip.Length * .55, true);
            async Task CaptureInspector(string section, string name)
            {
                ShowInspector("画面", section);
                QueueStill(true);
                for (int i = 0; i < 250 && stillTask != null; ++i) await Task.Delay(60);
                if (stillTask != null || still.Source == null) throw new TimeoutException("Example frame unavailable");
                await Task.Delay(260);
                inspectorScroll.ScrollToBottom();
                UpdateLayout();
                CaptureUi((FrameworkElement)Content, Path.Combine(folder, "snap-editor-" + name + ".png"));
            }
            materialKey = "壁纸";
            clip.Scene.BackgroundImage = null;
            clip.Scene.Material = "wash-iris";
            await CaptureInspector("背景", "wallpapers");
            FrameAppearance.Select(clip.Scene, "browserDark");
            clip.Scene.BrowserAddress = "github.com/uinaqx/FoxRec";
            await CaptureInspector("样机", "frame");
            void CaptureDialog(Window popup, string name)
            {
                popup.WindowStartupLocation = WindowStartupLocation.Manual;
                popup.Left = popup.Top = -4000;
                popup.Show(); popup.UpdateLayout();
                CaptureUi((FrameworkElement)popup.Content, Path.Combine(folder, "snap-editor-" + name + ".png"));
                popup.Close();
            }
            var finder = new Finder(this);
            finder.Filter.Text = L.Text("预览", "preview");
            CaptureDialog(finder.Window, "finder");
            CaptureDialog(OriginalDialog(ProjectRecordings(example).First()), "original");
        }
        finally { doc = original; }
    }
}
