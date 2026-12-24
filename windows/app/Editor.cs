using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor : Window
{
    Project? doc;
    readonly StackPanel inspector = new() { Margin = new Thickness(14, 4, 14, 18), Background = Brushes.Transparent };
    readonly Grid stage = new();
    readonly Image still = new() { Stretch = Stretch.Uniform, Margin = new Thickness(24, 18, 24, 4) };
    readonly Slider seek = new() { Minimum = 0 };
    readonly Canvas primaryTrack = new() { Height = 54, ClipToBounds = false, Background = Brushes.Transparent };
    TextBlock time = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly EditHistory undo = new();
    byte[]? pendingUndo;
    Scene? copied; bool syncing, playing, wave, recording, createdEffectInGesture;
    int selectedClipIndex = -1;
    CancellationTokenSource? stillTask, operation, thumbs;
    CancellationTokenSource? playback;
    readonly List<MediaPlayer> soundPlayers = [];
    readonly List<(Border Card, Image Thumb, TextBlock Badge, Border LeftGrip, Border RightGrip, TranslateTransform Shift, ScaleTransform Scale)> clipViews = [];
    long lastScrubMs, lastFastPreviewMs;
    WriteableBitmap? previewBitmap;
    SkiaSharp.SKBitmap? previewScratch;
    CancellationTokenSource? saveCts;
    readonly object saveGate = new();
    bool dirty;
    string? saveError;
    TextBlock? saveState;
    void SaveStatus()
    {
        if (saveState == null) return;
        saveState.Text = saveError != null ? Text("保存失败", "Save failed") : dirty ? Text("保存中…", "Saving…") : Text("已保存", "Saved");
        if (savedBadgeHost.Content is Button saveButton)
            System.Windows.Automation.AutomationProperties.SetItemStatus(saveButton, saveState.Text);
        saveState.ToolTip = saveError;
        saveState.Foreground = saveError != null ? DS.DestructiveInk : DS.SecondaryText;
    }
    static readonly JsonSerializerOptions FastUndoJson = new();
    static string Root => SettingsStore.ProjectsFolder;
    static BitmapImage Bitmap(byte[] bytes) { using var ms = new MemoryStream(bytes); var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = ms; image.EndInit(); image.Freeze(); return image; }

    void PresentBitmap(SkiaSharp.SKBitmap src)
    {
        if (previewSleeping || src.Width <= 0 || src.Height <= 0 || src.GetPixels() == IntPtr.Zero || src.ByteCount <= 0) return;
        if (previewBitmap == null || previewBitmap.PixelWidth != src.Width || previewBitmap.PixelHeight != src.Height)
        {
            PrepareCanvasTransition(src.Width, src.Height);
            previewBitmap = new WriteableBitmap(src.Width, src.Height, 96, 96, PixelFormats.Bgra32, null);
        }
        previewBitmap.WritePixels(new Int32Rect(0, 0, src.Width, src.Height), src.GetPixels(), src.ByteCount, src.RowBytes);
        if (!ReferenceEquals(still.Source, previewBitmap)) still.Source = previewBitmap;
        if (inspectorPreview != null && !ReferenceEquals(inspectorPreview.Source, previewBitmap)) inspectorPreview.Source = previewBitmap;
        PreviewPictureReady();
        RefreshLayerOutline();
    }

    void ScheduleSave(bool deferSnapshot = false)
    {
        if (doc == null) return;
        revision = Guid.NewGuid().ToString("N");
        ReviewRevisionChanged();
        var project = doc;
        var snapshot = deferSnapshot ? null : project.Snapshot();
        saveCts?.Cancel();
        dirty = true; saveError = null; SaveStatus();
        var cts = saveCts = new CancellationTokenSource();
        var token = cts.Token;
        _ = SaveAfterDelay();
        async Task SaveAfterDelay()
        {
            try
            {
                await Task.Delay(250, token);
                if (token.IsCancellationRequested || doc != project) return;
                snapshot ??= project.Snapshot();
                bool journaled = await Task.Run(() =>
                {
                    lock (saveGate) return snapshot.SaveDocument(token, true);
                }, token);
                if (saveCts == cts)
                {
                    dirty = false; SaveStatus();
                    if (!journaled) ShowToast(Text("项目已保存，但未能保留上一版。", "Saved. Previous version unavailable."));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (saveCts == cts) { saveError = e.Message; SaveStatus(); ShowToast(Text("保存失败 · ", "Save failed · ") + e.Message); }
            }
            finally { if (saveCts == cts) saveCts = null; cts.Dispose(); }
        }
    }

    bool FlushSave(bool force = false)
    {
        saveCts?.Cancel();
        saveCts = null;
        if (doc == null || !force && !dirty && pendingUndo == null) return true;
        try
        {
            doc.CompleteEdit();
            lock (saveGate)
                if (!doc.SaveDocument(default, true))
                    ShowToast(Text("项目已保存，但未能保留上一版。", "Saved. Previous version unavailable."));
            dirty = false; saveError = null; SaveStatus();
            return true;
        }
        catch (Exception ex) { dirty = true; saveError = ex.Message; SaveStatus(); Error(ex); return false; }
    }

    readonly bool interactive;
    public Editor(string? file, bool interactive = false)
    {
        this.interactive = interactive;
        wave = interactive && SettingsStore.WaveformClips;
        if (interactive) (mediaWidth, inspectorWidth, timelineHeight, sidebarOpen) = SettingsStore.Workspace;
        Title = "FoxRec";
        Width = Math.Min(1260, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(800, SystemParameters.WorkArea.Height - 24);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Icon.png"));
        PrepareWorkspace();
        seek.ValueChanged += (_, _) =>
        {
            if (selectedLayer != null) RefreshPoseInspector();
            if (syncing || doc == null) return;
            PausePlayer();
            SelectAt(seek.Value);
            QueueStill(immediate: true);
        };
        KeyDown += Keys;
        PreviewMouseDown += (_, _) =>
        {
            if (sourcePreview is { IsMouseOver: false }) CloseSourcePreview();
        };
        Closing += (_, e) => { if (operation != null) { operation.Cancel(); e.Cancel = true; return; } if (recording) { e.Cancel = true; return; } stillTask?.Cancel(); thumbs?.Cancel(); PausePlayer(refreshUi: false); InvalidateMix(); if (!FlushSave()) { e.Cancel = true; return; } previewScratch?.Dispose(); previewScratch = null; };
        Closed += (_, _) => { ResetPictures(); Media.ClearCache(); RevokeReview(); bridge?.Dispose(); bridge = null; };
        PreparePresentation();
        Chrome(); Empty();
        Loaded += (_, _) =>
        {
            if (file == "--demo") OpenExample();
            else if (file != null && DogPackage.IsPackage(file)) ImportDogSC(file);
            else if (file != null && File.Exists(file))
            {
                if (Imports.IsProject(file)) Open(file);
                else CreateFromVideo(file);
            }
        };
    }

    int Index => doc == null || doc.Clips.Count == 0 ? -1 : Math.Clamp(selectedClipIndex < 0 ? 0 : selectedClipIndex, 0, doc.Clips.Count - 1);

    void Empty()
    {
        ClearRestingCover();
        ResetPreviewStats();
        inspector.Children.Clear();
        inspector.Children.Add(DS.InspectorHeader(Text("最近项目", "Recent projects"), null));
        var browse = DS.PillButton(Text("浏览与搜索", "Browse and search"), () => BrowseRecent(this), "folder", id: "recent.browse");
        browse.Margin = new Thickness(0, 0, 0, 8);
        inspector.Children.Add(browse);
        var list = new StackPanel();
        list.Loaded += async (_, _) =>
        {
            if (doc != null || !interactive) return;
            var root = Root;
            using var request = new CancellationTokenSource();
            void Stop(object sender, RoutedEventArgs e) => request.Cancel();
            list.Unloaded += Stop;
            try
            {
                var found = await Task.Run(() => RecentProjects.Local.Scan(root, request.Token), request.Token);
                if (doc != null || request.IsCancellationRequested || !list.IsLoaded) return;
                list.Children.Clear();
                foreach (var item in found.Take(12))
                {
                    string label = (item.Recoverable ? Text("恢复录制", "Recover") + " · " : "") + item.Title;
                    var b = DS.PillButton(label, () => OpenRecent(this, item), item.Recoverable ? "refresh" : item.Pinned ? "bookmark" : "film");
                    b.ToolTip = item.File;
                    b.Margin = new Thickness(0, 0, 0, 6);
                    list.Children.Add(b);
                }
                if (found.Count == 0) list.Children.Add(DS.InfoNote("folder", Text("暂无最近项目，点击「开始录制」或「打开项目」。", "Start recording or open a project.")));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (list.IsLoaded) list.Children.Add(DS.InfoNote("folder", ex.Message)); }
            finally { list.Unloaded -= Stop; }
        };
        inspector.Children.Add(list);
        if (stage.Children.Count == 2)
        {
            var welcome = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            welcome.Children.Add(new Image { Source = Icon, Width = 72, Height = 72, Margin = new Thickness(0, 0, 0, 14) });
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var startBtn = DS.PillButton(Text("开始录制", "Start recording"), Record, icon: "record", variant: "primary");
            var openBtn = DS.PillButton(Text("打开项目…", "Open project…"), Pick, icon: "folder");
            openBtn.Margin = new Thickness(8, 0, 0, 0);
            btnRow.Children.Add(startBtn); btnRow.Children.Add(openBtn);
            welcome.Children.Add(btnRow);
            if (ExamplePath() != null)
            {
                var sample = DS.PillButton(Text("打开示例副本", "Try a sample project"), OpenExample, "play", id: "editor.example");
                sample.Margin = new Thickness(0, 10, 0, 0); sample.HorizontalAlignment = HorizontalAlignment.Center;
                welcome.Children.Add(sample);
            }
            stage.Children.Add(welcome);
        }
        UpdateChromeState();
    }

    bool BrowseRecent(Window owner)
    {
        if (operation != null || recording || !FlushSave()) return false;
        PausePlayer();
        var browser = new RecentWindow(Root, RecentProjects.Local) { Owner = owner };
        browser.ShowDialog();
        return browser.Chosen is { } item && OpenRecent(owner, item);
    }

    bool OpenRecent(Window owner, RecentProject item)
    {
        if (operation != null || recording || !FlushSave()) return false;
        try
        {
            if (string.Equals(doc?.ProjectFile, item.File, StringComparison.OrdinalIgnoreCase))
            {
                Show(); Activate(); return true;
            }
            var loaded = item.Recoverable ? Project.RecoverRecording(item.Folder) : ReadOrRecover(owner, item.File);
            if (loaded == null) return false;
            Load(loaded);
            if (doc != loaded) return false;
            Show(); Activate(); return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, "FoxRec", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    void Pick() { var d = new OpenFileDialog { Filter = "FoxRec (*.foxrec;*.dogscwin)|*.foxrec;*.dogscwin" }; if (d.ShowDialog() == true) Open(d.FileName); }
    internal void Open(string path)
    {
        if (operation != null || !FlushSave()) return;
        try { if (ReadOrRecover(this, path) is { } loaded) Load(loaded); } catch (Exception e) { Error(e); }
    }

    void Load(Project p)
    {
        if (!FlushSave()) return;
        // Probe the next file before detaching the current editor. An unreadable
        // or truncated take should leave the open timeline and its history intact.
        double fps = PreviewTiming.EditRate(p.Media, Tools.Probe(p.Media).Fps);
        bool hasPointer = File.Exists(Path.Combine(p.Folder, "pointer.csv")) && File.ReadLines(Path.Combine(p.Folder, "pointer.csv")).Skip(1).Any();
        stillTask?.Cancel(); stillTask = null;
        thumbs?.Cancel(); thumbs = null;
        PausePlayer(refreshUi: false);
        InvalidateMix();
        Media.ClearCache(p.Folder);
        ClearRestingCover();
        still.Source = null;
        previewBitmap = null;
        undo.Clear(); redo.Clear(); pendingUndo = null;
        selectedEffect = null; copied = null; copiedEffect = null; createdEffectInGesture = false;
        FlushTracks();
        doc = p; selectedClipIndex = 0;
        EndCanvasTransition();
        syncTarget = null; syncSelection = null; syncLane = null;
        ResetPreviewStats();
        ReadTrackPresentation(p);
        blade = rangeTool = false; EditTools(); Gutter();
        tabKey = "画面"; frameKey = "背景"; overview = true; ResetSidePanel();
        pointerAvailable = hasPointer;
        sourceFps = fps;
        secondaryRates.Clear();
        while (stage.Children.Count > 2) stage.Children.RemoveAt(stage.Children.Count - 1);
        SetTime(0);
        Refresh(structural: true);
        Title = p.DisplayTitle + " · FoxRec";
        if (interactive) RecentProjects.Local.Remember(p.ProjectFile);
        if (interactive && !SettingsStore.TourSeen(false))
            Dispatcher.InvokeAsync(() => { if (IsVisible && doc == p && !playing && operation == null) GuideEditor(); },
                System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    void Error(Exception e)
    {
        // Headless verification must report the original stack to its caller
        // instead of blocking the runner on a modal dialog.
        if (!interactive) throw new InvalidOperationException("Editor workflow failed", e);
        ShowToast(e.Message);
        MessageBox.Show(this, e.Message, "FoxRec", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    internal void NotifyError(string message) => ShowToast(message);
    void SetTime(double t, bool select = false) { syncing = true; seek.Value = Math.Clamp(t, 0, seek.Maximum); syncing = false; if (select) SelectAt(t); Clock(); }
    void Clock() { time.Text = Timecode(seek.Value); PositionHead(); if (!playing) updateOverlayFocus?.Invoke(); }

    void SelectAt(double t)
    {
        if (doc == null) return;
        int i = doc.Map(t).Index;
        bool changed = selectedClipIndex != i;
        selectedClipIndex = i;
        if (changed && !playing)
        {
            if (ActiveEffect != null && ActiveEffect.Group != doc.Clips[i].Group) selectedEffect = null;
            RefreshClipSelectionVisuals(); Inspect(preserveScroll: true);
        }
        Clock();
    }

    IEnumerable<double> MarkerTimes() => doc?.MarkerTimes() ?? [];

    void RefreshClipSelectionVisuals()
    {
        for (int i = 0; i < clipViews.Count; i++)
        {
            var (card, _, _, lg, rg, _, _) = clipViews[i];
            bool sel = group.Count == 0 && i == Index && selectedEffect == null && selectedLayer == null && selectedCue == null;
            card.BorderBrush = sel ? DS.Highlight : DS.Hairline;
            card.BorderThickness = new Thickness(sel ? 2.0 : 0.9);
            lg.Opacity = rg.Opacity = sel ? 1.0 : 0.7;
            lg.Visibility = rg.Visibility = sel && card.Width >= 26 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    void RebuildPrimaryTrack()
    {
        HideJunction();
        primaryTrack.Children.Clear();
        clipViews.Clear();
        if (doc == null || doc.Clips.Count == 0) return;

        double trackW = TrackWidth();
        double totalLen = Math.Max(0.001, doc.Length);

        var dropLine = new Border
        {
            Width = 3, Height = 50, CornerRadius = new CornerRadius(1.5), Background = SwiftViews.ColorBrush("#E02F80ED"),
            Visibility = Visibility.Collapsed, IsHitTestVisible = false, Effect = DS.SoftShadow(6, 0, .25)
        };
        Canvas.SetTop(dropLine, 2);
        Panel.SetZIndex(dropLine, 120);

        double clipHead = 0;
        for (int idx = 0; idx < doc.Clips.Count; idx++)
        {
            int clipIdx = idx;
            var c = doc.Clips[idx];
            double leftX = clipHead / totalLen * trackW;
            clipHead += c.Length;
            double clipW = SegmentWidth(c.Length / totalLen * trackW);

            var img = new Image { Height = 46, Stretch = Stretch.Fill, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left };
            string badgeTxt = c.Frozen ? Text($"定格 {c.Length:0.0}s", $"Hold {c.Length:0.0}s") : c.Speed != 1 ? $"{c.Length:0.0}s · {c.Speed:0.##}×" : $"{c.Length:0.0}s";
            var badge = new TextBlock { Text = badgeTxt, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            var badgePill = new Border
            {
                Background = SwiftViews.ColorBrush("#B8141518"), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false, Child = badge
            };
            var leftGrip = new Border
            {
                Width = 5, Height = 20, CornerRadius = new CornerRadius(2.5),
                Background = SwiftViews.ColorBrush("#EEFFFFFF"), BorderBrush = DS.Accent, BorderThickness = new Thickness(0.7),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 0, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed
            };
            var rightGrip = new Border
            {
                Width = 5, Height = 20, CornerRadius = new CornerRadius(2.5),
                Background = SwiftViews.ColorBrush("#EEFFFFFF"), BorderBrush = DS.Accent, BorderThickness = new Thickness(0.7),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 3, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed
            };

            var grid = new Grid { ClipToBounds = true };
            grid.Children.Add(img);
            var segmentBadge = new Border
            {
                Background = SwiftViews.ColorBrush("#AD17181A"), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Child = DS.Text(Text($"第 {clipIdx + 1} 段", $"Clip {clipIdx + 1}"), 9.5, Brushes.White, FontWeights.SemiBold)
            };
            void FitLabels(double width)
            {
                badgePill.Visibility = width > 52 ? Visibility.Visible : Visibility.Hidden;
                segmentBadge.Visibility = width >= (c.Speed == 1 && !c.Frozen ? 111 : 155) ? Visibility.Visible : Visibility.Hidden;
                bool selected = group.Count == 0 && clipIdx == Index && selectedEffect == null && selectedLayer == null && selectedCue == null;
                leftGrip.Visibility = rightGrip.Visibility = selected && width >= 22 ? Visibility.Visible : Visibility.Collapsed;
            }
            FitLabels(clipW);
            grid.SizeChanged += (_, e) => FitLabels(e.NewSize.Width);
            grid.Children.Add(segmentBadge);
            grid.Children.Add(badgePill);
            grid.Children.Add(leftGrip);
            grid.Children.Add(rightGrip);

            var shift = new TranslateTransform();
            var scale = new ScaleTransform(1, 1);
            var tg = new TransformGroup();
            tg.Children.Add(scale);
            tg.Children.Add(shift);

            var inner = new Border { CornerRadius = new CornerRadius(6.5), ClipToBounds = true, Child = grid };
            var card = new Border
            {
                Width = clipW, Height = 48, CornerRadius = new CornerRadius(7.5),
                Background = SwiftViews.ColorBrush("#EEF0F3"), BorderBrush = DS.Hairline, BorderThickness = new Thickness(0.9),
                Cursor = Cursors.Hand, ToolTip = Text($"第 {clipIdx + 1} 段", $"Clip {clipIdx + 1}") +
                    $"  ·  {Timecode(c.Start)} – {Timecode(c.End)}   {c.Speed:0.##}×", Child = inner,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = tg
            };
            Canvas.SetLeft(card, leftX + 1);
            Canvas.SetTop(card, 3);

            // Direct manipulation: click to select & scrub, edge-drag to trim Start/End, middle-drag to reorder with lift + sibling parting!
            int dragMode = 0; // 0=none, 1=reorder, 2=trimLeft, 3=trimRight
            double startMouseX = 0, origStart = 0, origEnd = 0;
            bool dragged = false, lifted = false;
            int targetInsert = -1, lastTargetInsert = -1;
            bool OverSecondary(MouseEventArgs e)
            {
                var point = e.GetPosition(filmTracks);
                double y = e.GetPosition(primaryTrack).Y;
                return (y > primaryTrack.ActualHeight + 6 || y < -6) && point.Y >= 24 &&
                    point.Y < filmTracks.ActualHeight && point.X >= 0 && point.X <= filmTracks.ActualWidth;
            }

            card.MouseEnter += (_, _) =>
            {
                if (dragMode != 0 || isTimelineDragging) return;
                bool sel = clipIdx == Index && selectedEffect == null;
                if (!sel)
                {
                    card.BorderBrush = SwiftViews.ColorBrush("#9CA3AF");
                    leftGrip.Opacity = rightGrip.Opacity = 0.65;
                    leftGrip.Visibility = rightGrip.Visibility = card.ActualWidth >= 26 ? Visibility.Visible : Visibility.Collapsed;
                }
            };
            card.MouseLeave += (_, _) =>
            {
                if (dragMode != 0) return;
                RefreshClipSelectionVisuals();
            };

            card.MouseMove += (_, e) =>
            {
                if (doc == null || clipIdx >= doc.Clips.Count) return;
                if (dragMode == 0)
                {
                    double lx = e.GetPosition(card).X;
                    double edge = Math.Min(9, card.ActualWidth * 0.25);
                    card.Cursor = (lx <= edge || lx >= card.ActualWidth - edge) ? Cursors.SizeWE : Cursors.Hand;
                    return;
                }
                double curX = e.GetPosition(primaryTrack).X;
                double dx = curX - startMouseX;
                if (Math.Abs(dx) > 5 || dragMode == 1 && doc.Clips.Count > 1 && OverSecondary(e)) dragged = true;
                if (!dragged) return;
                double w = Math.Max(1, TrackWidth());
                var curClip = doc.Clips[clipIdx];

                if (dragMode is 2 or 3)
                {
                    if (!lifted)
                    {
                        lifted = true;
                        isTimelineDragging = true;
                        hoverGuide.Visibility = Visibility.Collapsed;
                        card.BorderBrush = DS.Highlight;
                        card.BorderThickness = new Thickness(2.0);
                        card.Effect = DS.SoftShadow(10, 3, 0.16);
                    }
                    double dtSrc = (dx / w) * totalLen * curClip.Speed;
                    double snapTol = totalLen * 8 / Math.Max(100, w);
                    bool snapped = false;
                    double snapPx = 0;

                    if (dragMode == 2)
                    {
                        double ns = Math.Clamp(origStart + dtSrc, 0, Math.Max(0, origEnd - 0.12));
                        if (ShouldSnap)
                        {
                            double outEdge = doc.Begin(clipIdx) + (ns - origStart) / curClip.Speed;
                            var targets = MarkerTimes().Append(seek.Value);
                            double best = targets.MinBy(t => Math.Abs(t - outEdge));
                            if (Math.Abs(best - outEdge) < snapTol)
                            {
                                ns = Math.Clamp(origStart + (best - doc.Begin(clipIdx)) * curClip.Speed, 0, Math.Max(0, origEnd - 0.12));
                                snapped = true; snapPx = best / totalLen * w;
                            }
                        }
                        if (snapped) ShowSnapGuide(snapPx); else HideSnapGuide();
                        doc.Clips[clipIdx] = curClip with { Start = ns };
                        double newW = SegmentWidth(doc.Clips[clipIdx].Length / totalLen * w);
                        double deltaW = clipW - newW;
                        double newLeft = leftX + 1 + deltaW;
                        Canvas.SetLeft(card, newLeft);
                        card.Width = newW;
                        badge.Text = curClip.Speed != 1 ? $"{doc.Clips[clipIdx].Length:0.0}s · {curClip.Speed:0.##}×" : $"{doc.Clips[clipIdx].Length:0.0}s";
                        double outT = doc.Begin(clipIdx);
                        SetTime(outT, false);
                        ShowDragHud(newLeft, 2, $"{Timecode(ns)} · {doc.Clips[clipIdx].Length:0.00}s");
                        RenderScrubPreview();
                    }
                    else
                    {
                        double ne = Math.Clamp(origEnd + dtSrc, Math.Min(doc.Limit(curClip), origStart + 0.12), doc.Limit(curClip));
                        if (ShouldSnap)
                        {
                            double outEdge = doc.Begin(clipIdx) + (ne - origStart) / curClip.Speed;
                            var targets = MarkerTimes().Append(seek.Value);
                            double best = targets.MinBy(t => Math.Abs(t - outEdge));
                            if (Math.Abs(best - outEdge) < snapTol)
                            {
                                ne = Math.Clamp(origStart + (best - doc.Begin(clipIdx)) * curClip.Speed, Math.Min(doc.Limit(curClip), origStart + 0.12), doc.Limit(curClip));
                                snapped = true; snapPx = best / totalLen * w;
                            }
                        }
                        if (snapped) ShowSnapGuide(snapPx); else HideSnapGuide();
                        doc.Clips[clipIdx] = curClip with { End = ne };
                        double newW = SegmentWidth(doc.Clips[clipIdx].Length / totalLen * w);
                        card.Width = newW;
                        badge.Text = curClip.Speed != 1 ? $"{doc.Clips[clipIdx].Length:0.0}s · {curClip.Speed:0.##}×" : $"{doc.Clips[clipIdx].Length:0.0}s";
                        double outT = Math.Max(0, doc.Begin(clipIdx) + doc.Clips[clipIdx].Length - 0.02);
                        SetTime(outT, false);
                        ShowDragHud(leftX + 1 + newW, 2, $"{Timecode(ne)} · {doc.Clips[clipIdx].Length:0.00}s");
                        RenderScrubPreview();
                    }
                }
                else if (dragMode == 1 && doc.Clips.Count > 1)
                {
                    // Auto-scroll timeline viewport when dragging near left/right edges while zoomed in
                    if (timelineScroll.ScrollableWidth > 0.5)
                    {
                        double vpX = e.GetPosition(timelineScroll).X;
                        if (vpX < 42)
                            timelineScroll.ScrollToHorizontalOffset(Math.Max(0, timelineScroll.HorizontalOffset - 18));
                        else if (vpX > timelineScroll.ActualWidth - 42)
                            timelineScroll.ScrollToHorizontalOffset(Math.Min(timelineScroll.ScrollableWidth, timelineScroll.HorizontalOffset + 18));
                        curX = e.GetPosition(primaryTrack).X;
                    }
                    double clampedMouseX = Math.Clamp(curX, 0, w);

                    if (!lifted)
                    {
                        lifted = true;
                        isTimelineDragging = true;
                        hoverGuide.Visibility = Visibility.Collapsed;
                        Panel.SetZIndex(card, 100);
                        card.Effect = DS.SoftShadow(18, 6, 0.28);
                        card.Opacity = 0.88;
                        card.BorderBrush = DS.Highlight;
                        card.BorderThickness = new Thickness(2.0);
                        // Compact long clips into a sleek floating preview card centered on cursor so target slots stay visible
                        double compactScaleX = clipW > 110 ? 110.0 / clipW : 1.035;
                        AnimateDouble(scale, ScaleTransform.ScaleXProperty, compactScaleX, 130);
                        AnimateDouble(scale, ScaleTransform.ScaleYProperty, 1.04, 130);
                        AnimateDouble(shift, TranslateTransform.YProperty, -4.0, 130);
                    }

                    // Keep the dragged preview card centered directly under the mouse cursor
                    shift.BeginAnimation(TranslateTransform.XProperty, null);
                    shift.X = clampedMouseX - (leftX + 1 + clipW / 2.0);

                    // Determine insertion slot directly from mouse cursor X (effortless for both long and short clips!)
                    targetInsert = doc.Clips.Count;
                    double dropX = w - 2;
                    double slot = 0;
                    for (int k = 0; k < doc.Clips.Count; k++)
                    {
                        double b = slot / totalLen * w;
                        slot += doc.Clips[k].Length;
                        double mid = b + (doc.Clips[k].Length / totalLen * w) / 2;
                        if (clampedMouseX < mid) { targetInsert = k; dropX = b; break; }
                    }
                    int dest = targetInsert > clipIdx ? targetInsert - 1 : targetInsert;
                    if (targetInsert != lastTargetInsert)
                    {
                        lastTargetInsert = targetInsert;
                        for (int k = 0; k < clipViews.Count; k++)
                        {
                            if (k == clipIdx) continue;
                            double siblingShift = 0;
                            if (dest != clipIdx)
                            {
                                if (k < targetInsert) siblingShift = -5;
                                else siblingShift = 5;
                            }
                            AnimateDouble(clipViews[k].Shift, TranslateTransform.XProperty, siblingShift, 150);
                        }
                        if (dest != clipIdx)
                        {
                            Canvas.SetLeft(dropLine, Math.Clamp(dropX - 1.5, 0, w - 3));
                            dropLine.Visibility = Visibility.Visible;
                        }
                        else
                        {
                            dropLine.Visibility = Visibility.Collapsed;
                        }
                    }
                    string hudLabel = dest != clipIdx
                        ? Text($"插入到 #{dest + 1}", $"Insert at #{dest + 1}")
                        : Text($"保持 #{clipIdx + 1}", $"Keep #{clipIdx + 1}");
                    if (OverSecondary(e))
                    {
                        dropLine.Visibility = Visibility.Collapsed;
                        hudLabel = Text("移至叠加轨", "Move to overlay");
                    }
                    ShowDragHud(Math.Clamp(clampedMouseX, 0, w), 2, hudLabel);
                }
            };

            card.MouseLeftButtonDown += (_, e) =>
            {
                if (doc == null || clipIdx >= doc.Clips.Count) return;
                if (blade || Keyboard.Modifiers == ModifierKeys.Alt) { e.Handled = true; CutAt(e.GetPosition(primaryTrack).X); return; }
                if (rangeTool) { BeginRange(e); e.Handled = true; return; }
                if (Keyboard.Modifiers == ModifierKeys.Shift) { e.Handled = true; SelectClipRange(clipIdx); return; }
                HideJunction();
                PausePlayer();
                // Zoom and resize update existing cards without rebuilding
                // their handlers. Start the gesture from today's geometry.
                clipW = card.Width;
                leftX = Canvas.GetLeft(card) - 1;
                double lx = e.GetPosition(card).X;
                double edge = Math.Min(9, card.ActualWidth * 0.25);
                dragMode = lx <= edge ? 2 : lx >= card.ActualWidth - edge ? 3 : 1;
                startMouseX = e.GetPosition(primaryTrack).X;
                origStart = doc.Clips[clipIdx].Start;
                origEnd = doc.Clips[clipIdx].End;
                dragged = false; lifted = false; targetInsert = -1; lastTargetInsert = -1;
                var original = doc.Clips[clipIdx];
                BeginTimelineDrag(card, () =>
                {
                    dragMode = 0;
                    dropLine.Visibility = Visibility.Collapsed;
                    if (clipIdx < doc.Clips.Count && doc.Clips[clipIdx].Lineage == original.Lineage)
                        doc.Clips[clipIdx] = original;
                });
                e.Handled = true;
            };

            card.MouseLeftButtonUp += (_, e) =>
            {
                if (dragMode == 0 || doc == null || clipIdx >= doc.Clips.Count) return;
                int mode = dragMode;
                dragMode = 0; isTimelineDragging = false;
                ReleaseTimelineDrag(card);
                dropLine.Visibility = Visibility.Collapsed;
                HideDragHud(); HideSnapGuide();
                e.Handled = true;

                if (dragged && mode is 2 or 3)
                {
                    card.Effect = null;
                    var trimmed = doc.Clips[clipIdx];
                    doc.Clips[clipIdx] = trimmed with { Start = origStart, End = origEnd };
                    Change(() => doc.Clips[clipIdx] = trimmed, clipIdx);
                }
                else if (dragged && mode == 1 && targetInsert >= 0 && doc.Clips.Count > 1)
                {
                    int dest = targetInsert > clipIdx ? targetInsert - 1 : targetInsert;
                    card.Effect = null;
                    card.Opacity = 1;
                    Panel.SetZIndex(card, 0);
                    if (OverSecondary(e))
                    {
                        double at = doc.Begin(clipIdx) + (e.GetPosition(primaryTrack).X - startMouseX) / TrackWidth() * doc.Length;
                        if (doc.Length + .000001 < doc.Clips[clipIdx].Length * 2) RebuildPrimaryTrack();
                        Demote(clipIdx, at);
                        return;
                    }
                    if (dest != clipIdx)
                    {
                        Change(() =>
                        {
                            var item = doc.Clips[clipIdx];
                            doc.Clips.RemoveAt(clipIdx);
                            doc.Clips.Insert(Math.Clamp(dest, 0, doc.Clips.Count), item);
                        }, Math.Clamp(dest, 0, doc.Clips.Count - 1));
                    }
                    else
                    {
                        AnimateDouble(scale, ScaleTransform.ScaleXProperty, 1.0, 140);
                        AnimateDouble(scale, ScaleTransform.ScaleYProperty, 1.0, 140);
                        AnimateDouble(shift, TranslateTransform.XProperty, 0, 150);
                        AnimateDouble(shift, TranslateTransform.YProperty, 0, 140);
                        for (int k = 0; k < clipViews.Count; k++)
                            if (k != clipIdx) AnimateDouble(clipViews[k].Shift, TranslateTransform.XProperty, 0, 150);
                        RefreshClipSelectionVisuals();
                    }
                }
                else
                {
                    card.Effect = null; card.Opacity = 1; Panel.SetZIndex(card, 0);
                    // Reliable single click: select clip, clear effect selection, and jump playhead to clicked spot!
                    selectedClipIndex = clipIdx;
                    ClearSecondarySelection();
                    double clickT = Math.Clamp(e.GetPosition(primaryTrack).X / Math.Max(1, TrackWidth()), 0, 1) * doc.Length;
                    SetTime(clickT, false);
                    RefreshClipSelectionVisuals();
                    DrawLanes();
                    Inspect(preserveScroll: true);
                    QueueStill(immediate: true);
                }
            };

            card.MouseRightButtonUp += (_, e) =>
            {
                if (doc == null || clipIdx >= doc.Clips.Count) return;
                selectedClipIndex = clipIdx; ClearSecondarySelection(); RefreshClipSelectionVisuals(); DrawLanes();
                var menu = new ContextMenu();
                void AddM(string txt, Action act) { var mi = new MenuItem { Header = txt }; mi.Click += (_, _) => act(); menu.Items.Add(mi); }
                AddM(Text("在播放头处分割 (S)", "Split at playhead (S)"), SplitSelection);
                AddM(Text("在播放头处定格 (F)", "Freeze at playhead (F)"), FreezeSelection);
                AddM(Text("在播放头插入黑场", "Insert black at playhead"), () => _ = InsertSolid());
                AddM(Text("插入色卡…", "Insert colour card…"), SolidDialog);
                foreach (int edge in new[] { clipIdx, clipIdx + 1 })
                    if (doc.AtJunction(edge) is { } repair)
                    {
                        string side = edge == clipIdx ? Text("左侧", "Left") : Text("右侧", "Right");
                        AddM(side + " · " + JunctionLabel(repair), () => RepairCut(repair));
                    }
                if (doc.Clips.Count > 1) AddM(Text("移至叠加轨", "Move to overlay"), () => Demote(clipIdx));
                AddM(Text("复制片段", "Copy clip"), CopySelection);
                if (copiedClip != null) AddM(Text("粘贴片段", "Paste clip"), PasteSelection);
                if (clipIdx > 0) AddM(Text("向左移动", "Move left"), () => Move(-1));
                if (clipIdx < doc.Clips.Count - 1) AddM(Text("向右移动", "Move right"), () => Move(1));
                var spd = new MenuItem { Header = Text("播放速度", "Playback speed") };
                foreach (var v in new[] { .25, .5, .75, 1.0, 1.25, 1.5, 2.0, 3.0, 4.0, 8, 16, 32, 64, 100 })
                {
                    var si = new MenuItem { Header = Tools.N(v) + "×" };
                    si.Click += (_, _) => Change(() => doc.Clips[clipIdx] = doc.Clips[clipIdx] with { Speed = v }, clipIdx);
                    spd.Items.Add(si);
                }
                menu.Items.Add(spd);
                AddM(Text("复制效果", "Copy effects"), CopyEffects);
                if (copied != null) AddM(Text("粘贴效果", "Paste effects"), () => PasteEffects(false));
                if (doc.Clips.Count > 1) AddM(Text("删除片段", "Delete clip"), Delete);
                menu.IsOpen = true;
                e.Handled = true;
            };

            card.Tag = new Target(Part.Clip, c.Lineage);
            primaryTrack.Children.Add(card);
            clipViews.Add((card, img, badge, leftGrip, rightGrip, shift, scale));
        }
        primaryTrack.Children.Add(dropLine);
        RefreshClipSelectionVisuals();
    }

    void LayoutPrimaryTrack()
    {
        if (doc == null || doc.Length <= 0) return;
        double w = TrackWidth();
        double total = Math.Max(0.001, doc.Length);
        double begin = 0;
        for (int i = 0; i < clipViews.Count && i < doc.Clips.Count; i++)
        {
            double x = begin / total * w;
            begin += doc.Clips[i].Length;
            double cw = SegmentWidth(doc.Clips[i].Length / total * w);
            Canvas.SetLeft(clipViews[i].Card, x + 1);
            clipViews[i].Card.Width = cw;
        }
        RefreshVisibleStrips();
    }

    // Structural timeline refresh: NEVER tears down the window chrome, and paints from cached filmstrip immediately!
    void Refresh(int? selected = null, bool structural = true)
    {
        if (doc == null) return;
        syncing = true;
        seek.Maximum = doc.Length; seek.IsMoveToPointEnabled = true;
        int i = selected.HasValue ? Math.Clamp(selected.Value, 0, doc.Clips.Count - 1) : doc.Map(seek.Value).Index;
        selectedClipIndex = i;
        if (selected.HasValue) seek.Value = Math.Clamp(doc.Begin(i), 0, doc.Length);
        syncing = false;

        if (structural)
        {
            RebuildPrimaryTrack();
            System.Windows.Automation.AutomationProperties.SetItemStatus(seek, Text($"主轨 {doc.Clips.Count} 段", $"{doc.Clips.Count} main clips"));
            ResizeFilm();
            LoadThumbsIfNeeded();
        }
        else
        {
            RefreshClipSelectionVisuals();
        }
        RenderSidePanel();
        UpdateChromeState(rebuildHud: true);
        Inspect(preserveScroll: !structural);
        DrawLanes();
        Clock();
        QueueStill(immediate: true);
    }

    // Fast scene edit: NEVER touches primary video clips, NEVER clears thumbnails, NEVER rebuilds window chrome!
    void PreviewScene(Action edit)
    {
        if (doc == null || Index < 0 || operation != null) return;
        PausePlayer();
        stillTask?.Cancel();
        if (pendingUndo == null) pendingStyle = CreationStyle();
        pendingUndo ??= JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson);
        edit();
        long now = Environment.TickCount64;
        if (now - lastFastPreviewMs < 16) return;
        lastFastPreviewMs = now;
        RenderPreviewFast();
    }

    void CommitScene(Action edit, bool rebuildInspector = false)
    {
        if (doc == null || Index < 0 || operation != null) return;
        try
        {
            PausePlayer();
            var style = pendingUndo == null ? CreationStyle() : pendingStyle;
            pendingStyle = default;
            var before = pendingUndo ?? JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson);
            pendingUndo = null;
            edit();
            if (before.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson)))
            {
                createdEffectInGesture = false;
                QueueStill(true);
                return;
            }
            bool doRebuild = rebuildInspector || createdEffectInGesture;
            createdEffectInGesture = false;
            FinishStyle(style);
            ScheduleSave();
            undo.Push(before); redo.Clear();
            UpdateChromeState(rebuildHud: false);
            if (ActiveEffect != null || tabKey == "运镜" || syncTarget != null) DrawLanes();
            if (tabKey == "声音" || syncTarget is { Mic: true } || ActiveLayer is { Kind: "audio" or "html" })
            {
                foreach (var view in clipViews) view.Thumb.Tag = null;
                RefreshVisibleStrips();
            }
            if (doRebuild) Inspect(preserveScroll: true);
            QueueStill(immediate: true);
        }
        catch (Exception e) { pendingUndo = null; createdEffectInGesture = false; Error(e); }
    }

    // Structural edit (split, trim, delete, reorder, speed, effect add/move/trim/delete)
    void Change(Action edit, int? selected = null, bool retime = true)
    {
        if (doc == null || Index < 0 || operation != null) return;
        try
        {
            PausePlayer();
            var before = pendingUndo ?? JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson);
            pendingUndo = null;
            var old = doc.Snapshot();
            try
            {
                edit();
                if (retime) doc.ReconcileTiming(old);
                doc.CompleteEdit();
                if (before.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson))) return;
            }
            catch { doc.Restore(old); throw; }
            ScheduleSave();
            undo.Push(before); redo.Clear();
            Refresh(selected, structural: true);
        }
        catch (Exception e) { pendingUndo = null; Error(e); }
    }

    void Undo() { if (RestoreHistory(undo, redo)) ShowToast(Text("已撤销", "Undone")); }
    void Redo() { if (RestoreHistory(redo, undo)) ShowToast(Text("已重做", "Redone")); }
    bool RestoreHistory(EditHistory from, EditHistory to)
    {
        if (doc == null || from.Count == 0 || operation != null) return false;
        PausePlayer();
        pendingUndo = null; createdEffectInGesture = false;
        var old = JsonSerializer.Deserialize<Project>(from.Peek())!;
        if (from == undo && from.Head == appliedUndo)
        {
            appliedUndo = null; appliedRevision = null;
            assistantMessage = Text("已撤销这次助手修改。", "Assistant changes undone.");
        }
        to.Push(JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson)); from.Pop();
        doc.Restore(old); ClearSecondarySelection();
        Title = doc.DisplayTitle + " · FoxRec";
        ScheduleSave(); Refresh(structural: true); return true;
    }

    void Trim(bool start) { if (doc == null || Index < 0) return; var c = doc.Clips[Index]; var (i, s) = doc.Map(seek.Value); if (i != Index || s - c.Start < .034 || c.End - s < .034) return; Change(() => doc.Clips[Index] = start ? c with { Start = s } : c with { End = s }, Index); }
    void Move(int d) { if (doc == null || Index < 0 || Index + d < 0 || Index + d >= doc.Clips.Count) return; int i = Index; Change(() => { (doc.Clips[i], doc.Clips[i + d]) = (doc.Clips[i + d], doc.Clips[i]); }, i + d); }
    void Delete() { if (DeleteSecondary()) return; if (doc != null && ActiveEffect is { } effect) { Change(() => { doc.Effects.Remove(effect); selectedEffect = null; }); return; } if (doc == null || Index < 0 || doc.Clips.Count <= 1) return; int i = Index; Change(() => doc.Clips.RemoveAt(i), Math.Min(i, doc.Clips.Count - 2)); }

    void Keys(object sender, KeyEventArgs e)
    {
        if (timelineDrag != null) return;
        if (sourcePreview != null)
        {
            if (e.Key == Key.Escape) { CloseSourcePreview(); e.Handled = true; }
            return;
        }
        if (cropSurface != null) return;
        if (e.Key == Key.Escape && operation != null) { operation.Cancel(); e.Handled = true; return; }
        if (operation != null || Keyboard.FocusedElement is TextBox or System.Windows.Controls.Primitives.TextBoxBase) return;
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.S or Key.Q or Key.W)
        {
            if (!e.IsRepeat) TimelineEdit(e.Key);
            e.Handled = true;
            return;
        }
        double? pointer = skimTarget;
        if (e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.System)) EndSkim();
        if (e.Key == Key.F1 && doc != null) { e.Handled = true; GuideEditor(); return; }
        if (e.Key == Key.F11) { e.Handled = true; FullScreenReview(); return; }
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.P)
        { if (!e.IsRepeat) FindCommand(); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.L && doc != null)
        { if (!e.IsRepeat) ToggleLoop(); }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.F && doc != null)
        { if (!e.IsRepeat) TogglePreviewStats(); }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.X && doc != null)
            ExportDialog(selectedClips: true);
        else if (Keyboard.Modifiers == (ModifierKeys.Alt | ModifierKeys.Control) && key == Key.L) ToggleSidebar();
        else if (Keyboard.Modifiers == (ModifierKeys.Alt | ModifierKeys.Control) && key == Key.I && doc != null) AppendRecording();
        else if (ctrl && e.Key == Key.OemOpenBrackets && doc != null) GoBack();
        else if (e.Key == Key.System && e.SystemKey is Key.Left or Key.Right && CanMoveGroup())
            MoveGroup((e.SystemKey == Key.Left ? -1 : 1) / Math.Max(1, sourceFps));
        else if (chosenAssets.Count > 0 && e.Key == Key.Delete && sidePanel.IsKeyboardFocusWithin && sideMode == "media")
            SetInBin(chosenAssets, false);
        else if (ctrl && e.Key == Key.A && sidePanel.IsKeyboardFocusWithin && sideMode == "media")
        {
            chosenAssets.UnionWith(visibleAssets);
            foreach (var frame in assetFrames.Values) frame.BorderBrush = DS.Highlight;
        }
        else if (ctrl && e.Key == Key.O && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) BrowseRecent(this);
        else if (ctrl && e.Key == Key.O) Pick();
        else if (ctrl && e.Key == Key.S) { if (FlushSave(true)) ShowToast(Text("项目已保存", "Saved")); }
        else if (ctrl && e.Key == Key.E) ExportDialog(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? "frame" : "video");
        else if (ctrl && e.Key == Key.OemComma) OpenSettings();
        else if (ctrl && (e.Key == Key.Y || e.Key == Key.Z && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))) Redo();
        else if (ctrl && e.Key == Key.Z) Undo();
        else if (ctrl && e.Key == Key.D && group.Count > 0 && doc != null)
        {
            double at = GroupExtent(doc, group).End;
            CopyGroup(); SetTime(at); PasteGroup();
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.C && doc != null)
        { if (!e.IsRepeat) CopyCurrentFrame(); }
        else if (ctrl && e.Key == Key.C && doc != null && Index >= 0) CopySelection();
        else if (ctrl && e.Key == Key.V && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) PasteEffects(true);
        else if (ctrl && e.Key == Key.V)
        {
            if (pointer is double at) { SetTime(at, true); QueueStill(true); }
            PasteCommand();
        }
        else if (ctrl && e.Key == Key.OemQuestion) Shortcuts();
        else if (ctrl && e.Key == Key.K) OpenSide("ai");
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.K && ActiveLayer is { } current) ToggleKey(current);
        else if (ctrl && e.Key == Key.I) PickAssets();
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.I or Key.O && doc != null) MarkRange(e.Key == Key.I);
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Z && doc != null)
            ZoomScreen(new Point(still.ActualWidth / 2, still.ActualHeight / 2), 120);
        else if (!ctrl && e.Key == Key.M) AddMarker();
        else if (!ctrl && e.Key is Key.OemOpenBrackets or Key.OemCloseBrackets) MoveToMarker(e.Key == Key.OemOpenBrackets ? -1 : 1);
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.A or Key.B or Key.V) ChooseTimelineTool(e.Key == Key.B ? "cut" : "select");
        else if (ctrl && e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract)
            ZoomAt(timelineZoom * (e.Key is Key.OemPlus or Key.Add ? 1.5 : 1 / 1.5));
        else if (ctrl && e.Key == Key.D0) ZoomAt(1);
        else if (!ctrl && e.Key is Key.Home or Key.End && doc != null) JumpTo(e.Key == Key.Home ? 0 : doc.Length);
        else if (e.Key == Key.Escape)
        {
            StopAudition();
            if (chosenAssets.Count > 0) { chosenAssets.Clear(); RenderSidePanel(); }
            else { ChooseTimelineTool("select"); GoBack(); }
        }
        else if (e.Key == Key.F && !ctrl) FreezeSelection();
        else if (e.Key == Key.Delete || e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.None) { if (!e.IsRepeat) Delete(); }
        else if (e.Key is Key.Left or Key.Right && doc != null) StepFrame(e.Key == Key.Left ? -1 : 1);
        else if (e.Key == Key.Space) Play();
        else return;
        e.Handled = true;
    }

    // Never rasterize a UHD preview on the dispatcher while dragging.
    static int InteractionHeight(Project project)
    {
        int selected = SettingsStore.PreviewHeight;
        if (selected > 0) return selected;
        var (w, h) = project.Size(0);
        return (long)w * h > 1280 * 720 ? 720 : 0;
    }

    // Use LRU or in-memory filmstrip pixels while the pointer is moving.
    void RenderScrubPreview(bool force = false)
    {
        if (previewSleeping || doc == null || playing || operation != null) return;
        long now = Environment.TickCount64;
        if (!force && now - lastScrubMs < 16) return;
        lastScrubMs = now;
        stillTask?.Cancel();
        if (Media.TryRenderScrubTo(doc, seek.Value, InteractionHeight(doc), ref previewScratch) && previewScratch != null)
        {
            PresentBitmap(previewScratch);
        }
    }

    // Redraw from cached pixels during live edits.
    void RenderPreviewFast()
    {
        if (previewSleeping || doc == null || playing || operation != null) return;
        stillTask?.Cancel();
        if (Media.TryRenderScrubTo(doc, seek.Value, InteractionHeight(doc), ref previewScratch) && previewScratch != null)
            PresentBitmap(previewScratch);
        else QueueStill();
    }

    async void QueueStill(bool immediate = false, int step = 0)
    {
        stillTask?.Cancel(); if (previewSleeping || doc == null || playing || operation != null) return;
        var d = doc; double t = seek.Value; int h = SettingsStore.PreviewHeight;
        int interactiveHeight = InteractionHeight(d);
        if (h == interactiveHeight && Media.TryRenderFastTo(d, t, h, ref previewScratch, fastQuality: false) && previewScratch != null)
        {
            PresentBitmap(previewScratch);
            return;
        }
        // Instant placeholder from RAM cache while FFmpeg decodes full-res frame in background
        if (!waitingForPicture && Media.TryRenderScrubTo(d, t, interactiveHeight, ref previewScratch) && previewScratch != null)
            PresentBitmap(previewScratch);

        var src = new CancellationTokenSource(); var ct = src.Token; var snap = d.Snapshot(); stillTask = src;
        try
        {
            if (!immediate) await Task.Delay(35, ct);
            using var bmp = await Task.Run(() => Media.RenderStepBitmap(snap, t, h, ct, step), ct);
            if (!ct.IsCancellationRequested && ReferenceEquals(doc, d) && !playing)
                PresentBitmap(bmp);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!ct.IsCancellationRequested) { PreviewPictureReady(); ShowToast(e.Message); } }
        finally { if (stillTask == src) stillTask = null; src.Dispose(); }
    }
}
