// ZoomBezierCurve and the normalized spring follow DogSC RecorderCore (MIT).
using System;

namespace DogSC;

public sealed record ZoomCurve
{
    public string Preset { get; init; } = "spring";
    public double X1 { get; init; } = .65;
    public double Y1 { get; init; }
    public double X2 { get; init; } = .35;
    public double Y2 { get; init; } = 1;
    public double Mass { get; init; } = 2.4;
    public double Stiffness { get; init; } = 210;
    public double Damping { get; init; } = 42;
    internal static readonly ZoomCurve Legacy = new() { Preset = "cubic" };
    internal ZoomCurve Normalize() => this with
    {
        X1 = Math.Clamp(X1, 0, 1), X2 = Math.Clamp(X2, 0, 1), Y1 = Math.Clamp(Y1, 0, 1), Y2 = Math.Clamp(Y2, 0, 1),
        Mass = Math.Clamp(Mass, .01, 100), Stiffness = Math.Clamp(Stiffness, .01, 10_000), Damping = Math.Clamp(Damping, .01, 1000),
        Preset = Preset is "linear" or "quadratic" or "quintic" or "custom" or "spring" ? Preset : "cubic"
    };

    internal double At(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        return Preset switch
        {
            "linear" => t,
            "quadratic" => Composer.CubicBezierEase(t, .45, 0, .55, 1),
            "quintic" => Composer.CubicBezierEase(t, .82, 0, .18, 1),
            "custom" => Composer.CubicBezierEase(t, X1, Y1, X2, Y2),
            "spring" => Spring(t),
            _ => Composer.CubicBezierEase(t)
        };
    }
    double Spring(double t)
    {
        double mass = Math.Max(.01, Mass), stiffness = Math.Max(.01, Stiffness);
        double omega = Math.Sqrt(stiffness / mass);
        double z = Math.Min(.9999, Math.Max(.01, Damping) / (2 * Math.Sqrt(stiffness * mass)));
        double freq = omega * Math.Sqrt(1 - z * z);
        double Response(double s) => 1 - Math.Exp(-z * omega * s) *
            (Math.Cos(freq * s) + z * omega / freq * Math.Sin(freq * s));
        return Math.Clamp(Response(t * .72) / Math.Max(1e-12, Response(.72)), 0, 1);
    }
}
