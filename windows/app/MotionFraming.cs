using System;
using System.Windows;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    FrameworkElement SlotControls(Layer layer, ProjectAsset asset, MotionSlot initial)
    {
        void Edit(Func<MotionSlot, MotionSlot> edit, bool preview)
        {
            void Apply() => layer.SlotOverride = edit(layer.SlotOverride ?? initial);
            if (preview) PreviewScene(Apply); else LayerChanged(Apply, false);
        }
        FrameworkElement Slide(string name, double value, double min, double max, Func<MotionSlot, double, MotionSlot> set) =>
            DS.BarSlider(name, value, min, max, .005, n => $"{n:P1}", n => Edit(s => set(s,n), false),
                onPreview: n => Edit(s => set(s,n), true));
        var position = initial.ContentPosition ?? new MotionPoint(.5, .5);
        return DS.Disclosure(Text("动效中的摄像头", "Camera in motion"), "", () => DS.Section(null,
        [
            DS.ToggleRow(Text("跟随模板取景", "Use camera slot"), !layer.IgnoreSlot, on => LayerChanged(() => layer.IgnoreSlot = !on)),
            Slide(Text("水平位置", "Horizontal"), initial.X, 0, Math.Max(0,1 - initial.Width), (s,n) => s with { X = n }),
            Slide(Text("垂直位置", "Vertical"), initial.Y, 0, Math.Max(0,1 - initial.Height), (s,n) => s with { Y = n }),
            Slide(Text("圆角", "Corners"), initial.Radius, 0, .5, (s,n) => s with { Radius = n }),
            Slide(Text("画面放大", "Fill zoom"), initial.ContentScale ?? 1, 1, 4, (s,n) => s with { ContentScale = n }),
            Slide(Text("水平取景", "Pan X"), position.X, 0, 1, (s,n) => s with { ContentPosition = (s.ContentPosition ?? position) with { X = n } }),
            Slide(Text("垂直取景", "Pan Y"), position.Y, 0, 1, (s,n) => s with { ContentPosition = (s.ContentPosition ?? position) with { Y = n } }),
            DS.PillButton(Text("还原取景", "Reset framing"), () => LayerChanged(() =>
            {
                layer.SlotOverride = asset.CameraSlot == null ? initial with { ContentScale = null, ContentPosition = null } : null;
                layer.BehindCamera = asset.CameraSlot?.AboveGraphics ?? initial.AboveGraphics;
                layer.IgnoreSlot = false;
            }), "refresh")
        ], false));
    }
}
