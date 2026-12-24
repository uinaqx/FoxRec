using System;
using System.IO;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace DogSC;

// The compositor owns opaque BGRA pixels. Match the selected encoder's exact
// 4:2:0 layout before crossing the process boundary, using the recorder's
// BT.709 conversion. Each pipe writer owns and reuses one staging buffer.
internal sealed class PixelPipe
{
    const string Library = "FoxRec.Pixels.dll";
    [DllImport(Library, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern int FoxRecPixelsVersion();

    [DllImport(Library, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    internal static extern int FoxRecBgra420(IntPtr pixels, int bytes, int stride, int width, int height,
        [Out] byte[] output, int capacity, int interleave);
    [DllImport(Library, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    internal static extern int FoxRecTimedPrefix(int width, int height, int fps, int interleave, int first, int copies,
        [Out] byte[] output, int capacity);

    readonly int width, height;
    readonly bool nv12;
    byte[] buffer;
    internal string Format => nv12 ? "nv12" : "yuv420p";

    PixelPipe(int w, int h, bool interleave)
    {
        width = w;
        height = h;
        nv12 = interleave;
        buffer = GC.AllocateUninitializedArray<byte>(checked(w * h * 3 / 2));
    }

    internal static PixelPipe? Create(int w, int h, bool nv12)
    {
        if (w is < 2 or > 16384 || h is < 2 or > 16384 || ((w | h) & 1) != 0) return null;
        try { return FoxRecPixelsVersion() == 1 ? new PixelPipe(w, h, nv12) : null; }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            // Older or incomplete installs can still export using FFmpeg's RGB input.
            return null;
        }
    }

    internal ReadOnlySpan<byte> Convert(SKBitmap frame)
    {
        if (frame.Width != width || frame.Height != height || frame.ColorType != SKColorType.Bgra8888 ||
            FoxRecBgra420(frame.GetPixels(), frame.ByteCount, frame.RowBytes, width, height, buffer,
                buffer.Length, nv12 ? 1 : 0) != buffer.Length)
            throw new IOException("Invalid compositor frame layout");
        GC.KeepAlive(frame);
        return buffer;
    }

    internal byte[] Exchange(byte[]? spare)
    {
        var image = buffer;
        buffer = spare ?? GC.AllocateUninitializedArray<byte>(image.Length);
        return image;
    }

    internal void Prefix(Stream stream, byte[] data, int fps, int first, int copies)
    {
        int size;
        try { size = FoxRecTimedPrefix(width, height, fps, nv12 ? 1 : 0, first, copies, data, data.Length); }
        catch (EntryPointNotFoundException e) { throw new IOException("Update FoxRec.Pixels.dll to enable VFR export.", e); }
        if (size <= 0 || size > data.Length) throw new IOException("Invalid VFR packet");
        stream.Write(data.AsSpan(0, size));
    }
}
