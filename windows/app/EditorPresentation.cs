using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DogSC;

// Keyed by the take and folder creation stamps. This survives renames and
// atomic document saves, without retaining paths or changing project files.
internal sealed record TrackPresentation(string Key, double Zoom, string[] Hidden, string[] Folded,
    bool Compact, bool Expanded)
{
    internal static string? Identity(Project project)
    {
        try
        {
            var media = new FileInfo(project.Media);
            if (!media.Exists) return null;
            return $"{media.CreationTimeUtc.Ticks:x}-{media.Length:x}-{media.Directory!.CreationTimeUtc.Ticks:x}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
    internal static List<TrackPresentation> Update(List<TrackPresentation>? history, TrackPresentation view)
    {
        var result = new List<TrackPresentation>(128);
        if (view is not { Zoom: 1, Hidden.Length: 0, Folded.Length: 0, Compact: false, Expanded: false })
            result.Add(view);
        if (history != null)
            foreach (var previous in history)
            {
                if (result.Count == 128) break;
                if (previous != null && previous.Key != view.Key) result.Add(previous);
            }
        return result;
    }
}

internal sealed record EditorPlacement(int Left, int Top, int Right, int Bottom, bool Maximized)
{
    // Preserve workspace coordinates, including negative origins. USER32
    // moves the restored rect back on screen if a monitor was disconnected.
    [StructLayout(LayoutKind.Sequential)]
    struct Placement
    {
        public int Length, Flags, Show, MinX, MinY, MaxX, MaxY, Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hwnd, ref Placement placement);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr hwnd, ref Placement placement);

    internal bool Usable => (long)Right - Left is >= 300 and <= 32768 &&
        (long)Bottom - Top is >= 200 and <= 32768 && Left is >= -131072 and <= 131072 && Top is >= -131072 and <= 131072;

    internal static EditorPlacement? Capture(Window host)
    {
        if (!host.IsVisible) return null;
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(new WindowInteropHelper(host).Handle, ref placement)) return null;
        bool maximized = placement.Show == 3 || placement.Show == 2 && (placement.Flags & 2) != 0;
        var value = new EditorPlacement(placement.Left, placement.Top, placement.Right, placement.Bottom, maximized);
        return value.Usable ? value : null;
    }
    internal bool Restore(Window host)
    {
        if (!Usable || !host.IsVisible) return false;
        var placement = new Placement
        {
            Length = Marshal.SizeOf<Placement>(), Show = Maximized ? 3 : 1,
            MinX = -1, MinY = -1, MaxX = -1, MaxY = -1,
            Left = Left, Top = Top, Right = Right, Bottom = Bottom
        };
        return SetWindowPlacement(new WindowInteropHelper(host).Handle, ref placement);
    }
}

internal sealed partial class AppSettingsData
{
    public List<TrackPresentation>? Tracks { get; set; }
    public EditorPlacement? EditorPlacement { get; set; }
}

internal static partial class SettingsStore
{
    internal static EditorPlacement? Placement
    {
        get => data.EditorPlacement;
        set { if (data.EditorPlacement != value) { data.EditorPlacement = value; Save(); } }
    }
    internal static TrackPresentation? TracksFor(string key) => data.Tracks?.FirstOrDefault(view => view?.Key == key);
    internal static void SaveTracks(TrackPresentation view)
    {
        data.Tracks = TrackPresentation.Update(data.Tracks, view);
        Save();
    }
}

internal sealed partial class Editor
{
    string? trackIdentity;
    DispatcherTimer? pendingTracks;
    bool placementApplied;
    void PreparePresentation()
    {
        if (!interactive) return;
        Loaded += (_, _) =>
        {
            if (placementApplied) return;
            placementApplied = true;
            if (SettingsStore.Placement?.Restore(this) != true) WindowState = WindowState.Maximized;
        };
        Closing += (_, e) =>
        {
            if (e.Cancel) return;
            FlushTracks();
            RememberPlacement();
        };
    }
    void RememberPlacement()
    {
        if (interactive && placementApplied && EditorPlacement.Capture(this) is { } saved) SettingsStore.Placement = saved;
    }
    void ReadTrackPresentation(Project project)
    {
        trackIdentity = interactive ? TrackPresentation.Identity(project) : null;
        ApplyTrackPresentation(trackIdentity != null ? SettingsStore.TracksFor(trackIdentity) : null);
    }
    void ApplyTrackPresentation(TrackPresentation? view)
    {
        scaleTimer.Stop(); targetZoom = null;
        shortEditScale = 1;
        extraPixels = 0;
        ClearFuture();
        timelineZoom = view != null && double.IsFinite(view.Zoom) ? Math.Clamp(view.Zoom, 1, MaxZoom) : 1;
        hiddenRows.Clear(); foldedTracks.Clear();
        foreach (string key in view?.Hidden ?? [])
            if (key is "captions" or "masks" or "audio" or "overlays" or "screen3D" or "videoZoom" or "Motion" or "Camera" or "Pointer" or "Canvas")
                hiddenRows.Add(key);
        foreach (string key in view?.Folded ?? [])
            if (key is "overlays" or "masks") foldedTracks.Add(key);
        showAllLayers = view?.Expanded ?? false;
        compactLabels = view?.Compact ?? false;
        timelineScroll.ScrollToHorizontalOffset(0);
        timelineScroll.ScrollToVerticalOffset(0);
    }
    TrackPresentation TrackState(string key) => new(key, timelineZoom, hiddenRows.Order().ToArray(),
        foldedTracks.Order().ToArray(), compactLabels, showAllLayers);
    void RememberTracks()
    {
        if (!interactive || doc == null || trackIdentity == null) return;
        if (pendingTracks == null)
        {
            pendingTracks = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
            pendingTracks.Tick += (_, _) => FlushTracks();
        }
        pendingTracks.Stop(); pendingTracks.Start();
    }
    void FlushTracks()
    {
        if (pendingTracks?.IsEnabled != true) return;
        pendingTracks.Stop();
        if (trackIdentity != null) SettingsStore.SaveTracks(TrackState(trackIdentity));
    }
    void ResetTracks()
    {
        if (doc == null) return;
        ApplyTrackPresentation(null);
        EditTools(); Gutter(); DrawLanes(); ResizeFilm(); RememberTracks();
    }
}
