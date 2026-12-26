using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace DogSC;

internal sealed partial class Editor
{
    static double SegmentWidth(double pixels) => Math.Max(1, pixels - Math.Min(2, pixels * .18));
    readonly Border splitMark = new()
    {
        Width = 4, Background = DS.Highlight, CornerRadius = new CornerRadius(2),
        BorderThickness = new Thickness(.7), BorderBrush = DS.PanelRaised,
        IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    readonly DispatcherTimer splitTimer = new() { Interval = TimeSpan.FromMilliseconds(440) };
    double splitTime;
    string? splitRevision;

    void InstallSplitFeedback()
    {
        timelineOverlay.Children.Add(splitMark);
        splitTimer.Tick += (_, _) => HideSplitFeedback();
        Closed += (_, _) => splitTimer.Stop();
    }
    void HideSplitFeedback()
    {
        splitTimer.Stop();
        splitMark.Visibility = Visibility.Collapsed;
        splitMark.BeginAnimation(OpacityProperty, null);
        splitRevision = null;
    }
    void ShowSplit(double time)
    {
        splitTimer.Stop();
        splitTime = time; splitRevision = revision;
        splitMark.Visibility = Visibility.Visible;
        PositionSplitFeedback();
        splitMark.BeginAnimation(OpacityProperty, null);
        if (SystemParameters.ClientAreaAnimation)
            splitMark.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(320))
                { BeginTime = TimeSpan.FromMilliseconds(120) });
        splitTimer.Start();
    }
    void PositionSplitFeedback()
    {
        if (splitRevision == null) return;
        if (doc == null || revision != splitRevision) { HideSplitFeedback(); return; }
        splitMark.Height = Math.Max(48, filmTracks.ActualHeight - 20);
        Canvas.SetLeft(splitMark, splitTime / Math.Max(.001, doc.Length) * TrackWidth() - splitMark.Width / 2);
        Canvas.SetTop(splitMark, 18);
    }
}
