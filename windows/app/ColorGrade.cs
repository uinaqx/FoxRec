using System;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace DogSC;

// Source-only color. No additional pass over the frame or copies of video
// files. An unset adjustment retains the old camera and screen draw paths.
public sealed record ColorGrade(double Brightness = 0, double Contrast = 1, double Saturation = 1,
    double Warmth = 0, double Tint = 0, bool Enabled = true)
{
    internal static readonly ColorGrade Neutral = new();
    internal static readonly ColorGrade Crisp = new(.01, 1.12, 1.09);
    internal static readonly ColorGrade Soft = new(.06, .88, .88, .05);
    internal static readonly ColorGrade Warm = new(.03, 1.03, 1.04, .48, .08);
    internal static readonly ColorGrade Cool = new(.01, 1.08, .96, -.42, -.05);
    internal static readonly ColorGrade Mono = new(0, 1.05, 0);

    internal static SKColorFilter? Filter(ColorGrade? grade, double light = 0)
    {
        if (grade is not { Enabled: true } || grade == Neutral)
            return light > 0 ? CameraProfile.Brighten(light) : null;
        static float Limit(double value, double min, double max, double fallback = 0) =>
            double.IsFinite(value) ? (float)Math.Clamp(value, min, max) : (float)fallback;
        float contrast = Limit(grade.Contrast, 0, 2, 1);
        float saturation = Limit(grade.Saturation, 0, 2, 1);
        float warmth = Limit(grade.Warmth, -1, 1) * .095f, tint = Limit(grade.Tint, -1, 1) * .06f;
        // Combine brightness and white balance before adjusting saturation.
        // Matrix offsets are normalized. Leave the alpha row untouched.
        float lift = Limit(light, 0, 1) * (46f / 255f);
        float gain = contrast * (1 - lift);
        float level = (.5f - .5f * contrast) + contrast * lift + .25f * Limit(grade.Brightness, -1, 1);
        float red = warmth + tint, green = -tint, blue = -warmth + tint;
        float neutral = 1 - saturation;
        float luma = (red * .2126f + green * .7152f + blue * .0722f) * neutral;
        float r = .2126f * neutral, g = .7152f * neutral, b = .0722f * neutral;
        return SKColorFilter.CreateColorMatrix([
            gain * (r + saturation), gain * g, gain * b, 0, level + luma + red * saturation,
            gain * r, gain * (g + saturation), gain * b, 0, level + luma + green * saturation,
            gain * r, gain * g, gain * (b + saturation), 0, level + luma + blue * saturation,
            0, 0, 0, 1, 0
        ]);
    }
}

public sealed partial record Layer
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ColorGrade? Grade { get; set; }
}
