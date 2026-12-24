using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    [DllImport("user32.dll")]
    static extern uint GetClipboardSequenceNumber();

    // Copying a clip does not overwrite the user's Windows clipboard. Keep
    // only its sequence number, so a later external screenshot takes priority.
    uint? timelineCopySequence;
    void MarkTimelineCopy() => timelineCopySequence = GetClipboardSequenceNumber();

    static (BitmapSource Image, byte[] Png) FrameForClipboard(Project project, double at, CancellationToken ct)
    {
        at = Math.Clamp(at, 0, Math.Max(0, project.Length - .00001));
        Media.ValidateMedia(project, false, new(at, Math.Min(project.Length, at + .000001)));
        using var frame = Media.RenderStillBitmap(project, at, 0, ct);
        using var image = SkiaSharp.SKImage.FromBitmap(frame);
        using var png = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100) ?? throw new IOException("PNG encoding failed");
        ct.ThrowIfCancellationRequested();
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, System.Windows.Media.PixelFormats.Bgra32,
            null, frame.GetPixels(), frame.ByteCount, frame.RowBytes);
        bitmap.Freeze();
        return (bitmap, png.ToArray());
    }

    async void CopyCurrentFrame()
    {
        if (doc == null || operation != null) return;
        PausePlayer();
        var snap = doc.Snapshot(); double at = seek.Value;
        uint sequence = GetClipboardSequenceNumber();
        using var cancel = operation = new CancellationTokenSource();
        try
        {
            var frame = await Task.Run(() => FrameForClipboard(snap, at, cancel.Token), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (sequence != GetClipboardSequenceNumber())
            {
                ShowToast(Text("剪贴板内容已更改，保留最新复制的内容。", "Clipboard changed. Kept the newer copy."));
                return;
            }
            using var stream = new MemoryStream(frame.Png, writable: false);
            var data = new DataObject();
            data.SetImage(frame.Image);
            data.SetData("PNG", stream, false);
            Clipboard.SetDataObject(data, true);
            timelineCopySequence = null;
            ShowToast(Text("已复制当前帧", "Frame copied") + $"  ·  {frame.Image.PixelWidth} × {frame.Image.PixelHeight}");
        }
        catch (OperationCanceledException) { }
        catch (ExternalException) { ShowToast(Text("剪贴板正忙，请稍后重试。", "Clipboard busy. Try again.")); }
        catch (Exception ex) { ShowToast(ex.Message); }
        finally { if (ReferenceEquals(operation, cancel)) operation = null; }
    }

    void PasteCommand(bool pictureOnly = false)
    {
        if (doc == null || operation != null) return;
        if (!pictureOnly && timelineCopySequence == GetClipboardSequenceNumber())
        {
            PasteSelection(); return;
        }
        try
        {
            // Prefer the registered PNG format for transparent screenshots.
            // Never request HTML, file lists or serialized clipboard objects.
            var data = Clipboard.GetDataObject();
            BitmapSource? picture = null;
            if (data != null && data.GetDataPresent("PNG", false))
                picture = ReadClipboardPng(data);
            picture ??= Clipboard.ContainsImage() ? Clipboard.GetImage() : null;
            if (picture != null)
            {
                _ = PastePicture(picture);
                return;
            }
            if (pictureOnly) ShowToast(Text("先复制图片或截图", "Copy an image or a screenshot first."));
            else PasteSelection();
        }
        catch (ExternalException) { ShowToast(Text("剪贴板正忙，请稍后重试。", "Clipboard busy. Try again.")); }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    static BitmapSource? ReadClipboardPng(IDataObject data)
    {
        if (!data.TryGetData<MemoryStream>("PNG", false, out var bytes) || bytes == null) return null;
        if (bytes.Length > 128 * 1024 * 1024) throw new InvalidDataException(Text("图片过大", "Image too large"));
        // Read the dimensions before decoding the pixels. Leave the stream
        // owned by the clipboard provider untouched.
        using var stream = new MemoryStream(bytes.ToArray(), false);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        var source = decoder.Frames[0];
        CheckImageSize(source);
        // Detach from the clipboard provider, retaining transparency.
        var bitmap = new WriteableBitmap(source);
        bitmap.Freeze();
        return bitmap;
    }

    static void CheckImageSize(BitmapSource source)
    {
        if (source.PixelWidth < 1 || source.PixelHeight < 1 || (long)source.PixelWidth * source.PixelHeight > 100_000_000)
            throw new InvalidDataException(Text("图片尺寸无效或过大", "Image dimensions are invalid or too large."));
    }

    async Task PastePicture(BitmapSource picture)
    {
        if (doc is not { } current || operation != null) return;
        PausePlayer();
        using var src = operation = new CancellationTokenSource();
        try
        {
            CheckImageSize(picture);
            if (!picture.IsFrozen)
            {
                picture = new WriteableBitmap(picture);
                picture.Freeze();
            }
            var copy = current.Snapshot();
            using var batch = new Imports(copy, src.Token);
            double at = Range?.Start ?? Math.Min(seek.Value, Math.Max(0, copy.Length - .1));
            double end = Range?.End ?? Math.Min(at + 3, copy.Length);
            string name = Text("剪贴板图片.png", "Clipboard image.png");
            var layer = await Task.Run(() =>
            {
                var temp = Directory.CreateTempSubdirectory("FoxRec-image-");
                try
                {
                    string file = Path.Combine(temp.FullName, name);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(picture));
                    using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
                        encoder.Save(output);
                    src.Token.ThrowIfCancellationRequested();
                    var asset = batch.ImportAsset(file);
                    var item = new Layer { AssetId = asset.Id, Kind = "image", Start = at, End = end,
                        X = .5, Y = .5, Size = .44, Shape = "original", Radius = 0 };
                    SettingsStore.Creation.Apply(item);
                    copy.Layers.Add(item);
                    copy.Validate();
                    return item;
                }
                finally { temp.Delete(true); }
            }, src.Token);
            src.Token.ThrowIfCancellationRequested();
            if (doc != current) return;
            operation = null;
            ClearSecondarySelection();
            Change(() => current.Restore(copy), retime: false);
            if (!current.Layers.Any(l => l.Id == layer.Id)) return;
            batch.Commit();
            SelectLayer(layer);
            ShowToast(Text("图片已作为贴图添加", "Image pasted as a sticker"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
        finally { if (operation == src) operation = null; }
    }
}
