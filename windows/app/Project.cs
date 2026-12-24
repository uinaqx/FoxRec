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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ColorGrade? Grade { get; set; }
    public string Background { get; set; } = "#173657";
    public string? Material { get; set; }
    public double MaterialScale { get; set; } = 1;
    public double MaterialOpacity { get; set; } = 1;
    public bool ScreenHidden { get; set; }
    public double Padding { get; set; } = .07;
    public double Radius { get; set; } = .025;
    public double Crop { get; set; }
    public double CropLeft { get; set; }
    public double CropTop { get; set; }
    public double CropRight { get; set; }
    public double CropBottom { get; set; }
    public double ContentScale { get; set; } = 1;
    public double ContentX { get; set; } = .5;
    public double ContentY { get; set; } = .5;
    public double BackgroundBlur { get; set; }
    public double FrameScale { get; set; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FrameAppearance? FrameDetail { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BrowserAddress { get; set; }
    public double BorderOpacity { get; set; } = 220d / 255;
    public string FrameTitle { get; set; } = "";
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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClickFocus { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ZoomCurve? ZoomEasing { get; set; }
    public string MotionMode { get; set; } = "zoom";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ZoomOverlay { get; set; }
    public double Tilt { get; set; }
    public double TiltY { get; set; }
    // Pre-0.5 edits used one lens for zoom and tilt. Preserve those edits
    // until a user creates an independent screen motion or opts into it.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MovesCard { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Roll { get; set; }
    public double Perspective { get; set; } = .65;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DynamicTilt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScreenPose? FrozenScreen { get; set; }
    public bool PushIn { get; set; }
    public double FocusRadius { get; set; } = .2;
    public double FocusStrength { get; set; } = .5;
    public bool FocusBlur { get; set; }
    public bool Intro { get; set; }
    public string OpeningPreset { get; set; } = "converge";
    public double OpeningDuration { get; set; } = .7;
    public string Cursor { get; set; } = "Recorded";
    public double CursorScale { get; set; } = 1;
    public string CursorMotion { get; set; } = "smooth";
    public double CursorTilt { get; set; } = 2;
    public double CursorMass { get; set; } = 2.8;
    public double CursorStiffness { get; set; } = 450;
    public double CursorDamping { get; set; } = 66;
    public bool Clicks { get; set; } = true;
    public string ClickColor { get; set; } = "#5BDBF2";
    public string ClickStyle { get; set; } = "ripple";
    public double ClickOpacity { get; set; } = .82;
    public double ClickScale { get; set; } = 1;
    public double IdleDelay { get; set; } = 1.5;
    public bool PressOnClick { get; set; } = true;
    public bool HideIdle { get; set; }
    public double CursorOffset { get; set; }
    public string? BackgroundImage { get; set; }
    public double StickerX { get; set; } = .05;
    public double StickerY { get; set; } = .05;
    public double StickerSize { get; set; } = .22;
    public string? Sticker { get; set; }
    public bool CameraFullscreen { get; set; }
    // Camera-only takes from earlier versions were always fullscreen even
    // though CameraFullscreen was reserved for the separate camera track.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PrimaryInset { get; set; }
    public double CameraBorder { get; set; }
    public double CameraShadow { get; set; }
    public bool CameraHidden { get; set; }
    public double CameraSize { get; set; } = .22;
    // Existing projects use a width fraction and normalized centre. The
    // DogSC model uses short-side height and position along the free space.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CameraDocked { get; set; }
    public double CameraScaleDuringZoom { get; set; } = 1;
    public double CameraOpacity { get; set; } = 1;
    public double CameraEnterDuration { get; set; }
    public double CameraExitDuration { get; set; }
    public string CameraCorner { get; set; } = "BR";
    public string CameraShape { get; set; } = "rounded";
    public double CameraRoundness { get; set; } = .25;
    public bool CameraMirror { get; set; }
    public double CameraX { get; set; } = -1;
    public double CameraY { get; set; } = -1;
    public double CameraPanX { get; set; } = .5;
    public double CameraPanY { get; set; } = .5;
    public double CameraZoom { get; set; } = 1;
    public double CameraBeauty { get; set; }
    public double CameraLight { get; set; }
    public double CameraLead { get; set; }
    public bool CameraIntro { get; set; } = true;
    public double SystemVolume { get; set; } = 1;
    public bool SystemMuted { get; set; }
    public double MicVolume { get; set; } = 1;
    public bool MicMuted { get; set; }
}
public sealed record Clip(double Start, double End, double Speed, Scene Scene)
{
    // SourceId selects a media folder. Group scopes source-time effects and
    // Lineage tracks surviving ranges when an edit splits or retimes a clip.
    public Guid SourceId { get; init; }
    public Guid Group { get; init; }
    public Guid Lineage { get; init; } = Guid.NewGuid();
    public double? FreezeFrame { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PrimaryCamera { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Layer? OverlayOrigin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlainInsert { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsGap { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SoundBinding? SoundBinding { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExternalMix { get; init; }
    [JsonIgnore] internal bool AudioInLayers => SoundBinding != null || ExternalMix;
    [JsonIgnore] public bool Frozen => IsGap || FreezeFrame.HasValue;
    public double Sample(double source) => FreezeFrame ?? source;
    [JsonIgnore] public double Length => (End - Start) / Speed;
    internal bool CanCut(double source, double frame) => frame > .000001 &&
        source - Start >= frame - .000001 && End - source >= frame - .000001;
    public override string ToString() => $"{Start:0.00} – {End:0.00} s    ·    {Speed:0.##}×";
}
public sealed partial class Project
{
    public int Version { get; set; } = 1;
    public string? Title { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VideoOutput? VideoExport { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Duration { get; set; }
    public double AudioLead { get; set; }
    public string Ratio { get; set; } = "Source";
    // null keeps the per-clip entrance used by earlier Windows projects.
    public OpeningSequence? Opening { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SmoothCuts { get; set; }
    internal OpeningSequence OpeningStyle()
    {
        if (Opening != null) return Opening;
        return Clips.FirstOrDefault()?.Scene is { Intro: true } legacy
            ? new OpeningSequence { Enabled = true, Duration = legacy.OpeningDuration, Preset = legacy.OpeningPreset,
                Included = ["screen"] }.Normalize() : new();
    }
    public List<Clip> Clips { get; set; } = [];
    public List<EffectSpan> Effects { get; set; } = [];
    public Scene SceneAt(Clip clip, double source)
    {
        if (clip.IsGap) return GapScene();
        var scene = clip.Scene;
        foreach (var e in Effects) if (clip.Group == e.Group && source >= e.Start && source < e.End) scene = e.Apply(scene);
        return scene;
    }
    public EffectSpan? EffectAt(EffectKind kind, double t, Guid group = default)
    {
        for (int i = Effects.Count - 1; i >= 0; --i)
        {
            var e = Effects[i];
            if (e.Group == group && e.Kind == kind && !e.IsIndependentMotion && t >= e.Start && t < e.End) return e;
        }
        return null;
    }
    public double EffectStart(EffectKind kind, Clip clip, double t) => EffectAt(kind, t, clip.Group)?.Start ?? clip.Start;
    public List<double> Markers { get; set; } = [];
    [JsonIgnore] public string Folder { get; private set; } = "";
    [JsonIgnore] public string ProjectFileName { get; private set; } = "project.foxrec";
    [JsonIgnore] public string ProjectFile => Path.Combine(Folder, ProjectFileName);
    [JsonIgnore] public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Path.GetFileName(Folder) : Title!;
    [JsonIgnore] public string Media => Path.Combine(Folder, "screen.mp4");
    [JsonIgnore] public double Length => Begin(Clips.Count);
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static Project Create(string folder, bool recorded = false, double? stopClick = null, bool recover = false)
    {
        var meta = Tools.Probe(Path.Combine(folder, "screen.mp4"));
        var p = new Project { Folder = folder, Width = meta.W, Height = meta.H, Duration = meta.Seconds,
            VideoExport = SettingsStore.DefaultVideo, SmoothCuts = recorded,
            NormalizeVoice = recorded && SettingsStore.NormalizeRecordings && File.Exists(Path.Combine(folder, "mic.wav")) };
        var manualFile = Path.Combine(folder, "manual-focus.txt");
        bool manualMode = File.Exists(manualFile);
        var appearance = new Scene { AutoZoom = !manualMode, FollowCursor = false };
        if (recorded)
            appearance = appearance with
            {
                CameraDocked = true, CameraScaleDuringZoom = .7, CameraSize = .29, CameraX = .96, CameraY = .47,
                CameraShape = "square", CameraRoundness = .5, CameraShadow = .25, CameraBorder = 3, CameraIntro = false
            };
        p.Clips.Add(new(0, p.Duration, 1, appearance));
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
        else if (recorded && File.Exists(Path.Combine(folder, "pointer.csv")))
        {
            var clip = p.Clips[0];
            clip.Scene.AutoZoom = false;
            clip.Scene.ZoomEasing = new ZoomCurve();
            p.Effects.AddRange(Composer.CachedPointer(folder).Plan(clip, p.Effects, stopClick));
        }
        p.Clips[0] = CameraProfile.Restore(folder, p.Clips[0]);
        if (recorded && !p.Clips[0].PrimaryCamera)
            p.CameraContentCrop = CameraLetterbox.Detect(Path.Combine(folder, "camera.mp4"), default);
        var markerFile = Path.Combine(folder, "markers.txt");
        if (File.Exists(markerFile)) p.Markers = File.ReadLines(markerFile)
            .Select(v => double.TryParse(v, CultureInfo.InvariantCulture, out double seconds) ? seconds : -1)
            .Where(t => t >= 0 && t <= p.Duration).Order().ToList();
        if (recover) { p.CompleteEdit(); p.SaveDocument(default, false, createOnly: true); }
        else p.Save();
        return p;
    }
    public static Project Open(string file) => ReadDocument(file, Path.GetFullPath(file));
    static Project ReadDocument(string file, string full)
    {
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var p = JsonSerializer.Deserialize<Project>(input, Json) ?? throw new InvalidDataException("Empty project");
        p.Folder = Path.GetDirectoryName(full)!;
        p.ProjectFileName = Path.GetFileName(full);
        p.Effects = (p.Effects ?? []).Where(e => e != null && e.Scene != null).ToList();
        p.Markers ??= [];
        p.VideoExport = p.VideoExport?.Valid();
        if (string.IsNullOrWhiteSpace(p.Ratio)) p.Ratio = "Source";
        p.Validate();
        return p;
    }
    public Project Snapshot() => new()
    {
        Version = Version,
        Title = Title,
        VideoExport = VideoExport,
        Width = Width,
        Height = Height,
        Duration = Duration,
        AudioLead = AudioLead,
        CameraContentCrop = CameraContentCrop,
        Ratio = Ratio,
        SmoothCuts = SmoothCuts,
        Opening = Opening == null ? null : Opening with { Order = [..Opening.Order], Included = [..Opening.Included] },
        Folder = Folder,
        ProjectFileName = ProjectFileName,
        Clips = Clips.Select(c => c with { Scene = c.Scene with { }, OverlayOrigin = c.OverlayOrigin?.CopyForSnapshot() }).ToList(),
        Effects = Effects.Select(e => e with { Scene = e.Scene with { } }).ToList(),
        Markers = [.. Markers], MarkerLabels = [.. MarkerLabels],
        Sources = Sources.Select(a => a with { Markers = [.. a.Markers] }).ToList(),
        Captions = Captions.Select(a => a with { }).ToList(),
        CaptionStyle = CaptionStyle with { }, CameraAnchors = [.. CameraAnchors], MicrophoneAnchors = [.. MicrophoneAnchors],
        Assets = Assets.Select(a => a with { Fields = a.Fields == null ? null : new(a.Fields),
            ElementEdits = a.ElementEdits == null ? null : new(a.ElementEdits) }).ToList(),
        Layers = Layers.Select(a => a.CopyForSnapshot()).ToList(),
        DuckMusic = DuckMusic, NormalizeVoice = NormalizeVoice, Voice = Voice
    };
    public void Save()
    {
        // An import, CLI operation or recovery can save without an editor transaction.
        // Persist the final per-clip IDs so reopening never changes clip identity.
        CompleteEdit();
        SaveDocument(default, false);
    }
    public (int Index, double Source) Map(double time)
    {
        var t = Math.Max(time, 0);
        for (int i = 0; i < Clips.Count; i++)
        {
            var c = Clips[i]; if (t < c.Length || i == Clips.Count - 1) return (i, Math.Clamp(c.Start + t * c.Speed, c.Start, c.End));
            t -= c.Length;
        }
        throw new InvalidDataException();
    }
    public double Begin(int i)
    {
        int end = Math.Min(i, Clips.Count);
        double total = 0;
        for (int j = 0; j < end; j++) total += Clips[j].Length;
        return total;
    }
    public void Split(double t, double frame = .033)
    {
        var (i, s) = Map(t); var c = Clips[i];
        if (!c.CanCut(s, frame)) return;
        Clips[i] = c with { End = s }; Clips.Insert(i + 1, c with { Start = s, Scene = c.Scene with { } });
    }
    public (int W, int H) Size(int height)
    {
        // A common project crop defines the native canvas. Clip-specific
        // crops are edits inside a stable canvas, never resolution switches.
        double nativeW = Math.Max(2, Width), nativeH = Math.Max(2, Height);
        // Empty time has no camera aperture of its own. Inserting a lead-in
        // or extending a title must not reset the whole movie's aspect ratio.
        if (Clips.Find(static c => !c.IsGap) is { } first)
        {
            var crop = Composer.SourceCrop(first.Scene);
            if ((crop.Width < 1 || crop.Height < 1) &&
                Clips.All(c => c.IsGap || Composer.SourceCrop(c.Scene) == crop) &&
                Effects.All(e => e.Kind != EffectKind.Canvas || Composer.SourceCrop(e.Scene) == crop))
            {
                nativeW = Math.Max(2, nativeW * crop.Width);
                nativeH = Math.Max(2, nativeH * crop.Height);
            }
        }
        double ratio = nativeW / nativeH;
        string[] parts = Ratio.Split(':');
        if (parts.Length == 2 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out double x) && double.TryParse(parts[1], CultureInfo.InvariantCulture, out double y)
            && x is > 0 and <= 100000 && y is > 0 and <= 100000) ratio = Math.Clamp(x / y, .1, 10);
        static int Even(double value) => Math.Max(2, 2 * (int)Math.Round(value * .5, MidpointRounding.AwayFromZero));
        double h = height > 0 ? height / Math.Min(1, ratio) : Math.Min(nativeH, nativeW / ratio);
        if (height is 1080 or 1440 or 2160 && Ratio == "Source") h = height * 16d / 9 / Math.Max(1, ratio);
        // Keep ultrawide, tall and custom ratios inside the selected long edge.
        if (height >= 1080 || height > 0 && (ratio > 3 || ratio < .33)) h = Math.Min(h, (height * 16d / 9) / Math.Max(1, ratio));
        h = Math.Min(h, 8192 / Math.Max(1, ratio));
        return (Even(h * ratio), Even(h));
    }
    public string? Asset(string? name) => IsLocalFile(name) ? Path.Combine(Folder, name!) : null;
    internal static bool IsLocalFile(string? name) => !string.IsNullOrWhiteSpace(name) && name is not "." and not ".." &&
        name.IndexOfAny(['/', '\\', ':', '\0']) < 0 && !Path.IsPathRooted(name) && name == Path.GetFileName(name);
}
public readonly record struct CursorSample(double T, double X, double Y, int Buttons, bool Visible, string Shape);
public sealed partial class PointerTrack
{
    readonly List<CursorSample> points = [];
    readonly List<double> motion = [], clicks = [];
    readonly List<(double Start, double End, double X, double Y)> groups = [];
    readonly List<(double T, double X, double Y)> smoothCursor = [];
    public PointerTrack(string folder)
    {
        var path = Path.Combine(folder, "pointer.csv"); if (!File.Exists(path)) return;
        Span<Range> fields = stackalloc Range[7];
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var a = line.AsSpan();
            if (a.Split(fields, ',') != 6) continue;
            if (!double.TryParse(a[fields[0]], CultureInfo.InvariantCulture, out var t) ||
               !double.TryParse(a[fields[1]], CultureInfo.InvariantCulture, out var x) || !double.TryParse(a[fields[2]], CultureInfo.InvariantCulture, out var y) ||
               !int.TryParse(a[fields[3]], out var buttons)) continue;
            if (!double.IsFinite(t) || t < 0 || (points.Count != 0 && t < points[^1].T) ||
                !double.IsFinite(x) || !double.IsFinite(y)) continue;
            var p = new CursorSample(t, Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1), buttons, a[fields[4]].SequenceEqual("1"), Shape(a[fields[5]])); var previous = points.Count > 0 ? points[^1] : default;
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
