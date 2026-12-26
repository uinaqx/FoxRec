using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DogSC;

internal sealed partial class Editor
{
    void VerifyAreaPicker(string output)
    {
        static void Check(bool ok, string reason) { if (!ok) throw new Exception("Area selection: " + reason); }
        Check(AreaGeometry.Pixel(320, 1536, 1920) == 400 && AreaGeometry.Pixel(950, 1280, 1920) == 1425 &&
            AreaGeometry.Pixel(-2, 1024, 2048) == 0 && AreaGeometry.Pixel(1030, 1024, 2048) == 2048, "DPI conversion");
        var start = new Desktop.Rect { L = 160, R = 800, T = 180, B = 540 };
        var right = AreaGeometry.Resize(start, 160, 180, 960, 540, true, false, 16d / 9, 1280, 720);
        Check(right is { L: 160, R: 960, T: 135, B: 585 }, "right edge grows about vertical centre");
        var top = AreaGeometry.Resize(start, 160, 540, 800, 270, false, true, 16d / 9, 1280, 720);
        Check(top is { L: 240, R: 720, T: 270, B: 540 }, "top edge grows about horizontal centre");
        var opposite = AreaGeometry.Resize(start, 640, 360, 0, 340, false, false, 16d / 9, 1280, 720);
        Check(opposite is { L: 0, R: 640, T: 0, B: 360 }, "flipped corner");
        static IEnumerable<TextBox> Fields(DependencyObject root)
        {
            if (root is TextBox field) yield return field;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var nested in Fields(VisualTreeHelper.GetChild(root, i))) yield return nested;
        }
        var display = new Desktop.Source("Sample", "monitor", IntPtr.Zero, new Desktop.Rect { R = 1024, B = 768 });
        foreach (bool cancel in new[] { false, true })
        {
            var picker = new AreaSelection(this, display, 60);
            Exception? issue = null;
            void Press(Key key) => picker.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(picker),
                Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try
                {
                    if (cancel) { Press(Key.Escape); return; }
                    ClickUi(picker, "area.preset.1");
                    var fields = Fields(picker).ToDictionary(AutomationProperties.GetAutomationId);
                    var w = fields["area.width"]; var h = fields["area.height"];
                    w.Focus(); w.Text = "800";
                    Check(h.Text == "450", "linked width");
                    Press(Key.Space);
                    Check(picker.IsVisible, "Space in pixel editor started a recording");
                    h.Text = "360";
                    Check(w.Text == "640", "linked height");
                    Press(Key.Enter);
                    Check(picker.IsVisible, "Enter in pixel editor confirmed the dialog");
                    CaptureUi((FrameworkElement)picker.Content, Path.Combine(output, "capture-area.png"));
                    ClickUi(picker, "area.lock");
                    w.Text = "2000"; ClickUi(picker, "area.confirm");
                    Check(picker.IsVisible, "accepted out-of-bounds width");
                    w.Text = "701"; h.Text = "443"; ClickUi(picker, "area.apply");
                    Check(w.Text == "700" && h.Text == "442", "unlocked size not rounded to even");
                    Check(Keyboard.FocusedElement == picker.Content, "canvas focus after apply"); Press(Key.Space);
                    Check(!picker.IsVisible, "Space did not confirm");
                }
                catch (Exception ex) { issue = ex; }
                finally { if (picker.IsVisible) picker.Close(); }
            }));
            var result = picker.Select();
            if (issue != null) throw issue;
            Check(cancel ? result == null : result is { L: 162, T: 163, R: 862, B: 605 }, "size, centre or cancellation");
        }
    }
}
