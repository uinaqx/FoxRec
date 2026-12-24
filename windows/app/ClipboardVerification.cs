using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Editor
{
    async Task CheckPastedPicture()
    {
        var p = doc!;
        int assets = p.Assets.Count, layers = p.Layers.Count, clips = p.Clips.Count;
        // Do not inspect or replace the actual clipboard during self-tests.
        var snapshot = p.Snapshot();
        double at = seek.Value;
        var output = await Task.Run(() => FrameForClipboard(snapshot, at, default));
        using (var decoded = SKBitmap.Decode(output.Png))
        {
            if (snapshot.Size(0) != (decoded.Width, decoded.Height) || !output.Image.IsFrozen)
                throw new Exception("Copied frame is not native size");
            var raw = new byte[decoded.ByteCount];
            output.Image.CopyPixels(raw, decoded.RowBytes, 0);
            if (!decoded.GetPixelSpan().SequenceEqual(raw)) throw new Exception("Clipboard bitmap and PNG differ");
        }
        var simulated = new DataObject();
        using var payload = new MemoryStream();
        byte[] pixels = [0,0,0,0, 0,0,255,255, 0,255,0,128, 255,0,0,255];
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, pixels, 8)));
        png.Save(payload);
        simulated.SetData("PNG", payload, false);
        var image = ReadClipboardPng(simulated) ?? throw new Exception("Clipboard PNG not decoded");
        if (!image.IsFrozen || image.PixelWidth != 2 || image.PixelHeight != 2) throw new Exception("Clipboard image size");
        rangeStart = .15;
        rangeEnd = 1.73;
        await PastePicture(image);
        if (ActiveLayer is not { Kind: "image", Start: .15, End: 1.73 } item || p.Clips.Count != clips ||
            p.Assets.Count != assets + 1 || p.Layers.Count != layers + 1)
            throw new Exception("Image did not enter the selected interval as a single overlay");
        var saved = p.Asset(p.AssetById(item.AssetId)!.File)!;
        using (var decoded = SKBitmap.Decode(saved))
            if (decoded.GetPixel(0, 0).Alpha != 0 || decoded.GetPixel(0, 1).Alpha != 128 || decoded.GetPixel(1, 0).Red != 255)
                throw new Exception("Clipboard transparency or colour lost");
        await PastePicture(image);
        if (p.Assets.Count != assets + 1 || p.Layers.Count != layers + 2 || ActiveLayer!.AssetId != item.AssetId)
            throw new Exception("Identical pictures should share one project asset");
        Undo(); Undo();
        if (p.Assets.Count != assets || p.Layers.Count != layers) throw new Exception("Paste undo");
        Redo();
        if (p.Layers.Last().Id != item.Id || !File.Exists(saved)) throw new Exception("Paste redo lost media");
        Undo();
    }
}
