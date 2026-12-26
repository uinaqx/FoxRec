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

    public static int Run(string projectPath, string outDir) => Editor.RunSnapshots(projectPath, outDir);
}

internal sealed partial class Editor
{
    internal static int RunSnapshots(string projectPath, string outDir)
    {
        Directory.CreateDirectory(outDir);
        using var practice = new SampleWorkspace();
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
            SnapshotRunner.RenderContent(rtb, root);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(outDir, file));
            enc.Save(fs);
        }

        app.Startup += async (_, _) =>
        {
            try
            {
                var ed = new Editor(null) { Width = 1280, Height = 760, Left = -4000, Top = -4000 };
                // Hosted desktops can be narrower than the layout being
                // verified. A Canvas measures its child without a screen
                // constraint, so we render the real editor at each size.
                var surface = ed.workspaceRoot;
                ed.Content = null;
                var host = new System.Windows.Controls.Canvas();
                host.Children.Add(surface);
                ed.Content = host;
                void Layout(int width, int height)
                {
                    ed.Width = surface.Width = width;
                    ed.Height = surface.Height = height;
                    ed.UpdateLayout();
                }
                Layout(1280, 760);
                ed.Show();
                ed.Open(Path.GetFullPath(projectPath));
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                bool Loading() => ed.thumbs != null || ed.stillTask != null || ed.waveformJobs.Values.Any(job => !job.IsCompleted) ||
                    ed.mediaPictures.Values.Any(job => !job.IsCompleted);
                async Task Ready()
                {
                    for (int n = 0; n < 600 && Loading(); ++n) await Task.Delay(50);
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    if (Loading() || ed.still.Source == null)
                        throw new TimeoutException("Editor pictures not available");
                }
                await Ready();

                var current = ed.doc ?? throw new InvalidOperationException("Missing sample");
                // The sample's recording stem is muted. Show its independent
                // voice lane alongside the film for the overview screenshots.
                ed.ShowSoundLanes(true);
                var inspectorHost = ed.inspectorHost;
                double sampleTime = current.Captions.FirstOrDefault() is { } cue ? (cue.Start + cue.End) * .5 : Math.Min(1.65, current.Length * .5);
                ed.SetTime(sampleTime, true);
                ed.QueueStill(true);
                for (int i = 0; i < 120 && ed.stillTask != null; ++i) await Task.Delay(100);
                await Task.Delay(350);

                Layout(1600, 950);
                await Task.Delay(350);
                await Ready();
                if (ed.sourcePictures.Values.Any(holder => holder.Background is not ImageBrush))
                    throw new InvalidOperationException("Missing source thumbnail in media bin");
                if (!ed.sidePanel.IsVisible || surface.ActualWidth != 1600 || surface.ActualHeight != 950)
                    throw new InvalidOperationException("Wide three-pane layout was constrained by the host");
                RenderVisual(surface, 1600, 950, 96, "snap-editor-wide.png");
                Layout(1280, 760);
                await Task.Delay(250);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-overview.png");
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                Appearance.Apply("dark");
                ed.RefreshVisibleStrips();
                await Task.Delay(200);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-dark.png");
                Appearance.Apply("light");
                ed.RefreshVisibleStrips();
                ed.OpenSide("captions");
                await Task.Delay(200);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-captions.png");
                ed.OpenSide("ai");
                await Task.Delay(200);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-assistant.png");
                await ed.ShowExampleReview(sampleTime);
                await Task.Delay(200);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-share.png");
                ed.ClearExampleReview();
                ed.OpenSide("media");
                ed.sidebarOpen = null;
                ed.overview = false;
                ed.materialKey = "动效";
                ed.Inspect(false);
                await Task.Delay(350);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-background.png");

                ed.frameKey = "布局";
                ed.Inspect(false);
                await Task.Delay(250);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-layout.png");

                ed.tabKey = "运镜";
                int showing = current.Clips.FindLastIndex(c => !c.Scene.ScreenHidden && !c.Scene.PushIn);
                if (showing >= 0)
                {
                    double at = current.Begin(showing) + current.Clips[showing].Length * .6;
                    ed.SetTime(at, true);
                    ed.QueueStill(true);
                    for (int i = 0; i < 120 && ed.stillTask != null; ++i) await Task.Delay(100);
                }
                ed.Inspect(false);
                ed.DrawLanes();
                await Task.Delay(250);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-motion.png");
                if (inspectorHost.Children.OfType<System.Windows.Controls.ScrollViewer>().FirstOrDefault() is { } sv)
                {
                    sv.ScrollToVerticalOffset(416);
                    await Task.Delay(150);
                    RenderVisual(surface, 1280, 760, 96, "snap-editor-motion-curve.png");
                    sv.ScrollToVerticalOffset(0);
                }

                if (showing >= 0)
                {
                    var style = current.Clips[showing].Scene;
                    var priorColor = style.Grade;
                    style.Grade = ColorGrade.Cool;
                    ed.tabKey = "画面";
                    ed.frameKey = "调色";
                    ed.Inspect(false);
                    ed.QueueStill(true);
                    for (int i = 0; i < 120 && ed.stillTask != null; ++i) await Task.Delay(100);
                    await Task.Delay(200);
                    RenderVisual(surface, 1280, 760, 96, "snap-editor-color.png");
                    style.Grade = priorColor;
                }
                ed.SetTime(sampleTime, true);
                ed.QueueStill(true);
                for (int i = 0; i < 120 && ed.stillTask != null; ++i) await Task.Delay(100);
                ed.tabKey = "声音";
                ed.Inspect(false);
                await Task.Delay(200);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-audio.png");

                ed.tabKey = "光标";
                ed.Inspect(false);
                await Task.Delay(200);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-cursor.png");

                ed.tabKey = "开场";
                var previousOpening = current.Opening;
                current.Opening = new OpeningSequence { Enabled = true };
                ed.Inspect(false);
                await Task.Delay(200);
                RenderVisual(surface, 1280, 760, 96, "snap-editor-opening.png");

                current.Opening = previousOpening;
                Layout(840, 600);
                await Task.Delay(250);
                if (ed.sidePanel.IsVisible || surface.ActualWidth != 840 || surface.ActualHeight != 600)
                    throw new InvalidOperationException("Compact layout did not collapse the sidebar");
                RenderVisual(surface, 840, 600, 192, "snap-editor-small-200dpi.png");

                if (current.Layers.FirstOrDefault(layer => layer.Kind == "image") is { } sticker)
                {
                    Layout(1280, 760);
                    ed.SelectLayer(sticker, true);
                    for (int i = 0; i < 120 && ed.stillTask != null; ++i) await Task.Delay(100);
                    await Task.Delay(250);
                    if (RecorderIsland.FindButton(ed, "canvas.quick.background") is not { IsVisible: true })
                        throw new InvalidOperationException("No quick controls for the selected sticker.");
                    RenderVisual(surface, 1280, 760, 96, "snap-editor-sticker.png");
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
                if (current.Clips.Any(c => !c.Scene.ScreenHidden && !c.Frozen))
                {
                    Layout(1400, 872);
                    var test = MakePractice(current, Path.Combine(practice.Folder, "Practice"), default);
                    ed.Load(test); await Ready();
                    if (test.Clips.Count != 1 || test.Effects.Count != 0) throw new InvalidOperationException("Practice needs an uncut shot");
                    ed.JumpTo(Math.Min(.85, test.Length / 3));
                    ed.PositionClip(0, .5, follow: true);
                    ed.ZoomAt(1);
                    await Ready();
                    if (!ed.ZoomScreen(new Point(ed.still.ActualWidth * .58, ed.still.ActualHeight * .4), 240) ||
                        ed.ActiveEffect is not { DirectZoom: true } || !ed.FlushSave(true))
                        throw new InvalidOperationException("Could not frame the practice clip");
                    await Task.Delay(450); await Ready();
                    var saved = Project.Open(test.ProjectFile);
                    if (saved.Clips is not [{ IsGap: true }, { IsGap: false }] || saved.Effects.Count != 1 ||
                        Math.Abs(saved.Effects[0].Scene.Zoom - 1.44) > .001 || !ed.inspector.IsVisible)
                        throw new InvalidOperationException("Missing practice edits");
                    RenderVisual(surface, 1400, 872, 96, "snap-editor-wheel.png");
                }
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
    sealed class SampleWorkspace : IDisposable
    {
        readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("FoxRec-example-");
        internal string Folder => directory.FullName;
        public void Dispose()
        {
            try { directory.Delete(true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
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
            Width = workspaceRoot.Width = 1400; Height = workspaceRoot.Height = 872;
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
                CaptureUi(workspaceRoot, Path.Combine(folder, "snap-editor-" + name + ".png"));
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
