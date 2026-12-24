using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DogSC;

// Animations are applied to the new visual only. No delayed removal, stale
// hit targets, duplicate accessibility nodes or extra playback timers.
internal static class SurfaceMotion
{
    internal static bool Enabled => SystemParameters.ClientAreaAnimation;

    static DoubleAnimation Move(double from, double to, int ms) => new(from, to, TimeSpan.FromMilliseconds(ms))
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        FillBehavior = FillBehavior.Stop
    };
    internal static void Reveal(FrameworkElement target, int direction = 0, bool vertical = false)
    {
        if (!Enabled) return;
        target.BeginAnimation(UIElement.OpacityProperty, Move(.32, 1, 140));
        if (direction == 0) return;
        var shift = new TranslateTransform();
        target.RenderTransform = shift;
        shift.BeginAnimation(vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty,
            Move(12 * Math.Sign(direction), 0, 175));
    }

    internal static void Indicator(Border next, double delta)
    {
        if (!Enabled || !double.IsFinite(delta) || Math.Abs(delta) < .5) return;
        var shift = new TranslateTransform();
        next.RenderTransform = shift;
        shift.BeginAnimation(TranslateTransform.YProperty, Move(delta, 0, 175));
    }

    internal static void FitIsland(Border shell, double oldWidth)
    {
        if (!Enabled || oldWidth <= 0) return;
        shell.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double natural = shell.DesiredSize.Width - shell.Margin.Left - shell.Margin.Right;
        if (natural >= 1 && Math.Abs(natural - oldWidth) > .5)
            shell.BeginAnimation(FrameworkElement.WidthProperty, Move(oldWidth, natural, 175));
    }

    internal static void Record(FrameworkElement indicator)
    {
        if (!Enabled) return;
        var scale = new ScaleTransform();
        indicator.RenderTransformOrigin = new Point(.5, .5);
        indicator.RenderTransform = scale;
        var pulse = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        pulse.KeyFrames.Add(new LinearDoubleKeyFrame(.85, TimeSpan.Zero));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.48, TimeSpan.FromMilliseconds(100), new CubicEase { EasingMode = EasingMode.EaseOut }));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1, TimeSpan.FromMilliseconds(270), new CubicEase { EasingMode = EasingMode.EaseOut }));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }
}
