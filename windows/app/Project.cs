using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DogSC;

public sealed record Scene
{
    public string Background { get; set; } = "#173657";
    public string? Material { get; set; }
    public double MaterialScale { get; set; } = 1;
    public double MaterialOpacity { get; set; } = 1;
    public double Padding { get; set; } = .07;
    public double Radius { get; set; } = .025;
    public double Crop { get; set; }
    public double BorderWidth { get; set; }
    public string BorderColor { get; set; } = "#FFFFFF";
    public bool Shadow { get; set; } = true;
    public double ShadowStrength { get; set; } = .55;
    public bool Frame { get; set; }
    public string MockupStyle { get; set; } = "";
    public double Zoom { get; set; } = 1;
    public double EnterDuration { get; set; } = .7;
    public double ExitDuration { get; set; } = .7;
    public double FocusX { get; set; } = .5;
    public double FocusY { get; set; } = .5;
    public bool AutoZoom { get; set; } = true;
    public bool FollowCursor { get; set; }
    public string MotionMode { get; set; } = "zoom";
    public double Tilt { get; set; }
    public double TiltY { get; set; }
    public bool FocusBlur { get; set; }
    public bool Intro { get; set; }
    public string OpeningPreset { get; set; } = "converge";
    public double OpeningDuration { get; set; } = .7;
    public string Cursor { get; set; } = "Recorded";
    public double CursorScale { get; set; } = 1;
    public bool Clicks { get; set; } = true;
    public string ClickColor { get; set; } = "#5BDBF2";
    public bool HideIdle { get; set; }
    public double CursorOffset { get; set; }
    public string? BackgroundImage { get; set; }
    public double StickerX { get; set; } = .05;
    public double StickerY { get; set; } = .05;
    public double StickerSize { get; set; } = .22;
    public string? Sticker { get; set; }
    public bool CameraHidden { get; set; }
    public double CameraSize { get; set; } = .22;
    public string CameraCorner { get; set; } = "BR";
    public string CameraShape { get; set; } = "rounded";
    public double CameraRoundness { get; set; } = .25;
    public bool CameraMirror { get; set; }
    public bool CameraIntro { get; set; } = true;
    public double SystemVolume { get; set; } = 1;
    public bool SystemMuted { get; set; }
    public double MicVolume { get; set; } = 1;
    public bool MicMuted { get; set; }
}
public sealed record Clip(double Start, double End, double Speed, Scene Scene)
{
    [JsonIgnore] public double Length => (End - Start) / Speed;
    public override string ToString() => $"{Start:0.00} – {End:0.00} s    ·    {Speed:0.##}×";
}
public sealed class Project
{
    public int Version { get; set; } = 1;
    public string? Title { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Duration { get; set; }
    public double AudioLead { get; set; }
    public string Ratio { get; set; } = "Source";
    public List<Clip> Clips { get; set; } = [];
    public List<EffectSpan> Effects { get; set; } = [];
    public Scene SceneAt(Clip clip, double source)
    {
        var scene = clip.Scene;
        foreach (var e in Effects) if (source >= e.Start && source < e.End) scene = e.Apply(scene);
        return scene;
    }
    public EffectSpan? EffectAt(EffectKind kind, double t) => Effects.FindLast(e => e.Kind == kind && t >= e.Start && t < e.End);
    public double EffectStart(EffectKind kind, Clip clip, double t) => EffectAt(kind, t)?.Start ?? clip.Start;
    public List<double> Markers { get; set; } = [];
    [JsonIgnore] public string Folder { get; private set; } = "";
    [JsonIgnore] public string ProjectFileName { get; private set; } = "project.foxrec";
    [JsonIgnore] public string ProjectFile => Path.Combine(Folder, ProjectFileName);
    [JsonIgnore] public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Path.GetFileName(Folder) : Title!;
    [JsonIgnore] public string Media => Path.Combine(Folder, "screen.mp4");
    [JsonIgnore] public double Length => Clips.Sum(c => c.Length);
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static Project Create(string folder)
    {
        var meta = Tools.Probe(Path.Combine(folder, "screen.mp4"));
        var p = new Project { Folder = folder, Width = meta.W, Height = meta.H, Duration = meta.Seconds };
        var manualFile = Path.Combine(folder, "manual-focus.txt");
        bool manualMode = File.Exists(manualFile);
        p.Clips.Add(new(0, p.Duration, 1, new Scene { AutoZoom = !manualMode, FollowCursor = false }));
        if (manualMode)
        {
            double zoom = SettingsStore.ManualFocusZoom;
            foreach (var raw in File.ReadAllLines(manualFile))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var parts = line.Split(',');
                if (parts.Length < 2 ||
                    !double.TryParse(parts[0], CultureInfo.InvariantCulture, out double s) ||
                    !double.TryParse(parts[1], CultureInfo.InvariantCulture, out double e))
                    continue;
                s = Math.Clamp(s, 0, p.Duration);
                e = Math.Clamp(e, 0, p.Duration);
                if (e - s < 0.08) continue;
                p.Effects.Add(new EffectSpan
                {
                    Kind = EffectKind.Motion,
                    Start = s,
                    End = e,
                    Scene = new Scene
                    {
                        Zoom = zoom,
                        AutoZoom = false,
                        FollowCursor = true,
                        EnterDuration = 0.55,
                        ExitDuration = 0.55
                    }
                });
            }
        }
        var markerFile = Path.Combine(folder, "markers.txt");
        if (File.Exists(markerFile)) p.Markers = File.ReadAllLines(markerFile).Select(v => double.Parse(v, CultureInfo.InvariantCulture)).Where(t => t >= 0 && t <= p.Duration).ToList();
        p.Save(); return p;
    }
    public static Project Open(string file)
    {
        var full = Path.GetFullPath(file);
        var p = JsonSerializer.Deserialize<Project>(File.ReadAllText(full), Json) ?? throw new InvalidDataException("Empty project");
        p.Folder = Path.GetDirectoryName(full)!;
        p.ProjectFileName = Path.GetFileName(full);
        p.Effects = (p.Effects ?? []).Where(e => e != null && e.Scene != null).ToList();
        p.Markers ??= [];
        if (string.IsNullOrWhiteSpace(p.Ratio)) p.Ratio = "Source";
        if (p.Version != 1 || p.Width < 2 || p.Height < 2 || !File.Exists(p.Media) || p.Duration <= 0 ||
           p.Clips.Count == 0 || p.Clips.Any(c => c.Scene == null || c.Start < 0 || c.End > p.Duration + .001 || c.End <= c.Start || c.Speed < .25 || c.Speed > 4))
            throw new InvalidDataException("项目或原始素材无效");
        return p;
    }
    public Project Snapshot() => new()
    {
        Version = Version,
        Title = Title,
        Width = Width,
        Height = Height,
        Duration = Duration,
        AudioLead = AudioLead,
        Ratio = Ratio,
        Folder = Folder,
        ProjectFileName = ProjectFileName,
        Clips = Clips.Select(c => c with { Scene = c.Scene with { } }).ToList(),
        Effects = Effects.Select(e => e with { Scene = e.Scene with { } }).ToList(),
        Markers = [.. Markers]
    };
    public void Save()
    {
        var file = ProjectFile;
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json)); File.Move(temp, file, true);
    }
    public (int Index, double Source) Map(double time)
    {
        var t = Math.Clamp(time, 0, Length);
        for (int i = 0; i < Clips.Count; i++)
        {
            var c = Clips[i]; if (t < c.Length || i == Clips.Count - 1) return (i, Math.Clamp(c.Start + t * c.Speed, c.Start, c.End));
            t -= c.Length;
        }
        throw new InvalidDataException();
    }
    public double Begin(int i) => Clips.Take(i).Sum(c => c.Length);
    public void Split(double t)
    {
        var (i, s) = Map(t); var c = Clips[i];
        if (s - c.Start < .033 || c.End - s < .033) return;
        Clips[i] = c with { End = s }; Clips.Insert(i + 1, c with { Start = s, Scene = c.Scene with { } });
    }
    public (int W, int H) Size(int height)
    {
        var ratio = Ratio switch { "16:9" => 16d / 9, "9:16" => 9d / 16, "1:1" => 1, "4:3" => 4d / 3, _ => Width / (double)Height };
        var h = height == 0 ? Height : height;
        if (ratio < 1 && height > 0) return (h, 2 * (int)Math.Round(h / ratio / 2));
        return (Math.Max(2, 2 * (int)Math.Round(h * ratio / 2)), h);
    }
    public string? Asset(string? name) => !string.IsNullOrEmpty(name) && Path.GetFileName(name) == name ? Path.Combine(Folder, name) : null;
}
public readonly record struct CursorSample(double T, double X, double Y, int Buttons, bool Visible, string Shape);
public sealed class PointerTrack
{
    readonly List<CursorSample> points = [];
    readonly List<double> motion = [], clicks = [];
    readonly List<(double Start, double End, double X, double Y)> groups = [];
    readonly List<(double T, double X, double Y)> smoothCursor = [];
    public PointerTrack(string folder)
    {
        var path = Path.Combine(folder, "pointer.csv"); if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var a = line.Split(','); if (a.Length != 6) continue;
            if (!double.TryParse(a[0], CultureInfo.InvariantCulture, out var t) ||
               !double.TryParse(a[1], CultureInfo.InvariantCulture, out var x) || !double.TryParse(a[2], CultureInfo.InvariantCulture, out var y) || !int.TryParse(a[3], out var buttons)) continue;
            var p = new CursorSample(t, x, y, buttons, a[4] == "1", a[5]); var previous = points.Count > 0 ? points[^1] : default;
            if (p.Visible && (p.Buttons & ~previous.Buttons) != 0) clicks.Add(t);
            if (Math.Abs(p.X - previous.X) + Math.Abs(p.Y - previous.Y) > .001 || p.Buttons != previous.Buttons) motion.Add(t);
            points.Add(p);
        }
        // Precompute deterministic smoothly damped cursor trajectory for FollowCursor tracking
        if (points.Count > 0)
        {
            var firstVis = points.FirstOrDefault(pt => pt.Visible);
            double cx = firstVis.Visible ? firstVis.X : 0.5;
            double cy = firstVis.Visible ? firstVis.Y : 0.5;
            double prevT = points[0].T;
            foreach (var p in points)
            {
                if (p.Visible)
                {
                    double dt = Math.Clamp(p.T - prevT, 0, 0.5);
                    double dx = p.X - cx, dy = p.Y - cy;
                    if (Math.Sqrt(dx * dx + dy * dy) > 0.025)
                    {
                        double alpha = 1.0 - Math.Exp(-dt / 0.14);
                        cx += dx * alpha;
                        cy += dy * alpha;
                    }
                }
                prevT = p.T;
                smoothCursor.Add((p.T, Math.Clamp(cx, 0, 1), Math.Clamp(cy, 0, 1)));
            }
        }
        // Match RecorderCore's temporal groups, spatial safe area, and activity hold.
        for (int first = 0; first < clicks.Count;)
        {
            int last = first;
            while (last + 1 < clicks.Count && clicks[last + 1] - clicks[last] <= 1.4) last++;
            var start = Math.Max(groups.Count == 0 ? 0 : groups[^1].End + .7, clicks[first] - .7 * .18);
            var end = Math.Max(start + .7, clicks[last] + .9);
            var next = last + 1 < clicks.Count ? clicks[last + 1] - .7 * .18 : double.PositiveInfinity;
            var activity = clicks[last];
            for (int m = Before(motion, activity, x => x) + 1; m < motion.Count && motion[m] < next && motion[m] - activity <= 1.4; m++)
            {
                activity = motion[m]; end = Math.Max(end, activity + .55);
            }
            var location = points[Before(points, clicks[first], p => p.T)];
            double left = location.X, right = left, top = location.Y, bottom = top;
            for (int k = first + 1; k <= last; k++)
            {
                var sample = points[Before(points, clicks[k], p => p.T)];
                double l = Math.Min(left, sample.X), r = Math.Max(right, sample.X);
                double u = Math.Min(top, sample.Y), d = Math.Max(bottom, sample.Y);
                if (r - l > .50 / 1.6 || d - u > .70 / 1.6) break;
                left = l; right = r; top = u; bottom = d;
            }
            groups.Add((start, Math.Min(end, next), Math.Clamp((left + right) / 2, .12, .88), Math.Clamp((top + bottom) / 2, .12, .88)));
            first = last + 1;
        }
    }
    static int Before<T>(List<T> list, double time, Func<T, double> key)
    {
        int lo = 0, hi = list.Count; while (lo < hi) { int m = (lo + hi) / 2; if (key(list[m]) <= time) lo = m + 1; else hi = m; }
        return lo - 1;
    }
    public (CursorSample P, double SinceClick, double Idle, double Zoom, double FocusX, double FocusY) At(double t)
    {
        int i = Before(points, t, p => p.T); var p = i < 0 ? default : points[i];
        int c = Before(clicks, t, x => x), m = Before(motion, t, x => x), g = Before(groups, t, x => x.Start);
        double z = 0, fx = .5, fy = .5;
        if (g >= 0)
        {
            var v = groups[g]; double phase = Math.Clamp(Math.Min((t - v.Start) / .7, (v.End + .7 - t) / .7), 0, 1);
            z = phase * phase * (3 - 2 * phase);
            fx = v.X; fy = v.Y;
            if (p.Visible) { fx = Math.Clamp(fx, p.X - .17, p.X + .17); fy = Math.Clamp(fy, p.Y - .23, p.Y + .23); }
        }
        return (p, c < 0 ? 999 : t - clicks[c], m < 0 ? t : t - motion[m], z, fx, fy);
    }
    public (double X, double Y) SmoothCursorAt(double t)
    {
        if (smoothCursor.Count == 0) return (0.5, 0.5);
        int i = Before(smoothCursor, t, s => s.T);
        if (i < 0) return (smoothCursor[0].X, smoothCursor[0].Y);
        if (i + 1 >= smoothCursor.Count) return (smoothCursor[^1].X, smoothCursor[^1].Y);
        var a = smoothCursor[i];
        var b = smoothCursor[i + 1];
        double dt = b.T - a.T;
        if (dt <= 1e-6) return (b.X, b.Y);
        double u = Math.Clamp((t - a.T) / dt, 0, 1);
        return (a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u);
    }
}
