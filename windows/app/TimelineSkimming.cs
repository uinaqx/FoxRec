using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    // The regular paused frame stays in place under this independent surface.
    // No changes to the playhead, inspector, audio, undo stack or export range.
    readonly Image skimPicture = new() { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly DispatcherTimer skimTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(32) };
    bool skimEnabled = SettingsStore.TimelineSkimming;
    double? skimTarget, skimShown;
    long skimMoved;
    CancellationTokenSource? skimReader;
    WriteableBitmap? skimDisplay;
    SKBitmap? skimScratch;

    Grid BuildMonitor()
    {
        skimPicture.Margin = still.Margin;
        var surface = new Grid();
        surface.Children.Add(still);
        ConnectCanvasTransition(surface);
        surface.Children.Add(emptyMonitor);
        surface.Children.Add(skimPicture);
        surface.Children.Add(StatisticsPanel());
        PrepareValuePill(surface);
        AttachRestingCover(surface);
        skimTimer.Tick += (_, _) => RenderSkim();
        PreviewMouseDown += (_, _) => EndSkim();
        Deactivated += (_, _) => EndSkim();
        Closed += (_, _) =>
        {
            EndSkim();
            skimScratch?.Dispose(); skimScratch = null;
            skimPicture.Source = null; skimDisplay = null;
        };
        return surface;
    }

    void EndSkim()
    {
        if (skimTarget == null) return;
        skimTimer.Stop();
        skimReader?.Cancel();
        skimTarget = skimShown = null;
        skimPicture.Visibility = Visibility.Collapsed;
        hoverGuide.Visibility = Visibility.Collapsed;
        if (!isTimelineDragging) HideDragHud();
        if (IsVisible) RefreshLayerOutline();
    }

    bool MaySkim => skimEnabled && !previewSleeping && doc != null && !playing && !recording && operation == null &&
        !isTimelineDragging && sourcePreview == null && cropSurface == null && pendingUndo == null;

    void HoverTimeline(double x)
    {
        if (doc == null || isTimelineDragging || x < 0 || x > TrackWidth())
        {
            EndSkim();
            hoverGuide.Visibility = Visibility.Collapsed;
            if (!isTimelineDragging) HideDragHud();
            if (doc != null && x > TrackWidth() && !isTimelineDragging && (ruler.IsMouseOver || openTime.IsMouseOver))
            {
                hoverGuide.Height = Math.Max(60, filmTracks.ActualHeight);
                hoverGuideShift.X = x; hoverGuide.Visibility = Visibility.Visible;
                ShowDragHud(x, 2, Timecode(OutputAt(x)));
            }
            return;
        }
        bool skim = MaySkim;
        if (!skim) EndSkim();
        double at = x / TrackWidth() * doc.Length;
        hoverGuide.Height = Math.Max(60, filmTracks.ActualHeight);
        hoverGuideShift.X = x;
        hoverGuide.Visibility = skim || blade || ruler.IsMouseOver ? Visibility.Visible : Visibility.Collapsed;
        if (hoverGuide.IsVisible) ShowDragHud(x, skim ? 1 : 26, Timecode(at));
        else HideDragHud();
        if (!skim || skimTarget == at) return;
        if (skimTarget == null)
        {
            layerOutline.Visibility = Visibility.Collapsed;
            HideQuickEditor();
        }
        skimTarget = at;
        skimMoved = Environment.TickCount64;
        skimReader?.Cancel();
        // Coalesce all mouse moves within a tick, even on a 1000 Hz mouse.
        if (!skimTimer.IsEnabled) skimTimer.Start();
    }

    void ShowSkim(SKBitmap picture, double at)
    {
        int w = picture.Width, h = picture.Height;
        if (skimDisplay == null || skimDisplay.PixelWidth != w || skimDisplay.PixelHeight != h)
            skimDisplay = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        skimDisplay.WritePixels(new Int32Rect(0, 0, w, h), picture.GetPixels(), picture.ByteCount, picture.RowBytes);
        skimPicture.Source = skimDisplay;
        skimPicture.Visibility = Visibility.Visible;
        skimShown = at;
    }

    async void RenderSkim()
    {
        if (!MaySkim || doc is not { } current || skimTarget is not { } at) { EndSkim(); return; }
        int height = SettingsStore.PreviewHeight;
        // Use a cached filmstrip frame during movement. Only start a decoder
        // once the mouse rests. A cancelled reader must exit before the next.
        if (Environment.TickCount64 - skimMoved < 115)
        {
            if (skimShown != at)
            {
                try
                {
                    if (Media.TryRenderScrubTo(current, at, 360, ref skimScratch) && skimScratch != null)
                        ShowSkim(skimScratch, at);
                    else skimPicture.Visibility = Visibility.Collapsed;
                }
                catch (Exception) { skimPicture.Visibility = Visibility.Collapsed; }
            }
            return;
        }
        if (skimReader != null) return;
        skimTimer.Stop();
        using var reader = skimReader = new CancellationTokenSource();
        var token = reader.Token;
        try
        {
            var snapshot = current.Snapshot();
            using var frame = await Task.Run(() => Media.RenderStillBitmap(snapshot, at, height, token), token);
            if (!token.IsCancellationRequested && MaySkim && doc == current && skimTarget == at)
                ShowSkim(frame, at);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) { EndSkim(); ShowToast(ex.Message); } }
        finally { skimReader = null; }
    }

    Button TimelineToggle(string id, string label, string icon, bool enabled, Action toggle)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ink = enabled ? DS.Highlight : DS.SecondaryText;
        panel.Children.Add(views.Icon(icon, 16, ink));
        if (!timelineIconsOnly)
        {
            var text = DS.Text(label, 12.5, ink, FontWeights.Medium);
            text.Margin = new Thickness(6, 0, 0, 0);
            panel.Children.Add(text);
        }
        var button = SwiftViews.Hit(label, id, new Border
        {
            Background = Brushes.Transparent, Height = 28, MinWidth = 28,
            Padding = timelineIconsOnly ? new Thickness(6, 0, 6, 0) : new Thickness(9, 0, 9, 0), Child = panel
        }, _ => toggle());
        AutomationProperties.SetItemStatus(button, enabled ? Text("已开启", "On") : Text("已关闭", "Off"));
        if (id == "timeline.snap")
            button.ToolTip = enabled ? Text("已开启吸附 · 开始拖动后按住 Ctrl 可暂时关闭", "Snapping on · Hold Ctrl after starting a drag to bypass") :
                Text("已关闭吸附 · 点击可对齐附近的边缘和标记", "Snapping off · Click to align with nearby edges and markers");
        button.Margin = new Thickness(0, 0, 2, 0);
        return button;
    }

    void ToggleSkim()
    {
        EndSkim();
        skimEnabled = !skimEnabled;
        if (interactive) SettingsStore.TimelineSkimming = skimEnabled;
        EditTools();
    }

    // Shortcut edits use the pointer only while skimming. Selection on a
    // secondary lane never redirects an out-of-range trim to the main video.
    void TimelineEdit(Key key)
    {
        if (doc == null || operation != null || isTimelineDragging) return;
        double t = skimTarget ?? seek.Value;
        EndSkim();
        if (key == Key.S) { SplitSelection(t); return; }
        bool left = key == Key.Q;
        if (group.Count != 0 || Range != null) return;
        static bool Inside(double t, double start, double end) => t - start >= .03 && end - t >= .03;
        if (ActiveLayer is { } layer)
        {
            if (!Inside(t, layer.Start, layer.End)) return;
            Change(() =>
            {
                if (left) { layer.Offset = layer.Sample(t); layer.Start = t; }
                else layer.End = t;
            });
        }
        else if (ActiveCue is { } cue)
        {
            if (!Inside(t, cue.Start, cue.End)) return;
            Change(() => doc.Captions[doc.Captions.IndexOf(cue)] =
                left ? cue with { Start = t, Edited = true } : cue with { End = t, Edited = true });
        }
        else
        {
            var (index, source) = doc.Map(t);
            var clip = doc.Clips[index];
            if (ActiveEffect is { } effect)
            {
                if (effect.Group != clip.Group || !Inside(source, effect.Start, effect.End)) return;
                Change(() => { if (left) effect.Start = source; else effect.End = source; });
                return;
            }
            double start = doc.Begin(index);
            if (!clip.CanCut(source, SourceFrame(clip))) return;
            double seam = left ? start : t;
            double previousLength = doc.Length;
            Change(() => doc.Clips[index] = left ? clip with { Start = source } : clip with { End = source }, playhead: seam);
            KeepTimeScale(previousLength);
            RevealTimelinePosition(seam);
        }
    }
}
