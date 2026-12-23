using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DogSC;

internal sealed partial class Editor
{
    async Task CheckSkimming(string output)
    {
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Skim: " + message);
        }
        void KeyPress(Key key)
        {
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, Environment.TickCount, key)
            { RoutedEvent = Keyboard.KeyDownEvent };
            RaiseEvent(e);
            Check(e.Handled, key + " shortcut not handled");
        }
        void Aim(double seconds) => HoverTimeline(TrackWidth() * seconds / doc!.Length);
        async Task WaitForFrame()
        {
            for (int n = 0; n < 240 && (skimTimer.IsEnabled || skimReader != null || stillTask != null); ++n)
                await Task.Delay(50);
            Check(!skimTimer.IsEnabled && skimReader == null && stillTask == null, "reader did not settle");
        }
        static byte[] Pixels(BitmapSource image)
        {
            int stride = image.PixelWidth * 4;
            var bytes = new byte[stride * image.PixelHeight];
            image.CopyPixels(bytes, stride, 0);
            return bytes;
        }
        var p = doc!;
        ClearSecondarySelection();
        SetTime(.35, true); QueueStill(true);
        await WaitForFrame();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(p, FastUndoJson);
        var paused = (BitmapSource)still.Source;
        var original = Pixels(paused);
        var length = p.Length;
        var initial = skimEnabled;
        if (initial) ClickUi(this, "timeline.skim");
        Aim(.8);
        Check(skimTarget == null && !skimTimer.IsEnabled, "off must be inert");
        ClickUi(this, "timeline.skim");
        for (int i = 1; i <= 120; ++i) Aim(.15 + .015 * i);
        Aim(2.1);
        await WaitForFrame();
        Check(skimShown is double at && Math.Abs(at - 2.1) < 1e-6 && skimPicture.IsVisible &&
            skimPicture.Source is BitmapSource frame && frame.PixelHeight == paused.PixelHeight &&
            !original.SequenceEqual(Pixels(frame)), "latest target did not produce a different, precise frame");
        Check(seek.Value == .35 && Index == 0 && !playing && !layerOutline.IsVisible &&
            bytes.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(p, FastUndoJson)), "hover moved the playhead or edited the project");
        CaptureUi((FrameworkElement)Content, Path.Combine(output, "timeline-skim.png"));
        HoverTimeline(-1);
        Check(!skimPicture.IsVisible && skimTarget == null && still.Source == paused &&
            original.SequenceEqual(Pixels(paused)), "paused frame not restored");
        Aim(3.2);
        skimMoved -= 200;
        RenderSkim();
        ClickUi(this, "timeline.skim");
        await WaitForFrame();
        Check(!skimPicture.IsVisible && skimTarget == null && seek.Value == .35, "late seek resurrected a hover");
        ClickUi(this, "timeline.skim");
        var count = p.Clips.Count;
        Aim(.9); KeyPress(Key.S);
        Check(p.Clips.Count == count + 1 && Math.Abs(p.Clips[0].End - .9) < 1e-6 && seek.Value == .35, "split at pointer");
        Undo();
        Aim(1.3); KeyPress(Key.Q);
        Check(Math.Abs(p.Clips[0].Start - 1.3) < 1e-6 && Math.Abs(p.Length - length + 1.3) < 1e-6 &&
            seek.Value == 0, "ripple left");
        Undo();
        double left = p.Clips[0].Length;
        Aim(1.8); KeyPress(Key.W);
        Check(Math.Abs(p.Clips[0].End - 1.8) < 1e-6 && Math.Abs(p.Length - length + left - 1.8) < 1e-6 &&
            Math.Abs(seek.Value - 1.8) < 1e-6, "ripple right");
        Undo();
        if (!initial) ClickUi(this, "timeline.skim");
        Check(bytes.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(p, FastUndoJson)), "undo changed the initial project");
    }
}
