using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DogSC;

internal sealed partial class Editor
{
    async Task CheckDragCancellation()
    {
        var p = doc!;
        int history = undo.Count;
        void Press(UIElement element)
        {
            element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            if (timelineDrag?.Owner != element || !element.IsMouseCaptured)
                throw new Exception("Timeline did not take mouse capture");
        }
        SetTime(.7, true);
        var clip = p.Clips[0];
        var button = clipViews[0].Card;
        Press(button);
        p.Clips[0] = clip with { Start = .3 };
        SetTime(1.1);
        var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, Environment.TickCount, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        RaiseEvent(escape);
        if (!escape.Handled || timelineDrag != null || p.Clips[0] != clip || seek.Value != .7 || button.IsMouseCaptured)
            throw new Exception("Escape did not cancel the primary trim");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        var bar = laneLayouts.SelectMany(l => l.Bars).First(b => b.Pill.Tag is Target { Track: Part.Effect }).Pill;
        var id = ((Target)bar.Tag).Id;
        var effect = p.Effects.Single(e => e.Id == id);
        var begin = effect.Start;
        Press(bar);
        effect.Start += .025;
        bar.ReleaseMouseCapture();
        if (timelineDrag != null || isTimelineDragging || effect.Start != begin || undo.Count != history)
            throw new Exception("Lost capture did not restore effect timing");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (!FlushSave(true)) throw new Exception("Could not save after drag cancellation");
        var loaded = Project.Open(p.ProjectFile);
        if (loaded.Clips[0].Start != clip.Start || loaded.Effects.Single(e => e.Id == id).Start != begin)
            throw new Exception("Temporary trim was saved");
    }
}
