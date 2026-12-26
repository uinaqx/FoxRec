using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    // Drive controls on the real WPF dispatcher. Always edit a private copy.
    internal static int VerifyUi(Application app, string projectPath, string outDir, bool motion = false)
    {
        if (Directory.Exists(outDir) || !File.Exists(projectPath)) return 2;
        SettingsStore.TestProfile = true;
        Directory.CreateDirectory(outDir);
        string report = Path.Combine(outDir, "editor.txt");
        void Log(string s) => File.AppendAllText(report, s + Environment.NewLine);
        int exit = 1;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, e) => { Log("DISPATCHER " + e.Exception); app.Shutdown(1); };
        app.Startup += async (_, _) =>
        {
            try
            {
                var original = Project.Open(projectPath);
                var media = Path.Combine(outDir, "项目 test");
                Media.ExportRaw(original, media, CancellationToken.None, _ => { });
                var editor = new Editor(null) { Width = 1420, Height = 880, WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = -4000 };
                app.MainWindow = editor;
                editor.Show();
                editor.Load(Project.Open(Path.Combine(media, "project.foxrec")));
                if (motion)
                {
                    editor.CheckAssistantPersistence(outDir);
                    Log("PASS per-project chat history, Windows current-user protection and clearing");
                    await editor.CheckMotionControls(outDir, true);
                    Log("PASS embedded gallery, DOM text and style editing, undo, redo, project reopen, scoped copies and delivery");
                }
                else await editor.ExerciseUi(Log, outDir);
                editor.Close();
                Log("PASS WPF workflow");
                exit = 0;
            }
            catch (Exception e) { Log("FAILED " + e); }
            finally { app.Shutdown(exit); }
        };
        return app.Run();
    }

    void CheckAssistantPersistence(string folder)
    {
        var path = doc!.ProjectFile;
        string store = Path.Combine(folder, "chats");
        var chats = new AssistantHistory(path, store);
        chats.Add("temporary", "local reply", "Local");
        if (Directory.Exists(store)) throw new Exception("Temporary chat saved without opt-in");
        chats.SetPersistence(true);
        if (chats.Error != null) throw new Exception(chats.Error);
        var first = chats.Active.Id;
        chats.New();
        chats.Add("second", "second reply", "Local");
        var copy = new AssistantHistory(path, store);
        if (!copy.Remember || copy.Active.Turns.Single().Question != "second" ||
            new AssistantHistory(path + ".other", store).Remember) throw new Exception("History scoping");
        copy.Select(first);
        if (copy.Active.Turns.Single().Reply != "local reply") throw new Exception("Missing previous chat");
        copy.DeleteCurrent();
        copy.SetPersistence(false);
        if (Directory.GetFiles(store).Length != 0) throw new Exception("History not removed");
    }

    static IEnumerable<Button> Buttons(DependencyObject? root)
    {
        if (root == null) yield break;
        if (root is Button b) yield return b;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
            foreach (var child in Buttons(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    static Button ClickUi(FrameworkElement root, string id)
    {
        root.UpdateLayout();
        var b = Buttons(root).FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == id && b.IsEnabled);
        if (b == null) throw new Exception("Missing enabled control " + id + " " + string.Join(", ", Buttons(root).Select(AutomationProperties.GetAutomationId)));
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (root is not Window { IsVisible: false }) root.UpdateLayout();
        return b;
    }
    static void CaptureUi(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        int w = (int)Math.Ceiling(element.ActualWidth + element.Margin.Left + element.Margin.Right);
        int h = (int)Math.Ceiling(element.ActualHeight + element.Margin.Top + element.Margin.Bottom);
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        SnapshotRunner.RenderContent(bitmap, element);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }
    async Task ExerciseUi(Action<string> log, string output)
    {
        void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
        async Task Ready(bool film = false)
        {
            for (int n = 0; n < 400 && (stillTask != null || film && thumbs != null || operation != null); ++n) await Task.Delay(50);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(still.Source != null && stillTask == null, "frame did not become ready");
        }
        void Capture(string name) => CaptureUi((FrameworkElement)Content, Path.Combine(output, name + ".png"));
        void Click(string id) => ClickUi(this, id);
        var d = doc!;
        await Ready(true);
        VerifyAreaPicker(output);
        log("PASS physical pixel entry, scaled display coordinates, linked width and height, edge resizing, presets, Space and Escape");
        VerifyPresentation(d);
        VerifyDirectZoom(d, output);
        await Ready(true);
        log("PASS direct canvas wheel, pointer focus and visible first frame, one undo per burst, retiming, last frame, hidden lane and independent 3D");
        log("PASS zoom across cuts as one bar, new source clock and focus, neighboring zoom and blank protection, reopen and undo");
        VerifyFreePlacement(d, output);
        await Ready(true);
        log("PASS free placement, 400 offsets, moving one long clip, linked timing, stable pixel scale, pan past end, gaps, crop, stable playhead, 100000 snap edges, save, undo and redo");
        await VerifyLongTimeline(d, output);
        await Ready(true);
        log("PASS one-hour 60 FPS timeline, horizontal and coalesced wheel, 4096x end, visible ticks, bounded filmstrip, control stretch and fit");
        log("PASS first and last single-frame cuts at 30, 59.94 and 60, trim, undo and double-speed source step");
        Assert(PreviewTiming.Fit((3840, 2160), 1080, 600, 60) == (1152, 648) &&
            PreviewTiming.Fit((3840, 2160), 3840, 2160, 60) == (1600, 900) &&
            PreviewTiming.Fit((2160, 3840), 2160, 3840, 30) == (1080, 1920) &&
            PreviewTiming.Fit((440, 240), 0, 0, 60) == (440, 240), "preview pixel budget");
        log("PASS native restore bounds, project-specific zoom, visibility, folding, invalid values and layout reset");
        await Task.Run(() => VerifyHeldPreview(d));
        log("PASS viewport and DPI preview budget, one bitmap for one hour of freeze, timed masks and captions invalidate hold");
        VerifyFinder(d, output);
        var originalWindow = OriginalDialog(ProjectRecordings(d).First());
        originalWindow.Show(); originalWindow.UpdateLayout();
        CaptureUi((FrameworkElement)originalWindow.Content, Path.Combine(output, "original-mp4.png"));
        ClickUi(originalWindow, "original.cancel");
        Assert(!originalWindow.IsVisible && operation == null, "original video cancellation");
        await Ready();
        log("PASS bilingual commands, keyboard selection, direct and relative jumps, marker and caption lookup");
        foreach (string label in new[] { "Trim pauses and add captions", "自动精简停顿并添加双语字幕" })
        {
            var action = DS.PillButton(label, () => { }, "scissors");
            var shell = (Border)action.Content;
            shell.Measure(new Size(150, 32));
            shell.Arrange(new Rect(0, 0, 150, 32));
            shell.UpdateLayout();
            var row = (FrameworkElement)((Viewbox)shell.Child).Child;
            var actionBounds = row.TransformToAncestor(shell).TransformBounds(new Rect(row.RenderSize));
            Assert(actionBounds.Width > 80 && actionBounds.Left >= 11.9 && actionBounds.Right <= 138.1 &&
                AutomationProperties.GetName(action) == label && (string)action.ToolTip == label, "clipped localized command");
        }
        log("PASS bilingual narrow action labels, full icon and accessible descriptions");
        Verification.VerifyWorkerExit();
        log("PASS active encoding kept alive, stalled writer stopped by independent export watchdog");
        log("PASS blocked FFmpeg worker exits on closing the last editor job handle");
        await VerifyRecentWindow(d, output);
        log("PASS recent project poster, search, pinning, pagination and selected path");
        const string releases = """
            [{"tag_name":"windows-0.4.1","draft":false,"prerelease":false,"assets":[{"name":"FoxRec-Windows-x64-compact-Setup.exe","size":1,"state":"uploaded"}]},
             {"tag_name":"windows-0.9.9","draft":true,"prerelease":false,"assets":[{"name":"FoxRec-Windows-x64-compact-Setup.exe","size":1,"state":"uploaded"}]},
             {"tag_name":"windows-0.5.0","draft":false,"prerelease":true,"assets":[{"name":"FoxRec-Windows-x64-compact-Setup.exe","size":1,"state":"uploaded"}]},
             {"tag_name":"windows-1.0.0","draft":false,"prerelease":false,"assets":[{"name":"FoxRec-Windows-arm64-compact-Setup.exe","size":1,"state":"uploaded"}]},
             {"tag_name":"windows-9.0.0/other","draft":false,"prerelease":false,"assets":[{"name":"FoxRec-Windows-x64-compact-Setup.exe","size":1,"state":"uploaded"}]}]
            """;
        Assert(ReleaseCheck.Latest(releases, "x64") == new Version(0,4,1) && ReleaseCheck.Latest(releases,"arm64") == new Version(1,0,0) &&
            ReleaseCheck.Latest("[]", "x64") == null && ReleaseCheck.Page(new Version(0,4,0)) ==
                "https://github.com/uinaqx/FoxRec/releases/tag/windows-0.4.0", "stable release filtering");
        var settings = new SettingsWindow(this, () => { }, () => { });
        var imageStyle = new Layer { Kind = "image", Start = 1, End = 2, Animated = true, Entrance = "slideRight",
            EnterDuration = .75, BackdropBlur = 30, X = .3, Y = .7, Size = .5, Rotation = 45 };
        var originalStyle = new StyleEdit(imageStyle.Id, StickerDefaults.From(imageStyle));
        imageStyle.Size = .15; imageStyle.X = .42; imageStyle.Rotation = 0;
        var unaltered = originalStyle.Apply(new(imageStyle.Id, StickerDefaults.From(imageStyle)), new());
        Assert(unaltered == new CreationDefaults(), "moving an old sticker replaced creation defaults");
        imageStyle.Exit = "fade"; imageStyle.EnterDuration = 3.5; imageStyle.HidesCamera = true;
        var remembered = originalStyle.Apply(new(imageStyle.Id, StickerDefaults.From(imageStyle)), new());
        var created = new Layer { Kind = "image", X = .1, Start = .6, End = 1.2 };
        remembered.Apply(created);
        Assert(created is { X: .1, Start: .6, End: 1.2, Rotation: 0, EnterDuration: 2, Entrance: "slideRight",
            Exit: "fade", BackdropBlur: 30, HidesCamera: true } && created.Id != imageStyle.Id, "sticker style scope");
        var targetMotion = new Scene();
        MotionDefaults.From(new Scene { TiltY = 25, Roll = -40, Perspective = 1.2, ExitDuration = 17, Zoom = 2.5,
            Padding = .31, Background = "#224455" }).Apply(targetMotion);
        Assert(targetMotion is { TiltY: 25, Roll: -40, Perspective: 1.2, ExitDuration: 5, Zoom: 2.5, Padding: .07,
            Background: "#173657" }, "screen motion creation style leaked framing");
        log("PASS remembered creation styles exclude time, placement, content and unrelated edits");
        settings.Show();
        foreach (string tab in new[] { "permissions", "recording", "shortcuts", "general" })
            ClickUi(settings, "settings.section." + tab);
        foreach (var (tab, control) in new[] {
            ("general", "settings.section.general"), ("editor", "settings.workspace.reset"), ("recording", "60 FPS"),
            ("ai", "settings.ai.copy"), ("shortcuts", "settings.section.shortcuts"), ("permissions", "settings.privacy.mic")
        })
        {
            ClickUi(settings, "settings.section." + tab);
            Assert(Buttons(settings).Any(b => AutomationProperties.GetAutomationId(b) == control), "missing setting " + control);
            if (SurfaceMotion.Enabled) await Task.Delay(220);
            CaptureUi((FrameworkElement)settings.Content, Path.Combine(output, "settings-" + tab + ".png"));
        }
        var cheats = ShortcutWindow();
        cheats.Show();
        var shortcuts = (DockPanel)cheats.Content;
        var filter = shortcuts.Children.OfType<TextBox>().Single();
        var scroll = shortcuts.Children.OfType<ScrollViewer>().Single();
        cheats.UpdateLayout();
        var commands = ((StackPanel)scroll.Content).Children.OfType<Grid>().ToArray();
        Assert(commands.Length >= 50 && commands.Select(r => r.ColumnDefinitions[0].ActualWidth).Distinct().Count() == 1 &&
            scroll.ScrollableWidth < 1, "shortcut alignment or horizontal overflow");
        CaptureUi(shortcuts, Path.Combine(output, "shortcuts.png"));
        foreach (var term in new[] { "Ctrl+Shift+E", "⌥⌘I", "⌘⇧V", "control + S", "保存项目", "save project", "⇧⌘Z" })
        {
            filter.Text = term;
            cheats.UpdateLayout();
            Assert(((StackPanel)scroll.Content).Children.OfType<Grid>().Count() == 1, "shortcut search " + term);
        }
        filter.Text = "Shift";
        Assert(((StackPanel)scroll.Content).Children.OfType<Grid>().Count() >= 4, "search by keyboard modifier");
        cheats.Close();
        log("PASS aligned shortcut keycaps, Windows and Mac modifiers, bilingual actions and keyboard search");
        log("PASS settings navigation, edit defaults, camera and microphone privacy, assistant configuration, shortcut filter");
        ClickUi(settings, "settings.section.about");
        if (SurfaceMotion.Enabled) await Task.Delay(220);
        foreach (var id in new[] { "updates.check", "updates.open", "about.source", "about.issues", "about.tour", "about.support" })
            Assert(RecorderIsland.FindButton(settings, id) != null, "missing about action " + id);
        CaptureUi((FrameworkElement)settings.Content, Path.Combine(output, "windows-about.png"));
        var day = new DateTimeOffset(2026, 12, 24, 9, 30, 0, TimeSpan.Zero);
        Assert(!new AppSettingsData().DailyUpdateCheck && !ReleaseCheck.Due(false, null, day) &&
            ReleaseCheck.Due(true, null, day) && ReleaseCheck.Due(true, day.AddDays(-1), day) &&
            !ReleaseCheck.Due(true, day.AddHours(-23.99), day) && ReleaseCheck.Due(true, day.AddDays(1), day),
            "opt-in daily update interval");
        var feed = """
            [{"tag_name":"windows-1.2.3","draft":false,"prerelease":false,"assets":[{"name":"FoxRec-Windows-ARCH-compact-Setup.exe",
            "size":6,"state":"uploaded","browser_download_url":"https://example.invalid/not-the-installer",
            "digest":"sha256:314da7e0931ebdfd502266f84ceba69413092ca7f6084c0152ddbd3b27a3f9de"}],
            "body":"[**FoxRec**](https://example.invalid) · 60 FPS\n\n录制、剪辑、导出\n\nRecording, editing and export"}]
            """.Replace("ARCH", ReleaseCheck.ArchitectureName);
        var updateInfo = ReleaseCheck.Read(feed, ReleaseCheck.ArchitectureName)!;
        Assert(updateInfo is { Notes: "FoxRec · 60 FPS\n\n录制、剪辑、导出\n\nRecording, editing and export" } &&
            updateInfo.Download == $"https://github.com/uinaqx/FoxRec/releases/download/windows-1.2.3/FoxRec-Windows-{ReleaseCheck.ArchitectureName}-compact-Setup.exe" &&
            ReleaseCheck.Read(feed, "wrong") == null && ReleaseCheck.Read(feed.Replace("sha256:", "sha512:"), ReleaseCheck.ArchitectureName)?.Digest == null,
            "fixed update URL, plain notes or digest filtering");
        string installerTest = Path.Combine(output, "digest-fixture.bin");
        File.WriteAllText(installerTest, "foxrec");
        Assert(await updateInfo.Matches(installerTest, CancellationToken.None), "matching local download");
        File.WriteAllText(installerTest, "FoxRec");
        Assert(!await updateInfo.Matches(installerTest, CancellationToken.None), "different download with same size");
        File.Delete(installerTest);
        var sheet = SettingsWindow.ReleaseSheet(settings, updateInfo);
        sheet.Show(); sheet.UpdateLayout();
        Assert(RecorderIsland.FindButton(sheet, "updates.verify")?.IsEnabled == true && RecorderIsland.FindButton(sheet, "updates.download") != null,
            "installer review actions");
        CaptureUi((FrameworkElement)sheet.Content, Path.Combine(output, "windows-update.png"));
        ClickUi(sheet, "updates.later");
        var support = SettingsWindow.SupportSheet(settings);
        support.Show(); support.UpdateLayout();
        Assert(support.Content is ScrollViewer { Content: StackPanel supportBody } &&
            supportBody.Children.OfType<Image>().Single().Source is BitmapFrame { PixelWidth: > 100 }, "support resource");
        ClickUi(support, "support.close");
        ClickUi(settings, "about.tour");
        Assert(settings.ReplayGuide && !support.IsVisible && !sheet.IsVisible && !settings.IsVisible, "about dialog lifetime");
        log("PASS manual release controls and architecture, draft, preview and malformed tag filtering offline");
        log("PASS daily opt-in, release preview, canonical browser target, local digest mismatch and dismissing about dialogs");
        int settingsOpens = 0;
        var tutorial = new RecorderIsland((_, _, _, _) => false, _ => false, () => { }, () => settingsOpens++);
        tutorial.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        tutorial.StartGuide(false);
        if (tutorial.ActiveGuide is not { Open: true, Surface: { } welcome }) throw new Exception("Recorder tour did not open");
        CaptureUi(welcome, Path.Combine(output, "recorder-tour.png"));
        ClickUi(welcome, "tour.next");
        ClickUi(tutorial.ActiveGuide.Surface!, "tour.back");
        ClickUi(tutorial.ActiveGuide.Surface!, "tour.skip");
        Assert(!tutorial.ActiveGuide.Open, "recorder tour did not close");
        ClickUi(tutorial, "destination");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var quick = tutorial.QuickSettings ?? throw new Exception("Recorder quick settings did not open");
        int oldRate = SettingsStore.DefaultFps;
        foreach (int rate in new[] { oldRate == 30 ? 60 : 30, oldRate })
        {
            ClickUi(quick, rate + " FPS");
            Assert(tutorial.QuickSettings == quick && SettingsStore.DefaultFps == rate, "FPS closed recorder settings");
        }
        if (RecorderIsland.FindButton(quick, Text("手动模式", "Manual")) != null)
        {
            bool oldMode = SettingsStore.ManualMotionMode;
            foreach (bool manual in new[] { !oldMode, oldMode })
            {
                ClickUi(quick, manual ? Text("手动模式", "Manual") : Text("自动运镜", "Auto motion"));
                Assert(tutorial.QuickSettings == quick && manual == SettingsStore.ManualMotionMode, "motion closed recorder settings");
            }
        }
        ClickUi(quick, "popover.settings");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert(tutorial.QuickSettings == null && settingsOpens == 1 && tutorial.IsVisible, "menu settings command");
        ClickUi(tutorial, "recorder.settings");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert(settingsOpens == 2 && tutorial.IsVisible, "gear settings command");
        log("PASS recorder gear and menu, consecutive frame rate and motion changes with the same popup");
        foreach (int shift in new[] { 0, 41 })
        {
            if (shift != 0) tutorial.Left += shift;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            double center = tutorial.Left + tutorial.ActualWidth / 2;
            foreach (int delay in new[] { 0, 47, 0 })
            {
                for (int step = 0; step < 5; ++step)
                {
                    ClickUi(tutorial, "recorder.source");
                    if (delay > 0) await Task.Delay(delay);
                }
                if (SurfaceMotion.Enabled) await Task.Delay(270);
                tutorial.UpdateLayout();
                double drift = tutorial.Left + tutorial.ActualWidth / 2 - center;
                Assert(Math.Abs(drift) < 3 && RecorderIsland.FindButton(tutorial, "recorder.start") != null,
                    $"recorder moved during source changes by {drift:0.###} DIP (shift {shift}, interval {delay})");
            }
        }
        log("PASS recorder center retained over 30 source changes with and without repositioning");
        tutorial.Close();
        GuideEditor();
        if (guide is not { Open: true, Surface: { } help }) throw new Exception("Editor tour did not open");
        CaptureUi(help, Path.Combine(output, "editor-tour.png"));
        for (int step = 0; step < 5; step++)
        {
            if (guide.Surface == null) throw new Exception("Missing editor tour step " + step);
            ClickUi(guide.Surface, "tour.next");
        }
        Assert(!guide.Open, "editor guide did not close");
        log("PASS three-step recorder tour, keyboard-accessible buttons, skip and five editor anchors");
        await CheckMotionControls(output, false);
        log("PASS template selection, isolated draft, motion selection and inline text");
        Assert(Timecode(90061.51) == "25:01:01.51" && RulerTime(3600, false) == "1:00:00" &&
            RulerTime(12.54, true) == "0:12.5", "hour-scale timeline");
        using (var icon = new WindowsTray(this))
        {
            var actions = TrayCommands().Where(c => c.Enabled).Select(c => c.Name).ToList();
            Assert(actions.SequenceEqual(["show", "record", "settings", "projects", "exports", "exit"]), "tray actions");
        }
        log("PASS Windows notification icon lifecycle and idle menu");
        // Use a callback with no filesystem access. The sample project can
        // never be trashed by an interrupted or timed-out UI check.
        int recycled = 0;
        var receipt = new RecordingCompletion(d, "", () => ++recycled);
        receipt.Show();
        for (int attempt = 0; !receipt.HasPreview && attempt < 180; ++attempt) await Task.Delay(60);
        Assert(receipt.HasPreview, "completion thumbnail");
        CaptureUi((FrameworkElement)receipt.Content, Path.Combine(output, "receipt.png"));
        ClickUi(receipt, "recording.completion.trash");
        Assert(receipt.PendingTrash && recycled == 0, "no recycle before grace period ends");
        ClickUi(receipt, "recording.completion.undo");
        Assert(!receipt.PendingTrash && !receipt.EditRequested && recycled == 0, "trash undo");
        ClickUi(receipt, "recording.completion.save");
        ClickUi(receipt, "recording.completion.open");
        Assert(receipt.EditRequested && !receipt.IsVisible && recycled == 0, "open from saved strip");
        var cancelTake = new RecordingCompletion(d, "", () => ++recycled);
        cancelTake.Show();
        ClickUi(cancelTake, "recording.completion.trash");
        cancelTake.Close();
        Assert(!cancelTake.EditRequested && recycled == 0, "close in grace period");
        var expired = new RecordingCompletion(d, "", () => ++recycled);
        expired.Show();
        ClickUi(expired, "recording.completion.trash");
        await Task.Delay(1000);
        Assert(recycled == 0, "early recycle callback");
        for (int j = 0; j < 150 && expired.IsVisible; ++j) await Task.Delay(50);
        Assert(recycled == 1 && !expired.IsVisible, "only the elapsed countdown calls recycle");
        log("PASS completion thumbnail, save and open, five second recycle grace period, cancel and undo with simulated bin");
        var draftPath = Path.Combine(output, "test-script.txt");
        var prompter = new Teleprompter(capture: false, scriptPath: draftPath);
        prompter.Show();
        const string draft = "请准备好。\r\n开始录制。\r\n下一行。\r\n检查收音。";
        prompter.Field.Text = draft;
        prompter.Field.CaretIndex = draft.IndexOf("开始", StringComparison.Ordinal);
        ClickUi(prompter, "notes.lines");
        Assert(prompter.Lines.Current == 1 && prompter.Lines.IsVisible &&
            RecorderIsland.FindButton(prompter, "notes.follow") is { IsEnabled: false }, "read from caret with mic disabled");
        ClickUi(prompter, "notes.next"); ClickUi(prompter, "notes.previous");
        ClickUi(prompter, "notes.rows"); ClickUi(prompter, "notes.larger");
        CaptureUi((FrameworkElement)prompter.Content, Path.Combine(output, "teleprompter.png"));
        ClickUi(prompter, "notes.mirror"); ClickUi(prompter, "notes.edit");
        Assert(prompter.Field.IsVisible && prompter.Field.CaretIndex == draft.IndexOf("开始", StringComparison.Ordinal), "cue to caret");
        ClickUi(prompter, "notes.play"); prompter.RecordingPause(true);
        ClickUi(prompter, "notes.pause"); prompter.Close();
        Assert(File.ReadAllText(draftPath) == draft, "private script changed");
        log("PASS manual prompter, caret, lines, mirroring, recording pause and separate script");
        string memoPath = Path.Combine(output, "private-notes.txt");
        var memo = new FloatingMemo(memoPath, () => 125.75, false) { Owner = this };
        memo.Show(); memo.Field.Text = "Note"; memo.Field.CaretIndex = 4;
        ClickUi(memo, "memo.stamp"); memo.Close();
        Assert(File.ReadAllText(memoPath) == "Note" + Environment.NewLine + "[02:05.75] " &&
            !File.Exists(Path.Combine(d.Folder, "private-notes.txt")), "private memo timestamp");
        var guarded = new FloatingMemo(memoPath, () => null, true) { Owner = this };
        guarded.Show();
        if (!guarded.Excluded) Assert(string.IsNullOrEmpty(guarded.Field.Text) && !guarded.Field.IsVisible, "unprotected memo");
        else Assert(guarded.Field.Text.Contains("02:05.75"), "read protected memo");
        guarded.Close();
        log("PASS local floating memo timestamp, separate storage and capture-exclusion guard");
        foreach (var mode in new[] { "display", "mirror" })
        {
            Appearance.Apply(mode == "display" ? "light" : "dark");
            var surface = (SolidColorBrush)DS.PanelSurface;
            var ink = (SolidColorBrush)DS.PrimaryText;
            Assert(!surface.IsFrozen && !ink.IsFrozen && (ink.Color.R > surface.Color.R) == (mode == "mirror"),
                "theme palette was frozen or failed to switch");
            Exception? issue = null;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var popup = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Owner == this);
                try
                {
                    Assert(popup != null, "source picker");
                    CaptureUi((FrameworkElement)popup!.Content, Path.Combine(output, mode + "-picker.png"));
                    ClickUi(popup, "recorder.cancel");
                }
                catch (Exception e) { issue = e; popup?.Close(); }
            }));
            Assert(PickSource(this, mode, 30) == null, "cancel picker");
            if (issue != null) throw issue;
        }
        Appearance.Apply(SettingsStore.Appearance);
        log("PASS monitor map, mirroring picker and cancel");
        Assert(clipViews.Count == d.Clips.Count && clipViews.All(view => view.Thumb.Source != null), "filmstrip not loaded");
        log($"Workspace {ActualWidth:F0}x{ActualHeight:F0}, media sidebar {sidePanel.Visibility}");
        if (sidePanel.Visibility != Visibility.Visible) Click(Text("素材、字幕与 AI", "Media, captions and AI"));
        Assert(sourcePictures.TryGetValue(Guid.Empty, out var cover) && cover.Background is ImageBrush, "recording preview missing");
        double entryTime = seek.Value;
        SetTime(.82, true); QueueStill(true); await Ready();
        Capture("overview");
        string originalRatio = d.Ratio;
        foreach (var ratio in new[] { "9:16", "1:1", originalRatio })
        {
            d.Ratio = ratio; QueueStill(true); await Ready(); UpdateLayout();
        }
        if (SurfaceMotion.Enabled) await Task.Delay(330);
        Assert(previewMask == null && still.Clip == null && previewEdges.Children.Count == 0 &&
            Math.Abs(seek.Value - .82) < .001, "canvas transition leaked geometry or changed time");
        log("PASS settings reversals, five recorder sources, three aspect changes and playback clock isolation");
        SetTime(entryTime, true); QueueStill(true); await Ready();
        string counterRoot = Directory.CreateDirectory(Path.Combine(output, "report-secret-path")).FullName;
        string testScreen = Path.Combine(counterRoot, "screen.mp4");
        File.WriteAllText(Path.Combine(counterRoot, "capture-stats.json"), """{"targetFps":60,"timing":"source"}""");
        Assert(PreviewTiming.EditRate(testScreen, 5.1) == 60 && PreviewTiming.Rate(60, 29.97) == 60 &&
            PreviewTiming.Rate(30, 59.94) == 30 && PreviewTiming.Rate(0, 29.97) == 30, "sparse source grid");
        File.WriteAllText(Path.Combine(counterRoot, "capture-stats.json"), """{"targetFps":600,"timing":"source"}""");
        Assert(PreviewTiming.EditRate(testScreen, 29.97) == 29.97, "malformed source rate");
        using (var stop = new CancellationTokenSource())
        using (var clock = new PreviewTiming(stop.Token))
        {
            clock.Align(1);
            Assert(clock.Skip(50, 60) && !clock.Skip(51, 60) && !clock.Skip(120, 60), "preview catch-up");
            for (int i = 0; i < 40; ++i)
            {
                double deadline = clock.Elapsed + .003;
                await clock.Until(deadline).WaitAsync(TimeSpan.FromSeconds(2));
                Assert(clock.Elapsed >= deadline - .001, "timer fired before the active deadline");
            }
            var waiting = clock.Until(10);
            stop.Cancel();
            try { await waiting; throw new Exception("timer ignored cancellation"); } catch (OperationCanceledException) { }
        }
        log("PASS 30/60 FPS preview, nominal sparse editing grid, bounded catch-up and cancellable timer");
        File.WriteAllText(Path.Combine(counterRoot, "capture-stats.json"),
            """{"source":"wgc","writer":"private-device","targetFps":60,"samples":600,"submitted":599,"seconds":10,"path":"private-file"}""");
        File.WriteAllText(Path.Combine(counterRoot, "mic-stats.json"),
            """{"rate":48000,"outputFrames":480000,"inputFrames":479700,"insertedFrames":300,"firstPacketMs":2003,"leadingPaddingFrames":240,"private":"private-value"}""");
        File.WriteAllText(Path.Combine(counterRoot, "system-stats.json"), "[broken");
        var report = new RecordingDetails(counterRoot, ProjectRecordings(d).First() with { Name = "private-recording" });
        Assert(report.Sections.Count == 3 && report.Summary.Contains("WGC") && report.Summary.Contains("599 / 600") &&
            report.Summary.Contains("2003 ms") && report.Summary.Contains("5 ms") &&
            !report.Summary.Contains("private") && !report.Summary.Contains("report-secret"), "recording details allowlist");
        File.WriteAllText(Path.Combine(counterRoot, "capture-stats.json"),
            """{"source":"gdi","writer":"ffmpeg","targetFps":30,"samples":300,"submitted":300,"seconds":10,"desktopRetries":7,"desktopChangedOnRetry":3}""");
        var compatibilityReport = new RecordingDetails(counterRoot, ProjectRecordings(d).First());
        Assert(compatibilityReport.Summary.Contains("GDI") && compatibilityReport.Summary.Contains("7 / 3"), "desktop retry diagnostics");
        File.WriteAllText(Path.Combine(counterRoot, "capture-stats.json"),
            """{"source":"wgc","writer":"media-foundation","pixelFormat":"nv12","targetFps":60,"timing":"source","seconds":10,"samples":600,"submitted":60,"updated":80,"identical":32,"omitted":540,"checkpoints":12,"missed":0,"writerDropped":0}""");
        var variable = new RecordingDetails(counterRoot, ProjectRecordings(d).First());
        Assert(variable.Summary.Contains("540 / 12") && variable.Summary.Contains("48 / ") && variable.Summary.Contains("32 / 520"),
            "source updates, idle checkpoints and content pictures");
        using (var monitor = new CaptureStatus { Visible = true })
        using (var status = MemoryMappedFile.OpenExisting(monitor.Name))
        using (var map = status.CreateViewAccessor())
        {
            map.Write(0, 0x46525831); map.Write(32, 1); map.Write(60, 1);
            map.Write(4, 60); map.Write(36, 1); map.Write(56, 5);
            monitor.Update(1, false, null);
            Assert(monitor.Report.Text.Contains("VFR") && monitor.Report.Text.Contains("60") &&
                monitor.Report.Text.Contains("5") && monitor.Report.Text.Contains("FPS"), "sample and submission rates conflated");
            monitor.Update(1, true, null);
            Assert(!monitor.Report.Text.Contains("FPS"), "paused rate remained visible");
            monitor.Dispose();
            monitor.Update(2, false, null);
            Assert(!monitor.Available && monitor.Frames == 0 && monitor.FreeMiB == -1 && !monitor.IsWgc &&
                monitor.Accepted == 0 && monitor.Dropped == 0, "late status callback after recorder exit");
        }
        var health = new CaptureHealth();
        health.Observe(1, 59, 1, 0, 1);
        Assert(health.Current == null, "isolated missed tick");
        health.Pause(); health.Observe(1, 60, 0, 1, 2);
        Assert(health.Current == null, "pause breaks consecutive loss");
        health.Observe(1, 58, 1, 0, 3);
        Assert(health.Current is { Recent: 1, Total: 3 }, "consecutive loss");
        for (int i = 0; i < 4; i++) health.Observe(1, 60, 0, 0, 3);
        Assert(health.Current != null, "early warning dismissal");
        health.Observe(1, 60, 0, 0, 3);
        Assert(health.Current == null, "clear after five healthy periods");
        health.Observe(1, 60, 1, 2, 6);
        Assert(health.Current is { Missed: 1, Dropped: 2, Accepted: 58, Total: 6 }, "burst loss");
        health = new();
        health.Observe(1, 30, 0, 2, 2);
        Assert(health.Current is { Recent: 2 }, "high ratio at lower frame rate");
        File.WriteAllText(Path.Combine(counterRoot, "capture-stats.json"),
            """{"source":"wgc","writer":"media-foundation","pixelFormat":"nv12","targetFps":60,"seconds":10,"samples":598,"submitted":598,"updated":526,"held":72,"lateArrivals":25,"missed":2,"writerDropped":0,"slowWrites":1,"maxWriteMs":26,"cpuPeak":22,"systemCpuPeak":59,"peakMiB":251,"resourceSamples":9}""");
        string trace = Path.Combine(counterRoot, "capture-cadence.csv");
        File.WriteAllLines(trace, [CadenceSpan.Header, "60,60,59,60,0,0,0,0", "60,60,58,60,0,0,0,0"]);
        Assert(CadenceSpan.Load(counterRoot, 60, 60, 60, 0).Length == 0, "accepted time reversal");
        File.WriteAllLines(trace, [CadenceSpan.Header, "60,60,59,60,0,0,0,0", "120,118,113,118,0,0,2,0",
            "180,178,146,178,0,0,2,0", "240,238,190,238,0,0,2,0", "300,298,244,298,0,0,2,0",
            "360,358,304,358,0,0,2,0", "420,418,358,418,0,0,2,0", "480,478,416,478,0,0,2,0",
            "540,538,469,538,0,0,2,0", "600,598,526,598,0,0,2,0"]);
        var cadence = new RecordingDetails(counterRoot, ProjectRecordings(d).First());
        Assert(cadence.Cadence.Length == 10 && cadence.Cadence[1].Missed == 2 &&
            cadence.Cadence.Sum(s => s.Updates) == 526, "capture cadence counters");
        var checkTime = d.Snapshot();
        checkTime.Clips = [new(1, 3, 2, new()), new(5, 6, 1, new())];
        Assert(cadence.Cadence[0].EditTime(checkTime, Guid.Empty, 60) == null &&
            cadence.Cadence[2].EditTime(checkTime, Guid.Empty, 60) == .5 &&
            cadence.Cadence[5].EditTime(checkTime, Guid.Empty, 60) == 1, "diagnostic seek after trim and speed change");
        Assert(cadence.Summary.Contains("NV12") && cadence.Summary.Contains("2 / 0") &&
            cadence.Summary.Contains("25 / 72") && cadence.Summary.Contains("22% / 59%") &&
            cadence.Summary.Contains("251 MiB"), "capture quality details");
        log("PASS video warning burst, pause and recovery, independent missed samples, held surfaces and recorder load");
        Exception? detailFailure = null;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Owner == this);
            try
            {
                Assert(dialog != null && RecorderIsland.FindButton(dialog, "details.copy") != null, "details dialog");
                Assert(RecorderIsland.FindButton(dialog!, "details.inspect") != null, "frame inspection in recording details");
                Assert(RecorderIsland.FindButton(dialog!, "details.worst") != null, "cadence chart and seek");
                CaptureUi((FrameworkElement)dialog!.Content, Path.Combine(output, "recording-details.png"));
                ClickUi(dialog, "details.close");
            }
            catch (Exception e) { detailFailure = e; dialog?.Close(); }
        }));
        var counters = new List<string>();
        try
        {
            foreach (string file in Directory.EnumerateFiles(counterRoot, "*-stats.json").Append(trace))
            {
                string dest = Path.Combine(d.Folder, Path.GetFileName(file));
                if (File.Exists(dest)) continue;
                File.Copy(file, dest); counters.Add(dest);
            }
            Click("editor.source.details");
        }
        finally { foreach (var file in counters) File.Delete(file); }
        if (detailFailure != null) throw detailFailure;
        log("PASS source details, incomplete diagnostics, private path, name and unexpected key exclusion");
        Assert(FindCommands(FinderCommands(), "逐帧检查").Any(x => x.Id == "inspect.source") &&
            FindCommands(FinderCommands(), "duplicates").Any(x => x.Id == "inspect.file"), "inspect commands");
        Assert(CadenceSpan.SourceToEdit(checkTime, Guid.Empty, 2.25, 2.4) == .625 &&
            CadenceSpan.SourceToEdit(checkTime, Guid.Empty, 4.9, 5.04) == 1 &&
            CadenceSpan.SourceToEdit(checkTime, Guid.Empty, 3.1, 4.9) == null, "partial trim and retiming for inspected holds");
        var auditWindow = FrameAuditWindow(Path.Combine(d.Folder, "screen.mp4"), Guid.Empty);
        auditWindow.Show();
        try
        {
            for (int i = 0; i < 600 && RecorderIsland.FindButton(auditWindow, "audit.close") == null; i++)
                await Task.Delay(50);
            auditWindow.UpdateLayout();
            CaptureUi((FrameworkElement)auditWindow.Content, Path.Combine(output, "frame-inspection.png"));
            Assert(RecorderIsland.FindButton(auditWindow, "audit.copy") != null, "decoded frame inspection");
            Assert(Enumerable.Range(0, 6).Any(i => RecorderIsland.FindButton(auditWindow, $"audit.interval.{i}") != null),
                "source links for in-range frame intervals");
        }
        finally { auditWindow.Close(); }
        var stopAudit = FrameAuditWindow(Path.Combine(d.Folder, "screen.mp4"), null);
        stopAudit.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (RecorderIsland.FindButton(stopAudit, "audit.cancel") != null) ClickUi(stopAudit, "audit.cancel");
        else stopAudit.Close();
        Assert(!stopAudit.IsVisible, "inspection cancellation");
        log("PASS local frame inspection in both languages, source time links, independent video and cancellation");
        bool wasList = mediaList;
        Click("media.view.list");
        Assert(mediaList, "list mode");
        Click("media.view.grid");
        Assert(!mediaList && mediaTiles != null, "grid mode");
        var media = d.Snapshot();
        ProjectAsset testAsset;
        using (var files = new Imports(media, CancellationToken.None))
        {
            testAsset = files.ImportAsset(Path.Combine(output, "overview.png"));
            files.Commit();
        }
        Change(() => d.Restore(media), retime: false);
        double positionBeforePreview = seek.Value;
        var beforeMonitor = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(d, FastUndoJson);
        async Task<AssetMonitor> MonitorReady()
        {
            for (int i = 0; i < 220 && sourcePreview is not { Ready: true }; ++i) await Task.Delay(50);
            if (sourcePreview is not { Ready: true } result) throw new Exception("Asset monitor did not load");
            UpdateLayout();
            return result;
        }
        Click("media.take." + Guid.Empty.ToString("N") + ".eye");
        var rawMonitor = await MonitorReady();
        Assert(rawMonitor.Picture != null && !playing && !rawMonitor.Playing, "start with an independent paused source");
        rawMonitor.Seek(.8);
        rawMonitor.Seek(1.2);
        rawMonitor.Step(1);
        Assert(rawMonitor.Position > 1.2 && rawMonitor.Position < 1.3, "frame stepping in source");
        Click("media.monitor.play");
        for (int i = 0; i < 200 && rawMonitor.Position < 1.4; ++i) await Task.Delay(50);
        Assert(rawMonitor.Playing && rawMonitor.Position >= 1.4 && !playing, "live source playback");
        Click("media.monitor.play");
        Assert(!rawMonitor.Playing, "pause source playback");
        Capture("video-source");
        rawMonitor.Seek(.15);
        rawMonitor.Seek(1.1);
        Click("media.item." + testAsset.Id + ".eye");
        var pictureMonitor = await MonitorReady();
        Assert(rawMonitor.Picture == null && pictureMonitor.Picture != null && !pictureMonitor.Playing, "release previous decoder");
        var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(pictureMonitor)!, Environment.TickCount, System.Windows.Input.Key.Escape)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        pictureMonitor.RaiseEvent(escape);
        Assert(escape.Handled && sourcePreview == null && positionBeforePreview == seek.Value &&
            beforeMonitor.SequenceEqual(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(d, FastUndoJson)),
            "source preview mutated project");
        PreviewSource(Path.Combine(d.Folder, "system.wav"), "audio", "QA audio", "Insert", () => throw new Exception("Audio inserted"));
        var audioMonitor = await MonitorReady();
        audioMonitor.Seek(1.2);
        Assert(audioMonitor.Picture == null && audioMonitor.Position == 1.2 && !audioMonitor.Playing, "audio source cursor");
        Click("media.monitor.close");
        Assert(sourcePreview == null && positionBeforePreview == seek.Value, "leave audio without moving the playhead");
        Click("media.item." + testAsset.Id + ".eye");
        await MonitorReady();
        Click("media.monitor.insert");
        Assert(sourcePreview == null && d.Layers.Single().AssetId == testAsset.Id, "monitor insertion");
        Undo();
        Assert(d.Layers.Count == 0, "undo source insertion");
        log("PASS independent source transport, scrub cancellation, still image, escape, no project mutation and insert");
        Click("media.item." + testAsset.Id);
        Assert(d.Layers.Single().AssetId == testAsset.Id, "media tile insertion");
        int primaryBefore = d.Clips.Count;
        var image = d.Layers.Single();
        Click("visual.toMain");
        await Ready();
        int inserted = d.Clips.FindIndex(c => c.OverlayOrigin?.AssetId == testAsset.Id);
        Assert(operation == null && inserted >= 0 && d.Layers.Count == 0 && d.Clips[inserted].Frozen, "promote image");
        Capture("image-on-main");
        Demote(inserted);
        await Ready();
        Assert(ActiveLayer?.AssetId == image.AssetId && ActiveLayer.X == image.X && ActiveLayer.Size == image.Size, "image round trip");
        Undo(); Undo();
        Assert(d.Clips.Count == primaryBefore && d.Layers.Single().Id == image.Id, "transfer undo");
        log("PASS overlay to main and back, preserving position, size and undo");
        SetInBin([testAsset.Id], false);
        Assert(d.AssetById(testAsset.Id)?.InBin == false && File.Exists(d.LayerFile(d.Layers.Single())), "media bin changed the timeline");
        Undo(); Assert(d.AssetById(testAsset.Id)?.InBin == true, "restore bin");
        Undo(); Undo();
        if (wasList) Click("media.view.list");
        Assert(d.Layers.Count == 0 && d.AssetById(testAsset.Id) == null, "media undo");
        log("PASS grid/list, media insertion, non-destructive bin cleanup, restore and undo");
        var visuals = Enumerable.Range(0, 5).Select(i => new Layer { Kind = "title", Text = $"Visual {i + 1}", Y = .2 + i * .15, Size = .18, Start = .1, End = 2 }).ToList();
        var focus = new Layer { Kind = "spotlight", Start = .4, End = 1.8 };
        Change(() => d.Layers.AddRange([.. visuals, focus]), retime: false);
        int VisualRows() => attachedTracks.Children.OfType<BufferedLane>().Count(l => l.Bars.Any(b => b.Pill.Tag is Target { Track: Part.Layer }));
        Assert(VisualRows() == 3 && lowerTracks.Children.OfType<BufferedLane>().Count() == 1, "overlay cap and independent focus lane");
        Click("tracks.more"); Assert(VisualRows() == 5, "additional overlay tracks");
        Click("tracks.fold.overlays"); Assert(VisualRows() == 0 && d.Layers.Count == 6, "folded overlays changed authored data");
        Click("tracks.fold.overlays"); Click("tracks.more");
        Click("tracks.fold.masks");
        Assert(!lowerTracks.Children.OfType<BufferedLane>().Any() && d.Layers.Contains(focus), "folded focus remains in the composition");
        Click("tracks.fold.masks"); UpdateLayout();
        Capture("track-groups");
        ClearItems([focus.Id], false);
        Assert(d.Layers.Count == 5 && d.Layers.All(l => !l.IsMask), "single-track clear");
        Undo(); Assert(d.Layers.Count == 6 && d.Layers.Any(l => l.Id == focus.Id), "single-track undo");
        Undo(); Assert(d.Layers.Count == 0, "overlay QA restoration");
        log("PASS three visual lanes, show all, group collapse, independent mask lane, isolated clear and undo");
        var previousCaptions = d.Captions;
        try
        {
            const int cueCount = 50000;
            double step = d.Length / cueCount;
            d.Captions = Enumerable.Range(0, cueCount).Select(i => new Caption(i * step, (i + 1) * step, "cue " + i)).ToList();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            DrawLanes(); UpdateLayout(); sw.Stop();
            var dense = attachedTracks.Children.OfType<BufferedLane>().First();
            Assert(dense.Buffered && dense.Bars.Count < 4 && dense.Miniatures > 0, "dense caption controls unbounded");
            Assert(dense.At(new Point(dense.Width * 12345.5 / cueCount, 10)) == new Target(Part.Caption, d.Captions[12345].Id) &&
                dense.At(new Point(1, 1)) == null, "subpixel cue hit test");
            Assert(GroupBounds().Count(h => h.Item.Track == Part.Caption) == cueCount, "marquee lost unmounted cues");
            var oldWidth = dense.Width;
            dense.Update(cueCount * 20, cueCount * 20 - 800, 800);
            Assert(dense.Bars.Count is > 30 and < 90 && dense.Bars[^1].Pill.Tag is Target { Track: Part.Caption } last &&
                last.Id == d.Captions[^1].Id && dense.Bars[0].Begin > d.Length * .99, "viewport at last caption");
            dense.Update(cueCount * 20, 0, 800);
            Assert(dense.Bars.Count < 90 && dense.Bars[0].Begin == 0 && dense.Bars[^1].End < .01 * d.Length &&
                dense.Edges(d.Captions[cueCount / 2].Id).Count() == (cueCount - 1) * 2, "pan and off-screen snapping");
            dense.Update(oldWidth, 0, oldWidth);
            log($"PASS buffered 50000 captions in {sw.Elapsed.TotalMilliseconds:F1} ms, hit test, marquee, pan and all snap edges");
        }
        finally { d.Captions = previousCaptions; DrawLanes(); }
        SetTime(.65, true);
        Assert(elapsedBar.Clip == elapsedClip && Math.Abs(elapsedClip.Rect.Width / positionBar.ActualWidth - seek.Value / d.Length) < .0001,
            "preview progress");
        Click("media.take." + Guid.Empty.ToString("N"));
        Assert(seek.Value == 0, "locate recording");
        int previousAssets = d.Assets.Count;
        AddRecording(ProjectRecordings(d).First(), true);
        await Ready();
        Assert(ActiveLayer is { Kind: "video" } take && d.LayerFile(take) == d.Media, "linked recording layer");
        void CheckMaskTarget(Layer item)
        {
            foreach (int angle in new[] { 0, 27, -40 })
            {
                var rotated = item with { Rotation = angle, Radius = .85, CornerPixels = null };
                var path = VideoTarget(rotated)!;
                var r = path.Bounds;
                Assert(r.Width > 30 && r.Height > 24 && path.FillContains(new Point(r.Left + r.Width / 2, r.Top + r.Height / 2)) &&
                    !path.FillContains(new Point(r.Left + .5, r.Top + .5)), "transparent video corner accepted " + angle);
            }
        }
        CheckMaskTarget(ActiveLayer!);
        Assert(videoOutline.IsVisible && selectionBox.Visibility == Visibility.Collapsed, "video selection path missing");
        Assert(Media.TryFastStill(d, seek.Value, SettingsStore.PreviewHeight) != null, "overlay cache failed");
        Capture("recording-overlay");
        double overlayAt = seek.Value;
        var beforeZoom = LayerRect(ActiveLayer!);
        int effectsBefore = d.Effects.Count;
        Click("video.zoom");
        Assert(ActiveEffect is { IsVideoZoom: true, Scene.FollowCursor: false } &&
            effectLanes.Children.OfType<Canvas>().Any(row => AutomationProperties.GetAutomationId(row) == "effect.track.videoZoom"),
            "overlay zoom lane and manual focus");
        SetTime(overlayAt + .93, true); QueueStill(true); await Ready();
        Assert(LayerRect(d.Layers.Single()).Width > beforeZoom.Width * 1.4, "overlay zoom handle did not follow card");
        CheckMaskTarget(d.Layers.Single());
        log("PASS video outline and hit test exclude transparent corners at three rotations, before and after zoom");
        inspectorScroll.ScrollToTop(); UpdateLayout(); Capture("video-zoom");
        Click(Text("主画面", "Screen"));
        Assert(ActiveEffect is { IsVideoZoom: false }, "switch zoom to recording");
        Click(Text("叠加视频", "Overlay video"));
        Assert(ActiveEffect is { IsVideoZoom: true }, "switch zoom to overlay");
        Undo(); Undo(); Undo();
        Assert(d.Effects.Count == effectsBefore && d.Layers.Count == 1, "zoom undo removed the video");
        log("PASS independent overlay video zoom, live handles, manual focus, target switching and undo");
        Undo();
        Assert(d.Assets.Count == previousAssets && d.Layers.Count == 0, "undo recording layer");
        Click("inspector.back");
        log("PASS recording card, progress, linked overlay, preview cache and undo");
        var initialScene = d.Clips[0].Scene with { };
        Click("hud.crop");
        Assert(cropSurface != null && cropSurface.Source.Width == d.Width, "crop source dimensions");
        Click("crop.ratio.4");
        Assert(Math.Abs(cropSurface!.Selection.Width - cropSurface.Selection.Height) <= 1, "square crop");
        Click("crop.cancel");
        Assert(cropSurface == null && d.Clips[0].Scene == initialScene, "cancel crop");
        Click("hud.crop");
        Click("crop.ratio.3");
        for (int n = 0; n < 200 && !Buttons(this).Any(b => AutomationProperties.GetAutomationId(b) == "crop.apply" && b.IsEnabled); ++n)
            await Task.Delay(50);
        Assert(Math.Abs(cropSurface!.Selection.Width / cropSurface.Selection.Height - 9d/16) < .01, "portrait crop");
        cropSurface.SetPixels(-15, 0, 420, 220, false);
        Assert(cropSurface.Selection.Left == 0 && cropSurface.Selection.Bottom <= d.Height, "constrained crop");
        Capture("crop");
        Click("crop.apply");
        Assert(cropSurface == null && d.Clips[0].Scene.CropRight > .2, "apply crop");
        Undo(); Assert(d.Clips[0].Scene == initialScene, "crop undo");
        log("PASS source crop, locked 9:16 and 1:1, boundary, cancellation, apply and undo");
        mediaWidth = 248; inspectorWidth = 285; ArrangeWorkspace(); UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var unchanged = still.Source;
        foreach (double size in new[] { 340, 480, 580, 705 })
        {
            hudControls.Width = size;
            UpdateLayout(); FitTransport(); UpdateLayout();
            Assert((Grid.GetRow(statusTools) == 1) == (size < 446) &&
                previewMenu?.IsVisible == (size is >= 446 and < 644) && previewOptions?.IsVisible != previewMenu?.IsVisible &&
                timeTotal?.IsVisible == (size != 480) &&
                ReferenceEquals(still.Source, unchanged), "adaptive playback toolbar " + size);
        }
        hudControls.ClearValue(WidthProperty);
        UpdateLayout();
        log("PASS 340, 480, 580 and 705 DIP playback controls, compact quality menu, two rows and unchanged preview");
        LayoutMonitor(true); UpdateLayout();
        Assert(hudSurface.ActualWidth <= 567 && stageHost.Background is DrawingBrush &&
            Math.Abs(positionBar.ActualWidth - still.ActualWidth) < 2, "floating bar and picture-width scrubber");
        LayoutMonitor(false); UpdateLayout();
        Assert(stageHost.Background is not DrawingBrush && ReferenceEquals(still.Source, unchanged) &&
            Math.Abs(hudSurface.ActualWidth + 24 - stageHost.ActualWidth) < 2, "wide transport and unmodified output");
        StageBrush(); UpdateLayout();
        string Sizes() => $"client {workspaceRoot.ActualWidth} media {leftColumn.ActualWidth} inspector {rightColumn.ActualWidth} stage {stage.ActualWidth}";
        Assert(Math.Abs(leftColumn.ActualWidth - 248) < 1.5 && Math.Abs(rightColumn.ActualWidth - 285) < 1.5, "side resize " + Sizes());
        mediaWidth = 520; inspectorWidth = 470; ArrangeWorkspace(); UpdateLayout();
        Assert(leftColumn.ActualWidth >= 214 && rightColumn.ActualWidth >= 259 &&
            stage.ActualWidth >= Math.Clamp(workspaceRoot.ActualWidth * .36, 318, 620) - 2, "stage should stay visible " + Sizes());
        mediaWidth = inspectorWidth = null; ArrangeWorkspace(); UpdateLayout();
        Exception? fullError = null;
        await Ready();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var popup = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Owner == this);
            try
            {
                Assert(popup != null && AutomationProperties.GetAutomationId(popup) == "preview.fullscreen", "full-screen review");
                var canvas = (Grid)popup!.Content;
                Assert(((Image)canvas.Children[0]).Source == still.Source, "review must share current preview");
                CaptureUi(canvas, Path.Combine(output, "full-screen.png"));
                ClickUi(popup, "preview.exit");
            }
            catch (Exception ex) { fullError = ex; popup?.Close(); }
        }));
        Click("preview.full"); if (fullError != null) throw fullError;
        log("PASS resizable media and inspector panels and full-screen preview sharing the current image");
        Click("editor.workspace.tool.调色");
        Click("color.mono");
        Assert(d.Clips[0].Scene.Grade == ColorGrade.Mono && d.Clips[1].Scene.Grade == null, "grade only selected clip");
        Click("color.compare");
        Assert(d.Clips[0].Scene.Grade is { Enabled: false }, "color compare");
        Click("color.compare"); Click("inspector.applyAll");
        Assert(d.Clips.All(c => c.Scene.Grade == ColorGrade.Mono), "apply only color pane");
        await Ready();
        Capture("color-pane");
        Undo(); Undo(); Undo(); Undo();
        Assert(d.Clips.All(c => c.Scene.Grade == null), "restore original color");
        log("PASS color presets, non-destructive comparison, application to all clips and undo");
        Click("inspector.back");
        Click("editor.workspace.tool.背景");
        Assert(frameKey == "背景" && !overview, "inspector navigation");
        double otherZoom = d.Clips[1].Scene.Zoom;
        CommitScene(() => d.Clips[0].Scene.Background = "#775588");
        Click("inspector.applyAll");
        Assert(d.Clips[1].Scene.Background == "#775588" && d.Clips[1].Scene.Zoom == otherZoom, "copy pane without overwriting zoom");
        Undo(); Undo();
        log("PASS apply background across clips without overwriting motion, undo");
        await CheckWallpapers(output);
        materialKey = "壁纸";
        ShowInspector("画面", "背景");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        for (int i = 0; i < 50 && !Buttons(this).Any(b => AutomationProperties.GetAutomationId(b) == "wash-iris"); ++i)
            await Task.Delay(25);
        Click("wash-iris"); await Ready();
        Assert(d.Clips[0].Scene is { Material: "wash-iris", BackgroundImage: null }, "gradient backdrop");
        inspectorScroll.ScrollToBottom(); UpdateLayout();
        Capture("wallpaper-gallery");
        Undo();
        log("PASS album discovery beyond nine items, asynchronous thumbs, gradients, duplicate content, name collision and undo");
        ShowInspector("画面", "样机");
        Click("mockup.browserDark");
        var authored = d.Clips[0].Scene;
        Assert(authored.FrameDetail == FrameAppearance.Defaults("browserDark"), "browser defaults");
        CommitScene(() =>
        {
            authored.BrowserAddress = "example.local"; authored.FrameTitle = "FoxRec";
            authored.FrameDetail = new(1.24, 46, 16); authored.BorderOpacity = .55;
        }, true);
        await Ready();
        inspectorScroll.ScrollToBottom(); UpdateLayout();
        Capture("frame-controls");
        Click("frame.appearance.reset");
        Assert(authored.FrameDetail == FrameAppearance.Defaults("browserDark") && authored.BrowserAddress == "example.local" &&
            authored.FrameTitle == "FoxRec", "reset erased title or address");
        Undo();
        Click("inspector.applyAll");
        Assert(d.Clips[1].Scene.FrameDetail == new FrameAppearance(1.24, 46, 16) &&
            d.Clips[1].Scene.BrowserAddress == "example.local" && d.Clips[1].Scene.Zoom == otherZoom, "frame appearance scope");
        Undo(); Undo(); Undo();
        ShowInspector("画面", "样机");
        Click("mockup.phone"); await Ready();
        Assert(d.Clips[0].Scene.FrameDetail == FrameAppearance.Defaults("phone"), "phone defaults");
        Capture("phone-frame");
        Undo();
        ShowInspector("画面", "背景");
        log("PASS frame defaults, toolbar, inner and outer corners, phone, browser fields, apply to all and undo");
        VerifyInspectorValues(d, output);
        log("PASS inspector percent, time, pixel and angle units, exact knob entry, preview readout, cancellation and undo");
        ShowInspector("画面", "背景");
        Click("inspector.back");
        Click("editor.workspace.tool.运镜");
        SetTime(.8, true);
        var count = d.Effects.Count;
        Click("effect.add.Motion");
        Assert(d.Effects.Count == count + 1 && ActiveEffect?.Kind == EffectKind.Motion, "new motion");
        Click(Text("弹簧", "Spring"));
        Assert(ActiveEffect?.Scene.ZoomEasing?.Preset == "spring", "spring easing");
        Click(Text("自定义曲线", "Custom"));
        Assert(ActiveEffect?.Scene.ZoomEasing?.Preset == "custom", "custom easing");
        UpdateLayout();
        var curve = RecorderIsland.FindButton(this, "zoom.reset") ?? throw new Exception("missing curve reset");
        curve.BringIntoView(); UpdateLayout(); Capture("zoom-curve");
        Undo(); Undo();
        log("PASS spring and custom curve controls on an editable zoom clip");
        Undo(); Assert(d.Effects.Count == count, "undo motion");
        Redo(); Assert(d.Effects.Count == count + 1, "redo motion");
        double authoredTilt = d.Clips[1].Scene.Tilt;
        AddEffect(EffectKind.Motion, atOutputTime: Math.Min(d.Length - .4, d.Begin(1) + .1), threeD: true);
        Assert(ActiveEffect?.Scene.MotionMode == "screen3D" && Index == 1 && ActiveEffect.Scene.Tilt == authoredTilt &&
            Math.Abs(ActiveEffect.Scene.Tilt) + Math.Abs(ActiveEffect.Scene.TiltY) > 1, "3D effect must keep the original angle");
        Assert(ActiveEffect!.IsScreenMotion, "new 3D motion not independent from zoom");
        SetTime((seek.Value + d.Length) / 2, true);
        QueueStill(true); await Ready();
        inspectorScroll.ScrollToBottom(); UpdateLayout(); Capture("motion-3d");
        var rows = effectLanes.Children.OfType<Canvas>().Select(AutomationProperties.GetAutomationId).ToArray();
        Assert(rows.Contains("effect.track.screen3D") && rows.Contains("effect.track.Motion"), "separate 3D and zoom");
        Click("timeline.hide.screen3D");
        Assert(effectLanes.Children.OfType<Canvas>().Count() == rows.Length - 1 && d.Effects.Count == count + 2,
            "hidden 3D lane changed project");
        hiddenRows.Clear(); Gutter();
        Undo(); Undo(); GoBack();
        log("PASS separate zoom and 3D lanes, hide and undo");
        SetTime(.35, true);
        int originalCount = d.Effects.Count;
        string mockCamera = d.Track(d.Clips[0], "camera.mp4");
        bool needsMock = !File.Exists(mockCamera);
        if (needsMock)
        {
            File.Copy(d.Media, mockCamera);
            Media.ClearCache(d.Folder);
        }
        await VerifySyncTrack(output, d);
        await Ready(true);
        log("PASS camera and microphone sync lanes, source clock across repeats and freezes, offset audition, return and cancellation");
        InsertLayout(LayoutPreset.Split(false), true);
        var linked = ActiveEffect ?? throw new Exception("linked camera selection");
        var partner = d.Partner(linked) ?? throw new Exception("layout missing screen motion");
        Assert(linked.Kind == EffectKind.Camera && partner.IsScreenMotion && linked.Start == partner.Start &&
            linked.End == partner.End && linked.Scene.CameraX > .8 && partner.Scene.FocusX == 0, "split layout positions");
        var timingEdit = new TimeEdit(d, d.Clips[0], linked);
        double oldStart = linked.Start, oldEnd = linked.End;
        timingEdit.Set(oldStart + .07, oldEnd + .07);
        Assert(partner.Start == linked.Start && partner.End == linked.End && Math.Abs(linked.Start - oldStart - .07) < .0001, "paired drag");
        timingEdit.Reset();
        Assert(partner.Start == oldStart && partner.End == oldEnd, "paired drag cancel");
        SetTime(.86, true); QueueStill(true); await Ready();
        inspectorScroll.ScrollToTop(); UpdateLayout(); Capture("layout-pair");
        Assert(FlushSave(true) && Project.Open(d.ProjectFile).Effects.Count(e => e.LayoutLink == linked.LayoutLink) == 2,
            "linked layout after save");
        Click("layout.unlink");
        Assert(partner.LayoutLink == null && linked.LayoutLink == null, "unlink");
        Undo();
        var restoredCamera = d.Effects.Single(e => e.Id == linked.Id);
        Assert(d.Partner(restoredCamera) != null, "undo unlink");
        selectedEffect = restoredCamera.Id; tabKey = "摄像头"; overview = false;
        SetTime(.6, true);
        TrimToHead(restoredCamera, true);
        Assert(Math.Abs(restoredCamera.Start - .6) < .001 && d.Partner(restoredCamera)?.Start == restoredCamera.Start, "paired trim");
        Undo();
        selectedEffect = restoredCamera.Id;
        SplitSelection(.95);
        Assert(d.Effects.Count == originalCount + 4 && d.Effects.Where(e => e.LayoutLink != null).Select(e => e.LayoutLink)
            .Distinct().Count() == 2 && d.Partner(ActiveEffect!) != null, "linked split failed");
        Undo(); Undo(); GoBack();
        Assert(d.Effects.Count == originalCount && !d.Effects.Any(e => e.LayoutLink != null), "linked undo did not restore effects");
        await Ready(true);
        if (needsMock)
        {
            File.Delete(mockCamera);
            Media.ClearCache(d.Folder);
            LoadThumbsIfNeeded();
            QueueStill(true);
            await Ready(true);
        }
        log("PASS linked layouts, paired trim, drag cancellation, save, unlink, split and undo");
        int before = d.Clips.Count;
        int originalMarks = d.Markers.Count;
        SetTime(.743, true); AddMarker();
        Assert(d.Markers.Count == originalMarks + 1 && Chapters(d).Contains("00:00"), "marker insertion");
        var added = d.VisibleMarkers().MinBy(m => Math.Abs(m.Time - .743));
        Change(() => d.LabelMarker(added.SourceId, added.SourceTime, "Intro test"), retime: false);
        Assert(d.MarkerLabels.Any(m => m.Name == "Intro test"), "named marker");
        SetTime(0); MoveToMarker(1);
        Assert(seek.Value > 0, "marker jump");
        Undo(); Undo(); Assert(d.Markers.Count == originalMarks, "marker undo");
        ZoomAt(32); Assert(TrackWidth() > 10000 && ruler.Children.Count < 180, "virtualized ruler");
        ZoomAt(64); UpdateLayout();
        timelineScroll.ScrollToHorizontalOffset(TrackWidth() * .35);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert(clipViews[0].Thumb.Tag is StripPart { Offset: > 0, Full: > 15000 } visible &&
            visible.Width <= timelineScroll.ViewportWidth + 645 && clipViews[0].Thumb.Source is BitmapSource { PixelWidth: < 4096 },
            "zoomed filmstrip must redraw only the visible region");
        Capture("filmstrip-zoom");
        timelineScroll.ScrollToRightEnd(); UpdateLayout();
        Assert(clipViews[^1].Thumb.Source != null && clipViews[0].Thumb.Source == null, "scrolling did not switch filmstrip viewport");
        var originalCard = clipViews[^1].Card;
        SetWaveformMode(true);
        Assert(clipViews[^1].Thumb.Tag is StripPart { Audio: true }, "waveform not refreshed");
        SetWaveformMode(false); ZoomAt(1); UpdateLayout();
        Assert(ReferenceEquals(originalCard, clipViews[^1].Card), "waveform toggle replaced clip controls");
        Assert(clipViews.All(v => v.Thumb.Source != null), "fit did not restore thumbnails");
        log("PASS 64x viewport-only filmstrips, pan, waveform and fit");
        var scopeBefore = includeSoundLanes;
        var audioBefore = d.Clips[0];
        var voiceId = Guid.NewGuid();
        var stem = new ProjectAsset(voiceId, "Waveform", "system.wav", "audio", d.Duration, 0, 0, true);
        var speechTrack = new Layer { Kind = "audio", AssetId = voiceId, Start = 0, End = Math.Min(d.Length, d.Duration) };
        d.Assets.Add(stem); d.Layers.Add(speechTrack);
        d.Clips[0] = audioBefore with { Scene = audioBefore.Scene with { SystemMuted = true, MicMuted = true } };
        try
        {
            ShowSoundLanes(false);
            SetWaveformMode(true);
            var firstStrip = clipViews[0].Thumb;
            var silentNote = ((Grid)firstStrip.Parent).Children.OfType<TextBlock>().Single();
            Assert(silentNote.Visibility == Visibility.Visible, "silent strip label");
            ShowSoundLanes(true);
            ShowSoundLanes(false);
            if (LayerPeaks(d, speechTrack) is not { } read) throw new Exception("missing test soundtrack");
            Assert(await read is { Audible: true }, "missing PCM voice index");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(silentNote.Visibility == Visibility.Visible && firstStrip.Tag is StripPart { Mixed: false },
                "stale audio result overlaid a muted clip");
            var audioScope = (MenuItem)timelineCenterMode.ContextMenu.Items[0];
            audioScope.IsChecked = true;
            audioScope.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert(includeSoundLanes && silentNote.Visibility == Visibility.Collapsed && firstStrip.Tag is StripPart { Mixed: true },
                "separate voice track absent");
            Capture("mixed-waveform");
            ShowSoundLanes(false);
            d.Layers.Remove(speechTrack);
            speechTrack = speechTrack with { MainGroup = audioBefore.Group };
            d.Layers.Add(speechTrack);
            firstStrip.Tag = null;
            RefreshVisibleStrips();
            Assert(silentNote.Visibility == Visibility.Collapsed, "linked soundtrack missing from clip-only mode");
        }
        finally
        {
            d.Layers.Remove(speechTrack); d.Assets.Remove(stem); d.Clips[0] = audioBefore;
            includeSoundLanes = scopeBefore;
            SetWaveformMode(false); RefreshVisibleStrips();
        }
        log("PASS continuous waveform, attached audio, optional independent lanes, silent label and late result rejection");
        Click("timeline.labels"); Assert(compactLabels, "collapse track names"); Click("timeline.labels");
        ChooseTimelineTool("cut");
        CutAt(.8 * TrackWidth() / d.Length);
        Assert(d.Clips.Count == before + 1 && splitMark.Visibility == Visibility.Visible &&
            Math.Abs(Canvas.GetLeft(splitMark) + splitMark.Width / 2 - .8 * TrackWidth() / d.Length) < .01, "blade split marker");
        Assert(SegmentWidth(4) <= 4 && SegmentWidth(200) == 198, "narrow clips cover adjacent edits");
        Undo(); ChooseTimelineTool("select");
        log("PASS markers and chapter timestamps, virtual ruler, labels and blade");
        await CheckSkimming(output);
        log("PASS coalesced timeline skimming, playhead isolation, late seek cancellation, pointer split, Q/W ripple and undo");
        log("PASS consecutive selection, adjacent clip joining, independent opening, middle and ending restoration");
        await CheckDragCancellation();
        log("PASS Escape and lost mouse capture undo an in-flight trim without modifying history or the saved project");
        await CheckPastedPicture();
        log("PASS transparent clipboard PNG to editable overlay, timing, deduplication, redo and undo without system clipboard access");
        SetTime(.7, true);
        double originalLength = d.Length;
        int originalSources = d.Sources.Count;
        Exception? cardError = null;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Owner == this);
            try
            {
                Assert(dialog != null && AutomationProperties.GetAutomationId(dialog) == "solid.dialog", "colour card dialog");
                ClickUi(dialog!, "color." + Text("颜色", "Colour") + ".#FFAB98");
                CaptureUi((FrameworkElement)dialog!.Content, Path.Combine(output, "solid-card.png"));
                ClickUi(dialog, "solid.insert");
            }
            catch (Exception ex) { cardError = ex; dialog?.Close(); }
        }));
        SolidDialog();
        if (cardError != null) throw cardError;
        await Ready(true);
        Assert(d.Sources.Count == originalSources + 1 && Math.Abs(d.Length - originalLength - 2) < .0001 &&
            d.Clips[Index].Scene.Background == "#FFAB98" && d.Clips[Index].Frozen &&
            Math.Abs(d.Begin(Index) - .7) < .0001, "insert colour card at playhead");
        Undo();
        Assert(d.Sources.Count == originalSources && d.Length == originalLength, "colour card undo");
        log("PASS colour card palette, insertion, placement and undo");
        SetTime(.8, true);
        Click(Text("分割", "Split"));
        Assert(d.Clips.Count == before + 1, "split");
        CopySelection(); SetTime(.1, true); PasteSelection();
        Assert(d.Clips.Count == before + 3, "insert paste");
        Undo(); Undo();
        SetTime(.65, true);
        Click(Text("定格帧", "Freeze frame"));
        Assert(d.Clips.Any(c => c.Frozen), "freeze");
        Undo();
        log("PASS overview, inspector, motion, split, clip copy and insert, hold, undo/redo");

        var lookPath = Path.Combine(output, "演示.foxrecscene");
        ScenePreset.Save(d, new Scene { Padding = .145, Radius = .05, CursorScale = 1.5 }, lookPath);
        var beforeStyle = d.Clips.Select(c => c.Scene.Padding).ToArray();
        Exception? scopeFailure = null;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Owner == this);
            try
            {
                Assert(dialog != null, "preset scope");
                CaptureUi((FrameworkElement)dialog!.Content, Path.Combine(output, "preset-scope.png"));
                if (d.Clips.Count > 1) ClickUi(dialog, Text("全部片段", "All clips"));
                ClickUi(dialog, "preset.apply");
            }
            catch (Exception e) { scopeFailure = e; dialog?.Close(); }
        }));
        PresetScope(lookPath);
        if (scopeFailure != null) throw scopeFailure;
        await Ready();
        Assert(d.Clips.All(c => c.Scene.Padding == .145), "application scope");
        Undo();
        Assert(beforeStyle.SequenceEqual(d.Clips.Select(c => c.Scene.Padding)), "undo scene preset");
        log("PASS scoped preset dialog, all-segment application and one-step undo");

        GoBack();
        Click("editor.workspace.tool.开场");
        var storedOpening = d.Opening;
        CommitScene(() => d.Opening = new OpeningSequence { Enabled = true }, true);
        UpdateLayout();
        var durationBar = RecorderIsland.FindButton(this, "opening.timing.screen") ?? throw new Exception("Missing opening rail");
        var rightKey = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(durationBar)!, Environment.TickCount, System.Windows.Input.Key.Right)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        durationBar.RaiseEvent(rightKey);
        Assert(rightKey.Handled && Math.Abs(d.Opening!.Duration - 2.3) < 1e-6, "opening timing keyboard adjustment");
        Undo();
        Assert(d.Opening!.Duration == 2.2, "opening timing keyboard undo");
        var timing = d.Opening;
        PreviewScene(() => d.Opening = OpeningTimeline.Adjust(timing, 1, true, .06));
        PreviewScene(() => d.Opening = OpeningTimeline.Adjust(d.Opening!, 1, true, .08));
        CommitScene(() => { }, true);
        Assert(Math.Abs(d.Opening!.Stagger - .30) < 1e-6, "opening multiple drag samples");
        Undo();
        Assert(d.Opening!.Stagger == .16 && d.Opening.Duration == 2.2, "single undo for a continuous opening adjustment");
        GoBack();
        Click("editor.workspace.tool.开场");
        Click(Text("侧滑", "Slide"));
        Click(Text("轻柔", "Gentle"));
        Click("disclosure." + Text("元素与顺序", "Elements and order"));
        Click("opening.order.camera.-1");
        Assert(d.Opening is { Curve: "gentle", Preset: "sideSlide" } entry && entry.Order[0] == "camera", "opening inspector");
        SetTime(.45); QueueStill(true); await Ready();
        Capture("opening");
        Undo(); Undo(); Undo(); Undo();
        Assert(d.Opening == storedOpening, "restore legacy opening");
        GoBack();
        log("PASS opening presets, curve selection, element reordering and undo");

        Click("editor.workspace.tool.声音");
        var previousEnhancement = d.Voice;
        CommitScene(() => d.Voice = VoiceProcessing.Speech, true);
        Click(Text("会议", "Meeting"));
        Click("disclosure." + Text("人声细调", "Fine-tune voice"));
        Assert(d.Voice == VoiceProcessing.Meeting && showVoiceDetails, "voice preset and parameters");
        var details = RecorderIsland.FindButton(this, "disclosure." + Text("人声细调", "Fine-tune voice"))!;
        details.BringIntoView(); UpdateLayout(); Capture("voice");
        Undo(); Undo();
        Assert(d.Voice == previousEnhancement, "voice undo");
        GoBack();
        log("PASS voice presets, detailed controls and undo");

        var captions = new List<Caption> { new(.12, 1.25, "打开项目，调整画面\nOpen the project and frame the shot"), new(1.35, 2.5, "剪辑与运镜") };
        Change(() => d.Captions = captions);
        Click("editor.side.captions");
        Click("caption." + captions[0].Id);
        Assert(ActiveCue != null, "cue selection");
        await Ready();
        var selectedBox = CaptionRect(id: captions[0].Id);
        Assert(selectedBox is { } captionHit && captionHit.Bounds.Width > 30 && captionHit.Bounds.Height > 5 &&
            CaptionRect(new Point(captionHit.Bounds.Left + 5, captionHit.Bounds.Top + 4))?.Cue.Id == captions[0].Id, "caption canvas bounds");
        Click("disclosure." + Text("全部字幕的样式", "Caption style"));
        Click(Text("上浮", "Rise"));
        Assert(d.CaptionStyle.Entrance == "rise", "subtitle entrance");
        SetTime(.61, false); QueueStill(true); await Ready();
        Capture("caption-style");
        Undo();
        Assert(d.CaptionStyle.Entrance == "none", "restore previous caption appearance");
        Click("disclosure." + Text("全部字幕的样式", "Caption style"));
        var revised = d.Captions.Select(c => Subtitles.Revise(c, line => line.Replace("打开", "导入"), "main")).ToList();
        ApplyCaptions(revised, 1);
        Assert(d.Captions[0].Text.StartsWith("导入项目") && d.Captions[0].Edited, "caption batch");
        Undo();
        Assert(d.Captions[0].Text.StartsWith("打开项目") && !d.Captions[0].Edited, "caption batch undo");
        log("PASS caption hit test, style changes, batch corrections and restore");
        SelectCue(d.Captions[0]);
        SetTime(.55, false); Click("caption.split");
        Assert(d.Captions.Count == 3 && d.Captions[0].Text.StartsWith("打开项目，\n") &&
            d.Captions[1].Text.StartsWith("调整画面\n"), "bilingual split");
        SelectCue(d.Captions[0]); Click("caption.join");
        Assert(d.Captions.Count == 2 && d.Captions[0].Edited &&
            d.Captions[0].Text == "打开项目，调整画面\nOpen the project and frame the shot", "merge translated cues");
        Undo(); Undo(); await Ready(); Capture("captions");
        log("PASS bilingual split, merge and undo");
        Click("editor.side.ai"); Capture("assistant");
        Click("editor.side.media");
        Exception? audioFailure = null;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
        {
            var panel = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Owner == this);
            try
            {
                Assert(panel != null, "sound dialog");
                ClickUi(panel!, "sound.layer.add");
                ClickUi(panel!, "sound.remove");
                ClickUi(panel!, "sound.layer.add");
                CaptureUi((FrameworkElement)panel!.Content, Path.Combine(output, "sound.png"));
                ClickUi(panel, "sound.add");
                for (int n = 0; n < 120 && panel.IsVisible; ++n) await Task.Delay(50);
                Assert(!panel.IsVisible, "failed to add sound");
            }
            catch (Exception e) { audioFailure = e; }
            finally { if (panel?.IsVisible == true) panel.Close(); }
        }));
        Click("media.sound");
        if (audioFailure != null) throw audioFailure;
        Assert(d.Layers.Single().AudioRole == "effect" && File.Exists(d.LayerFile(d.Layers[0])), "synthesized audio layer");
        Assert(d.AssetById(d.Layers[0].AssetId)?.Name.Contains("2") == true, "multi-layer sound");
        Undo(); Assert(d.Layers.Count == 0, "undo sound");
        log("PASS sound layers, add, remove, stereo generation, timeline insertion and undo");
        NewLayer("spotlight");
        Assert(ActiveLayer?.Kind == "spotlight", "new layer");
        CopySelection(); SetTime(1.8); PasteSelection();
        Assert(d.Layers.Count == 2, "layer copy");
        Delete(); Assert(d.Layers.Count == 1, "layer delete");
        SelectLayer(d.Layers[0]); await Ready(); Capture("selected-layer");
        var bounds = LayerRect(d.Layers[0]);
        Assert(layerOutline.IsVisible && !bounds.IsEmpty && Math.Abs(selectionBox.Width - bounds.Width) < .1 &&
            CornerAt(bounds, bounds.BottomRight) == 3, "selection handles");
        Assert(quickHost.IsVisible && Canvas.GetLeft(quickBar) >= 7.9 &&
            Canvas.GetLeft(quickBar) + quickBar.ActualWidth <= stageHost.ActualWidth - 7.9, "quick controls inside stage");
        var viewport = new Size(400, 200);
        var barSize = new Size(222, 36);
        Assert(QuickLocation(new Rect(180, 60, 90, 40), viewport, barSize) == new Point(170, 16) &&
            QuickLocation(new Rect(0, 5, 64, 50), viewport, barSize) == new Point(8, 63) &&
            QuickLocation(new Rect(0, 0, 400, 200), viewport, barSize) == new Point(8, 8), "quick controls above, below or inside");
        Assert(QuickLocation(new Rect(150, 76, 80, 40), viewport, barSize, [new Rect(170, 40, 32, 20)]) == new Point(150, 124),
            "float bar avoided a title above the selection");
        var originalMask = d.Layers[0].Id;
        Click("canvas.quick.blur"); await Ready();
        Assert(ActiveLayer is { Kind: "blur" } blur && blur.Id == originalMask, "switch mask in place");
        Click("canvas.quick.duplicate"); await Ready();
        Assert(d.Layers.Count == 2 && ActiveLayer is { } duplicate && duplicate.Id != originalMask &&
            duplicate.X > d.Layers[0].X && duplicate.Start == d.Layers[0].Start, "duplicate on canvas");
        Click("canvas.quick.remove"); await Ready();
        Assert(d.Layers.Count == 1 && d.Layers[0].Id == originalMask && quickHost.Visibility != Visibility.Visible, "remove only selected copy");
        Undo(); Undo(); Undo();
        Assert(d.Layers.Single().Kind == "spotlight", "undo inline mask edits");
        SelectLayer(d.Layers[0]); await Ready();
        log("PASS floating canvas toolbar placement, mask switch, duplicate, delete and undo");
        Assert(EvenGap([(0, 110), (290, 320)], 199, 40, 400) is { Center: 200, Left: 110, Right: 290 } &&
            EvenGap([(0, 110), (290, 320)], 212, 40, 400) == null, "equal spacing");
        Assert(AlignVisual([(75, 165)], 97, 24, 500) is { Center: 99, Guide: 75 } &&
            AlignVisual([(75, 165)], 123, 24, 500) is { Center: 120, Guide: 120 } &&
            AlignVisual([(75, 165)], 187, 24, 500) is { Center: 189, Guide: 165 } &&
            AlignVisual([], 478, 24, 500) is { Center: 476, Guide: 500 } &&
            AlignVisual([(75, 165)], 177, 24, 500) == null, "visual edges and centers");
        var resized = d.Layers[0] with { Shape = "rect", Size = .3, Height = .2 };
        ScaleLayer(resized, resized.Size, resized.Height, 1.2);
        Assert(Math.Abs(resized.Size - .36) < .00001 && Math.Abs(resized.Height - .24) < .00001, "scale mask");
        log("PASS selection handles, aspect-preserving resize and equal spacing");
        var spotlight = d.Layers[0];
        double firstKey = seek.Value;
        Click("layer.key.toggle");
        Assert(spotlight.IsKey(firstKey), "insert layer keyframe");
        SetTime(spotlight.End - .12, true);
        Click("layer.position.9.1");
        Assert(spotlight.Keys?.Length == 2 && spotlight.Pose(seek.Value).X == .9 &&
            spotlight.Pose((firstKey + seek.Value) / 2).X is > .6 and < .8, "edit at second key");
        Click("layer.key.previous");
        Assert(Math.Abs(seek.Value - firstKey) < .0001, "previous keyframe");
        Click("layer.key.next");
        Assert(Math.Abs(seek.Value - (spotlight.End - .12)) < .0001, "next keyframe");
        JumpTo((firstKey + seek.Value) / 2);
        await Ready(); Capture("layer-keys");
        SwitchMaskSpace(spotlight, true);
        Assert(spotlight.SourceAttached && !LayerRect(spotlight).IsEmpty && spotlight.Keys?.Length == 2, "attach mask to screen");
        SwitchMaskSpace(spotlight, false);
        Click("layer.key.clear");
        Assert(spotlight.Keys == null, "clear keys");
        Undo(); Undo(); Undo();
        Assert(d.Layers.Count == 1 && d.Layers[0].Keys == null, "key undo");
        SelectLayer(d.Layers[0]);
        log("PASS layer keyframe placement, interpolation, previous/next, coordinate conversion and undo");
        var originalLayer = d.Layers.Single();
        double middle = (originalLayer.Start + originalLayer.End) * .5;
        var expectedOffset = originalLayer.Sample(middle);
        double priorLength = d.Length;
        SetTime(middle); TimelineEdit(System.Windows.Input.Key.Q);
        Assert(Math.Abs(d.Layers.Single().Offset - expectedOffset) < .000001 &&
            d.Layers.Single().Start == middle && d.Length == priorLength, "trim overlay at source time");
        Undo();
        GoBack();
        double length = d.Length;
        rangeStart = 1.25; rangeEnd = 1.65; Delete();
        Assert(Math.Abs(d.Length - length + .4) < 1e-6, "ripple");
        Undo(); Assert(Math.Abs(d.Length - length) < 1e-6, "undo ripple");
        Assert(FlushSave(true), "save");
        var reopened = Project.Open(d.ProjectFile);
        Assert(reopened.Captions.Count == 2 && reopened.Layers.Count == 1 && reopened.Clips.Count == before, "save/reopen");
        log("PASS caption, assistant and media panels, layer edit, ripple delete and reopen");
        GoBack();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var cueId = d.Captions[0].Id;
        var layerId = d.Layers[0].Id;
        var originalStart = d.Captions[0].Start;
        void GroupPair()
        {
            ClearSecondarySelection();
            group.Add(new(Part.Caption, cueId));
            group.Add(new(Part.Layer, layerId));
            DrawGroup(); Inspect();
        }
        GroupPair();
        Assert(GroupBounds().Count(b => group.Contains(b.Item)) == 2 && groupArt.Children.Count == 2, "marquee targets");
        Capture("multiselect");
        MoveGroup(-.04);
        Assert(Math.Abs(d.Captions[0].Start - originalStart + .04) < .00001, "batch nudge");
        Undo();
        GroupPair(); Click("group.copy"); SetTime(.3); PasteSelection();
        Assert(d.Captions.Count == 3 && d.Layers.Count == 2 && group.Count == 2, "group copy");
        Click("group.delete");
        Assert(d.Captions.Count == 2 && d.Layers.Count == 1, "group delete");
        Undo(); Undo(); GoBack();
        Assert(Math.Abs(d.Captions[0].Start - originalStart) < .00001 && d.Layers.Single().Id == layerId, "group undo");
        log("PASS cross-track marquee bounds, nudge, copy, delete and undo");
        var checkFrames = new PreviewCounts();
        var midHold = new PreviewCounts();
        midHold.Hold(31); midHold.Hold(37); midHold.Submit(38);
        Assert(midHold.Held == 7 && midHold.Submitted == 1 && midHold.Skipped == 0, "started statistics inside a hold");
        checkFrames.Submit(0); checkFrames.Submit(1);
        checkFrames.Observe(TimeSpan.Zero); checkFrames.Observe(TimeSpan.FromMilliseconds(16));
        checkFrames.Submit(4); checkFrames.Observe(TimeSpan.FromMilliseconds(16));
        checkFrames.Hold(14); checkFrames.Submit(15);
        checkFrames.Observe(TimeSpan.FromMilliseconds(260)); checkFrames.Submit(0);
        Assert((checkFrames.Submitted, checkFrames.Observed, checkFrames.Unconfirmed, checkFrames.Skipped, checkFrames.Held)
            == (5, 2, 3, 2, 10), "preview coalescing, static holds, skips or replay counted incorrectly");
        TogglePreviewStats();
        SetTime(.4);
        long requestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        PlayAt(60);
        for (int i = 0; i < 300 && playing && seek.Value < 2.1; ++i) await Task.Delay(25);
        Assert(seek.Value >= 2.1, "playhead failed to advance");
        double launchMs = System.Diagnostics.Stopwatch.GetElapsedTime(requestedAt, previewBegan).TotalMilliseconds;
        double runningMs = System.Diagnostics.Stopwatch.GetElapsedTime(previewBegan).TotalMilliseconds;
        var measured = previewBitmap!;
        PausePlayer();
        await Ready();
        Assert(!observingPreview && previewCounts is { Submitted: > 0 } && previewCounts.Observed <= previewCounts.Submitted &&
            previewReport.Text.Contains("WPF") && previewReport.IsVisible, "preview report or cancellation");
        Capture("preview-stats");
        log($"PASS WPF 60 target: {previewCounts!.Submitted} submitted, {previewCounts.Observed} callbacks, " +
            $"{previewCounts.Unconfirmed} unconfirmed, {previewCounts.Skipped} skipped, {previewCounts.Held} held");
        Assert(previewCounts.Submitted + previewCounts.Held + previewCounts.Skipped >= 103 &&
            previewCounts.Observed + previewCounts.Unconfirmed == previewCounts.Submitted &&
            launchMs >= 0 && runningMs > 0, "preview accounting");
        log($"PASS WPF {measured.PixelWidth}x{measured.PixelHeight}, from Play to first frame {launchMs:F1} ms, " +
            $"{runningMs:F1} ms active, {1000 * previewCounts.Submitted / runningMs:F2} updates/s");
        foreach (int testHeight in new[] { 720, 1080 })
        {
            SetTime(.4);
            requestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            PlayAt(60, previewHeight: testHeight);
            for (int n = 0; n < 800 && playing && seek.Value < 2.1; ++n) await Task.Delay(25);
            var frame = previewBitmap!;
            Assert(seek.Value >= 2.1 && (frame.PixelWidth, frame.PixelHeight) == d.Size(testHeight) && observingPreview,
                $"forced {testHeight}p preview stalled");
            launchMs = System.Diagnostics.Stopwatch.GetElapsedTime(requestedAt, previewBegan).TotalMilliseconds;
            runningMs = System.Diagnostics.Stopwatch.GetElapsedTime(previewBegan).TotalMilliseconds;
            PausePlayer();
            var live = previewCounts!;
            Assert(live.Submitted > 0 && live.Submitted + live.Held + live.Skipped >= 103 &&
                live.Submitted == live.Observed + live.Unconfirmed && runningMs > 0, "full resolution preview accounting");
            log($"PASS WPF {frame.PixelWidth}x{frame.PixelHeight}, 60 target, {live.Submitted} submitted, {live.Observed} callbacks, " +
                $"{live.Unconfirmed} unconfirmed, {live.Skipped} skipped, {live.Held} held, reused audio, " +
                $"{launchMs:F1} ms first frame, {runningMs:F1} ms active, {1000 * live.Submitted / runningMs:F2} updates/s");
            await Ready();
        }
        TogglePreviewStats();
        Assert(!observingPreview && previewCounts == null && !previewReport.IsVisible, "preview stats did not turn off");
        log("PASS playback advanced to " + Timecode(seek.Value) + " at a 60 FPS target");
        var mixFile = cachedPreviewMix;
        Assert(mixFile != null && File.Exists(mixFile), "missing playback mix");
        CommitScene(() => d.Clips[0].Scene.Radius = .131);
        Assert(await PreviewMix(d.Snapshot(), CancellationToken.None) == mixFile, "visual edit forced a remix");
        Undo();
        var silent = d.Snapshot();
        silent.Clips[0].Scene.MicMuted = !silent.Clips[0].Scene.MicMuted;
        Assert(AudioMix.PreviewKey(silent) != AudioMix.PreviewKey(d), "audio edit kept stale samples");
        log("PASS hour-scale timecodes, reuse across visual edits and audio cache invalidation");
        await CheckPreviewAudio(output, log);
        // Exercise a cut and cancel while the producer can be blocked on its
        // buffer budget. Older tasks must never paint over the next position.
        double cutAt = d.Clips[0].Length;
        SetTime(Math.Max(0, cutAt - .22)); PlayAt(30);
        for (int i = 0; i < 240 && playing && seek.Value < cutAt + .15; ++i) await Task.Delay(50);
        Assert(seek.Value >= cutAt + .15, "playback stopped at the clip boundary");
        PausePlayer();
        SetTime(.32); Play(); await Task.Delay(35); PausePlayer();
        SetTime(.52); Play(); await Task.Delay(35); PausePlayer();
        SetTime(.61, true); await Task.Delay(180);
        Assert(!playing && Math.Abs(seek.Value - .61) < .001, "a cancelled player moved the playhead");
        log("PASS playback across cuts, repeated stop/start and cancellation isolation");
        await Ready();
        double restingTime = seek.Value;
        PlayAt(60);
        PreviewActivity(true, true);
        Assert(playing, "activation interrupted preview");
        PreviewActivity(true, false);
        Assert(previewSleeping && !playing && playback == null && !MaySkim && soundPlayers.Count == 0 &&
            restingImage.Source is BitmapSource { PixelWidth: 40 } && restingCover.IsVisible, "missing preview resting surface");
        // Interrupt a fade before it can retire the newly restored bitmap.
        PreviewActivity(true, true);
        await Ready();
        for (int i = 0; i < 100 && restingCover.IsVisible; ++i) await Task.Delay(25);
        Assert(!previewSleeping && !waitingForPicture && !restingCover.IsVisible && still.Source != null &&
            !playing && Math.Abs(restingTime - seek.Value) < .00001, "stale cover after focus reversal");
        PreviewActivity(true, false);
        PreviewActivity(false, false);
        Assert(previewSleeping && still.Source == null && previewBitmap == null && previewScratch == null &&
            skimDisplay == null && restingCover.IsVisible, "minimized monitor retained full surfaces");
        QueueStill(true); PlayAt(60); HoverTimeline(1);
        Assert(!playing && still.Source == null && skimTarget == null, "hidden editor resumed work");
        Capture("preview-rest");
        PreviewActivity(true, true);
        await Ready();
        for (int i = 0; i < 100 && restingCover.IsVisible; ++i) await Task.Delay(25);
        Assert(!restingCover.IsVisible && restingImage.Source == null && still.Source != null &&
            !playing && Math.Abs(restingTime - seek.Value) < .00001, "restore changed playhead or retained cover");
        log("PASS resting preview, 40px cover, foreground reversal, minimized surfaces released and playhead preserved");
        rangeStart = Math.Max(0, cutAt - .08); rangeEnd = Math.Min(d.Length, cutAt + .08);
        SetTime(rangeStart);
        Click("preview.loop");
        for (int i = 0; i < 320 && playing && reviewPasses < 3; i++)
        {
            Assert(seek.Value >= rangeStart - .0001 && seek.Value < rangeEnd + .0001, "loop left selected range");
            await Task.Delay(25);
        }
        Assert(reviewPasses >= 3 && playing && reviewLoop != null, "loop preview did not repeat");
        TogglePreviewStats();
        for (int i = 0; i < 120 && !observingPreview; ++i) await Task.Delay(25);
        Assert(observingPreview, "stats during loop");
        TogglePreviewStats();
        Assert(!observingPreview && playing, "statistics toggle paused playback");
        Click("preview.loop");
        Assert(!playing && reviewLoop == null && Range != null, "loop cancellation lost selection");
        ClearRange(); SetTime(.61, true);
        log("PASS three review passes across a cut, selection limits and stop without clearing I/O");
        var oldMarkers = d.Markers;
        d.Markers = [d.Clips[0].Start + d.Clips[0].Length * d.Clips[0].Speed * .45];
        Exception? dialogFailure = null;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Owner == this);
            try
            {
                Assert(dialog != null, "export window");
                CaptureUi((FrameworkElement)dialog!.Content, Path.Combine(output, "export.png"));
                Assert(Buttons(dialog).Any(b => AutomationProperties.GetAutomationId(b) == "HEVC"), "export codec");
                Assert(Buttons(dialog).Any(b => AutomationProperties.GetAutomationId(b) == Text("极致", "Maximum")), "export quality");
                ClickUi(dialog, "1440p"); ClickUi(dialog, "30 FPS"); ClickUi(dialog, "HEVC");
                ClickUi(dialog, Text("极致", "Maximum"));
                Assert(d.VideoExport == new VideoOutput(1440, 30, true, 2), "export preference changes");
                ClickUi(dialog, Text("合并相同帧", "Merge identical frames"));
                Assert(d.VideoExport == new VideoOutput(1440, 30, true, 2, true), "VFR setting not stored");
                ClickUi(dialog, Text("固定帧率", "Constant FPS"));
                ClickUi(dialog, Text("全片", "All"));
                ClickUi(dialog, Text("按章节", "By chapter"));
                dialog.UpdateLayout();
                CaptureUi((FrameworkElement)dialog.Content, Path.Combine(output, "chapter-export.png"));
                ClickUi(dialog, "GIF");
                ClickUi(dialog, "15 FPS");
                ClickUi(dialog, Text("当前片段", "Current clip"));
                CaptureUi((FrameworkElement)dialog.Content, Path.Combine(output, "gif.png"));
                ClickUi(dialog, "PNG");
                ClickUi(dialog, "720p");
                Assert(d.VideoExport == new VideoOutput(1440, 30, true, 2), "PNG changed video preferences");
            }
            catch (Exception e) { dialogFailure = e; }
            finally { dialog?.Close(); }
        }));
        try { ExportDialog(); } finally { d.Markers = oldMarkers; }
        if (dialogFailure != null) throw dialogFailure;
        Width = 840; Height = 600; sidebarOpen = null; ArrangeWorkspace();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert(leftColumn.ActualWidth == 0 && stageHost.ActualWidth > 320, "compact workspace");
        Assert(Compression(1600, 900, new Size(2560, 1440)) == 0 &&
            Compression(1600, 900, new Size(1920, 1080)) == .46 &&
            Compression(1260, 720, default) == .5 && Compression(840, 600, default) == 1,
            "window / display budget");
        Assert(timelineIconsOnly && compactTimeline && timelineZoomSlider?.Width == 64 &&
            timelineLeftTools.LayoutTransform == Transform.Identity &&
            RecorderIsland.FindButton(timelineLeftTools, "timeline.undo") != null, "icon-only timeline controls");
        ZoomAt(1); UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert(timelineScroll.ScrollableWidth > timelineScroll.ViewportWidth * .5 && timelineScroll.HorizontalOffset < .51 &&
            TrackWidth() < timelineScroll.ViewportWidth && Math.Abs(primaryTrack.Width - TrackWidth()) < .51 &&
            Math.Abs(filmTracks.Width - TimelineWidth()) < .51, "fit shows both ends and retains room to pan past the last clip");
        Assert(timelineLeftTools.TranslatePoint(new Point(timelineLeftTools.ActualWidth, 0), timelineTopBar).X <=
            timelineCenterMode.TranslatePoint(new Point(), timelineTopBar).X + .5 &&
            timelineCenterMode.TranslatePoint(new Point(timelineCenterMode.ActualWidth, 0), timelineTopBar).X <=
            timelineRightTools.TranslatePoint(new Point(), timelineTopBar).X + .5, "compact timeline toolbar overlap");
        Capture("compact");
        Assert(timelineMinus?.IsEnabled == false && timelineFit?.IsEnabled == false && timelinePlus?.IsEnabled == true,
            "zoom button minimum");
        Click("timeline.zoom.in");
        Assert(Math.Abs(timelineZoom - 1.5) < .0001 && timelineFit!.IsEnabled, "timeline zoom and fit availability");
        Click("timeline.fit");
        Assert(timelineZoom == 1 && !timelineFit!.IsEnabled, "timeline fit action");
        log("PASS compact timeline at 840, 28-unit targets, monitor pressure, zoom bounds and fit");
        Click("editor.save");
        log("PASS export panel, compact workspace and save button");
        long cost = CaptureDevices.BytesPerMinute(1920, 1080, 30, false, 0);
        Assert(CaptureDevices.ScreenSize(3840, 2160, true) == (1920, 1080) && CaptureDevices.ScreenSize(1366, 768, true) == (682, 384) &&
            CaptureDevices.ScreenSize(2160, 3840, true) == (1080, 1920) && CaptureDevices.ScreenSize(1367, 769, false) == (1366, 768),
            "capture dimensions or orientation");
        Assert(CaptureDevices.BytesPerMinute(1920, 1080, 30, false, 3) - cost == 23040000 &&
            CaptureDevices.BytesPerMinute(1920, 1080, 30, false, 7) - cost == 23040000 +
                CaptureDevices.CameraBytes(SettingsStore.Studio.Height, 30, false) &&
            CaptureDevices.CameraBytes(0, 30, false) == 93312000 &&
            CaptureDevices.CameraBytes(480, 30, false) == 18446400 &&
            CaptureDevices.CameraBytes(720, 30, false) == 41472000 &&
            CaptureDevices.CameraBytes(2160, 60, false) == 525000000 &&
            CaptureDevices.CameraBytes(2160, 60, true) == 466560000 &&
            CaptureDevices.Capacity(cost, cost * 5 + 64L * 1024 * 1024).Contains("5"), "space including independent audio and camera");
        var left = new Desktop.Rect { L = -1920, T = -120, R = 0, B = 960 };
        var right = new Desktop.Rect { L = 0, T = 0, R = 1920, B = 1080 };
        var across = new Desktop.Rect { L = -960, T = 0, R = 960, B = 960 };
        var lower = new Desktop.Rect { L = -1920, T = 960, R = 0, B = 2040 };
        Assert(Desktop.FullyOnScreen(left, [left]) && Desktop.FullyOnScreen(across, [right, left]) &&
            Desktop.FullyOnScreen(across with { B = 1080 }, [lower, right, left, left]) &&
            !Desktop.FullyOnScreen(across, [right]) && !Desktop.FullyOnScreen(across, [right, left with { R = -1 }]) &&
            !Desktop.FullyOnScreen(across with { T = -1 }, [left, right]) &&
            !Desktop.FullyOnScreen(across with { B = 1080 }, [lower with { T = 961 }, right, left]),
            "window spanning adjacent, overlapping or disconnected monitor rectangles");
        var parsed = CaptureDevices.Parse("mic\tendpoint-1\t话筒\r\ncamera\tuvc\tUSB Camera\r\nbad\r\n");
        string testLog = Path.Combine(output, "device-events.log");
        var journal = new CaptureJournal();
        File.WriteAllText(testLog, "mic: device interrupted, reconnecting.\r\ncamera: unavailable\r\nmic: device re");
        var batch = journal.Read(testLog);
        Assert(batch.Length == 2 && MicrophoneNotice.Parse(batch[0]) == MicrophoneNotice.State.Reconnecting &&
            MicrophoneNotice.Parse(batch[1]) == null && journal.Read(testLog).Length == 0, "multiple device messages and partial line");
        File.AppendAllText(testLog, "connected.\r\nmic: access denied\r\n");
        var events = journal.Read(testLog);
        Assert(events.Length == 2 && MicrophoneNotice.Parse(events[0]) == MicrophoneNotice.State.Normal &&
            MicrophoneNotice.Parse(events[1]) == MicrophoneNotice.State.Lost, "microphone recovery and failure");
        var notice = new MicrophoneNotice();
        notice.Show(MicrophoneNotice.State.Reconnecting);
        if (notice.Card is { } alert)
        {
            Assert(!alert.ShowActivated && !alert.ShowInTaskbar && !alert.IsActive, "microphone notice stole focus");
            CaptureUi((FrameworkElement)alert.Content, Path.Combine(output, "mic-retry.png"));
            notice.Show(MicrophoneNotice.State.Normal);
            Assert(notice.Card == null && !alert.IsVisible, "notice remained on reconnect");
            notice.Show(MicrophoneNotice.State.Lost);
            if (notice.Card is { } failure) ClickUi(failure, "recorder.mic.dismiss");
            Assert(notice.Card == null, "dismiss microphone notice");
        }
        log("PASS microphone event ordering, partial writes, non-activating notice or exclusion fallback");
        Assert(parsed.Count == 2 && parsed[0].Bit == 2 && parsed[0].Label == "话筒", "device names");
        var box = AreaGeometry.Fit(-1, 101, 765, 401, 1920, 1080, 16, 9);
        Assert(box.L == 0 && (box.R - box.L) * 9 == (box.B - box.T) * 16 && (box.B - box.T) % 2 == 0, "capture area");
        const string unavailable = "Windows Graphics Capture unavailable";
        Assert(CaptureMessages.MayOfferDesktopRetry("monitor", false, false, unavailable) &&
            !CaptureMessages.MayOfferDesktopRetry("window", false, false, unavailable) &&
            !CaptureMessages.MayOfferDesktopRetry("monitor", false, true, unavailable) &&
            !CaptureMessages.MayOfferDesktopRetry("monitor", true, false, unavailable), "capture retry scope");
        var cameraSetup = new CameraStudio(true, 60, exampleOnly: true);
        cameraSetup.Show();
        Assert(RecorderIsland.FindButton(cameraSetup, "studio.live") is { IsEnabled: false } &&
            RecorderIsland.FindButton(cameraSetup, "studio.example") is { IsEnabled: true } &&
            !cameraSetup.HasFrame && !cameraSetup.IsRehearsing, "studio should not open any device");
        CaptureUi((FrameworkElement)cameraSetup.Content, Path.Combine(output, "camera-studio.png"));
        ClickUi(cameraSetup, "studio.cancel");
        Assert(!cameraSetup.Accepted && !cameraSetup.IsVisible, "studio cancellation");
        CameraMonitor.CheckFrameProtocol();
        var ownedWindow = new Desktop.Source("owned", "window", IntPtr.Zero, default, 197);
        Assert(CaptureDevices.ApplicationId(ownedWindow, 1, true) == 197 &&
            CaptureDevices.ApplicationId(ownedWindow, 2, true) == 0 &&
            CaptureDevices.ApplicationId(ownedWindow, 1, false) == 0 &&
            CaptureDevices.ApplicationId(ownedWindow with { Kind = "monitor" }, 1, true) == 0, "window audio routing");
        try { CaptureDevices.ApplicationId(ownedWindow with { ProcessId = 0 }, 1, true); throw new Exception("missing application id accepted"); }
        catch (InvalidOperationException) { }
        log("PASS selected window audio routing and missing process validation");
        log("PASS device parsing, physical region geometry, preview size changes and torn-frame rejection");
        bridge = new LocalBridge(json => Dispatcher.InvokeAsync(() => HandleBridge(json)).Task.Unwrap());
        try
        {
            await Verification.CheckStdioTools(revision);
            log("PASS MCP subprocess initialize, tools/list and tools/call against the active project");
            await CheckReviewPanel(output);
            log("PASS 39 MCP tools, explicit PNG review, original-frame refusal, revocation and expired request protection");
            var data = await LocalBridge.Request("""{"name":"read_timeline","arguments":{}}""");
            Assert(data.Contains(revision) && !data.Contains(".mp4"), "local timeline");
            const string pointerQuery = """{"name":"pointer_events","arguments":{"limit":2}}""";
            try { await LocalBridge.Request(pointerQuery); throw new Exception("pointer sharing enabled by default"); }
            catch (InvalidDataException e) { Assert(e.Message.Contains("sharing is off"), "unrelated pointer error"); }
            sharePointer = true;
            string points = await LocalBridge.Request(pointerQuery);
            sharePointer = false;
            Assert(points.Contains(revision) && !points.Contains("pointer.csv") && points.Contains("items"), "pointer disclosure");
            bool secondary = d.CaptionStyle.ShowTranslation;
            await LocalBridge.Request(System.Text.Json.JsonSerializer.Serialize(new
            {
                name = "subtitles_style", arguments = new { revision, showsSecondary = !secondary }
            }));
            Assert(d.CaptionStyle.ShowTranslation == secondary && proposal?.Operations.Single().Kind == "setting",
                "caption style changed before review");
            Click("assistant.apply");
            Assert(d.CaptionStyle.ShowTranslation != secondary && CanUndoProposal, "style review");
            Click("assistant.undo");
            Assert(d.CaptionStyle.ShowTranslation == secondary, "style undo");
            log("PASS cursor permission, output-time page and reviewed subtitle style with undo");
            string message = System.Text.Json.JsonSerializer.Serialize(new
            {
                name = "propose_edits", arguments = new { revision, summary = "Review", operations = new[] { new { kind = "level" } } }
            });
            await LocalBridge.Request(message);
            Assert(proposal != null && !d.NormalizeVoice, "proposal requires review");
            Click("assistant.selectNone");
            Assert(skippedEdits.Count == 1 && !Buttons(this).Any(b => b.IsEnabled &&
                AutomationProperties.GetAutomationId(b) == "assistant.apply"), "empty review selection");
            Click("assistant.selectAll");
            Click("assistant.apply");
            Assert(d.NormalizeVoice && CanUndoProposal, "apply proposal");
            Capture("assistant-applied");
            Click("assistant.undo");
            Assert(!d.NormalizeVoice, "undo proposal");
            string fresh = System.Text.Json.JsonSerializer.Serialize(new
            {
                name = "propose_edits", arguments = new { revision, summary = "Review", operations = new[] { new { kind = "level" } } }
            });
            await LocalBridge.Request(fresh);
            Click("assistant.apply");
            bool oldVisibility = d.CaptionStyle.Visible;
            CommitScene(() => d.CaptionStyle.Visible = !oldVisibility);
            Assert(!CanUndoProposal, "assistant could discard later edits");
            UndoProposal();
            Assert(d.NormalizeVoice && d.CaptionStyle.Visible != oldVisibility, "manual edit lost");
            Undo(); Undo();
            Assert(!d.NormalizeVoice && d.CaptionStyle.Visible == oldVisibility, "manual undo stack");
            log("PASS review choices, one-step assistant undo and later manual edit protection");
            try { await LocalBridge.Request(message); throw new Exception("stale plan accepted"); }
            catch (InvalidDataException) { }
        }
        finally { RevokeReview(); bridge?.Dispose(); bridge = null; sharePointer = false; }
        log("PASS same-user MCP read, review, apply, undo and stale revision rejection");
        Width = 1440; Height = 900; ArrangeWorkspace();
        OpenSide("ai");
        Click("assistant.new");
        int layerCount = d.Layers.Count;
        provider = "local"; assistantRequest = "title A local title";
        SetTime(.2, true); AskAssistant();
        Assert(proposal?.Operations.Single().Kind == "title" && d.Layers.Count == layerCount, "local review");
        Click("assistant.apply");
        Assert(CanUndoProposal && d.Layers.Count == layerCount + 1 && history?.Active.Turns.Count == 1, "local proposal");
        Capture("local-assistant");
        Click("assistant.undo");
        Click("assistant.new");
        Assert(history!.Active.Turns.Count == 0 && history.Threads.Count > 1 && proposal == null &&
            d.Layers.Count == layerCount && !history.Remember, "new chat or local undo");
        log("PASS local command review, temporary conversations and one-step rollback");
        CommitScene(() => d.Title = "First version"); Assert(FlushSave(true), "first version");
        CommitScene(() => d.Title = "Second version"); Assert(FlushSave(true), "second version");
        Exception? revisionFailure = null;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var versions = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Owner == this);
            try
            {
                Assert(versions != null, "version history window");
                CaptureUi((FrameworkElement)versions!.Content, Path.Combine(output, "history.png"));
                ClickUi(versions, "version.restore.0");
            }
            catch (Exception ex) { revisionFailure = ex; versions?.Close(); }
        }));
        RestoreVersion();
        if (revisionFailure != null) throw revisionFailure;
        Assert(d.Title == "First version", "version list restored the wrong revision");
        Undo(); Assert(d.Title == "Second version", "could not undo restore");
        log("PASS project version picker and undo restore");
    }
}


internal sealed partial class CameraMonitor
{
    // Exercise the public shared-memory layout without requesting a camera.
    internal static void CheckFrameProtocol()
    {
        if (Bubble("circle", 16 / 9d, 1) != (240, 240, 120) ||
            Bubble("roundedSquare", .75, .5) != (120, 120, 21) ||
            Bubble("sourceAspect", 16 / 9d, 1) is not (288, 162, _) ||
            Bubble("sourceAspect", .75, 1) is not (216, 288, _))
            throw new Exception("Floating camera aperture");
        using var monitor = new CameraMonitor();
        using var writer = MemoryMappedFile.OpenExisting(monitor.Name, MemoryMappedFileRights.Write);
        using var view = writer.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Write);
        view.Write(0, 1);
        view.Write(4, 3); view.Write(8, 2); view.Write(12, (1920 << 16) | 1080);
        byte[] pixels = [
            211, 10, 19, 255, 59, 78, 245, 255, 29, 100, 100, 255,
            100, 72, 43, 255, 217, 24, 19, 255, 1, 78, 80, 255
        ];
        view.WriteArray(16, pixels, 0, pixels.Length);
        monitor.Next();
        if (monitor.bitmap != null) throw new InvalidDataException("Accepted camera frame while writer was updating it");
        view.Write(0, 2);
        monitor.Next();
        byte[] copy = new byte[pixels.Length];
        monitor.bitmap?.CopyPixels(copy, 12, 0);
        if (!copy.SequenceEqual(pixels)) throw new InvalidDataException("Incorrect camera preview pixels");
        if (monitor.InputWidth != 1920 || monitor.InputHeight != 1080) throw new Exception("Camera input size");
        monitor.Profile = new CameraProfile(1080, true);
        monitor.bitmap!.CopyPixels(copy, 12, 0);
        if (!copy.AsSpan(0,4).SequenceEqual(pixels.AsSpan(8,4))) throw new Exception("Camera preview mirror");
        monitor.Profile = new CameraProfile(1080, true, .4, .8);
        monitor.bitmap.CopyPixels(copy, 12, 0);
        if (copy[0] < 40 || copy[0] == 255 || copy[1] == 255) throw new Exception("Camera preview light");
        monitor.Profile = new CameraProfile();
        monitor.bitmap.CopyPixels(copy, 12, 0);
        if (!copy.SequenceEqual(pixels)) throw new InvalidDataException("Style changed camera input");
        view.Write(0, 3); view.Write(4, 10000); view.Write(0, 4);
        monitor.Next();
        if (monitor.bitmap?.PixelWidth != 3) throw new InvalidDataException("Invalid preview bounds accepted");
        view.Write(0, 5); view.Write(4, 2); view.Write(8, 3); view.Write(0, 6);
        monitor.Next();
        if (monitor.bitmap?.PixelHeight != 3 || monitor.bitmap.PixelWidth != 2)
            throw new InvalidDataException("Camera format change ignored");
    }
}
