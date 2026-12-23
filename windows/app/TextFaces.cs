using System;
using System.Collections.Generic;
using System.IO;
using SkiaSharp;

namespace DogSC;

internal static class TextFaces
{
    static readonly Lazy<SKTypeface> regular = new(() => Bundled("65-Medium"));
    static readonly Lazy<SKTypeface> strong = new(() => Bundled("75-SemiBold"));
    static readonly Dictionary<(string, bool), SKTypeface> installed = new();

    static SKTypeface Bundled(string suffix)
    {
        string name = $"AlibabaPuHuiTi-3-{suffix}.otf";
        foreach (string file in new[] { Path.Combine(AppContext.BaseDirectory, "Fonts", name), Path.Combine("Resources", "Fonts", name) })
            if (File.Exists(file) && SKTypeface.FromFile(file) is { } face) return face;
        return SKTypeface.FromFamilyName("Microsoft YaHei UI") ?? SKTypeface.Default;
    }
    internal static SKTypeface Resolve(string design, string? family, bool bold, string text)
    {
        var fallback = (bold ? strong : regular).Value;
        string? choice = family?.Trim();
        if (string.IsNullOrEmpty(choice)) choice = design switch
        {
            "system" => "Segoe UI", "rounded" => "Arial Rounded MT Bold",
            "serif" => "Georgia", "mono" => "Consolas", _ => null
        };
        if (string.IsNullOrEmpty(choice) || choice.Length > 128) return fallback;
        SKTypeface face;
        lock (installed)
        {
            var key = (choice, bold);
            if (!installed.TryGetValue(key, out face!))
            {
                var match = SKFontManager.Default.MatchFamily(choice, bold ? SKFontStyle.Bold : SKFontStyle.Normal);
                face = match ?? fallback;
                // A running composition may still hold a reference after eviction.
                if (installed.Count >= 48) installed.Clear();
                installed[key] = face;
            }
        }
        // A Latin-only family must not turn Chinese captions into empty boxes.
        return face.ContainsGlyphs(text) ? face : fallback;
    }
}
