using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DogSC;

internal sealed partial class Editor
{
    readonly record struct StripPart(int Full, int Offset, int Width, bool Audio, bool Dark, bool Mixed, double Start, double End, int Revision);
    bool includeSoundLanes = SettingsStore.ShowSoundLanes;

    void SetWaveformMode(bool expanded)
    {
        if (wave == expanded) return;
        wave = expanded;
        if (interactive) SettingsStore.WaveformClips = expanded;
        EditTools();
        if (doc == null) return;
        // Keep the selected clip, its handles and any in-flight thumbnail
        // jobs alive. Only the images in the current viewport change.
        RefreshVisibleStrips();
        if (thumbs == null) LoadThumbsIfNeeded();
        if (SurfaceMotion.Enabled)
            foreach (var clip in clipViews)
                if (clip.Thumb.Source != null) SurfaceMotion.Reveal(clip.Thumb);
    }

    void ShowSoundLanes(bool value)
    {
        includeSoundLanes = value;
        if (interactive) SettingsStore.ShowSoundLanes = value;
        RefreshVisibleStrips();
    }

    // Use primary output time for sound companions. A moved video can
    // bring its own editable soundtrack even when its recording has no WAV.
    // Unrelated voice and sound lanes are optional.
    async void DrawStrip(Project project, Clip clip, ProjectMediaCache cache, Image image, StripPart part, double begin,
        Layer[] sounds)
    {
        object ticket = part;
        image.Tag = ticket;
        var token = pictureJobs.Token;
        void Render(IReadOnlyList<StripSound>? extra)
        {
            if (token.IsCancellationRequested || !ReferenceEquals(doc, project) || !ReferenceEquals(image.Tag, ticket)) return;
            var result = cache.RenderClipStripBitmap(clip, part.Audio, Math.Min(8192, part.Width), part.Offset, part.Full, project,
                part.Dark, begin, extra);
            if (image.Parent is Grid grid)
            {
                bool silent = part.Audio && cache.Ready && !cache.HasSound(clip) && extra is not { Count: > 0 } && part.Full >= 110;
                var label = grid.Children.Count > 1 ? grid.Children[1] as TextBlock : null;
                if (silent && label == null)
                {
                    label = DS.Text(L.Text("没有声音", "No audio"), 11, DS.SecondaryText);
                    label.HorizontalAlignment = HorizontalAlignment.Center;
                    label.VerticalAlignment = VerticalAlignment.Bottom;
                    label.Margin = new Thickness(0, 0, 0, 3);
                    label.IsHitTestVisible = false;
                    grid.Children.Insert(1, label);
                }
                if (label != null) label.Visibility = silent ? Visibility.Visible : Visibility.Collapsed;
            }
            image.Width = part.Width;
            image.RenderTransform = part.Offset == 0 ? Transform.Identity : new TranslateTransform(part.Offset, 0);
            image.Source = result;
        }
        try
        {
            List<(Layer Sound, Task<PeakIndex?> Peaks)>? requests = null;
            foreach (var sound in sounds)
            {
                if (sound.End <= begin || sound.Start >= begin + clip.Length ||
                    !part.Mixed && sound.MainGroup != clip.Group) continue;
                if (LayerPeaks(project, sound) is { } peaks) (requests ??= []).Add((sound, peaks));
            }
            if (requests == null) { Render(null); return; }
            if (requests.Any(r => !r.Peaks.IsCompleted)) Render(null);
            List<StripSound> extra = [];
            foreach (var request in requests)
            {
                if (await request.Peaks is { Audible: true } peaks) extra.Add(new(request.Sound, peaks));
                if (token.IsCancellationRequested || !ReferenceEquals(image.Tag, ticket)) return;
            }
            Render(extra);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Never let a missing or damaged companion prevent editing.
            if (!token.IsCancellationRequested && ReferenceEquals(image.Tag, ticket)) image.Tag = null;
        }
    }

    // Rasterize a window around the visible interval, with stable source
    // tile boundaries. A 64x zoom no longer magnifies the original strip or
    // allocates a texture as wide as the full timeline.
    void RefreshVisibleStrips()
    {
        if (doc == null || clipViews.Count != doc.Clips.Count) return;
        double left = timelineScroll.HorizontalOffset;
        double viewport = timelineScroll.ViewportWidth > 1 ? timelineScroll.ViewportWidth : Math.Max(640, ActualWidth);
        double right = left + viewport;
        double at = 0;
        Layer[]? sounds = null;
        for (int i = 0; i < clipViews.Count; ++i)
        {
            var clip = doc.Clips[i];
            double begin = at;
            at += clip.Length;
            var card = clipViews[i].Card;
            var image = clipViews[i].Thumb;
            double x = Canvas.GetLeft(card) + 1;
            int full = Math.Max(2, (int)Math.Ceiling(card.Width - 2));
            if (clip.IsGap || x >= right + 192 || x + full <= left - 192)
            {
                if (image.Source != null) { image.Source = null; image.Tag = null; }
                continue;
            }
            int a = Math.Clamp((int)Math.Floor(left - x), 0, full);
            int b = Math.Clamp((int)Math.Ceiling(right - x), 0, full);
            var cache = Analysis.CacheFor(doc.ForSource(clip));
            int version = cache.Revision;
            if (image.Tag is StripPart part && part.Revision == version && part.Full == full && part.Audio == wave &&
                part.Dark == Appearance.Dark && part.Mixed == includeSoundLanes &&
                part.Start == clip.Start && part.End == clip.End && a >= part.Offset && b <= part.Offset + part.Width) continue;
            if (!cache.PreviewReady && !wave) continue;
            int first = Math.Max(0, a - 320), last = Math.Min(full, b + 320);
            int length = last - first;
            if (length < 1) continue;
            sounds ??= doc.Layers.Where(l => !l.Frozen && !l.Muted && l.Volume > 0 &&
                (l.MainGroup.HasValue && l.Kind is "audio" or "html" || includeSoundLanes && l.Kind == "audio")).ToArray();
            DrawStrip(doc, clip, cache, image, new(full, first, length, wave, Appearance.Dark, includeSoundLanes,
                clip.Start, clip.End, version), begin, sounds);
        }
    }
}
