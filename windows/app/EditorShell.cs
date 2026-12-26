using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    readonly ColumnDefinition leftColumn = new(), rightColumn = new();
    readonly RowDefinition trackRow = new();
    readonly DockPanel sidePanel = new() { Background = DS.PanelSurface };
    readonly StackPanel attachedTracks = new(), attachedLabels = new(), lowerTracks = new(), lowerLabels = new();
    bool? sidebarOpen;
    bool overview = true;
    double? timelineHeight, mediaWidth, inspectorWidth;
    Border? mediaResize;
    void RememberPanes()
    {
        if (interactive) SettingsStore.SaveWorkspace(mediaWidth, inspectorWidth, timelineHeight, sidebarOpen);
    }
    void ResetPanes()
    {
        mediaWidth = inspectorWidth = timelineHeight = null;
        sidebarOpen = null;
        ArrangeWorkspace(); RememberPanes(); ResetTracks();
    }

    void ResizeSidebar(bool media)
    {
        var grip = new Border
        {
            Width = 6, Background = Brushes.Transparent,
            HorizontalAlignment = media ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Cursor = System.Windows.Input.Cursors.SizeWE,
            ToolTip = Text("拖动调整面板，双击恢复", "Drag to resize. Double-click to reset.")
        };
        if (media) mediaResize = grip;
        double start = 0, initial = 0;
        grip.MouseEnter += (_, _) => grip.Background = DS.Hairline;
        grip.MouseLeave += (_, _) => { if (!grip.IsMouseCaptured) grip.Background = Brushes.Transparent; };
        grip.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount >= 2)
            {
                if (media) mediaWidth = null; else inspectorWidth = null;
                RememberPanes();
                ArrangeWorkspace();
                return;
            }
            initial = media ? leftColumn.ActualWidth : rightColumn.ActualWidth;
            start = e.GetPosition(workspaceRoot).X;
            grip.CaptureMouse(); grip.Background = DS.Highlight;
        };
        grip.MouseMove += (_, e) =>
        {
            if (!grip.IsMouseCaptured) return;
            double delta = e.GetPosition(workspaceRoot).X - start;
            if (media) mediaWidth = Math.Clamp(initial + delta, 215, 520);
            else inspectorWidth = Math.Clamp(initial - delta, 260, 470);
            ArrangeWorkspace();
        };
        grip.MouseLeftButtonUp += (_, e) => { grip.ReleaseMouseCapture(); e.Handled = true; };
        grip.LostMouseCapture += (_, _) => { grip.Background = Brushes.Transparent; RememberPanes(); };
        Grid.SetRow(grip, 1); Grid.SetColumn(grip, media ? 0 : 2); workspaceRoot.Children.Add(grip);
    }

    void ToggleSidebar()
    {
        sidebarOpen = leftColumn.ActualWidth < 50;
        RememberPanes();
        ArrangeWorkspace(); RenderSidePanel();
    }

    FrameworkElement ProjectButtons()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(FolderMenuButton());
        var toggle = Tool("layout", Text("素材、字幕与 AI", "Media, captions and AI"), _ => ToggleSidebar());
        toggle.ToolTip += " · Ctrl+Alt+L";
        row.Children.Add(toggle);
        return row;
    }

    void MountWorkspace(FrameworkElement title)
    {
        foreach (var host in new FrameworkElement[] { stageHost, inspectorHost, sidePanel, filmHost })
            if (host.Parent is Border b) b.Child = null;
        workspaceRoot.ColumnDefinitions.Clear(); workspaceRoot.RowDefinitions.Clear();
        workspaceRoot.Background = DS.PanelSurface;
        workspaceRoot.SizeChanged -= OnWorkspaceResize;
        workspaceRoot.SizeChanged += OnWorkspaceResize;
        workspaceRoot.ColumnDefinitions.Add(leftColumn);
        workspaceRoot.ColumnDefinitions.Add(new());
        workspaceRoot.ColumnDefinitions.Add(rightColumn);
        workspaceRoot.RowDefinitions.Add(new() { Height = new GridLength(46) });
        workspaceRoot.RowDefinitions.Add(new() { MinHeight = 200 });
        workspaceRoot.RowDefinitions.Add(new() { Height = new GridLength(5) });
        workspaceRoot.RowDefinitions.Add(trackRow);
        void Add(FrameworkElement content, int row, int col, int span, Thickness edges)
        {
            var border = new Border { BorderThickness = edges, BorderBrush = DS.Hairline, Child = content, ClipToBounds = true };
            Grid.SetColumn(border, col); Grid.SetRow(border, row); Grid.SetColumnSpan(border, span);
            workspaceRoot.Children.Add(border);
        }
        Add(title, 0, 0, 3, new Thickness(0, 0, 0, 1));
        Add(sidePanel, 1, 0, 1, new Thickness(0, 0, 1, 0));
        Add(stageHost, 1, 1, 1, new Thickness());
        Add(inspectorHost, 1, 2, 1, new Thickness(1, 0, 0, 0));
        ResizeSidebar(true); ResizeSidebar(false);
        var divider = new GridSplitter
        {
            Background = DS.Hairline, ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            VerticalAlignment = VerticalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = System.Windows.Input.Cursors.SizeNS, ShowsPreview = true, Height = 4
        };
        divider.DragCompleted += (_, _) => { timelineHeight = trackRow.ActualHeight; ArrangeWorkspace(); RememberPanes(); };
        divider.MouseDoubleClick += (_, _) => { timelineHeight = null; ArrangeWorkspace(); RememberPanes(); };
        Grid.SetColumnSpan(divider, 3); Grid.SetRow(divider, 2);
        workspaceRoot.Children.Add(divider);
        Add(filmHost, 3, 0, 3, new Thickness());
        ArrangeWorkspace();
        RenderSidePanel();
    }

    void OnWorkspaceResize(object sender, SizeChangedEventArgs e) => ArrangeWorkspace();

    // Match EditorWorkspaceLayout in window-local device-independent
    // units. A screen's physical resolution must never become a zoom value.
    Size usableDisplay;
    double compression;
    bool UpdateScreenBudget()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;
        var screen = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var available = new Size(screen.Width / dpi.DpiScaleX, screen.Height / dpi.DpiScaleY);
        if (available == usableDisplay) return false;
        usableDisplay = available;
        return true;
    }

    static double Compression(double width, double height, Size monitor)
    {
        double window = Math.Max((1440 - width) / 360, (820 - height) / 220);
        double screen = monitor.Width <= 0 || monitor.Height <= 0 ? 0 :
            Math.Max((2048 - monitor.Width) / 640, (1200 - monitor.Height) / 260);
        return Math.Round(Math.Clamp(Math.Max(window, screen), 0, 1), 2, MidpointRounding.AwayFromZero);
    }

    void ArrangeWorkspace()
    {
        double width = workspaceRoot.ActualWidth > 0 ? workspaceRoot.ActualWidth : ActualWidth > 0 ? ActualWidth : Width;
        double height = workspaceRoot.ActualHeight > 0 ? workspaceRoot.ActualHeight : ActualHeight > 0 ? ActualHeight : Height;
        if (!double.IsFinite(width) || !double.IsFinite(height)) return;
        if (IsVisible && usableDisplay.Width <= 0) UpdateScreenBudget();
        compression = Compression(width, height, usableDisplay);
        compactTimeline = compression > 0 && width < 1320;
        bool symbols = compression > 0 && width < 1120;
        if (symbols != timelineIconsOnly)
        {
            timelineIconsOnly = symbols;
            if (timelineZoomSlider != null) EditTools();
        }
        bool displaySide = sidebarOpen ?? width >= 1150;
        double minStage = Math.Clamp(width * .36, 318, 620);
        double right = Math.Clamp(inspectorWidth ?? Math.Clamp(width * .174, 266, 336), 260,
            Math.Max(260, Math.Min(470, width - minStage - (displaySide ? 215 : 0))));
        double left = Math.Clamp(mediaWidth ?? Math.Min(width * .215, 368), 215, Math.Max(215, Math.Min(520, width - right - minStage)));
        leftColumn.Width = new GridLength(displaySide ? left : 0);
        sidePanel.Visibility = displaySide ? Visibility.Visible : Visibility.Collapsed;
        if (mediaResize != null) mediaResize.Visibility = sidePanel.Visibility;
        rightColumn.Width = new GridLength(right);
        ArrangeTrackHeight(height);
        if (timelineZoomSlider != null) timelineZoomSlider.Width = compactTimeline ? 64 : 96;
        if (displaySide && sidePanel.Children.Count == 0) RenderSidePanel();
    }

    void ArrangeTrackHeight(double height)
    {
        if (!double.IsFinite(height)) return;
        trackRow.MinHeight = 150;
        trackRow.MaxHeight = Math.Max(165, height - 316);
        // Respect a user-sized pane. Only the automatic height uses the
        // compact screen budget, reserving room for the main clip row.
        double surrounding = 28 - 10 * compression;
        double budget = Math.Max(170, height - (320 - 60 * compression) - surrounding);
        double compact = Math.Max(170, Math.Min(budget, height * .44));
        double maxAuto = budget + (compact - budget) * compression;
        static double Rows(StackPanel section) => section.Children.OfType<FrameworkElement>()
            .Sum(row => double.IsFinite(row.Height) ? row.Height : 33);
        double fitPrimary = 144 + Rows(attachedTracks);
        double below = Rows(lowerTracks) + Rows(effectLanes);
        double preferred = Math.Min(maxAuto, Math.Ceiling(Math.Max(300 - 72 * compression, Math.Max(fitPrimary, Math.Min(fitPrimary + below, height * .34)))));
        trackRow.Height = new GridLength(Math.Clamp(timelineHeight ?? preferred, 150, trackRow.MaxHeight));
    }

    FrameworkElement LaneLabel(string icon, string label, double height, string? key = null, int count = 0)
    {
        var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        var glyph = views.Icon(icon, 12, DS.SecondaryText);
        DockPanel.SetDock(glyph, Dock.Left); row.Children.Add(glyph);
        var cell = new Border { Height = height, Margin = new Thickness(4, 0, 0, 0), Child = row, Background = Brushes.Transparent,
            ToolTip = count > 0 ? $"{label} · {count}" : label, ClipToBounds = true };
        if (compactLabels) { row.LastChildFill = false; return cell; }
        var name = DS.Text(label, 12, DS.SecondaryText, key == null ? FontWeights.Medium : FontWeights.Normal);
        name.VerticalAlignment = VerticalAlignment.Center;
        name.TextTrimming = TextTrimming.CharacterEllipsis; name.Margin = new Thickness(5, 0, 0, 0);
        if (key != null)
        {
            var tail = new Grid { Width = 21, Height = 22 };
            var number = DS.Text(count > 99 ? "99+" : count > 0 ? count.ToString() : "", 10, DS.TertiaryText);
            number.HorizontalAlignment = HorizontalAlignment.Center; number.VerticalAlignment = VerticalAlignment.Center;
            var hide = SwiftViews.Hit(Text($"隐藏「{label}」轨道", $"Hide {label} track"), "timeline.hide." + key,
                views.Icon("eyeOff", 13, DS.SecondaryText), _ => HideTrack(key));
            hide.ToolTip = Text("只隐藏轨道，预览和导出仍然生效", "Hide the row only. Preview and export are unchanged.");
            tail.Children.Add(number); tail.Children.Add(hide);
            DockPanel.SetDock(tail, Dock.Right); row.Children.Add(tail);
            void Reveal()
            {
                bool over = cell.IsMouseOver || hide.IsKeyboardFocusWithin;
                hide.Opacity = over ? 1 : 0;
                number.Opacity = over ? 0 : 1;
                name.Foreground = over ? DS.PrimaryText : DS.SecondaryText;
            }
            cell.MouseEnter += (_, _) => Reveal(); cell.MouseLeave += (_, _) => Reveal();
            hide.IsKeyboardFocusWithinChanged += (_, _) => Reveal();
            Reveal();
        }
        row.Children.Add(name);
        return cell;
    }

    void ShowInspector(string tab, string? sub = null)
    {
        ClearSecondarySelection();
        overview = false; tabKey = tab;
        if (sub != null) frameKey = sub;
        RefreshClipSelectionVisuals(); Inspect(); DrawLanes();
    }
    void InspectorOverview(Clip c)
    {
        if (doc == null) return;
        tabStrip.Content = null;
        var s = c.Scene;
        var heading = DS.Text(Text("全片设置", "Project settings"), 20, DS.PrimaryText, FontWeights.SemiBold);
        heading.Margin = new Thickness(2, 8, 0, 2);
        inspector.Children.Add(heading);
        int number = doc.MaterialNumber(Index), total = doc.MaterialCount;
        var detail = DS.Text(doc.Clips.Count == 1 ? Text("当前为整段录制", "One recording") :
            Text($"当前为第 {number} 段，共 {total} 段", $"Clip {number} of {total}"), 11.5, DS.TertiaryText);
        detail.Margin = new Thickness(2, 0, 2, 8);
        inspector.Children.Add(detail);
        if (doc.Clips.Count > 1)
        {
            var segment = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 1, 0, 6) };
            header.Children.Add(DS.Text(Text($"第 {number} 段", $"Clip {number}"), 12.5, DS.PrimaryText, FontWeights.SemiBold));
            var interval = DS.Text($"{Timecode(doc.Begin(Index))} – {Timecode(doc.Begin(Index) + c.Length)}", 11, DS.SecondaryText);
            header.Children.Add(new Viewbox { Child = interval, HorizontalAlignment = HorizontalAlignment.Right,
                StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(5, 0, 0, 0) });
            segment.Children.Add(header);
            segment.ToolTip = doc.Source(c)?.Name ?? doc.DisplayTitle;
            segment.Children.Add(DS.Text(Text("所选片段的设置可单独修改。", "Edit this clip independently."), 11, DS.Highlight));
            inspector.Children.Add(DS.Section(null, [segment, SourceSummary(c)]));
        }
        else inspector.Children.Add(DS.Section(null, [SourceSummary(c)]));
        void Row(string icon, string label, string value, string tab, string? sub = null, bool enabled = true)
        {
            var row = new DockPanel { Height = 30, Margin = new Thickness(3, 0, 3, 0) };
            var arrow = views.Icon("chevron", 10, DS.TertiaryText);
            DockPanel.SetDock(arrow, Dock.Right); row.Children.Add(arrow);
            var glyph = views.Icon(icon, 14, DS.SecondaryText); glyph.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(glyph);
            row.Children.Add(DS.Text(label, 13, DS.PrimaryText, FontWeights.Medium));
            var val = DS.Text(value, 11.5, DS.TertiaryText);
            val.TextAlignment = TextAlignment.Right; val.TextTrimming = TextTrimming.CharacterEllipsis;
            val.Margin = new Thickness(5, 0, 7, 0); row.Children.Add(val);
            var b = SwiftViews.Hit(label, "editor.workspace.tool." + (sub ?? tab), row, _ => ShowInspector(tab, sub));
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.IsEnabled = enabled;
            inspector.Children.Add(b);
        }
        void Rule() => inspector.Children.Add(new Border { Background = DS.Hairline, Height = 1, Margin = new Thickness(3, 4, 3, 4) });
        Row("layers", Text("背景", "Background"), doc.VideoBackground(s.BackgroundImage) != null ? Text("视频", "Video") : s.BackgroundImage != null ? Text("图片", "Image") :
            s.Material != null ? Text("纹理与动效", "Texture / motion") : s.Background, "画面", "背景");
        Row("layout", Text("布局", "Layout"), Text($"边距 {s.Padding * 100:0.#}% · 圆角 {s.Radius * 100:0.#}%", $"Inset {s.Padding * 100:0.#}% · Radius {s.Radius * 100:0.#}%"), "画面", "布局");
        Row("sliders", Text("调色", "Color"), GradeName(s.Grade), "画面", "调色");
        Row("window", Text("样机", "Mockup"), s.MockupStyle switch
        {
            "windows" => "Windows", "window" => Text("简洁窗框", "Window"), "windowDark" => Text("深色窗框", "Dark window"),
            "browser" => Text("浏览器", "Browser"), "browserDark" => Text("深色浏览器", "Dark browser"),
            "phone" => Text("手机", "Phone"), "tablet" => Text("平板", "Tablet"),
            _ => s.Frame || s.MockupStyle == "dark" ? Text("深色样机", "Dark") : Text("无", "None")
        }, "画面", "样机");
        Rule();
        bool pointer = File.Exists(doc.Track(c, "pointer.csv")), camera = c.PrimaryCamera || File.Exists(doc.Track(c, "camera.mp4"));
        bool audio = File.Exists(doc.Track(c, "system.wav")) || File.Exists(doc.Track(c, "mic.wav"));
        string missing = Text("没有素材", "No media");
        Row("cursor", Text("光标", "Cursor"), pointer ? $"{CursorLabel(s.Cursor)} · {s.CursorScale:0.##}×" : missing, "光标", enabled: pointer);
        Row("camera", Text("摄像头", "Camera"), c.PrimaryCamera ? Text("主画面", "Main video") : camera ? s.CameraHidden ? Text("已隐藏", "Hidden") : $"{s.CameraSize * 100:0}%" : missing, "摄像头", enabled: camera);
        double clipStart = doc.Begin(Index);
        var tracks = doc.Layers.Where(l => l.Start < clipStart + c.Length && l.End > clipStart && !l.Frozen && !l.Muted &&
            l.Volume > 0 && l.Kind is "video" or "audio" or "html" && (doc.AssetById(l.AssetId)?.HasAudio == true || doc.LinkedSound(l))).ToList();
        bool mic = File.Exists(doc.Track(c, "mic.wav")) && !s.MicMuted && s.MicVolume > .001;
        bool system = File.Exists(doc.Track(c, "system.wav")) && !s.SystemMuted && s.SystemVolume > .001;
        string summary = system ? Text($"原声 {s.SystemVolume:P0}", $"System {s.SystemVolume:P0}") :
            mic ? Text($"麦克风 {s.MicVolume:P0}", $"Mic {s.MicVolume:P0}") : audio ? Text("原声静音", "Source muted") : missing;
        if (tracks.Count > 0)
        {
            string layerAudio = tracks.Count == 1 && tracks[0].AudioRole == "voice" ? Text("旁白", "Voice") : Text($"{tracks.Count} 条音轨", $"{tracks.Count} tracks");
            summary = system || mic ? summary + " + " + layerAudio : audio ? summary + " · " + layerAudio : layerAudio;
        }
        Row("speaker", Text("声音", "Audio"), summary, "声音", enabled: audio || tracks.Count > 0);
        Rule();
        var opening = doc.OpeningStyle();
        Row("opening", Text("开场", "Opening"), opening.Enabled ? $"{opening.Duration:0.##} s" : Text("未启用", "Off"), "开场");
        int count = doc.Effects.Count(e => e.Kind == EffectKind.Motion && e.Group == c.Group && e.Start < c.End && e.End > c.Start);
        Row("target", Text("运镜", "Motion"), count > 0 ? Text($"{count} 段", $"{count} clips") :
            s.AutoZoom ? Text("自动 · 滚轮放大", "Auto · Scroll to zoom") : Text("滚轮放大", "Scroll to zoom"), "运镜");
    }

    internal static string Timecode(double t)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, t));
        var hours = (long)span.TotalHours;
        return (hours > 0 ? $"{hours}:" : "") + span.ToString(@"mm\:ss\.ff");
    }

    static string RulerTime(double t, bool tenths)
    {
        var label = Timecode(t);
        if (t < 600) label = label[1..];
        return tenths ? label[..^1] : label[..^3];
    }

    void GoBack()
    {
        ClearSecondarySelection(); overview = true; RefreshClipSelectionVisuals(); Inspect(); DrawLanes();
    }
    void InspectorBackButton()
    {
        var back = DS.PillButton(Text("全片设置", "Project settings"), GoBack, "chevronLeft", id: "inspector.back");
        back.HorizontalAlignment = HorizontalAlignment.Left; back.Margin = new Thickness(0, 4, 0, 8);
        if (doc?.MaterialCount > 1 && ActiveLayer == null && ActiveCue == null && tabKey != "开场")
        {
            var bar = new DockPanel { LastChildFill = false };
            var apply = DS.PillButton(Text("应用到全片", "Apply to all"), ApplyPane, id: "inspector.applyAll");
            apply.Margin = new Thickness(0, 4, 0, 8);
            apply.ToolTip = Text("复制此页设置到每个主片段，保留独立效果轨。", "Copy this pane to all clips. Keep independent effects.");
            DockPanel.SetDock(apply, Dock.Right);
            bar.Children.Add(apply); bar.Children.Add(back);
            inspector.Children.Add(bar);
        }
        else inspector.Children.Add(back);
    }

    void ApplyPane()
    {
        if (doc == null || Index < 0 || operation != null) return;
        var s = ActiveEffect?.Scene ?? doc.Clips[Index].Scene;
        string pane = tabKey == "画面" ? frameKey : tabKey;
        Scene CopyTo(Scene target) => pane switch
        {
            "背景" => target with { Background = s.Background, BackgroundImage = s.BackgroundImage, BackgroundBlur = s.BackgroundBlur,
                Material = s.Material, MaterialScale = s.MaterialScale, MaterialOpacity = s.MaterialOpacity },
            "布局" => target with { ScreenHidden = s.ScreenHidden, Radius = s.Radius, Padding = s.Padding, Crop = s.Crop, CropLeft = s.CropLeft, CropTop = s.CropTop,
                CropRight = s.CropRight, CropBottom = s.CropBottom, Shadow = s.Shadow, ShadowStrength = s.ShadowStrength,
                BorderColor = s.BorderColor, BorderWidth = s.BorderWidth, BorderOpacity = s.BorderOpacity, ContentX = s.ContentX, ContentY = s.ContentY, ContentScale = s.ContentScale,
                Sticker = s.Sticker, StickerSize = s.StickerSize, StickerX = s.StickerX, StickerY = s.StickerY },
            "调色" => target with { Grade = s.Grade },
            "样机" => target with { Frame = s.Frame, FrameScale = s.FrameScale, FrameTitle = s.FrameTitle,
                BrowserAddress = s.BrowserAddress, FrameDetail = s.FrameDetail, MockupStyle = s.MockupStyle },
            "运镜" => new EffectSpan { Kind = EffectKind.Motion, Scene = s }.Apply(target) with
                { Intro = target.Intro, OpeningPreset = target.OpeningPreset, OpeningDuration = target.OpeningDuration },
            "光标" => new EffectSpan { Kind = EffectKind.Pointer, Scene = s }.Apply(target),
            "摄像头" => new EffectSpan { Kind = EffectKind.Camera, Scene = s }.Apply(target) with { CameraLead = target.CameraLead },
            "声音" => target with { SystemMuted = s.SystemMuted, SystemVolume = s.SystemVolume, MicMuted = s.MicMuted, MicVolume = s.MicVolume },
            _ => target
        };
        Change(() =>
        {
            for (int i = 0; i < doc.Clips.Count; i++)
            {
                var clip = doc.Clips[i];
                if (clip.IsGap) continue;
                doc.Clips[i] = clip with { Scene = CopyTo(clip.Scene) };
            }
        }, retime: false);
        ShowToast(Text($"已将{pane}设置应用到 {doc.MaterialCount} 段，保留独立效果", $"Applied {SwiftViews.Local(pane)} to {doc.MaterialCount} clips. Separate effects kept."));
    }
    static readonly Lazy<FontFamily?> KeyFont = new(() => Fonts.SystemFontFamilies
        .FirstOrDefault(f => f.Source.Equals("Consolas", StringComparison.OrdinalIgnoreCase)));
    internal static StackPanel ShortcutList(string query = "")
    {
        var panel = new StackPanel();
        Grid.SetIsSharedSizeScope(panel, true);
        static string Fold(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)))
            .Replace('＋', '+').Replace('−', '-').Replace("⌘", "Ctrl+").Replace("⇧", "Shift+").Replace("⌥", "Alt+")
            .Replace("Control+", "Ctrl+", StringComparison.OrdinalIgnoreCase)
            .Replace("Cmd+", "Ctrl+", StringComparison.OrdinalIgnoreCase)
            .Replace("Alt+Ctrl+", "Ctrl+Alt+", StringComparison.OrdinalIgnoreCase)
            .Replace("Shift+Ctrl+", "Ctrl+Shift+", StringComparison.OrdinalIgnoreCase);
        query = Fold(query);
        void Group(string title)
        {
            if (query.Length > 0) return;
            var heading = DS.Text(title, 13, DS.PrimaryText, FontWeights.SemiBold);
            heading.Margin = new Thickness(0, panel.Children.Count == 0 ? 4 : 16, 0, 6);
            panel.Children.Add(heading);
        }
        void Row(string keys, string zh, string en)
        {
            if (query.Length > 0)
            {
                var options = Fold(zh + "|" + en + "|" + keys);
                int match = options.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (match < 0) return;
                // A complete Ctrl+S does not match Ctrl+Shift+... while
                // partial searches like "Shift" or "Ctrl+" still work.
                if (query.Contains('+') && query[^1] != '+' && match + query.Length < options.Length &&
                    char.IsAsciiLetterOrDigit(options[match + query.Length])) return;
            }
            var row = new Grid { MinHeight = 32, Margin = new Thickness(0, 1, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 96, MaxWidth = 214, SharedSizeGroup = "Gesture" });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var glyph = DS.Text(keys, 11, DS.PrimaryText, FontWeights.Medium);
            glyph.TextWrapping = TextWrapping.Wrap;
            // Use the bundled face for CJK and symbols. Minimal Windows
            // installations may not have any of the optional system faces.
            glyph.FontFamily = keys.All(c => c < 128) && KeyFont.Value is { } mono ? mono : App.InterfaceFont;
            var key = new Border { Background = DS.PanelRaised, BorderBrush = DS.Hairline, BorderThickness = new Thickness(1, 1, 1, 1.5),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 10, 0),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Child = glyph };
            var name = DS.Text(Text(zh, en), 12.5, DS.PrimaryText);
            Grid.SetColumn(name, 1);
            name.VerticalAlignment = VerticalAlignment.Center;
            name.TextWrapping = TextWrapping.Wrap;
            row.Children.Add(key); row.Children.Add(name); panel.Children.Add(row);
        }
        Group(Text("播放与浏览", "Playback and navigation"));
        Row("Space", "空格播放或暂停", "Play or pause");
        Row("← / →   ·   Shift + ← / →", "前后 1 帧或 5 帧", "Step 1 or 5 frames");
        Row(Text("拖动进度条", "Drag progress bar"), "快速定位播放头", "Seek to a position");
        Row("Ctrl + P", "搜索命令、标记和字幕，或跳至时间", "Find commands, markers, captions or jump to time");
        Row("Ctrl + Shift + F", "显示或隐藏预览统计", "Show or hide preview stats");
        Row("F11  ·  Esc", "进入、退出全屏预览", "Full-screen preview, exit");
        Row("Ctrl + L", "循环播放选区或当前片段", "Loop range or current clip");
        Row(Text("Ctrl + 滚轮或双指捏合", "Ctrl + wheel or pinch"), "缩放时间线并保持指针位置", "Zoom at the pointer");
        Row(Text("中键拖动 · Shift + 滚轮", "Middle drag · Shift + wheel"), "横向移动时间线，可越过片尾", "Pan the timeline, including past the end");
        Row(Text("双击空白", "Double-click empty space"), "片尾外延长时间线，片段之间合拢空白", "Extend past the end or close an existing gap");
        Row(Text("拖动主轨 · Alt + ← / →", "Drag clip · Alt + ← / →"), "自由摆放片段或微调一帧，右键可输入时间", "Place a clip or nudge one frame. Right-click to type a time.");
        Row(Text("Ctrl + 拖主轨右边缘", "Ctrl + drag right edge"), "自由变速，保留原素材范围", "Change speed without trimming the source");
        Row(Text("画面上滚轮 · Z", "Canvas wheel · Z"), "直接添加缩放，拖动画面调整焦点，滚回原大移除本段", "Zoom at the pointer or center. Drag to reframe. Scroll back to 1× to remove.");
        Row("M  ·  [ / ]", "添加、跳转标记", "Add or navigate markers");
        Row("Ctrl + ＋ / − / 0", "时间线缩放、适应", "Timeline zoom and fit");
        Row("Shift + Z", "切换逐帧刻度与全片视图", "Toggle frame detail and full timeline");
        Group(Text("项目与导出", "Projects and export"));
        Row("Ctrl + O", "打开项目", "Open project");
        Row("Ctrl + S", "保存项目", "Save project");
        Row("Ctrl + E", "导出成片", "Export video");
        Row("Ctrl + Shift + O", "搜索最近项目", "Search recent projects");
        Row("I / O", "标记导出入点、出点", "Set in and out points");
        Row("Alt + X", "导出选中主片段范围", "Export selected main clip range");
        Row("Ctrl + Alt + L", "显示或隐藏素材侧栏", "Toggle media sidebar");
        Row("Ctrl + Alt + I", "导入录屏项目", "Import recording project");
        Row("Ctrl + I", "导入素材", "Import media");
        Row("Ctrl + [", "返回全片设置", "Back to project settings");
        Row("Ctrl + Shift + E", "保存当前帧", "Save current frame");
        Row("Ctrl + Shift + C", "复制当前帧到剪贴板", "Copy current frame to clipboard");
        Group(Text("剪辑和轨道", "Editing and tracks"));
        Row("A · V / B", "选择、切割工具", "Select, blade tools");
        Row("Ctrl + " + Text("单击 / 框选", "click / drag"), "跨轨多选", "Select across tracks");
        Row("Shift + " + Text("单击", "click"), "连续选择主片段", "Select consecutive main clips");
        Row(Text("悬停剪切点", "Hover at cut"), "合并片段或还原缺口", "Join clips or restore a cut");
        Row("Ctrl + D", "复制一组到其末尾", "Duplicate group at its end");
        Row("K", "添加或移除画面关键帧", "Add or remove a layer keyframe");
        Row(Text("双击同步轨", "Double-click sync lane"), "添加摄像头或麦克风校准点", "Add camera or microphone sync point");
        Row("↑ / ↓  ·  Shift + ↑ / ↓", "校准点提前或延后 5 / 50 ms", "Nudge sync by 5 or 50 ms");
        Row("Enter  ·  Esc", "同步轨加点或试听，关闭同步轨", "Insert or audition a point, close sync lane");
        Row(Text("拖动效果轨空白处", "Drag empty effect lane"), "创建缩放或运动片段", "Create a zoom or motion clip");
        Row("S   ·   F", "分割、定格", "Split, freeze");
        Row("Q / W", "修剪左侧或右侧，主轨自动合拢", "Trim left or right, ripple on main");
        Row("Alt + " + Text("单击", "click"), "在指针处分割主片段", "Split main clip at pointer");
        Row(Text("扫视", "Skim") + " · S / Q / W", "悬停预览并在指针处剪辑", "Preview and edit at the pointer");
        Row("Ctrl + " + Text("拖动中按住", "hold during drag"), "暂时关闭时间线吸附", "Temporarily disable snapping");
        Row("Esc", "取消时间线拖动", "Cancel a timeline drag");
        Row("Shift + " + Text("拖动标尺", "drag ruler"), "选择时间范围", "Select a time range");
        Row("D / Delete", "删除选中内容并合拢主轨", "Delete selection and close the gap");
        Row("Ctrl + C", "复制片段或效果", "Copy clip or effect");
        Row("Ctrl + V", "粘贴片段或图片，扫视时粘贴到指针处", "Paste clip or image at the skim position or playhead");
        Row("Ctrl + Shift + V", "仅粘贴属性", "Paste properties only");
        Row("Ctrl + Z", "撤销", "Undo");
        Row("Ctrl + Y / Ctrl + Shift + Z", "重做", "Redo");
        Group(Text("通用与录制", "General and recording"));
        Row("Ctrl + ,", "设置", "Settings");
        Row(Text("双击分栏柄", "Double-click divider"), "恢复面板默认尺寸", "Reset pane size");
        Row("Ctrl + K", "剪辑助手", "Editing assistant");
        Row("Ctrl + Alt + M", "添加录制标记", "Add recording marker");
        Row("Ctrl + Alt + P", "暂停或继续录制", "Pause or resume recording");
        Row("Ctrl + Alt + S", "停止录制", "Stop recording");
        Row("F1", "分步引导", "Guided tour");
        Row("Ctrl + /", "快捷键速查", "Shortcuts");
        if (panel.Children.Count == 0) panel.Children.Add(DS.Text(Text("没有匹配的快捷键", "No shortcuts found"), 13, DS.SecondaryText));
        return panel;
    }
    Window ShortcutWindow()
    {
        var panel = ShortcutList();
        panel.Measure(new Size(530, double.PositiveInfinity));
        double column = panel.Children.OfType<Grid>().Select(r => r.Children[0].DesiredSize.Width).DefaultIfEmpty(96).Max();
        var page = new DockPanel { Margin = new Thickness(18, 12, 12, 12) };
        var hint = Text("搜索操作或按键", "Search actions or keys");
        var title = DS.Text(hint, 12, DS.SecondaryText);
        title.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(title, Dock.Top); page.Children.Add(title);
        var search = SettingsWindow.Field(hint, "shortcuts.search");
        search.Margin = new Thickness(0, 0, 6, 8);
        DockPanel.SetDock(search, Dock.Top); page.Children.Add(search);
        var list = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 8, 0) };
        page.Children.Add(list);
        var win = Dialog(this, Text("快捷键速查", "Shortcuts"), page,
            Math.Min(344 + Math.Clamp(column, 96, 214), Math.Max(300, SystemParameters.WorkArea.Width - 24)));
        win.SizeToContent = SizeToContent.Manual;
        win.Height = Math.Min(526, Math.Max(220, SystemParameters.WorkArea.Height - 24));
        search.TextChanged += (_, _) => { list.Content = ShortcutList(search.Text); list.ScrollToTop(); };
        win.Loaded += (_, _) => search.Focus();
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) { win.Close(); e.Handled = true; }
            if (e.Key is System.Windows.Input.Key.PageDown or System.Windows.Input.Key.PageUp)
            {
                if (e.Key == System.Windows.Input.Key.PageUp) list.PageUp(); else list.PageDown();
                e.Handled = true;
            }
        };
        return win;
    }
    void Shortcuts() => ShortcutWindow().ShowDialog();
}
