using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DogSC;

internal static class Appearance
{
    static readonly List<(SolidColorBrush Brush, Color Light, Color Dark)> palette = [];
    public static bool Dark { get; private set; } = IsDark(SettingsStore.Appearance);
    static bool IsDark(string value)
    {
        if (value != "system") return value == "dark";
        if (!OperatingSystem.IsWindows()) return false;
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
        catch (Exception) { return false; }
    }
    public static Brush Pair(string light, string dark)
    {
        var a = (Color)ColorConverter.ConvertFromString(light);
        var b = (Color)ColorConverter.ConvertFromString(dark);
        var brush = new SolidColorBrush(Dark ? b : a);
        palette.Add((brush, a, b));
        return brush;
    }
    public static void Apply(string mode)
    {
        Dark = IsDark(mode);
        foreach (var (brush, light, dark) in palette)
            if (!brush.IsFrozen) brush.Color = Dark ? dark : light;
    }
    public static readonly Brush Ground = Pair("#F2F2F0", "#1B1B1A");
    public static readonly Brush Caption = Pair("#EAEAE9", "#363634");
    public static readonly Brush Audio = Pair("#DBEBE5", "#253E36");
    public static readonly Brush Overlay = Pair("#E6E2F2", "#3C354D");
    public static readonly Brush Rail = Pair("#14000000", "#20FFFFFF");
    public static readonly Brush Thumb = Pair("#54000000", "#72FFFFFF");
    public static readonly Brush ThumbHover = Pair("#88000000", "#9CFFFFFF");
    public static readonly Brush PublicInk = Pair("#1A1A1A", "#ECECE9");
    public static readonly Brush PublicMuted = Pair("#5C5C5C", "#B3B2AE");
    public static readonly Brush PublicFaint = Pair("#858585", "#9F9F98");
    public static readonly Brush PublicWell = Pair("#0E000000", "#15FFFFFF");
    public static readonly Brush PublicPanel = Pair("#FAFAF9", "#232322");
    public static readonly Brush PublicOnInk = Pair("#FFFFFF", "#1B1B1A");
}
