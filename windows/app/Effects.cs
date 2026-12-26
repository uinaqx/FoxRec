using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;
namespace DogSC;

public enum EffectKind { Canvas, Motion, Pointer, Camera }

// Wall-clock slices are stored in the source's units so a cut, a retime
// or an imported take boundary cannot restart an entry or return animation.
public sealed record MotionSlice(double Before = 0, double After = 0, double EnterProgress = 0,
    double ReturnProgress = 0, double Hold = 0, bool Imported = false);

public sealed record EffectSpan
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid Group { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? LayoutLink { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MotionSlice? Timing { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DirectZoom { get; init; }
    internal double Origin => Start - Math.Max(0, Timing?.Before ?? 0);
    internal double Finish => End + Math.Max(0, Timing?.After ?? 0);
    internal double Phase(double fraction, bool leave = false)
    {
        double offset = Math.Clamp((leave ? Timing?.ReturnProgress : Timing?.EnterProgress) ?? 0, 0, 1);
        return offset + (1 - offset) * Math.Clamp(fraction, 0, 1);
    }
    public EffectKind Kind { get; init; }
    public double Start { get; set; }
    public double End { get; set; }
    public Scene Scene { get; set; } = new();
    internal bool IsScreenMotion => Kind == EffectKind.Motion && Scene.MotionMode == "screen3D" && Scene.MovesCard;
    internal bool IsVideoZoom => Kind == EffectKind.Motion && Scene.MotionMode == "zoom" && Scene.ZoomOverlay;
    internal bool IsIndependentMotion => IsScreenMotion || IsVideoZoom;
    public Scene Apply(Scene basis)
    {
        var s = Scene;
        // Screen-card transforms live outside the independent zoom lens.
        if (IsIndependentMotion) return basis;
        return Kind switch
        {
            EffectKind.Canvas => basis with { Grade = s.Grade, ScreenHidden = s.ScreenHidden, Background = s.Background, BackgroundImage = s.BackgroundImage, Material = s.Material, MaterialScale = s.MaterialScale, MaterialOpacity = s.MaterialOpacity, Padding = s.Padding, Radius = s.Radius, Crop = s.Crop,
                CropLeft = s.CropLeft, CropRight = s.CropRight, CropTop = s.CropTop, CropBottom = s.CropBottom,
                ContentX = s.ContentX, ContentY = s.ContentY, ContentScale = s.ContentScale,
                FrameScale = s.FrameScale, FrameTitle = s.FrameTitle, BrowserAddress = s.BrowserAddress, FrameDetail = s.FrameDetail,
                BorderOpacity = s.BorderOpacity, BackgroundBlur = s.BackgroundBlur, BorderWidth = s.BorderWidth, BorderColor = s.BorderColor, Shadow = s.Shadow, ShadowStrength = s.ShadowStrength, Frame = s.Frame, MockupStyle = s.MockupStyle, Sticker = s.Sticker, StickerSize = s.StickerSize, StickerX = s.StickerX, StickerY = s.StickerY },
            EffectKind.Motion => basis with { Zoom = s.Zoom, EnterDuration = s.EnterDuration, ExitDuration = s.ExitDuration, FocusX = s.FocusX, FocusY = s.FocusY, AutoZoom = s.AutoZoom, FollowCursor = s.FollowCursor, ClickFocus = s.ClickFocus, MotionMode = s.MotionMode, ZoomEasing = s.ZoomEasing, Tilt = s.Tilt, TiltY = s.TiltY, PushIn = s.PushIn, FocusRadius = s.FocusRadius, FocusStrength = s.FocusStrength, FocusBlur = s.FocusBlur, Intro = s.Intro, OpeningPreset = s.OpeningPreset, OpeningDuration = s.OpeningDuration },
            EffectKind.Pointer => basis with { Cursor = s.Cursor, CursorScale = s.CursorScale, CursorOffset = s.CursorOffset,
                CursorMotion = s.CursorMotion, CursorTilt = s.CursorTilt, CursorMass = s.CursorMass, CursorStiffness = s.CursorStiffness, CursorDamping = s.CursorDamping, HideIdle = s.HideIdle, Clicks = s.Clicks, ClickColor = s.ClickColor,
                ClickStyle = s.ClickStyle, ClickOpacity = s.ClickOpacity, ClickScale = s.ClickScale, IdleDelay = s.IdleDelay, PressOnClick = s.PressOnClick },
            EffectKind.Camera => basis with { CameraHidden = s.CameraHidden, CameraFullscreen = s.CameraFullscreen, CameraBorder = s.CameraBorder, CameraShadow = s.CameraShadow, CameraSize = s.CameraSize, CameraDocked = s.CameraDocked, CameraScaleDuringZoom = s.CameraScaleDuringZoom, CameraOpacity = s.CameraOpacity, CameraEnterDuration = s.CameraEnterDuration, CameraExitDuration = s.CameraExitDuration, CameraCorner = s.CameraCorner, CameraShape = s.CameraShape, CameraRoundness = s.CameraRoundness, CameraMirror = s.CameraMirror, CameraIntro = s.CameraIntro, CameraX = s.CameraX, CameraY = s.CameraY, CameraZoom = s.CameraZoom, CameraPanX = s.CameraPanX, CameraPanY = s.CameraPanY, CameraBeauty = s.CameraBeauty, CameraLight = s.CameraLight, CameraLead = s.CameraLead },
            _ => basis
        };
    }
}

internal sealed partial class Editor
{
    readonly StackPanel effectLanes = new();
    readonly List<(Canvas Lane, List<(Border Pill, double Begin, double End)> Bars)> laneLayouts = [];
    Guid? selectedEffect;
    EffectSpan? copiedEffect;
    EffectSpan? ActiveEffect => doc?.Effects.FirstOrDefault(e => e.Id == selectedEffect);
    static string TabFor(EffectKind kind) => kind switch { EffectKind.Canvas => "画面", EffectKind.Motion => "运镜", EffectKind.Pointer => "光标", _ => "摄像头" };
    static string TrackName(EffectKind kind) => kind switch
    {
        EffectKind.Canvas => Text("画面", "Canvas"),
        EffectKind.Motion => Text("运镜", "Motion"),
        EffectKind.Pointer => Text("光标", "Cursor"),
        _ => Text("摄像头", "Camera")
    };
    static string TrackIcon(EffectKind kind) => kind switch
    {
        EffectKind.Canvas => "layers",
        EffectKind.Motion => "search",
        EffectKind.Pointer => "cursor",
        _ => "camera"
    };
    static (Brush Fill, Brush Border, Brush Ink) TrackColors(EffectKind kind, Scene? scene = null) => kind switch
    {
        EffectKind.Motion when scene?.MotionMode == "screen3D" => (DS.AmberFill, DS.AmberBorder, DS.AmberInk),
        EffectKind.Motion => (DS.LimeFill, DS.LimeBorder, DS.LimeInk),
        EffectKind.Canvas => (DS.TealFill, DS.TealBorder, DS.TealInk),
        EffectKind.Camera => (DS.CoralFill, DS.CoralBorder, DS.CoralInk),
        _ => (SwiftViews.ColorBrush("#DCEBF8"), SwiftViews.ColorBrush("#3B82C4"), SwiftViews.ColorBrush("#102A43"))
    };
    static string SpanTitle(EffectSpan span)
    {
        var s = span.Scene;
        if (span.Kind == EffectKind.Motion)
        {
            if (s.MotionMode == "screen3D") return Text($"屏幕 3D · {s.Tilt:0}°", $"3D · {s.Tilt:0}°");
            double z = Math.Clamp(s.Zoom, 1, 6);
            if (span.IsVideoZoom) return Text($"视频缩放 {z:0.##}×", $"Overlay zoom {z:0.##}×");
            if (s.PushIn) return Text($"缓缓推进 {z:0.##}×", $"Slow push {z:0.##}×");
            if (s.FollowCursor && s.ClickFocus) return Text($"自动缩放 {z:0.##}×", $"Auto zoom {z:0.##}×");
            if (s.FollowCursor) return Text($"聚焦跟随 {z:0.##}×", $"Follow {z:0.##}×");
            string mode = s.AutoZoom ? Text("自动", "Auto") : Text("手动", "Manual");
            return Text($"缩放 {z:0.##}× · {mode}", $"Zoom {z:0.##}× · {mode}");
        }
        return TrackName(span.Kind);
    }

    internal static bool HasClipMotion(Scene s) =>
        s.Zoom > 1.02 || Math.Abs(s.Tilt) > 0.2 || Math.Abs(s.TiltY) > 0.2 || s.MotionMode == "screen3D" || s.FollowCursor || s.FocusBlur || s.PushIn;

    internal static (double Start, double End) ComputeMotionSpanRange(Project doc, Clip clip, double sourceTime, double defaultLen = 2.5)
    {
        var overlapping = doc.Effects
            .Where(e => e.Group == clip.Group && e.Kind == EffectKind.Motion && !e.IsIndependentMotion && e.End > clip.Start + 0.01 && e.Start < clip.End - 0.01)
            .OrderBy(e => e.Start)
            .ToList();
        if (overlapping.Count == 0 && clip.End - clip.Start <= 6.0)
            return (clip.Start, clip.End);

        double gapStart = clip.Start, gapEnd = clip.End;
        foreach (var sp in overlapping)
        {
            if (sp.End <= sourceTime + 0.01) gapStart = Math.Max(gapStart, sp.End);
            if (sp.Start >= sourceTime - 0.01) gapEnd = Math.Min(gapEnd, sp.Start);
        }
        if (gapEnd - gapStart < 0.15)
        {
            double s = Math.Clamp(sourceTime, clip.Start, Math.Max(clip.Start, clip.End - 0.15));
            return (s, Math.Min(clip.End, s + Math.Min(defaultLen, clip.End - clip.Start)));
        }
        double availAhead = gapEnd - sourceTime;
        double start = gapEnd - gapStart >= 0.4 && availAhead >= 0.4
            ? Math.Clamp(sourceTime, gapStart, gapEnd - 0.4)
            : Math.Clamp(gapEnd - Math.Min(defaultLen, gapEnd - gapStart), gapStart, gapEnd);
        return (start, Math.Min(gapEnd, start + defaultLen));
    }

    static Scene ClearBaseMotion(Scene s) => s with
    {
        Zoom = 1, Tilt = 0, TiltY = 0, Roll = 0, MovesCard = false, DynamicTilt = false,
        MotionMode = "zoom", FocusBlur = false, FollowCursor = false, PushIn = false
    };

    EffectSpan EnsureMotionEffectForEdit()
    {
        if (ActiveEffect is { Kind: EffectKind.Motion } cur) return cur;
        var (clipIdx, src) = doc!.Map(seek.Value);
        var clip = doc.Clips[clipIdx];
        if (doc.EffectAt(EffectKind.Motion, src, clip.Group) is { } existing)
        {
            selectedEffect = existing.Id;
            createdEffectInGesture = true;
            RefreshClipSelectionVisuals();
            DrawLanes();
            return existing;
        }
        var (start, end) = ComputeMotionSpanRange(doc, clip, src);
        var motionScene = clip.Scene with { AutoZoom = false };
        if (Math.Abs(start - clip.Start) < 0.02 && Math.Abs(end - clip.End) < 0.02 && HasClipMotion(clip.Scene))
        {
            doc.Clips[clipIdx] = clip with { Scene = ClearBaseMotion(clip.Scene) };
        }
        var span = new EffectSpan { Group = clip.Group, Kind = EffectKind.Motion, Start = start, End = end, Scene = motionScene };
        doc.Effects.Add(span);
        selectedEffect = span.Id;
        createdEffectInGesture = true;
        RefreshClipSelectionVisuals();
        DrawLanes();
        return span;
    }

    static void InitMotion(Scene scene, bool threeD, bool videoZoom = false)
    {
        scene.AutoZoom = false;
        scene.ZoomOverlay = videoZoom && !threeD;
        if (scene.ZoomOverlay) { scene.FollowCursor = scene.ClickFocus = false; scene.FocusX = scene.FocusY = .5; }
        scene.MovesCard = threeD;
        scene.MotionMode = threeD ? "screen3D" : "zoom";
        var defaults = SettingsStore.Creation;
        if (threeD)
        {
            scene.Zoom = 1.2;
            scene.FollowCursor = scene.ClickFocus = scene.PushIn = false;
            scene.FocusX = scene.FocusY = .5;
        }
        else scene.Zoom = Math.Clamp(defaults.Zoom, 1, 6);
        if (!threeD) { scene.Tilt = 0; scene.TiltY = 0; scene.Roll = 0; scene.DynamicTilt = false; }
        else if (defaults.Screen is { } remembered) remembered.Apply(scene);
        else if (Math.Abs(scene.Tilt) + Math.Abs(scene.TiltY) < .1) { scene.Tilt = 6; scene.TiltY = -8; }
    }

    void AddEffect(EffectKind kind, EffectSpan? copy = null, double? atOutputTime = null, bool threeD = false, bool videoZoom = false)
    {
        if (doc == null || Index < 0) return;
        double outT = atOutputTime ?? seek.Value;
        var (clipIdx, t) = doc.Map(outT);
        if (atOutputTime != null) SetTime(outT, true);
        var c = doc.Clips[clipIdx];
        if (c.End - t < .08) t = Math.Max(c.Start, c.End - .6);
        var baseScene = (copy?.Scene ?? doc.SceneAt(c, t)) with { };
        if (kind == EffectKind.Motion && copy == null)
        {
            InitMotion(baseScene, threeD, videoZoom);
        }
        if (kind == EffectKind.Camera && copy == null)
        {
            baseScene.CameraEnterDuration = baseScene.CameraExitDuration = .45;
            baseScene.CameraIntro = false;
            baseScene.CameraSize = Math.Min(.6, baseScene.CameraSize * 1.4);
        }
        var span = new EffectSpan { Group = c.Group, Kind = kind, Start = t, End = Math.Min(c.End, t + (copy == null ? 2.5 : copy.End - copy.Start)), Scene = baseScene };
        CommitScene(() => { doc.Effects.Add(span); ClearSecondarySelection(); selectedEffect = span.Id; overview = false; tabKey = TabFor(kind); }, rebuildInspector: true);
        RefreshClipSelectionVisuals();
        DrawLanes();
    }

    void EffectControls()
    {
        if (doc == null || tabKey is "声音" or "开场") return;
        var active = ActiveEffect;
        var kind = tabKey switch { "画面" => EffectKind.Canvas, "运镜" => EffectKind.Motion, "光标" => EffectKind.Pointer, _ => EffectKind.Camera };
        if (active == null)
        {
            if (kind == EffectKind.Motion) return;
            string addLabel = TrackName(kind) + Text("效果片段", " effect clip");
            var addBtn = DS.PillButton(addLabel, () => AddEffect(kind), icon: "plus", variant: kind == EffectKind.Motion ? "primary" : "quiet", id: "effect.add." + kind);
            addBtn.Margin = new Thickness(0, 2, 0, 10);
            inspector.Children.Add(addBtn);
            return;
        }
        var take = ZoomTake.At(doc, Index, active);
        var clip = take.Clip;
        double begin = take.Output(Math.Max(active.Start, clip.Start));
        double length = Math.Max(0, Math.Min(clip.End, active.End) - Math.Max(clip.Start, active.Start)) / clip.Speed;
        string detail = Text($"开始 {begin:0.##}s · 时长 {length:0.##}s", $"Start {begin:0.##}s · Length {length:0.##}s");
        if (doc.Partner(active) != null)
        {
            var unlink = DS.PillButton(Text("解除相机与屏幕联动", "Unlink camera and screen"),
                () => CommitScene(() => doc.Unlink(active), true), "layers", id: "layout.unlink");
            unlink.Margin = new Thickness(0, 0, 0, 10);
            inspector.Children.Add(unlink);
        }
        inspector.Children.Add(DS.Disclosure(Text("片段时间", "Clip timing"), detail, () =>
        {
            var stack = new StackPanel();
            var row = new Grid();
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(8) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var bStart = DS.PillButton(Text("设起点", "Set start"), () => TrimToHead(active, true));
            var bEnd = DS.PillButton(Text("设终点", "Set end"), () => TrimToHead(active, false));
            Grid.SetColumn(bStart, 0); Grid.SetColumn(bEnd, 2);
            row.Children.Add(bStart); row.Children.Add(bEnd);
            stack.Children.Add(row);

            var back = DS.PillButton(Text("返回片段", "Back to clip"), () => { selectedEffect = null; RefreshClipSelectionVisuals(); Inspect(); DrawLanes(); }, icon: "chevronLeft");
            back.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(back);
            return stack;
        }));
        var del = DS.PillButton(Text("删除片段", "Delete clip"), () =>
        {
            CommitScene(() => { doc.Effects.Remove(active); selectedEffect = null; }, rebuildInspector: true);
            RefreshClipSelectionVisuals(); DrawLanes();
        }, icon: "trash", variant: "destructive");
        del.Margin = new Thickness(0, 0, 0, 8);
        if (!active.DirectZoom || active.IsIndependentMotion || active.Scene.MotionMode != "zoom") inspector.Children.Add(del);
        if (active.Kind == EffectKind.Motion)
        {
            var addMore = DS.PillButton(Text("添加新运镜片段", "Add another motion clip"),
                () => AddEffect(EffectKind.Motion, threeD: active.Scene.MotionMode == "screen3D", videoZoom: active.IsVideoZoom), icon: "plus");
            addMore.Margin = new Thickness(0, 0, 0, 10);
            inspector.Children.Add(addMore);
        }
    }

    void LayoutEffectLanes()
    {
        if (doc == null || doc.Length <= 0) return;
        double lw = TrackWidth();
        double duration = Math.Max(0.001, doc.Length);
        foreach (var (lane, bars) in laneLayouts)
        {
            if (lane is BufferedLane { Buffered: true } buffered)
            {
                buffered.Update(lw, timelineScroll.HorizontalOffset, timelineScroll.ViewportWidth);
                continue;
            }
            lane.Width = lw;
            foreach (var bar in bars)
            {
                Canvas.SetLeft(bar.Pill, bar.Begin / duration * lw);
                double pixels = (bar.End - bar.Begin) / duration * lw;
                bar.Pill.Width = lane is BufferedLane ? SegmentWidth(pixels) : Math.Max(1, pixels);
            }
        }
    }

    void DrawLanes()
    {
        directZoomLabel = null;
        effectLanes.Children.Clear();
        effectGutter.Children.Clear();
        laneLayouts.Clear();
        if (doc == null) return;
        DrawAttachedLanes();
        double duration = Math.Max(0.001, doc.Length);
        double trackW = TrackWidth();

        DrawSyncLane(doc, trackW);
        var kindsToShow = new List<(EffectKind Kind, bool ThreeD, bool Video)>();
        foreach (var type in Enum.GetValues<EffectKind>())
        {
            if (type == EffectKind.Motion)
            {
                bool Has(bool spatial) =>
                    doc.Effects.Any(e => e.Kind == type && !e.IsVideoZoom && (e.Scene.MotionMode == "screen3D") == spatial) ||
                    doc.Clips.Any(c => HasClipMotion(c.Scene) && (c.Scene.MotionMode == "screen3D") == spatial);
                if (Has(false) || tabKey == "运镜" || doc.Effects.Count == 0) kindsToShow.Add((type, false, false));
                if (doc.Effects.Any(e => e.IsVideoZoom)) kindsToShow.Add((type, false, true));
                if (Has(true)) kindsToShow.Add((type, true, false));
            }
            else if (doc.Effects.Any(e => e.Kind == type)) kindsToShow.Add((type, false, false));
        }
        foreach (var (kind, threeD, videoZoom) in kindsToShow)
        {
            string rowName = videoZoom ? "videoZoom" : threeD ? "screen3D" : kind.ToString();
            if (hiddenRows.Contains(rowName)) continue;
            var spans = doc.Effects.Where(e => e.Kind == kind && e.IsVideoZoom == videoZoom &&
                (kind != EffectKind.Motion || (e.Scene.MotionMode == "screen3D") == threeD)).ToArray();
            var grouped = spans.ToLookup(e => e.Group);
            var laneName = videoZoom ? Text("视频缩放", "Overlay") : threeD ? Text("3D 运镜", "3D") : kind == EffectKind.Motion ? Text("缩放", "Zoom") : TrackName(kind);
            var trackName = LaneLabel(videoZoom ? "film" : threeD ? "cube" : TrackIcon(kind), laneName, 32, rowName, spans.Length);
            trackName.ContextMenu = LaneMenu(rowName, laneName, () => ClearTrack(kind, threeD, videoZoom));
            effectGutter.Children.Add(trackName);

            var lane = new Canvas { Height = 32, Width = trackW, ClipToBounds = false, Background = SwiftViews.ColorBrush("#05000000") };
            bool creating = false;
            double createStartX = 0;
            Border? createPreview = null;
            TextBlock? createLabel = null;
            AutomationProperties.SetAutomationId(lane, "effect.track." + rowName);
            var (laneFill, laneBorder, laneInk) = TrackColors(kind, threeD ? new Scene { MotionMode = "screen3D" } : null);

            lane.MouseLeftButtonDown += (_, e) =>
            {
                double lw = Math.Max(1, TrackWidth());
                double clickX = e.GetPosition(lane).X;
                double t = Math.Clamp(clickX / lw, 0, 1) * duration;
                if (e.ClickCount >= 2)
                {
                    AddEffect(kind, atOutputTime: t, threeD: threeD, videoZoom: videoZoom);
                    e.Handled = true;
                    return;
                }
                PausePlayer();
                creating = true;
                createStartX = Math.Clamp(clickX, 0, lw);
                createPreview = null;
                createLabel = null;
                BeginTimelineDrag(lane, () =>
                {
                    creating = false;
                    if (createPreview != null) lane.Children.Remove(createPreview);
                    createPreview = null;
                });
                e.Handled = true;
            };
            lane.MouseMove += (_, e) =>
            {
                if (!creating || doc == null) return;
                double lw = Math.Max(1, TrackWidth());
                double curX = Math.Clamp(e.GetPosition(lane).X, 0, lw);
                double spanPx = Math.Abs(curX - createStartX);
                if (spanPx < 8) return;
                isTimelineDragging = true;
                hoverGuide.Visibility = Visibility.Collapsed;
                if (createPreview == null)
                {
                    createLabel = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = laneInk, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
                    createPreview = new Border
                    {
                        Height = 26, CornerRadius = new CornerRadius(7.5), Background = laneFill,
                        BorderBrush = laneBorder, BorderThickness = new Thickness(1.6), Opacity = 0.82,
                        IsHitTestVisible = false, Child = createLabel, Effect = DS.SoftShadow(10, 3, .16)
                    };
                    Canvas.SetTop(createPreview, 3);
                    Panel.SetZIndex(createPreview, 90);
                    lane.Children.Add(createPreview);
                }
                double x0 = Math.Min(createStartX, curX), x1 = Math.Max(createStartX, curX);
                Canvas.SetLeft(createPreview, x0);
                createPreview.Width = Math.Max(16, x1 - x0);
                double t0 = x0 / lw * duration, t1 = x1 / lw * duration;
                createLabel!.Text = $"{laneName} · {t1 - t0:0.0}s";
                ShowDragHud((x0 + x1) / 2, 2, $"{Timecode(t0)} – {Timecode(t1)}");
            };
            lane.MouseLeftButtonUp += (_, e) =>
            {
                if (!creating || doc == null) return;
                creating = false;
                isTimelineDragging = false;
                ReleaseTimelineDrag(lane);
                HideDragHud();
                double lw = Math.Max(1, TrackWidth());
                double endX = Math.Clamp(e.GetPosition(lane).X, 0, lw);
                if (createPreview != null) { lane.Children.Remove(createPreview); createPreview = null; }

                if (Math.Abs(endX - createStartX) >= 8)
                {
                    double t0 = Math.Min(createStartX, endX) / lw * duration;
                    double t1 = Math.Max(createStartX, endX) / lw * duration;
                    var (ci0, s0) = doc.Map(t0);
                    var clip = doc.Clips[ci0];
                    double s1 = Math.Clamp(clip.Start + (t1 - doc.Begin(ci0)) * clip.Speed, Math.Min(clip.End, s0 + 0.12), clip.End);
                    if (s1 - s0 >= 0.12)
                    {
                        var baseScene = doc.SceneAt(clip, s0) with { };
                        if (kind == EffectKind.Motion) InitMotion(baseScene, threeD, videoZoom);
                        var span = new EffectSpan { Group = clip.Group, Kind = kind, Start = s0, End = s1, Scene = baseScene };
                        CommitScene(() => { doc.Effects.Add(span); ClearSecondarySelection(); selectedEffect = span.Id; overview = false; tabKey = TabFor(kind); }, rebuildInspector: true);
                        SetTime(t0 + Math.Min(0.25, (t1 - t0) * 0.25), false);
                        RefreshClipSelectionVisuals();
                        DrawLanes();
                        QueueStill(immediate: true);
                    }
                }
                else
                {
                    double t = Math.Clamp(endX / lw, 0, 1) * duration;
                    if (selectedEffect != null) { selectedEffect = null; RefreshClipSelectionVisuals(); DrawLanes(); Inspect(preserveScroll: true); }
                    SetTime(t, true);
                    QueueStill(immediate: true);
                }
                e.Handled = true;
            };

            var bars = new List<(Border Pill, double Begin, double End)>();
            var takes = spans.Any(ZoomTake.CanMove) ? ZoomTake.Index(doc) : null;
            double laneTime = 0;
            for (int i = 0; i < doc.Clips.Count; i++)
            {
                var c = doc.Clips[i]; double begin = laneTime; laneTime += c.Length;
                foreach (var span in grouped[c.Group])
                {
                    double lo = Math.Max(c.Start, span.Start), hi = Math.Min(c.End, span.End); if (hi <= lo) continue;
                    double start = begin + (lo - c.Start) / c.Speed, end = begin + (hi - c.Start) / c.Speed;
                    var segment = takes != null && ZoomTake.CanMove(span) && takes[i].Contains(span)
                        ? takes[i] : new ZoomTake(i, i, c, begin);
                    if (segment.First != segment.Last)
                    {
                        if (i > segment.First && span.Start < c.Start - 1e-8) continue;
                        start = segment.Output(span.Start);
                        end = segment.Output(span.End);
                    }
                    bool isSel = selectedEffect == span.Id;
                    var (fill, border, ink) = TrackColors(kind, span.Scene);
                    var label = new TextBlock
                    {
                        Text = SpanTitle(span), FontSize = 11, FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Medium,
                        Foreground = ink, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 10, 0), IsHitTestVisible = false
                    };
                    var lg = new Border { Width = 3, Height = 12, CornerRadius = new CornerRadius(1.5), Background = border, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0), IsHitTestVisible = false, Visibility = isSel ? Visibility.Visible : Visibility.Collapsed };
                    var rg = new Border { Width = 3, Height = 12, CornerRadius = new CornerRadius(1.5), Background = border, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 3, 0), IsHitTestVisible = false, Visibility = isSel ? Visibility.Visible : Visibility.Collapsed };
                    var inner = new Grid();
                    if (span.LayoutLink != null && doc.Partner(span) != null)
                    {
                        var pair = new DockPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(9, 0, 9, 0), IsHitTestVisible = false };
                        pair.Children.Add(views.Icon("link", 11, ink));
                        label.Margin = new Thickness(4, 0, 0, 0);
                        pair.Children.Add(label);
                        inner.Children.Add(pair);
                    }
                    else inner.Children.Add(label);
                    inner.Children.Add(lg); inner.Children.Add(rg);

                    var shift = new TranslateTransform();
                    var scale = new ScaleTransform(1, 1);
                    var tg = new TransformGroup();
                    tg.Children.Add(scale);
                    tg.Children.Add(shift);

                    double pxLeft = start / duration * trackW;
                    double pxWidth = Math.Max(1, (end - start) / duration * trackW);
                    var pill = new TimelineCard
                    {
                        Height = 26, Width = pxWidth, CornerRadius = new CornerRadius(7.5), Background = fill,
                        BorderBrush = border, BorderThickness = new Thickness(isSel ? 2.0 : 0.9),
                        Cursor = Cursors.Hand, ToolTip = $"{SpanTitle(span)}  ({start:0.00} – {end:0.00} s)",
                        Child = inner, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = tg
                    };
                    AutomationProperties.SetName(pill, SpanTitle(span));
                    if (span.Kind == EffectKind.Motion && isSel && segment.First <= Index && Index <= segment.Last)
                        directZoomLabel = label;
                    if (ZoomTake.CanMove(span))
                        AutomationProperties.SetAutomationId(pill, "effect.zoom." + i);
                    pill.ClipToBounds = true;
                    pill.SizeChanged += (_, _) =>
                    {
                        lg.Visibility = rg.Visibility = selectedEffect == span.Id && pill.ActualWidth >= 22
                            ? Visibility.Visible : Visibility.Collapsed;
                    };
                    Canvas.SetLeft(pill, pxLeft);
                    Canvas.SetTop(pill, 3);

                    int dragMode = 0; // 0=none, 1=move, 2=left, 3=right
                    double dragStartX = 0, origStart = span.Start, origEnd = span.End;
                    bool moved = false, lifted = false;
                    int sourceIndex = i;
                    var capturedClip = segment.Clip; var capturedSpan = span;
                    TimeEdit? timing = null;
                    ZoomPlacement? movingZoom = null;
                    ZoomPlacement.Drop? zoomDrop = null;
                    double headBefore = 0;

                    pill.MouseEnter += (_, _) =>
                    {
                        if (dragMode != 0 || isTimelineDragging) return;
                        if (selectedEffect != capturedSpan.Id)
                        {
                            pill.BorderThickness = new Thickness(1.4);
                            lg.Opacity = rg.Opacity = 0.72;
                            lg.Visibility = rg.Visibility = pill.ActualWidth >= 22 ? Visibility.Visible : Visibility.Collapsed;
                        }
                    };
                    pill.MouseLeave += (_, _) =>
                    {
                        if (dragMode != 0) return;
                        bool curSel = selectedEffect == capturedSpan.Id;
                        pill.BorderThickness = new Thickness(curSel ? 2.0 : 0.9);
                        lg.Opacity = rg.Opacity = 1.0;
                        lg.Visibility = rg.Visibility = curSel && pill.ActualWidth >= 22 ? Visibility.Visible : Visibility.Collapsed;
                    };

                    double TrySnapSrc(double src, double tolSrc, out double snappedOutX, out bool snapped)
                    {
                        snapped = false; snappedOutX = 0;
                        if (!ShouldSnap || doc == null) return src;
                        var targets = new List<double> { capturedClip.Start, capturedClip.End };
                        var head = doc.Map(seek.Value);
                        if (doc.Clips[head.Index].Group == capturedClip.Group) targets.Add(head.Source);
                        foreach (var other in spans)
                        {
                            if (other.Id == capturedSpan.Id || other.Group != capturedSpan.Group) continue;
                            targets.Add(other.Start);
                            targets.Add(other.End);
                        }
                        double best = src;
                        double bestDist = tolSrc;
                        foreach (var tgt in targets)
                        {
                            double dist = Math.Abs(tgt - src);
                            if (dist < bestDist) { bestDist = dist; best = tgt; snapped = true; }
                        }
                        if (snapped)
                        {
                            double outT = segment.Output(best);
                            snappedOutX = outT / duration * Math.Max(1, TrackWidth());
                        }
                        return best;
                    }

                    void MoveSpan(double mouse)
                    {
                        double dx = mouse - dragStartX;
                        if (Math.Abs(dx) >= 2.5) moved = true;
                        if (!moved) return;
                        if (!lifted)
                        {
                            lifted = true;
                            isTimelineDragging = true;
                            hoverGuide.Visibility = Visibility.Collapsed;
                            Panel.SetZIndex(pill, 100);
                            pill.BorderThickness = new Thickness(2.0);
                            if (dragMode == 1)
                            {
                                AnimateDouble(scale, ScaleTransform.ScaleYProperty, 1.035, 100);
                                AnimateDouble(shift, TranslateTransform.YProperty, -2.5, 100);
                            }
                        }

                        double lw = Math.Max(1, TrackWidth());
                        if (movingZoom != null)
                        {
                            var drop = zoomDrop = movingZoom.Move(dx / lw * duration, mouse / lw * duration, MainSnapRadius(lw / duration));
                            doc.Effects[movingZoom.Slot] = drop?.Effect ?? capturedSpan;
                            shift.X = ((drop?.Begin ?? start) - start) * lw / duration;
                            pill.Width = Math.Max(1, ((drop?.End ?? end) - (drop?.Begin ?? start)) * lw / duration);
                            if (drop?.Guide is double guide) ShowSnapGuide(guide / duration * lw);
                            else HideSnapGuide();
                            if (drop is { } position)
                            {
                                SetTime(Math.Clamp(mouse / lw * duration, position.Begin, position.End - .000001));
                                var note = position.Shortened ? Text(" · 已缩短至可用时长", " · Shortened to fit") : "";
                                ShowDragHud(mouse, 2, $"{Timecode(position.Begin)} – {Timecode(position.End)}" + note);
                            }
                            else
                            {
                                SetTime(headBefore);
                                ShowDragHud(mouse, 2, Text("这里是空白或已有运镜，松开保留原位", "No free picture here. Release to keep the original."));
                            }
                            RenderScrubPreview();
                            return;
                        }
                        double dtSrc = (dx / lw) * duration * capturedClip.Speed;
                        double tolSrc = MainSnapRadius(lw / duration) * capturedClip.Speed;
                        bool snapped = false;
                        double snapX = 0;

                        if (dragMode == 1)
                        {
                            double len = origEnd - origStart;
                            double ns = Math.Clamp(origStart + dtSrc, capturedClip.Start, Math.Max(capturedClip.Start, capturedClip.End - len));
                            double sStart = TrySnapSrc(ns, tolSrc, out double sx1, out bool hit1);
                            double sEnd = TrySnapSrc(ns + len, tolSrc, out double sx2, out bool hit2);
                            if (hit1 && (!hit2 || Math.Abs(sStart - ns) <= Math.Abs(sEnd - (ns + len))))
                            {
                                ns = Math.Clamp(sStart, capturedClip.Start, Math.Max(capturedClip.Start, capturedClip.End - len));
                                snapped = true; snapX = sx1;
                            }
                            else if (hit2)
                            {
                                ns = Math.Clamp(sEnd - len, capturedClip.Start, Math.Max(capturedClip.Start, capturedClip.End - len));
                                snapped = true; snapX = sx2;
                            }
                            capturedSpan.Start = ns; capturedSpan.End = ns + len;
                        }
                        else if (dragMode == 2)
                        {
                            double maxStart = Math.Max(capturedClip.Start, origEnd - .12);
                            double ns = Math.Clamp(origStart + dtSrc, capturedClip.Start, maxStart);
                            double sStart = TrySnapSrc(ns, tolSrc, out snapX, out snapped);
                            if (snapped) ns = Math.Clamp(sStart, capturedClip.Start, maxStart);
                            capturedSpan.Start = ns;
                        }
                        else if (dragMode == 3)
                        {
                            double minEnd = Math.Min(capturedClip.End, origStart + .12);
                            double ne = Math.Clamp(origEnd + dtSrc, minEnd, capturedClip.End);
                            double sEnd = TrySnapSrc(ne, tolSrc, out snapX, out snapped);
                            if (snapped) ne = Math.Clamp(sEnd, minEnd, capturedClip.End);
                            capturedSpan.End = ne;
                        }

                        timing?.Set(capturedSpan.Start, capturedSpan.End);
                        ShowLinkedTiming(timing?.Paired, capturedClip, segment.Begin, duration, lw);
                        if (snapped) ShowSnapGuide(snapX); else HideSnapGuide();

                        double nb = segment.Output(Math.Max(capturedClip.Start, capturedSpan.Start));
                        double neOut = segment.Output(Math.Min(capturedClip.End, capturedSpan.End));
                        double newLeftPx = nb / duration * lw;
                        double newWidthPx = Math.Max(1, (neOut - nb) / duration * lw);

                        if (dragMode == 1)
                        {
                            // Pure GPU horizontal translation while moving (zero layout pass!)
                            shift.BeginAnimation(TranslateTransform.XProperty, null);
                            shift.X = newLeftPx - pxLeft;
                        }
                        else
                        {
                            Canvas.SetLeft(pill, newLeftPx);
                            pill.Width = newWidthPx;
                        }
                        ShowDragHud(mouse, 2, $"{Timecode(nb)} – {Timecode(neOut)} · {neOut - nb:0.00}s");
                        if (capturedSpan.DirectZoom && dragMode == 1)
                            SetTime(Math.Clamp(mouse / lw * duration, nb, Math.Max(nb, neOut - .00001)));
                        RenderScrubPreview();
                    }
                    void RepeatMove() => MoveSpan(Mouse.GetPosition(lane).X);
                    pill.MouseMove += (_, e) =>
                    {
                        if (dragMode == 0)
                        {
                            double lx = e.GetPosition(pill).X;
                            double edge = Math.Min(9, pill.ActualWidth * 0.25);
                            pill.Cursor = (lx <= edge || lx >= pill.ActualWidth - edge) ? Cursors.SizeWE : Cursors.Hand;
                            return;
                        }
                        MoveSpan(e.GetPosition(lane).X);
                        if (moved) FollowDrag(RepeatMove, intoEmptyTime: false);
                    };

                    pill.MouseLeftButtonDown += (_, e) =>
                    {
                        if (blade || Keyboard.Modifiers == ModifierKeys.Alt) { e.Handled = true; CutAt(e.GetPosition(lane).X, effect: capturedSpan.Id); return; }
                        double lx = e.GetPosition(pill).X;
                        double edge = Math.Min(9, pill.ActualWidth * 0.25);
                        dragMode = lx <= edge ? 2 : lx >= pill.ActualWidth - edge ? 3 : 1;
                        dragStartX = e.GetPosition(lane).X; origStart = capturedSpan.Start; origEnd = capturedSpan.End;
                        pxLeft = Canvas.GetLeft(pill);
                        timing = new TimeEdit(doc, capturedClip, capturedSpan);
                        headBefore = seek.Value;
                        zoomDrop = null;
                        movingZoom = null;
                        if (dragMode == 1 && takes != null && ZoomTake.CanMove(capturedSpan))
                        {
                            var move = new ZoomPlacement(doc, takes, sourceIndex, capturedSpan, seek.Value);
                            if (move.CanMove) movingZoom = move;
                        }
                        moved = false; lifted = false;
                        PausePlayer();
                        BeginTimelineDrag(pill, () =>
                        {
                            dragMode = 0;
                            if (movingZoom != null) doc.Effects[movingZoom.Slot] = capturedSpan;
                            movingZoom = null;
                            timing?.Reset();
                        });
                        e.Handled = true;
                    };

                    pill.MouseLeftButtonUp += (_, e) =>
                    {
                        if (dragMode == 0) return;
                        MoveSpan(e.GetPosition(lane).X);
                        dragMode = 0; isTimelineDragging = false;
                        selectedClipIndex = sourceIndex;
                        ReleaseTimelineDrag(pill);
                        pill.Effect = null;
                        Panel.SetZIndex(pill, 0);
                        HideDragHud(); HideSnapGuide();
                        e.Handled = true;
                        if (moved && movingZoom is { } move)
                        {
                            doc.Effects[move.Slot] = capturedSpan;
                            movingZoom = null;
                            if (zoomDrop is { } target)
                            {
                                selectedClipIndex = doc.Map(seek.Value).Index;
                                CommitScene(() => doc.Effects[move.Slot] = target.Effect);
                                SelectZoomAt(target.Effect, Index, seek.Value);
                                if (target.Shortened)
                                    ShowToast(Text($"可用时长 {target.End - target.Begin:0.##} 秒 · Ctrl+Z 撤销",
                                        $"Available time {target.End - target.Begin:0.##} s · Ctrl+Z to undo"));
                            }
                            else
                            {
                                SetTime(headBefore, true); DrawLanes(); QueueStill(true);
                            }
                        }
                        else if (moved)
                        {
                            double fs = capturedSpan.Start, fe = capturedSpan.End;
                            timing!.Reset();
                            CommitScene(() => { timing.Set(fs, fe); ClearSecondarySelection(); selectedEffect = capturedSpan.Id; overview = false; tabKey = TabFor(kind); }, rebuildInspector: true);
                            RefreshClipSelectionVisuals(); DrawLanes();
                            QueueStill(immediate: true);
                        }
                        else
                        {
                            PausePlayer();
                            ClearSecondarySelection(); selectedEffect = capturedSpan.Id; overview = false;
                            tabKey = TabFor(kind);
                            // Reveal span only if playhead is outside it
                            if (future.HasValue || seek.Value < start || seek.Value >= end)
                                SetTime(start + Math.Min(0.4, (end - start) * 0.4), false);
                            if (segment.First != segment.Last) selectedClipIndex = doc.Map(seek.Value).Index;
                            RefreshClipSelectionVisuals();
                            Inspect();
                            DrawLanes();
                            QueueStill(immediate: true);
                        }
                    };

                    pill.MouseRightButtonUp += (_, e) =>
                    {
                        selectedClipIndex = sourceIndex;
                        ClearSecondarySelection(); selectedEffect = capturedSpan.Id; overview = false; tabKey = TabFor(kind); RefreshClipSelectionVisuals(); DrawLanes(); Inspect();
                        var menu = new ContextMenu();
                        void AddM(string txt, Action act) { var mi = new MenuItem { Header = txt }; mi.Click += (_, _) => act(); menu.Items.Add(mi); }
                        AddM(Text("设起点到播放头", "Set start to playhead"), () => TrimToHead(capturedSpan, true));
                        AddM(Text("设终点到播放头", "Set end to playhead"), () => TrimToHead(capturedSpan, false));
                        if (doc.Partner(capturedSpan) != null)
                            AddM(Text("解除联动", "Unlink"), () => CommitScene(() => doc.Unlink(capturedSpan), true));
                        AddM(Text("复制效果", "Copy effect"), CopyEffects);
                        AddM(Text("删除效果片段", "Delete effect"), () =>
                        {
                            CommitScene(() => { doc.Effects.Remove(capturedSpan); selectedEffect = null; }, rebuildInspector: true);
                            RefreshClipSelectionVisuals(); DrawLanes();
                        });
                        menu.IsOpen = true;
                        e.Handled = true;
                    };

                    pill.Tag = new Target(Part.Effect, capturedSpan.Id);
                    lane.Children.Add(pill); bars.Add((pill, start, end));
                }

                // Promote/display legacy clip-level motion on the Motion track when no Motion EffectSpan overlaps that clip
                if (kind == EffectKind.Motion && !videoZoom && HasClipMotion(c.Scene) && (c.Scene.MotionMode == "screen3D") == threeD &&
                    !grouped[c.Group].Any(sp => sp.End > c.Start + 0.01 && sp.Start < c.End - 0.01))
                {
                    int capturedIdx = i;
                    var capturedClip = c;
                    double start = begin, end = begin + c.Length;
                    var proxySpan = new EffectSpan { Group = c.Group, Kind = EffectKind.Motion, Start = c.Start, End = c.End, Scene = c.Scene with { AutoZoom = false } };
                    var (fill, border, ink) = TrackColors(kind, proxySpan.Scene);
                    string title = SpanTitle(proxySpan);
                    double pxLeft = start / duration * trackW;
                    double pxWidth = Math.Max(1, (end - start) / duration * trackW);
                    var label = new TextBlock
                    {
                        Text = title, FontSize = 11, FontWeight = FontWeights.Medium,
                        Foreground = ink, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 10, 0), IsHitTestVisible = false
                    };
                    var pill = new Border
                    {
                        Height = 26, Width = pxWidth, CornerRadius = new CornerRadius(7.5), Background = fill,
                        BorderBrush = border, BorderThickness = new Thickness(0.9), Cursor = Cursors.Hand,
                        ToolTip = $"{title}  ({start:0.00} – {end:0.00} s) · " + Text("点击转为可拖动效果条", "Click to edit as motion clip"),
                        Child = label
                    };
                    AutomationProperties.SetName(pill, title);
                    Canvas.SetLeft(pill, pxLeft);
                    Canvas.SetTop(pill, 3);
                    pill.MouseLeftButtonUp += (_, e) =>
                    {
                        if (doc == null || capturedIdx >= doc.Clips.Count) return;
                        e.Handled = true;
                        PausePlayer();
                        var promoted = new EffectSpan
                        {
                            Group = capturedClip.Group, Kind = EffectKind.Motion,
                            Start = capturedClip.Start,
                            End = capturedClip.End,
                            Scene = capturedClip.Scene with { AutoZoom = false }
                        };
                        CommitScene(() =>
                        {
                            doc.Clips[capturedIdx] = doc.Clips[capturedIdx] with { Scene = ClearBaseMotion(doc.Clips[capturedIdx].Scene) };
                            doc.Effects.Add(promoted);
                            ClearSecondarySelection(); selectedEffect = promoted.Id; overview = false;
                            tabKey = TabFor(EffectKind.Motion);
                        }, rebuildInspector: true);
                        if (seek.Value < start || seek.Value > end) SetTime(start + Math.Min(0.25, (end - start) * 0.25), false);
                        RefreshClipSelectionVisuals();
                        DrawLanes();
                        QueueStill(immediate: true);
                    };
                    lane.Children.Add(pill); bars.Add((pill, start, end));
                }
            }
            laneLayouts.Add((lane, bars));
            effectLanes.Children.Add(lane);
        }
        ArrangeTrackHeight(ActualHeight > 0 ? ActualHeight : Height);
        if (group.Count != 0) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => DrawGroup()));
    }

    void CopyEffects()
    {
        if (doc == null || Index < 0) return;
        MarkTimelineCopy();
        copiedGroup = null; copiedItems = null;
        copiedClip = null; copiedCue = null; copiedLayer = null;
        var effect = ActiveEffect; copiedEffect = effect == null ? null : effect with { Scene = effect.Scene with { } };
        copied = (effect?.Scene ?? doc.Clips[Index].Scene) with { };
        ShowToast(Text("已复制效果", "Effects copied"));
    }
    void PasteEffects(bool propertiesOnly)
    {
        if (doc == null || Index < 0 || copied == null) return;
        if (copiedEffect != null && !propertiesOnly) { AddEffect(copiedEffect.Kind, copiedEffect); return; }
        if (ActiveEffect is { } destination && copiedEffect != null &&
            (destination.Kind != copiedEffect.Kind || destination.IsScreenMotion != copiedEffect.IsScreenMotion ||
                destination.IsVideoZoom != copiedEffect.IsVideoZoom))
        {
            ShowToast(Text("请选中同类效果片段。", "Select the same effect type.")); return;
        }
        CommitScene(() =>
        {
            if (ActiveEffect is { } e)
            {
                if (e.IsScreenMotion && copied.MovesCard || e.IsVideoZoom && copied.ZoomOverlay) e.Scene = copied with { };
                else e.Scene = new EffectSpan { Kind = e.Kind, Scene = copied }.Apply(e.Scene);
            }
            else
            {
                var clip = doc.Clips[Index];
                doc.Clips[Index] = clip with { Scene = copiedEffect?.Apply(clip.Scene) ?? copied with { } };
            }
        }, rebuildInspector: true);
        ShowToast(Text("已粘贴效果", "Effects pasted"));
    }
}
