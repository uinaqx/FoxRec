using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    readonly Dictionary<string, Task<PeakIndex?>> waveformJobs = new(StringComparer.OrdinalIgnoreCase);

    static float[] ReadAudioPeaks(string path, double duration, CancellationToken ct)
    {
        const int rate = 4000;
        int count = (int)Math.Clamp(duration * 140, 256, 16000);
        var peaks = new float[count];
        long total = Math.Max(1, (long)Math.Round(rate * duration)), sample = 0;
        using var process = Tools.Start("ffmpeg", ["-nostdin", "-v", "error", "-i", path, "-map", "0:a:0", "-vn",
            "-ac", "1", "-ar", rate.ToString(), "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1"], output: true);
        using var stop = ct.Register(() => Tools.Kill(process));
        var errors = process.StandardError.ReadToEndAsync();
        var buffer = new byte[32 * 1024];
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int n = process.StandardOutput.BaseStream.ReadAtLeast(buffer, buffer.Length, false);
                if (n <= 0) break;
                for (int i = 0; i + 1 < n; i += 2, ++sample)
                {
                    int bin = (int)Math.Min(count - 1, sample * count / total);
                    int value = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(i, 2));
                    peaks[bin] = Math.Max(peaks[bin], Math.Abs(value) / 32768f);
                }
            }
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException(errors.GetAwaiter().GetResult());
            return peaks;
        }
        finally { Tools.Kill(process); }
    }

    async Task<PeakIndex?> DecodePeaks(string path, double duration, CancellationToken ct)
    {
        try
        {
            await thumbnailSlots.WaitAsync(ct);
            try
            {
                return await Task.Run(() =>
                {
                    if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) &&
                        PeakIndex.Read(path, ct, 65536) is { } pcm) return pcm;
                    return PeakIndex.FromLevels(ReadAudioPeaks(path, duration, ct), duration);
                }, ct);
            }
            finally { thumbnailSlots.Release(); }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    Task<PeakIndex?>? LayerPeaks(Project d, Layer layer)
    {
        if (d.AssetById(layer.AssetId) is not { Duration: > 0, HasAudio: true } asset ||
            d.LayerFile(layer) is not string path || !File.Exists(path)) return null;
        if (waveformJobs.TryGetValue(path, out var task)) return task;
        if (waveformJobs.Count >= 192)
            foreach (var key in waveformJobs.Where(p => p.Value.IsCompleted).Take(32).Select(p => p.Key).ToArray())
                waveformJobs.Remove(key);
        return waveformJobs[path] = DecodePeaks(path, asset.Duration, pictureJobs.Token);
    }

    async void DrawAudioPeaks(System.Windows.Shapes.Path wavePath, Project d, Layer layer, int width)
    {
        var token = pictureJobs.Token;
        try
        {
            if (LayerPeaks(d, layer) is not { } task) return;
            if (await task is not { } peaks || token.IsCancellationRequested || !ReferenceEquals(d, doc)) return;
            int bars = Math.Clamp(width / 3, 3, 900);
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                double length = layer.End - layer.Start;
                for (int i = 0; i < bars; i++)
                {
                    double t = length * i / bars;
                    double peak = peaks.Peak(layer.Offset + t * layer.Speed, layer.Offset + (t + length / bars) * layer.Speed);
                    double gain = layer.Muted ? 0 : layer.Volume;
                    if (layer.FadeIn > 0) gain *= Math.Min(1, t / layer.FadeIn);
                    if (layer.FadeOut > 0) gain *= Math.Min(1, (length - t) / layer.FadeOut);
                    double h = .35 + 4.3 * Math.Sqrt(Math.Clamp(peak * gain, 0, 1));
                    g.BeginFigure(new Point(i * 3 + 1, 5 - h), false, false);
                    g.LineTo(new Point(i * 3 + 1, 5 + h), true, false);
                }
            }
            geometry.Freeze();
            wavePath.Data = geometry;
        }
        catch (OperationCanceledException) { }
    }

    FrameworkElement AudioStrip(TextBlock name, Project d, Layer layer, int width)
    {
        var row = new Grid { IsHitTestVisible = false, ClipToBounds = true };
        name.VerticalAlignment = VerticalAlignment.Top; name.FontSize = 10;
        name.Text = layer.Muted ? Text("已静音 · ", "Muted · ") + name.Text : name.Text;
        var wavePath = new System.Windows.Shapes.Path
        {
            Stroke = DS.TealInk, StrokeThickness = 1.6, Opacity = layer.Muted ? .2 : .67,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2),
            Stretch = Stretch.Fill, Height = 10
        };
        row.Children.Add(name); row.Children.Add(wavePath);
        DrawAudioPeaks(wavePath, d, layer, width);
        return row;
    }
}
