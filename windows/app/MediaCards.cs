using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    const string DragRecording = "FoxRec.RecordingId";
    readonly Dictionary<Guid, Border> sourcePictures = [];
    readonly Dictionary<string, Task<BitmapSource?>> mediaPictures = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim thumbnailSlots = new(2);
    CancellationTokenSource pictureJobs = new();

    void ResetPictures()
    {
        StopAudition();
        chosenAssets.Clear(); assetFrames.Clear(); visibleAssets.Clear(); selectionAnchor = null;
        sourcePictures.Clear();
        pictureJobs.Cancel();
        pictureJobs.Dispose();
        mediaPictures.Clear(); waveformJobs.Clear();
    }

    internal static BitmapSource ToPreviewImage(SKBitmap frame)
    {
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null,
            frame.GetPixels(), frame.ByteCount, frame.RowBytes);
        bitmap.Freeze();
        return bitmap;
    }
    static void DisplayPreview(Border holder, BitmapSource bitmap)
    {
        holder.Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
        holder.Child = null;
    }
    Border PreviewHolder(string icon) => new()
    {
        Width = 63, Height = 39, CornerRadius = new CornerRadius(5), Background = DS.ControlWell,
        Child = views.Icon(icon, 16, DS.SecondaryText), Margin = new Thickness(0, 0, 9, 0)
    };

    // Do not rebuild the panel on decode completion. The search box, focus and
    // scroll position must survive asynchronous filmstrip and artwork updates.
    void RefreshRecordingPicture(Project source, Guid id)
    {
        if (!sourcePictures.TryGetValue(id, out var holder)) return;
        using var frame = Analysis.CacheFor(source).CopyNearestFrame(Math.Min(1.1, source.Duration * .22));
        if (frame != null) DisplayPreview(holder, ToPreviewImage(frame));
    }

    async Task<BitmapSource?> DecodeMediaPicture(string path, ProjectAsset a, CancellationToken ct, double? at = null)
    {
        await thumbnailSlots.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                if (a.Kind == "image")
                {
                    var image = new BitmapImage();
                    image.BeginInit(); image.DecodePixelWidth = 240; image.CacheOption = BitmapCacheOption.OnLoad;
                    image.UriSource = new Uri(path); image.EndInit(); image.Freeze();
                    return (BitmapSource)image;
                }
                if (a.Width < 2 || a.Height < 2)
                {
                    var info = Tools.Probe(path);
                    a = a with { Width = info.W, Height = info.H };
                }
                int width = Math.Clamp(a.Width, 2, 240), height = Math.Clamp(a.Height, 2, 160);
                double scale = Math.Min(width / (double)Math.Max(1, a.Width), height / (double)Math.Max(1, a.Height));
                width = Math.Max(2, (int)(scale * a.Width) / 2 * 2);
                height = Math.Max(2, (int)(scale * a.Height) / 2 * 2);
                using var preview = new Decoder(path, at ?? Math.Min(.8, a.Duration * .3), width, height, 15, ct, alpha: a.Kind == "html", single: true);
                preview.Next();
                return ToPreviewImage(preview.Frame);
            }, ct);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        finally { thumbnailSlots.Release(); }
    }

    async void LoadMediaPicture(Border target, ProjectAsset asset, string path)
    {
        var token = pictureJobs.Token;
        try
        {
            var stamp = new FileInfo(path);
            string cacheKey = path + "|" + stamp.Length + "|" + stamp.LastWriteTimeUtc.Ticks;
            if (!mediaPictures.TryGetValue(cacheKey, out var task))
            {
                if (mediaPictures.Count >= 192)
                    foreach (var key in mediaPictures.Where(pair => pair.Value.IsCompleted).Take(48).Select(pair => pair.Key).ToArray())
                        mediaPictures.Remove(key);
                mediaPictures[cacheKey] = task = DecodeMediaPicture(path, asset, token);
            }
            if (await task is { } picture && !token.IsCancellationRequested) DisplayPreview(target, picture);
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void MakeDraggable(Button button, string type, Guid id)
    {
        Point? origin = null;
        button.PreviewMouseLeftButtonDown += (_, e) => origin = e.GetPosition(button);
        button.PreviewMouseLeftButtonUp += (_, _) => origin = null;
        button.PreviewMouseMove += (_, e) =>
        {
            if (origin is not Point start || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(button) - start).Length < 6) return;
            origin = null;
            button.ReleaseMouseCapture();
            DragDrop.DoDragDrop(button, new DataObject(type, id.ToString()), DragDropEffects.Copy);
        };
    }

    IEnumerable<RecordingSource> ProjectRecordings(Project d)
    {
        yield return new(Guid.Empty, d.DisplayTitle, d.Width, d.Height, d.Duration, d.AudioLead, d.Markers);
        foreach (var source in d.Sources) yield return source;
    }
    void AddRecording(RecordingSource source, bool overlay, double? at = null)
    {
        if (doc == null || operation != null) return;
        if (!File.Exists(Path.Combine(doc.SourceFolder(source.Id), "screen.mp4")))
        {
            ShowToast(Text("找不到录制文件", "Missing recording")); return;
        }
        if (overlay)
        {
            var asset = doc.Assets.FirstOrDefault(a => a.RecordingId == source.Id && a.Kind == "video") ??
                new ProjectAsset(Guid.NewGuid(), source.Name, "screen.mp4", "video", source.Duration, source.Width, source.Height, false)
                { RecordingId = source.Id };
            NewLayer("video", asset);
        }
        else
        {
            ClearSecondarySelection();
            var sourceScene = new Scene { AutoZoom = File.Exists(Path.Combine(doc.SourceFolder(source.Id), "pointer.csv")) };
            var take = new Clip(0, source.Duration, 1, sourceScene) { SourceId = source.Id, Group = Guid.NewGuid() };
            if (at is double t)
            {
                double before = doc.Length;
                Change(() => doc.InsertAt(t, take));
                if (t > before) KeepTimeScale(before);
                SetTime(t, true); QueueStill(true);
            }
            else Change(() => doc.Clips.Add(take), doc.Clips.Count);
        }
    }
    FrameworkElement RecordingCard(Project d, RecordingSource source)
    {
        var preview = PreviewHolder("film");
        sourcePictures[source.Id] = preview;
        var clip = d.Clips.FirstOrDefault(c => !c.IsGap && c.SourceId == source.Id);
        string folder = d.SourceFolder(source.Id);
        string file = Path.Combine(folder, "screen.mp4");
        if (clip != null) RefreshRecordingPicture(d.ForSource(clip), source.Id);
        else LoadMediaPicture(preview, new(Guid.NewGuid(), source.Name, "screen.mp4", "video", source.Duration, source.Width, source.Height, false), file);

        void Locate()
        {
            if (doc != d || operation != null) return;
            int index = d.Clips.FindIndex(c => c.SourceId == source.Id);
            if (index < 0) { AddRecording(source, false); return; }
            PausePlayer(); ClearSecondarySelection(); SetTime(d.Begin(index), true);
            RefreshClipSelectionVisuals(); Inspect(); DrawLanes(); QueueStill(true);
        }
        void Rename() => RenameMedia(source.Name, name =>
        {
            if (source.Id == Guid.Empty) { d.Title = name; Title = name + " · FoxRec"; }
            else d.Sources[d.Sources.IndexOf(source)] = source with { Name = name };
        }, false);
        void SaveVideo() => AddFavoriteFile(file, SanitizeFileName(source.Name) + ".mp4");
        var detail = (clip == null ? Text("录屏", "Source") : Text("主轨", "Main")) + "  ·  " + Timecode(source.Duration);
        string help = $"{source.Name}  ·  {source.Width} × {source.Height}\n" + (clip == null
            ? Text("单击恢复到主轨", "Click to restore to the timeline")
            : Text("单击定位，拖到主轨插入，拖到画布添加画中画", "Click to locate. Drop on the main track to insert or on the canvas to overlay."));
        var card = BrowserCard(source.Name, detail, "media.take." + source.Id.ToString("N"), preview, Locate, () => [
            (Text("插入到播放头", "Insert at playhead"), () => AddRecording(source, false, CursorTime)),
            (Text("添加为无声画中画", "Add as silent overlay"), () => AddRecording(source, true)),
            (Text("将完整录屏追加到主轨", "Append full recording"), () => AddRecording(source, false)),
            (Text("录制详情", "Recording details"), () => ShowRecordingDetails(source.Id)),
            (Text("原片快速导出…", "Quick original MP4…"), () => SaveTake(source)),
            (Text("重命名录制…", "Rename recording…"), Rename),
            (Text("收藏录屏画面", "Save screen video to library"), SaveVideo),
            (Text("在文件夹中显示", "Show in folder"), () => FileLocations.OpenFolder(folder))
        ], drag: DragRecording, dragId: source.Id, favorite: SaveVideo, help: help,
            monitor: () => PreviewSource(file, "video", source.Name + Text(" · 录屏原画", " · Screen only"),
                Text("插入主轨", "Insert"), () => AddRecording(source, false, CursorTime)));
        if (clip != null)
        {
            var input = d.ForSource(clip);
            long last = -100;
            card.MouseMove += (_, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed || Environment.TickCount64 - last < 55) return;
                last = Environment.TickCount64;
                double at = Math.Clamp(e.GetPosition(card).X / Math.Max(1, card.ActualWidth), 0, 1) * source.Duration;
                using var frame = Analysis.CacheFor(input).CopyNearestFrame(at);
                if (frame != null) DisplayPreview(preview, ToPreviewImage(frame));
            };
            card.MouseLeave += (_, _) => { if (doc == d) RefreshRecordingPicture(input, source.Id); };
        }
        return card;
    }
}
