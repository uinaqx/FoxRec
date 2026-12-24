using System;

namespace DogSC;

// DogSC authors window radii on a 1080-point short edge. Device radii
// instead scale with the visible content, independently from the bezel.
public sealed record FrameAppearance(double Toolbar, double OuterRadius, double ContentRadius, string Direction = "auto")
{
    internal static FrameAppearance Defaults(string style) => style switch
    {
        "phone" => new(1, 64, 40),
        "tablet" => new(1, 48, 24),
        "window" or "windowDark" => new(.96, 22, 0),
        "browser" or "browserDark" => new(1.08, 22, 0),
        "windows" => new(1, 10, 0),
        _ => new(1, 24, 24)
    };
    internal static void Select(Scene scene, string style)
    {
        scene.MockupStyle = style; scene.Frame = style.Length > 0;
        if (style == "dark") { scene.FrameDetail = null; return; }
        var detail = Defaults(style);
        scene.FrameDetail = style.Length > 0 ? detail : null;
        scene.FrameScale = 1;
        scene.Radius = detail.ContentRadius / 1080;
        scene.BorderWidth = 0; scene.BorderColor = "#FFFFFF";
        scene.Shadow = true;
        scene.ShadowStrength = style switch { "" => .28, "windowDark" => .32, "browser" => .22, "browserDark" => .30, _ => .24 };
    }

    internal readonly record struct Metrics(float Inner, float Outer, float Bezel, bool Landscape);

    internal Metrics Resolve(string style, float w, float h, float unit, float frameScale, float entrance)
    {
        float shortSide = Math.Max(1, Math.Min(w, h));
        float scale = unit * entrance / 1080;
        float inside = (float)Math.Clamp(ContentRadius, 0, 160);
        float outside = (float)Math.Clamp(OuterRadius, 0, 160);
        if (style is not ("phone" or "tablet"))
            return new(Math.Min(shortSide / 2, inside * scale * frameScale),
                Math.Min(shortSide / 2, outside * scale * frameScale), 0, false);
        bool phone = style == "phone";
        float bezel = Math.Min(Math.Max(shortSide * (phone ? .036f : .046f) * frameScale, 2 * scale), shortSide * (phone ? .08f : .09f));
        float native = shortSide * (phone ? .145f : .034f);
        bool landscape = Direction == "landscape" || Direction != "portrait" && w >= h;
        return new(Math.Min(shortSide / 2, native * inside / (phone ? 40 : 24)),
            Math.Min(shortSide / 2 + bezel, (native + bezel) * outside / (phone ? 64 : 48)), bezel, landscape);
    }
}
