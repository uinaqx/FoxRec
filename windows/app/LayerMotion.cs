using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace DogSC;

// Source-local time keeps animation keys attached to the same frame when
// a layer is cut, moved, duplicated, frozen or retimed.
public readonly record struct LayerKey(double Time, double X, double Y, double Size, double Height,
    double Opacity, double Rotation)
{
    internal bool Valid => Time is >= 0 and < 1e9 && X is >= 0 and <= 1 && Y is >= 0 and <= 1 &&
        Size is > 0 and <= 2 && Height is > 0 and <= 2 && Opacity is >= 0 and <= 1 && Math.Abs(Rotation) <= 36000;
}

public sealed partial record Layer
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LayerKey[]? Keys { get; set; }
    public string Interpolation { get; set; } = "linear";
    public double Rotation { get; set; }
    public double BorderWidth { get; set; }
    public string BorderColor { get; set; } = "#FFFFFF";
    public double ShadowOpacity { get; set; }
    public double ShadowRadius { get; set; } = 30;
    public double ShadowOffsetX { get; set; }
    public double ShadowOffsetY { get; set; } = 12;
    public double BackdropBlur { get; set; }
    public bool BackdropBlurIncludesCamera { get; set; }
    public bool HidesScreen { get; set; }
    public bool HidesCamera { get; set; }
    public double? CornerPixels { get; set; }
    public string? Entrance { get; set; }
    public string? Exit { get; set; }
    public string AnimationCurve { get; set; } = "swift";
    public double EnterDuration { get; set; } = .45;
    public double ExitDuration { get; set; } = .3;
    public double Intensity { get; set; } = .55;
    public double SpotlightDimming { get; set; } = .72;
    public bool SourceAttached { get; set; }

    internal bool IsMask => Kind is "blur" or "spotlight" or "pixelate";
    internal bool ValidMotion()
    {
        if (Keys is { Length: > 20000 }) return false;
        if (Keys != null)
            for (int i = 0; i < Keys.Length; i++)
                if (!Keys[i].Valid || i > 0 && Keys[i - 1].Time >= Keys[i].Time) return false;
        return Math.Abs(Rotation) <= 36000 && ShadowRadius is >= 0 and <= 2000 && BackdropBlur is >= 0 and <= 500 &&
            Math.Abs(ShadowOffsetX) <= 10000 && Math.Abs(ShadowOffsetY) <= 10000 && BorderWidth is >= 0 and <= 500 &&
            EnterDuration is >= 0 and <= 3600 && ExitDuration is >= 0 and <= 3600 && (!SourceAttached || IsMask);
    }

    internal double KeyTime(double t) => Sample(Math.Clamp(t, Start, End));
    internal bool IsKey(double t)
    {
        double at = KeyTime(t);
        return Keys?.Any(k => Math.Abs(k.Time - at) < .0001) == true;
    }
    internal IEnumerable<double> VisibleKeys()
    {
        if (Keys == null || Frozen || Speed <= 0) yield break;
        foreach (var k in Keys)
        {
            double t = Start + (k.Time - Offset) / Speed;
            if (t >= Start - .00001 && t <= End + .00001) yield return Math.Clamp(t, Start, End);
        }
    }
    internal LayerKey Pose(double t)
    {
        double at = KeyTime(t);
        if (Keys is not { Length: > 0 } points) return new(at, X, Y, Size, Height, Opacity, Rotation);
        if (points[0].Time >= at) return points[0] with { Time = at };
        if (points[^1].Time <= at) return points[^1] with { Time = at };
        int left = 0, right = points.Length - 1;
        while (left + 1 < right)
        {
            int mid = (left + right) >> 1;
            if (points[mid].Time <= at) left = mid; else right = mid;
        }
        var a = points[left]; var b = points[right];
        double f = Ease((at - a.Time) / (b.Time - a.Time), Interpolation);
        double Blend(double from, double to) => from + (to - from) * f;
        return new(at, Blend(a.X, b.X), Blend(a.Y, b.Y), Blend(a.Size, b.Size), Blend(a.Height, b.Height),
            Blend(a.Opacity, b.Opacity), Blend(a.Rotation, b.Rotation));
    }

    internal void SetPose(LayerKey pose, bool create = false)
    {
        if (!pose.Valid) return;
        if (!create && Keys is not { Length: > 0 })
        {
            X = pose.X; Y = pose.Y; Size = pose.Size; Height = pose.Height; Rotation = pose.Rotation; Opacity = pose.Opacity;
            return;
        }
        var keys = (Keys ?? []).Where(k => Math.Abs(k.Time - pose.Time) >= .0001).ToList();
        if (keys.Count == 20000) return;
        keys.Insert(keys.FindLastIndex(k => k.Time < pose.Time) + 1, pose);
        Keys = keys.ToArray();
    }
    internal void ToggleKey(double t)
    {
        var pose = Pose(t);
        if (!IsKey(t)) { SetPose(pose, true); return; }
        Keys = Keys!.Where(k => Math.Abs(k.Time - pose.Time) >= .0001).ToArray();
        if (Keys.Length == 0) ClearKeys(t, pose);
    }
    internal void ClearKeys(double t, LayerKey? frame = null)
    {
        var pose = frame ?? Pose(t);
        Keys = null; SetPose(pose);
    }

    internal static double Ease(double f, string curve)
    {
        f = Math.Clamp(f, 0, 1);
        return curve switch
        {
            "smooth" => f * f * f * (f * (f * 6 - 15) + 10),
            "swift" => 1 - Math.Pow(1 - f, 4), "gentle" => 1 - Math.Pow(1 - f, 3),
            "hold" => f >= 1 ? 1 : 0, _ => f
        };
    }
    internal static string Opposite(string preset) => preset switch
    {
        "slideLeft" => "slideRight", "slideRight" => "slideLeft", "slideUp" => "slideDown", "slideDown" => "slideUp",
        "slideTopLeft" => "slideBottomRight", "slideBottomRight" => "slideTopLeft",
        "slideTopRight" => "slideBottomLeft", "slideBottomLeft" => "slideTopRight", _ => preset
    };

    internal (double Alpha, double Scale, double X, double Y) AppearanceAt(double t, LayerKey pose, bool suppressEntry = false)
    {
        if (!Animated) return (1, 1, 0, 0);
        if (Entrance == null && Exit == null)
        {
            double old = Composer.CubicBezierEase((suppressEntry ? End - t : Math.Min(t - Start, End - t)) / Math.Max(.00001, Math.Min(.38, (End - Start) / 2)));
            return (old, 1, 0, (1 - old) * .04);
        }
        string enter = Entrance ?? "none", exit = Exit ?? Opposite(enter);
        double a = enter == "none" ? 0 : EnterDuration, b = exit == "none" ? 0 : ExitDuration;
        double factor = a + b <= End - Start ? 1 : (End - Start) / Math.Max(.00001, a + b);
        double fi = !suppressEntry && a > 0 ? Math.Clamp((t - Start) / (a * factor), 0, 1) : 1;
        double fo = b > 0 ? Math.Clamp((End - t) / (b * factor), 0, 1) : 1;
        string mode = fi < fo ? enter : exit;
        double p = Ease(Math.Min(fi, fo), AnimationCurve);
        double extent = Math.Max(.85, pose.Size / 2 + .06);
        double dx = mode switch
        {
            "slideLeft" or "slideTopLeft" or "slideBottomLeft" => -extent - pose.X,
            "slideRight" or "slideTopRight" or "slideBottomRight" => 1 + extent - pose.X, _ => 0
        };
        double dy = mode switch
        {
            "slideUp" or "slideTopLeft" or "slideTopRight" => -extent - pose.Y,
            "slideDown" or "slideBottomLeft" or "slideBottomRight" => 1 + extent - pose.Y, _ => 0
        };
        return (p, mode == "pop" ? .72 + p * .28 : 1, dx * (1 - p), dy * (1 - p));
    }
}
