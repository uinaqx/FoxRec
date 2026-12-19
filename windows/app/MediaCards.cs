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
        sourcePictures.Clear();
        pictureJobs.Cancel();
        pictureJobs.Dispose();
        mediaPictures.Clear(); waveformJobs.Clear();
    }

    static BitmapSource ToPreviewImage(SKBitmap frame)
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

    async Task<BitmapSource?> DecodeMediaPicture(string path, ProjectAsset a, CancellationToken ct)
    {
        await thumbnailSlots.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                if (a.Kind == "image")
                {
                    var image = new BitmapImage();
                    image.BeginInit(); image.DecodePixelWidth = 140; image.CacheOption = BitmapCacheOption.OnLoad;
                    image.UriSource = new Uri(path); image.EndInit(); image.Freeze();
                    return (BitmapSource)image;
                }
                int width = Math.Clamp(a.Width, 2, 140), height = Math.Clamp(a.Height, 2, 90);
                double scale = Math.Min(width / (double)Math.Max(1, a.Width), height / (double)Math.Max(1, a.Height));
                width = Math.Max(2, (int)(scale * a.Width) / 2 * 2);
                height = Math.Max(2, (int)(scale * a.Height) / 2 * 2);
                using var preview = new Decoder(path, Math.Min(.8, a.Duration * .3), width, height, 15, ct, alpha: a.Kind == "html");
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
            if (!mediaPictures.TryGetValue(path, out var task))
            {
                if (mediaPictures.Count >= 192)
                    foreach (var key in mediaPictures.Where(pair => pair.Value.IsCompleted).Take(48).Select(pair => pair.Key).ToArray())
                        mediaPictures.Remove(key);
                mediaPictures[path] = task = DecodeMediaPicture(path, asset, token);
            }
            if (await task is { } picture && !token.IsCancellationRequested) DisplayPreview(target, picture);
        }
        catch (OperationCanceledException) { }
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
    void AddRecording(RecordingSource source, bool overlay)
    {
        if (doc == null || operation != null) return;
        if (!File.Exists(Path.Combine(doc.SourceFolder(source.Id), "screen.mp4")))
        {
            ShowToast(Text("找不到录制文件", "Missing recording")); return;
        }
        if (overlay)
        {
            var asset = doc.Assets.FirstOrDefault(a => a.RecordingId == source.Id) ??
                new ProjectAsset(Guid.NewGuid(), source.Name, "screen.mp4", "video", source.Duration, source.Width, source.Height, false)
                { RecordingId = source.Id };
            NewLayer("video", asset);
        }
        else
        {
            ClearSecondarySelection();
            var sourceScene = new Scene { AutoZoom = File.Exists(Path.Combine(doc.SourceFolder(source.Id), "pointer.csv")) };
            var take = new Clip(0, source.Duration, 1, sourceScene) { SourceId = source.Id, Group = Guid.NewGuid() };
            Change(() => doc.Clips.Add(take), doc.Clips.Count);
        }
    }
    FrameworkElement RecordingCard(Project d, RecordingSource source)
    {
        var card = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var more = Tool("chevronDown", Text("录屏操作", "Recording options"), button => Menu(button, [
            (Text("添加为无声画中画", "Add as silent overlay"), () => AddRecording(source, true)),
            (Text("将完整录屏追加到主轨", "Append full recording"), () => AddRecording(source, false)),
            (Text("在文件夹中显示", "Show in folder"), () => FileLocations.OpenFolder(d.SourceFolder(source.Id)))
        ]));
        DockPanel.SetDock(more, Dock.Right); card.Children.Add(more);
        var inner = new DockPanel { Height = 50, Margin = new Thickness(4, 0, 0, 0) };
        var preview = PreviewHolder("film");
        sourcePictures[source.Id] = preview;
        var clip = d.Clips.FirstOrDefault(c => c.SourceId == source.Id);
        if (clip != null) RefreshRecordingPicture(d.ForSource(clip), source.Id);
        else LoadMediaPicture(preview, new(Guid.NewGuid(), source.Name, "screen.mp4", "video", source.Duration, source.Width, source.Height, false),
            Path.Combine(d.SourceFolder(source.Id), "screen.mp4"));
        inner.Children.Add(preview);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = DS.Text(source.Name, 12, DS.PrimaryText, FontWeights.Medium);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        info.Children.Add(name);
        var detail = DS.Text((clip == null ? Text("录屏", "Source") : Text("主轨", "Main")) + "  ·  " + Timecode(source.Duration), 10.5, DS.TertiaryText);
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        info.Children.Add(detail); inner.Children.Add(info);
        var button = SwiftViews.Hit(source.Name, "media.take." + source.Id.ToString("N"),
            new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(7), Child = inner }, _ =>
            {
                if (doc != d || operation != null) return;
                int index = d.Clips.FindIndex(c => c.SourceId == source.Id);
                if (index < 0) { AddRecording(source, false); return; }
                PausePlayer(); ClearSecondarySelection(); SetTime(d.Begin(index), true);
                RefreshClipSelectionVisuals(); Inspect(); DrawLanes(); QueueStill(true);
            });
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.ToolTip = $"{source.Name}  ·  {source.Width} × {source.Height}\n" + (clip == null
            ? Text("单击恢复到主轨", "Click to restore to the timeline")
            : Text("单击定位，拖入画布可添加无声画中画", "Click to locate or drag onto the canvas for a silent overlay"));
        MakeDraggable(button, DragRecording, source.Id);
        card.Children.Add(button);
        return card;
    }
}
