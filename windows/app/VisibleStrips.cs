using System;
using System.Windows.Controls;
using System.Windows.Media;

namespace DogSC;

internal sealed partial class Editor
{
    readonly record struct StripPart(int Full, int Offset, int Width, bool Audio, double Start, double End, int Revision);

    // Rasterize a window around the visible interval, with stable source
    // tile boundaries. A 64x zoom no longer magnifies the original strip or
    // allocates a texture as wide as the full timeline.
    void RefreshVisibleStrips()
    {
        if (doc == null || clipViews.Count != doc.Clips.Count) return;
        double left = timelineScroll.HorizontalOffset;
        double viewport = timelineScroll.ViewportWidth > 1 ? timelineScroll.ViewportWidth : Math.Max(640, ActualWidth);
        double right = left + viewport;
        for (int i = 0; i < clipViews.Count; ++i)
        {
            var card = clipViews[i].Card;
            var image = clipViews[i].Thumb;
            double x = Canvas.GetLeft(card) + 1;
            int full = Math.Max(2, (int)Math.Ceiling(card.Width - 2));
            if (x >= right + 192 || x + full <= left - 192)
            {
                if (image.Source != null) { image.Source = null; image.Tag = null; }
                continue;
            }
            var clip = doc.Clips[i];
            int a = Math.Clamp((int)Math.Floor(left - x), 0, full);
            int b = Math.Clamp((int)Math.Ceiling(right - x), 0, full);
            var cache = Analysis.CacheFor(doc.ForSource(clip));
            int version = cache.Revision;
            if (image.Tag is StripPart part && part.Revision == version && part.Full == full && part.Audio == wave &&
                part.Start == clip.Start && part.End == clip.End && a >= part.Offset && b <= part.Offset + part.Width) continue;
            if (!cache.PreviewReady && !wave) continue;
            int first = Math.Max(0, a - 320), last = Math.Min(full, b + 320);
            int length = last - first;
            if (length < 1) continue;
            int pixels = Math.Min(8192, length);
            var result = cache.RenderClipStripBitmap(clip, wave, pixels, first, full, doc);
            if (wave && image.Parent is Grid grid && grid.Children.Count > 1 && grid.Children[1] is TextBlock silence)
                silence.Visibility = cache.Ready && !cache.HasSound(clip) && full >= 110
                    ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            image.Width = length;
            image.RenderTransform = first == 0 ? Transform.Identity : new TranslateTransform(first, 0);
            image.Source = result;
            image.Tag = new StripPart(full, first, length, wave, clip.Start, clip.End, version);
        }
    }
}
