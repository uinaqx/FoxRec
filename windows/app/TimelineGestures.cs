using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace DogSC;

internal sealed partial class Editor
{
    sealed record DragSession(UIElement Owner, Project Project, double Playhead, double StartX, Action Restore);
    DragSession? timelineDrag;
    bool ShouldSnap => snapEnabled && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

    // Some handles temporarily update the source-time ranges so the user
    // sees the actual frame under the edge. Commit only on button release.
    bool BeginTimelineDrag(UIElement handle, Action restore)
    {
        if (doc == null || operation != null || timelineDrag != null) { restore(); return false; }
        var active = timelineDrag = new(handle, doc, seek.Value, Mouse.GetPosition(timelineScroll).X, restore);
        handle.LostMouseCapture += LostTimelineMouse;
        if (handle.CaptureMouse()) return timelineDrag == active;
        CancelTimelineDrag();
        return false;
    }

    void LostTimelineMouse(object sender, MouseEventArgs e)
    {
        if (timelineDrag?.Owner == sender && !timelineDrag.Owner.IsMouseCaptured)
            CancelTimelineDrag();
    }

    void ReleaseTimelineDrag(UIElement owner)
    {
        if (timelineDrag?.Owner != owner) return;
        StopEdgePan();
        timelineDrag = null;
        owner.LostMouseCapture -= LostTimelineMouse;
        if (owner.IsMouseCaptured) owner.ReleaseMouseCapture();
        isTimelineDragging = false;
        HideDragHud();
        HideSnapGuide();
    }

    void CancelTimelineDrag()
    {
        if (timelineDrag is not { } current) return;
        ReleaseTimelineDrag(current.Owner);
        selectingRange = false;
        if (doc != current.Project) return;
        current.Restore();
        SetTime(current.Playhead);
        // Losing capture can occur while WPF is walking an old visual tree.
        // Restore the model synchronously and rebuild the controls afterward.
        Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible && timelineDrag == null && doc == current.Project && operation == null && !playing)
                Refresh(structural: true);
        }, DispatcherPriority.Loaded);
    }

    void ConnectDragCancellation()
    {
        PreviewKeyDown += (_, e) =>
        {
            if (timelineDrag == null) return;
            if (e.Key == Key.Escape) { CancelTimelineDrag(); e.Handled = true; }
            else if (e.Key is not (Key.System or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift))
                e.Handled = true;
        };
        Deactivated += (_, _) => CancelTimelineDrag();
        Closing += (_, _) => CancelTimelineDrag();
    }
}
