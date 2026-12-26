using System;

namespace DogSC;

// Creation defaults deliberately omit geometry, media, timing on the
// timeline, IDs and keyframes. Moving an existing item isn't a style change.
internal sealed record StickerDefaults(bool Animated = true, string? Entrance = "pop", string? Exit = null,
    string Curve = "swift", double In = .45, double Out = .3, double Blur = 20,
    bool BlurCamera = false, bool HideScreen = false, bool HideCamera = false)
{
    internal static StickerDefaults From(Layer layer) => new(layer.Animated, layer.Entrance, layer.Exit,
        layer.AnimationCurve, layer.EnterDuration, layer.ExitDuration, layer.BackdropBlur,
        layer.BackdropBlurIncludesCamera, layer.HidesScreen, layer.HidesCamera);

    internal void Apply(Layer item)
    {
        if (item.Kind != "image") return;
        static string? Mode(string? name) => name is null or "none" or "fade" or "pop" or "slideLeft" or "slideRight" or
            "slideUp" or "slideDown" or "slideTopLeft" or "slideTopRight" or "slideBottomLeft" or "slideBottomRight" ? name : "fade";
        item.Animated = Animated; item.Entrance = Mode(Entrance); item.Exit = Mode(Exit);
        item.AnimationCurve = Curve is "linear" or "smooth" or "gentle" ? Curve : "swift";
        item.EnterDuration = Math.Clamp(In, 0, 2); item.ExitDuration = Math.Clamp(Out, 0, 2);
        item.BackdropBlur = Math.Clamp(Blur, 0, 60); item.BackdropBlurIncludesCamera = BlurCamera;
        item.HidesScreen = HideScreen; item.HidesCamera = HideCamera;
    }
}

internal sealed record MotionDefaults(double Scale, double X, double Y, double Pitch, double Yaw, double Roll,
    double Perspective, ZoomCurve? Easing, double In, double Out)
{
    internal static MotionDefaults From(Scene scene) => new(scene.Zoom, scene.FocusX, scene.FocusY, scene.TiltY,
        scene.Tilt, scene.Roll, scene.Perspective, scene.ZoomEasing, scene.EnterDuration, scene.ExitDuration);

    internal void Apply(Scene scene)
    {
        scene.Zoom = Math.Clamp(Scale, .2, 4);
        scene.FocusX = Math.Clamp(X, 0, 1); scene.FocusY = Math.Clamp(Y, 0, 1);
        scene.TiltY = Math.Clamp(Pitch, -89, 89); scene.Tilt = Math.Clamp(Yaw, -89, 89);
        scene.Roll = Math.Clamp(Roll, -180, 180); scene.Perspective = Math.Clamp(Perspective, 0, 2);
        scene.ZoomEasing = Easing?.Normalize();
        scene.EnterDuration = Math.Clamp(In, 0, 5); scene.ExitDuration = Math.Clamp(Out, 0, 5);
    }
}

internal sealed record CreationDefaults(StickerDefaults? Sticker = null, MotionDefaults? Screen = null,
    double Zoom = 1.6, bool CameraAboveVideo = true)
{
    internal void Apply(Layer item)
    {
        if (item.Kind == "image") (Sticker ?? new()).Apply(item);
        if (item.Kind == "video") item.BehindCamera = CameraAboveVideo;
    }
}

internal sealed partial class AppSettingsData
{
    public CreationDefaults? Creation { get; set; }
}
internal static partial class SettingsStore
{
    internal static CreationDefaults Creation
    {
        get => data.Creation ?? new();
        set { if (Creation != value) { data.Creation = value; Save(); } }
    }
}

internal sealed partial class Editor
{
    readonly record struct StyleEdit(Guid Item, object? Style)
    {
        internal CreationDefaults Apply(StyleEdit next, CreationDefaults defaults)
        {
            if (Item == Guid.Empty || Item != next.Item || Equals(Style, next.Style)) return defaults;
            return next.Style switch
            {
                StickerDefaults sticker => defaults with { Sticker = sticker },
                MotionDefaults motion => defaults with { Screen = motion },
                double scale => defaults with { Zoom = Math.Clamp(scale, 1, 6) },
                bool behind => defaults with { CameraAboveVideo = behind },
                _ => defaults
            };
        }
    }
    StyleEdit pendingStyle;
    StyleEdit CreationStyle()
    {
        if (!interactive) return default;
        if (ActiveLayer is { Kind: "image" } image) return new(image.Id, StickerDefaults.From(image));
        if (ActiveLayer is { Kind: "video" } video) return new(video.Id, video.BehindCamera);
        if (ActiveEffect is { Kind: EffectKind.Motion } motion)
            return new(motion.Id, motion.IsScreenMotion ? MotionDefaults.From(motion.Scene) :
                motion.Scene.MotionMode == "zoom" ? motion.Scene.Zoom : null);
        return default;
    }
    void FinishStyle(StyleEdit before)
    {
        if (interactive && before.Item != Guid.Empty)
            SettingsStore.Creation = before.Apply(CreationStyle(), SettingsStore.Creation);
    }
}
