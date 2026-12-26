using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using static DogSC.L;

namespace DogSC;

// Appearance only. Presets never carry source paths, recorded media, edits,
// camera calibration or the linkage of the original project.
internal sealed record LayoutPreset(string Name, bool Full, string Shape, string Corner, double CameraX,
    double CameraY, double Size, double Roundness, double ScreenX, double ScreenY, double Scale,
    bool Docked = false, double ScaleDuringZoom = 1)
{
    internal static LayoutPreset From(string name, Scene camera, Scene screen) =>
        new(name.Trim(), camera.CameraFullscreen, camera.CameraShape, camera.CameraCorner,
            camera.CameraX, camera.CameraY, camera.CameraSize, camera.CameraRoundness,
            screen.MovesCard ? screen.FocusX : screen.ContentX, screen.MovesCard ? screen.FocusY : screen.ContentY,
            screen.MovesCard ? screen.Zoom : screen.ContentScale, camera.CameraDocked, camera.CameraScaleDuringZoom);

    internal Scene Camera(Scene basis) => basis with
    {
        CameraFullscreen = Full, CameraHidden = false, CameraOpacity = 1, CameraIntro = false,
        CameraShape = Shape is "circle" or "square" or "wide" or "portrait" ? Shape : "rounded",
        CameraCorner = Corner is "BL" or "TL" or "TR" ? Corner : "BR",
        CameraX = CameraX < 0 ? -1 : Math.Clamp(CameraX, 0, 1),
        CameraY = CameraY < 0 ? -1 : Math.Clamp(CameraY, 0, 1),
        CameraSize = Math.Clamp(Size, .02, .95), CameraRoundness = Math.Clamp(Roundness, 0, 1),
        CameraDocked = Docked, CameraScaleDuringZoom = Math.Clamp(ScaleDuringZoom, .1, 2)
    };

    internal Scene Screen(Scene basis) => basis with
    {
        FocusX = Math.Clamp(ScreenX, 0, 1), FocusY = Math.Clamp(ScreenY, 0, 1), Zoom = Math.Clamp(Scale, .2, 4),
        MovesCard = true, MotionMode = "screen3D", Tilt = 0, TiltY = 0, Roll = 0,
        AutoZoom = false, ClickFocus = false, FollowCursor = false, PushIn = false, DynamicTilt = false, FocusBlur = false
    };
    internal static LayoutPreset Split(bool left) => new(left ? Text("左侧人像", "Presenter left") : Text("右侧人像", "Presenter right"),
        false, "portrait", left ? "BL" : "BR", left ? .16 : .84, .5, .26, .16, left ? 1 : 0, .5, .66);
}

internal sealed partial class AppSettingsData
{
    public List<LayoutPreset>? Layouts { get; set; }
}

internal static partial class SettingsStore
{
    internal static IReadOnlyList<LayoutPreset> Layouts => data.Layouts ?? [];
    internal static void SaveLayout(LayoutPreset layout, bool remove)
    {
        var list = Layouts.Where(v => v != null && !string.Equals(v.Name, layout.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!remove) list.Insert(0, layout);
        data.Layouts = list;
        Save();
    }
}

public sealed partial class Project
{
    internal EffectSpan? Partner(EffectSpan effect)
    {
        if (effect.LayoutLink is not Guid link || link == Guid.Empty ||
            !(effect.IsScreenMotion || effect.Kind == EffectKind.Camera)) return null;
        return Effects.FirstOrDefault(e => e.Group == effect.Group && e.LayoutLink == link && e.Id != effect.Id &&
            (effect.IsScreenMotion ? e.Kind == EffectKind.Camera : e.IsScreenMotion));
    }

    internal void Unlink(EffectSpan span)
    {
        if (Partner(span) is { } linked) linked.LayoutLink = null;
        span.LayoutLink = null;
    }

    internal EffectSpan? PlaceLayout(Clip clip, double time, LayoutPreset layout, bool paired, bool dryRun = false)
    {
        if (time < clip.Start || time >= clip.End) return null;
        var camera = EffectAt(EffectKind.Camera, time, clip.Group);
        var card = paired ? Effects.LastOrDefault(e => e.Group == clip.Group && e.IsScreenMotion &&
            e.Start <= time && time < e.End) : null;
        double start = camera?.Start ?? card?.Start ?? time;
        double end = camera?.End ?? card?.End ?? Math.Min(clip.End, start + 2.5 * clip.Speed);
        foreach (var effect in Effects)
        {
            if (effect.Group != clip.Group || effect.Start <= time) continue;
            if (camera == null && effect.Kind == EffectKind.Camera || paired && card == null && effect.IsScreenMotion)
                end = Math.Min(end, effect.Start);
        }
        if (end - start < Math.Min(clip.Speed * .05, .05)) return null;
        if (dryRun) return camera ?? new EffectSpan();
        var scene = SceneAt(clip, time);
        var link = camera?.LayoutLink ?? card?.LayoutLink ?? Guid.NewGuid();
        if (camera == null)
        {
            camera = new EffectSpan { Kind = EffectKind.Camera, Group = clip.Group, Start = start, End = end,
                Scene = scene with { CameraEnterDuration = .45, CameraExitDuration = .45 } };
            Effects.Add(camera);
        }
        else Unlink(camera);
        camera.Scene = layout.Camera(camera.Scene);
        if (!paired) return camera;
        if (card == null)
        {
            card = new EffectSpan { Kind = EffectKind.Motion, Group = clip.Group, Start = start, End = end,
                Scene = scene with { EnterDuration = camera.Scene.CameraEnterDuration, ExitDuration = camera.Scene.CameraExitDuration } };
            Effects.Add(card);
        }
        else Unlink(card);
        card.Scene = layout.Screen(card.Scene);
        camera.LayoutLink = card.LayoutLink = link;
        return camera;
    }

    internal EffectSpan SplitEffect(EffectSpan active, double at)
    {
        var partner = Partner(active);
        bool together = partner != null && at - partner.Start >= .03 && partner.End - at >= .03;
        Guid? link = together ? Guid.NewGuid() : null;
        EffectSpan Divide(EffectSpan span)
        {
            var tail = span with { Start = at, Scene = span.Scene with { }, Id = Guid.NewGuid(), LayoutLink = link };
            if (span.Kind is EffectKind.Motion or EffectKind.Camera)
            {
                var timing = span.Timing ?? new();
                tail.Timing = timing with { Before = timing.Before + at - span.Start };
                span.Timing = timing with { After = timing.After + span.End - at };
            }
            span.End = at; Effects.Add(tail);
            return tail;
        }
        if (together) Divide(partner!);
        else Unlink(active);
        return Divide(active);
    }
}

internal sealed partial class Editor
{
    sealed class TimeEdit
    {
        readonly Clip clip;
        readonly EffectSpan active;
        readonly EffectSpan? partner;
        readonly double start, end, otherStart, otherEnd;

        internal TimeEdit(Project project, Clip clip, EffectSpan active)
        {
            this.clip = clip; this.active = active;
            partner = project.Partner(active);
            start = active.Start; end = active.End;
            otherStart = partner?.Start ?? 0; otherEnd = partner?.End ?? 0;
        }

        internal void Set(double from, double to)
        {
            if (partner != null)
            {
                // Apply the same movement to both tracks, preserving any offset
                // in an imported pair. Never push the partner past the take.
                double min = Math.Min(clip.Start, otherStart), max = Math.Max(clip.End, otherEnd);
                double a = from - start, b = to - end;
                double length = Math.Min(.03, otherEnd - otherStart);
                if (Math.Abs(a - b) < .000001) a = b = Math.Clamp(a, min - otherStart, max - otherEnd);
                else if (b == 0) a = Math.Clamp(a, min - otherStart, otherEnd - otherStart - length);
                else if (a == 0) b = Math.Clamp(b, otherStart - otherEnd + length, max - otherEnd);
                partner.Start = otherStart + a; partner.End = otherEnd + b;
                from = start + a; to = end + b;
            }
            active.Start = from; active.End = to;
        }
        internal void Reset() => Set(start, end);
        internal EffectSpan? Paired => partner;
    }

    LayoutPreset? CurrentLayout(string name)
    {
        if (doc is not { } p || Index < 0) return null;
        var (i, time) = p.Map(seek.Value);
        var clip = p.Clips[i];
        var scene = p.SceneAt(clip, time);
        var card = p.Effects.LastOrDefault(e => e.IsScreenMotion && e.Group == clip.Group && e.Start <= time && time < e.End);
        return LayoutPreset.From(name, scene, card?.Scene ?? scene);
    }

    void InsertLayout(LayoutPreset? layout, bool linked)
    {
        if (doc is not { } p || operation != null || layout == null) return;
        var (i, time) = p.Map(seek.Value);
        var clip = p.Clips[i];
        // Validate there is room on both tracks before creating an undo item.
        if (p.PlaceLayout(clip, time, layout, linked, dryRun: true) == null)
        {
            ShowToast(Text("播放头附近没有足够的空间，请移动播放头。", "Move the playhead to a longer gap."));
            return;
        }
        PausePlayer();
        CommitScene(() =>
        {
            var result = p.PlaceLayout(clip, time, layout, linked)!;
            ClearSecondarySelection(); selectedEffect = result.Id; selectedClipIndex = i;
            overview = false; tabKey = "摄像头";
        }, rebuildInspector: true);
        hiddenRows.Remove("Camera");
        if (linked) hiddenRows.Remove("screen3D");
        RememberTracks(); Gutter(); RefreshClipSelectionVisuals(); DrawLanes();
    }

    void TrimToHead(EffectSpan span, bool start)
    {
        if (doc is not { } p) return;
        var (index, src) = p.Map(seek.Value);
        var clip = p.Clips[index];
        if (clip.Group != span.Group || (start ? src >= span.End - .05 : src <= span.Start + .05)) return;
        var timing = new TimeEdit(p, clip, span);
        CommitScene(() => timing.Set(start ? src : span.Start, start ? span.End : src), true);
        DrawLanes();
    }

    void ShowLinkedTiming(EffectSpan? partner, Clip clip, double begin, double duration, double width)
    {
        if (partner == null) return;
        foreach (var (_, bars) in laneLayouts)
            foreach (var (bar, _, _) in bars)
            {
                if (bar.Tag is not Target { Track: Part.Effect } hit || hit.Id != partner.Id) continue;
                double lo = Math.Max(clip.Start, partner.Start), hi = Math.Min(clip.End, partner.End);
                if (hi <= lo) continue;
                Canvas.SetLeft(bar, (begin + (lo - clip.Start) / clip.Speed) / duration * width);
                bar.Width = Math.Max(1, (hi - lo) / clip.Speed / duration * width);
            }
    }

    void NameLayout()
    {
        var body = new StackPanel { Margin = new Thickness(18) };
        string title = Text("保存相机与屏幕布局", "Save camera and screen layout");
        var win = Dialog(this, title, body, 370);
        var name = Input("", Text("预设名称", "Preset name")); name.MaxLength = 80;
        var save = DS.PillButton(Text("保存", "Save"), () =>
        {
            if (CurrentLayout(name.Text) is not { Name.Length: > 0 } layout) return;
            SettingsStore.SaveLayout(layout, false); win.Close();
        }, "bookmark", "primary");
        save.IsEnabled = false; save.IsDefault = true;
        name.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);
        body.Children.Add(DS.Section(title, [name, DS.Text(Text("同名预设会更新", "Replaces a preset with the same name"), 11, DS.SecondaryText)]));
        body.Children.Add(save);
        win.Loaded += (_, _) => name.Focus();
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.ShowDialog();
    }

    void LayoutMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        void Add(string name, Action action, ItemsControl? container = null)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => action();
            (container ?? menu).Items.Add(item);
        }
        foreach (bool left in new[] { true, false })
        {
            var split = LayoutPreset.Split(left);
            Add(split.Name, () => InsertLayout(split, true));
        }
        menu.Items.Add(new Separator());
        var layouts = SettingsStore.Layouts.Where(v => !string.IsNullOrWhiteSpace(v?.Name)).ToList();
        foreach (var preset in layouts) Add(preset.Name, () => InsertLayout(preset, true));
        Add(Text("存为预设…", "Save as preset…"), NameLayout);
        if (layouts.Count > 0)
        {
            var delete = new MenuItem { Header = Text("删除预设", "Delete preset") };
            foreach (var preset in layouts) Add(preset.Name, () => SettingsStore.SaveLayout(preset, true), delete);
            menu.Items.Add(delete);
        }
        menu.IsOpen = true;
    }

    FrameworkElement LayoutSection(Clip clip)
    {
        var row = new Grid();
        foreach (var units in new[] { 1d, 1, 1.24 }) row.ColumnDefinitions.Add(new() { Width = new GridLength(units, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        void Add(Button button) { Grid.SetColumn(button, row.Children.Count); row.Children.Add(button); }
        Add(DS.PillButton(Text("当前", "Current"), () => InsertLayout(CurrentLayout(""), false), id: "layout.current"));
        Add(DS.PillButton(Text("全屏", "Full"), () => InsertLayout(CurrentLayout("")! with { Full = true }, false), id: "layout.full"));
        Add(DS.PillButton(Text("画中画", "Inset"), () => InsertLayout(LayoutPreset.From("", clip.Scene, clip.Scene)
            with { Full = false }, false), id: "layout.inset"));
        var title = Text("我的摄像头布局预设", "My camera layouts");
        var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 3; ++i) dots.Children.Add(new System.Windows.Shapes.Ellipse
            { Width = 3.5, Height = 3.5, Margin = new Thickness(1), Fill = DS.SecondaryText });
        var menu = SwiftViews.Hit(title, "layout.presets", dots, LayoutMenu);
        menu.ToolTip = title; menu.Width = 28;
        Add(menu);
        return DS.Section(Text("在播放头切换布局", "Switch layout at playhead"), [row]);
    }
}
