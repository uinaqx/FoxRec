using System;
using System.Collections.Generic;

namespace DogSC;

public sealed partial class PointerTrack
{
    // Keep one shared string per shape even on multi-hour 60 fps takes.
    static string Shape(ReadOnlySpan<char> value) => value switch
    {
        "text" => "text", "cross" => "cross", "hand" => "hand", "open" => "open",
        "grab" => "grab", "no" => "no", "Dot" => "Dot", "move" => "move",
        "ew" => "ew", "ns" => "ns", "nesw" => "nesw", "nwse" => "nwse",
        "wait" => "wait", "busy" => "busy", "help" => "help", _ => "arrow"
    };

    internal static double ClickDuration(string style) => style switch
    {
        "ripple" => .36, "glow" => .32, "pulse" => .38, "burst" => .22, "none" => 0, _ => .36
    };
    internal static double PressScale(double since)
    {
        if (since is < 0 or >= .26) return 1;
        if (since < .08) return .82 + .18 * Math.Pow(1 - since / .08, 2);
        double q = (since - .08) / .18 - 1;
        return 1 + .18 * q * q * (2.2 * q + 1.2);
    }

    readonly record struct Location(double X, double Y);
    static Location Mix(Location a, Location b, double f) => new(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
    static Location AtPoint(CursorSample value) => new(value.X, value.Y);
    static bool Continuous(CursorSample a, CursorSample b)
    {
        double gap = b.T - a.T, dx = b.X - a.X, dy = b.Y - a.Y;
        return a.Visible && b.Visible && gap > 0 && (gap <= .12 || gap <= .5 && dx * dx + dy * dy <= .0009);
    }
    Location Slope(int i)
    {
        var p = points[i];
        int left = i - 1, right = i + 1;
        while (left >= 0 && points[left].T >= p.T) left--;
        while (right < points.Count && points[right].T <= p.T) right++;
        var a = left >= 0 ? points[left] : p;
        var b = right < points.Count ? points[right] : p;
        bool incoming = Continuous(a, p), outgoing = Continuous(p, b);
        double dt = p.T - a.T, next = b.T - p.T;
        double Axis(double first, double center, double last)
        {
            if (!incoming) return outgoing ? (last - center) / next : 0;
            if (!outgoing) return (center - first) / dt;
            double before = (center - first) / dt, after = (last - center) / next;
            if (before * after <= 0) return 0;
            double u = 2 * next + dt, v = next + 2 * dt;
            return (u + v) / (u / before + v / after);
        }
        return new(Axis(a.X, p.X, b.X), Axis(a.Y, p.Y, b.Y));
    }

    Location Interpolate(int i, double time, string mode)
    {
        var a = points[i];
        if (i == points.Count - 1 || !Continuous(a, points[i + 1])) return AtPoint(a);
        var b = points[i + 1];
        double dt = b.T - a.T, f = Math.Clamp((time - a.T) / dt, 0, 1);
        if (mode == "none") return Mix(AtPoint(a), AtPoint(b), f);
        var m0 = Slope(i); var m1 = Slope(i + 1);
        double strength = dt * (mode == "medium" ? .78 : 1);
        double Axis(double x, double y, double dx, double dy)
        {
            double value = x + (y - x) * f * f * (3 - 2 * f) + f * (1 - f) * ((1 - f) * dx - f * dy) * strength;
            return Math.Clamp(value, Math.Min(x, y), Math.Max(x, y));
        }
        return new(Axis(a.X, b.X, m0.X, m1.X), Axis(a.Y, b.Y, m0.Y, m1.Y));
    }

    const int Frequency = 240, BlockSeconds = 4, Margin = Frequency;
    readonly record struct SpringConfig(long Block, double Mass, double Stiffness, double Damping);
    readonly Dictionary<SpringConfig, Location[]> pages = new();
    readonly Queue<SpringConfig> order = new();

    // Bidirectional spring smoothing, computed in small overlapping blocks.
    // Seek time and memory stay bounded independently of take duration.
    Location[] BuildPage(SpringConfig config)
    {
        var values = new Location[Frequency * BlockSeconds + Margin * 2 + 1];
        double begin = config.Block * BlockSeconds - 1;
        int index = Math.Max(0, Before(points, begin, a => a.T));
        Location pos = AtPoint(points[index]), stable = pos, velocity = default;
        double spring = config.Stiffness * 4 / config.Mass;
        double damping = config.Damping * 2 / config.Mass;
        Location Step(Location goal)
        {
            velocity = new(velocity.X + ((goal.X - pos.X) * spring - velocity.X * damping) / Frequency,
                velocity.Y + ((goal.Y - pos.Y) * spring - velocity.Y * damping) / Frequency);
            return pos = new(Math.Clamp(pos.X + velocity.X / Frequency, 0, 1), Math.Clamp(pos.Y + velocity.Y / Frequency, 0, 1));
        }
        for (int j = 0; j < values.Length; ++j)
        {
            double t = begin + j / (double)Frequency;
            bool jump = false;
            while (index + 1 < points.Count && points[index + 1].T <= t)
            {
                jump |= !Continuous(points[index], points[index + 1]) && points[index + 1].T > points[index].T;
                index++;
            }
            var target = Interpolate(index, t, "none");
            double x = target.X - stable.X, y = target.Y - stable.Y;
            if (x * x + y * y >= .00035 * .00035) stable = target;
            if (jump) { velocity = default; pos = stable = target; }
            values[j] = Step(stable);
        }
        velocity = default;
        for (int j = values.Length - 2; j >= 0; --j)
        {
            var target = values[j];
            if (Math.Abs(target.X - pos.X) + Math.Abs(target.Y - pos.Y) > .3)
            { velocity = default; pos = target; }
            values[j] = Step(target);
        }
        return values;
    }

    Location Smooth(double time, Scene scene)
    {
        long block = (long)Math.Floor(time / BlockSeconds);
        var spec = new SpringConfig(block, Math.Clamp(scene.CursorMass, 1, 8),
            Math.Clamp(scene.CursorStiffness, 75, 1100), Math.Clamp(scene.CursorDamping, 10, 140));
        Location[] page;
        lock (pages)
        {
            if (!pages.TryGetValue(spec, out page!))
            {
                if (pages.Count >= 24) pages.Remove(order.Dequeue());
                pages.Add(spec, page = BuildPage(spec)); order.Enqueue(spec);
            }
        }
        double v = Math.Clamp((time - block * BlockSeconds) * Frequency, 0, BlockSeconds * Frequency);
        int offset = (int)v;
        return Mix(page[Margin + offset], page[Margin + offset + 1], v - offset);
    }

    Location Resolve(int i, double t, Scene s)
    {
        if (s.CursorMotion != "smooth") return Interpolate(i, t, s.CursorMotion);
        var p = points[i];
        if (i + 1 < points.Count && !Continuous(p, points[i + 1]) && t - p.T > .12) return AtPoint(p);
        var smooth = Smooth(t, s);
        int click = Before(clicks, t, a => a);
        if (click + 1 < clicks.Count && (click < 0 || clicks[click + 1] - t < t - clicks[click])) click++;
        if (click < 0) return smooth;
        double at = clicks[click], distance = Math.Abs(t - at);
        double range = .18;
        if (at < t && click + 1 < clicks.Count) range = Math.Min(range, (clicks[click + 1] - at) / 2);
        if (at > t && click > 0) range = Math.Min(range, (at - clicks[click - 1]) / 2);
        if (distance >= range || range <= 0) return smooth;
        var target = points[Before(points, at, a => a.T)];
        var anchor = Smooth(at, s);
        double gain = 1 - Layer.Ease(distance / range, "smooth");
        return new(Math.Clamp(smooth.X + gain * (target.X - anchor.X), 0, 1), Math.Clamp(smooth.Y + gain * (target.Y - anchor.Y), 0, 1));
    }

    internal (CursorSample Sample, double Degrees) Display(double time, Scene s)
    {
        int i = Before(points, time, a => a.T);
        if (i < 0 || !points[i].Visible || points.Count == 1) return (i < 0 ? default : points[i], 0);
        var pos = Resolve(i, time, s);
        var sample = points[i] with { X = pos.X, Y = pos.Y };
        if (s.CursorMotion == "none" || s.CursorTilt <= 0) return (sample, 0);
        var (delta, amplitude, weight, response) = s.CursorMotion switch
        {
            "medium" => (.065, 8, .24, .22), "rapid" => (.05, 7, .12, .28), _ => (.08, 9, .38, .18)
        };
        int j = Before(points, time - delta, a => a.T), k = Before(points, time - delta * 2, a => a.T);
        if (k < 0 || !points[j].Visible || !points[k].Visible) return (sample, 0);
        var a = Resolve(j, time - delta, s); var b = Resolve(k, time - delta * 2, s);
        double dx = ((pos.X - a.X) * (1 - weight) + (a.X - b.X) * weight) / delta;
        double dy = ((pos.Y - a.Y) * (1 - weight) + (a.Y - b.Y) * weight) / delta;
        double velocity = Math.Sqrt(dx * dx + dy * dy);
        double strength = Math.Clamp(s.CursorTilt, 2, 4), threshold = .006 / strength;
        if (velocity <= threshold) return (sample, 0);
        double f = Math.Clamp((velocity - threshold) / (response / strength), 0, 1);
        double torque = (dx - dy) / (Math.Sqrt(2) * velocity);
        double decay = Math.Clamp(1 - (time - sample.T) / .18, 0, 1);
        return (sample, -amplitude * (.35 + .65 * strength) * f * f * (3 - 2 * f) * torque * decay);
    }
}
