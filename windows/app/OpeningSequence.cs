// Motion constants and easing adapted from DogSC RecorderCore under MIT.
using System;
using System.IO;
using System.Linq;
using SkiaSharp;

namespace DogSC;

internal readonly record struct OpeningPose(double Opacity, double Scale, double X, double Y,
    double RotateX = 0, double RotateY = 0, double Perspective = 0)
{
    internal static readonly OpeningPose Rest = new(1, 1, 0, 0);
    internal SKRect Move(SKRect r, float w, float h)
    {
        if (this == Rest) return r;
        r.Inflate((float)(r.Width * (Scale - 1) / 2), (float)(r.Height * (Scale - 1) / 2));
        r.Offset((float)(w * X), (float)(h * Y));
        return r;
    }
}

public sealed record OpeningSequence
{
    internal static readonly string[] Elements = ["screen", "camera", "stickers"];
    public bool Enabled { get; init; }
    public string Preset { get; init; } = "light3D";
    public string Curve { get; init; } = "swift";
    public double Duration { get; init; } = 2.2;
    public double Stagger { get; init; } = .16;
    public string[] Order { get; init; } = [..Elements];
    public string[] Included { get; init; } = [..Elements];

    internal double MaxGap(int count) => count <= 1 ? 1.2 : Math.Clamp((Duration - .18) / (count - 1), 0, 1.2);

    internal OpeningSequence Normalize()
    {
        string[] order = (Order ?? []).Concat(Elements).Where(Elements.Contains).Distinct().ToArray();
        string[] included = (Included ?? Elements).Where(Elements.Contains).Distinct().ToArray();
        var normalized = this with
        {
            Duration = double.IsFinite(Duration) ? Math.Clamp(Duration, .4, 8) : 2.2,
            Order = order, Included = included,
            Preset = Preset is "converge" or "sideSlide" ? Preset : "light3D",
            Curve = Curve is "smooth" or "gentle" ? Curve : "swift"
        };
        return normalized with { Stagger = Math.Clamp(double.IsFinite(Stagger) ? Stagger : .16, 0, normalized.MaxGap(included.Length)) };
    }
    internal string[] Participants(Project p)
    {
        if (p.Clips.Count == 0) return [];
        var first = p.Clips[0];
        bool camera = !first.Scene.CameraHidden && File.Exists(p.Track(first, "camera.mp4"));
        bool stickers = first.Scene.Sticker != null || p.Layers.Any(l => l.Kind == "image" && l.Start <= .0001 && l.End > .0001);
        return Order.Where(e => Included.Contains(e) && (e == "screen" || e == "camera" && camera || e == "stickers" && stickers)).ToArray();
    }
    internal (double Start, double End) Window(int i, int count)
    {
        double gap = Math.Min(Stagger, MaxGap(count));
        double duration = Math.Max(.18, Duration - gap * Math.Max(0, count - 1));
        return (i * gap, i * gap + duration);
    }

    internal OpeningPose At(string element, string[] members, double time)
    {
        if (!Enabled || time >= Duration) return OpeningPose.Rest;
        int index = Array.IndexOf(members, element);
        if (index == -1) return OpeningPose.Rest;
        var window = Window(index, members.Length);
        double f = Math.Clamp((time - window.Start) / (window.End - window.Start), 0, 1);
        if (f >= 1) return OpeningPose.Rest;
        double eased = Layer.Ease(f, Curve);
        double remaining = 1 - eased, rotation = Math.Pow(1 - f, 1.5);
        double overshoot = Math.Clamp(1 + 1.35 * Math.Pow(f - 1, 3) + .35 * Math.Pow(f - 1, 2), 0, 1.04);
        (double start, double dx, double dy) = (Preset, element) switch
        {
            ("converge", "screen") => (.72, -1.05, -.62),
            ("converge", "camera") => (.58, 1.12, .72),
            ("converge", _) => (.62, -1.30, -.70),
            ("sideSlide", "screen") => (.94, -1.12, 0d),
            ("sideSlide", "camera") => (.88, 1.15, 0d),
            ("sideSlide", _) => (.90, -1.35, 0d),
            ("light3D", "screen") => (.80, -1.05, .08),
            ("light3D", "camera") => (.72, 1.10, .16),
            _ => (.76, -1.30, -.12)
        };
        double axis = Preset == "light3D" && element == "screen" ? rotation : 0;
        return new(Layer.Ease(Math.Min(1, f * 1.65), Curve), start + (overshoot - start) * eased,
            dx * remaining, dy * remaining, 9 * axis, -22 * axis, .72 * axis);
    }
}

internal sealed partial class Composer
{
    string[]? openingElements;
    OpeningSequence? activeOpening;
    OpeningPose Entrance(string part, double timeline)
    {
        if (project.Opening is not { Enabled: true } opening || timeline >= opening.Duration) return OpeningPose.Rest;
        if (!ReferenceEquals(opening, activeOpening))
        {
            activeOpening = opening;
            openingElements = opening.Participants(project);
        }
        return opening.At(part, openingElements!, timeline);
    }
}
