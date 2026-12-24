using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading.Channels;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Editor
{
    readonly HashSet<MediaPlayer> startedAudio = [];
    string? cachedPreviewMix, previewMixKey;
    void InvalidateMix()
    {
        var file = cachedPreviewMix;
        cachedPreviewMix = previewMixKey = null;
        if (file != null) _ = PreviewAudio.Remove(file);
    }
    async Task<string> PreviewMix(Project snap, CancellationToken ct)
    {
        string key = AudioMix.PreviewKey(snap);
        if (previewMixKey == key && cachedPreviewMix is { } hit && File.Exists(hit)) return hit;
        InvalidateMix();
        var destination = Path.Combine(Path.GetTempPath(), $"FoxRec-{Guid.NewGuid():N}.wav");
        var work = Directory.CreateTempSubdirectory("FoxRec-audio-");
        try
        {
            ShowToast(L.Text("正在准备混音…", "Preparing audio mix…"));
            await Task.Run(() => AudioMix.Render(snap, destination, work.FullName, snap.Length, ct), ct);
            ct.ThrowIfCancellationRequested();
            previewMixKey = key;
            return cachedPreviewMix = destination;
        }
        finally
        {
            if (destination != cachedPreviewMix) try { File.Delete(destination); } catch (IOException) { }
            try { work.Delete(true); } catch (IOException) { }
        }
    }
    void CloseAudio()
    {
        foreach (var player in soundPlayers) player.Close();
        soundPlayers.Clear(); startedAudio.Clear();
    }
    void PausePlayer(bool refreshUi = true)
    {
        EndSkim();
        bool wasPlaying = playing; playing = false;
        playback?.Cancel(); playback = null; CloseAudio();
        if (wasPlaying && refreshUi) { RefreshTransport(); SelectAt(seek.Value); RefreshLayerOutline(); }
    }
    void OpenAudio(Project project, Clip clip, string? mix)
    {
        CloseAudio();
        if (mix != null)
        {
            var player = new MediaPlayer { Volume = 1 };
            player.Open(new Uri(mix)); soundPlayers.Add(player);
            return;
        }
        if (clip.Frozen) return;
        foreach (string name in new[] { "system.wav", "mic.wav" })
        {
            string path = project.Track(clip, name);
            if (!File.Exists(path)) continue;
            bool isMic = name == "mic.wav";
            bool muted = isMic ? clip.Scene.MicMuted : clip.Scene.SystemMuted;
            double vol = isMic ? clip.Scene.MicVolume : clip.Scene.SystemVolume;
            if (muted || vol <= 0.001) continue;
            try
            {
                var audio = new MediaPlayer();
                audio.Open(new Uri(path)); audio.SpeedRatio = clip.Speed; audio.Volume = Math.Clamp(vol, 0, 1); soundPlayers.Add(audio);
            }
            catch { }
        }
    }
    void SyncAudio(double source, bool first)
    {
        if (source < 0) return;
        foreach (var audio in soundPlayers)
        {
            try
            {
                if (!audio.NaturalDuration.HasTimeSpan || source >= audio.NaturalDuration.TimeSpan.TotalSeconds) continue;
                if (startedAudio.Add(audio) || first || Math.Abs(audio.Position.TotalSeconds - source) > .12)
                {
                    audio.Position = TimeSpan.FromSeconds(source); audio.Play();
                }
            }
            catch { }
        }
    }
    readonly record struct PreviewFrame(int Number, int ClipIndex, double Source, SKBitmap Bitmap);

    // Render a small, bounded number of frames ahead of the UI. Decoding and
    // starting the next clip never block the WPF dispatcher or its media clock.
    static void ProducePreview(Project snap, double start, int width, int height, int fps,
        ChannelWriter<PreviewFrame> frames, BlockingCollection<SKBitmap> available, CancellationToken ct)
    {
        try
        {
            using var composer = new Composer(snap);
            using var sequence = new Media.FrameSequence();
            int count = Math.Max(1, (int)Math.Ceiling((snap.Length - start) * fps - .0000001));
            int bytes = checked(width * height * 4);
            foreach (var range in Media.Ranges(snap, start, count, fps))
            {
                ct.ThrowIfCancellationRequested();
                var clip = snap.Clips[range.ClipIndex];
                Media.Frames(snap, clip, range.Source, range.Count, width, height, fps, composer, ct, (image, n) =>
                {
                    if (image.Width != width || image.Height != height || image.ByteCount < bytes)
                        throw new IOException("Unexpected preview frame size");
                    double source = range.Source + n * clip.Speed / fps;
                    if (!frames.TryWrite(new(range.FrameIndex + n, range.ClipIndex, source, image)))
                        throw new OperationCanceledException(ct);
                }, range.ClipIndex, sequence, () => available.Take(ct));
            }
            frames.TryComplete();
        }
        catch (Exception ex) { frames.TryComplete(ex); }
    }

    static bool CanContinueAudio(Clip previous, Clip next) =>
        previous.SourceId == next.SourceId && previous.Frozen == next.Frozen &&
        Math.Abs(previous.End - next.Start) < .000001 && previous.Speed == next.Speed &&
        previous.Scene.SystemMuted == next.Scene.SystemMuted && previous.Scene.MicMuted == next.Scene.MicMuted &&
        previous.Scene.SystemVolume == next.Scene.SystemVolume && previous.Scene.MicVolume == next.Scene.MicVolume;

    async void Play()
    {
        if (doc == null || operation != null) return;
        EndSkim();
        if (playing) { PausePlayer(); return; }
        StopAudition();
        stillTask?.Cancel();
        var p = doc;
        var snap = p.Snapshot();
        using var src = new CancellationTokenSource();
        var ct = src.Token;
        playback = src;
        playing = true;
        layerOutline.Visibility = Visibility.Collapsed;
        HideQuickEditor();
        RefreshTransport();
        try
        {
            double start = seek.Value >= snap.Length - .035 ? 0 : seek.Value;
            const int fps = 30;
            var (width, height) = snap.Size(SettingsStore.PreviewHeight);
            if (previewBitmap == null || previewBitmap.PixelWidth != width || previewBitmap.PixelHeight != height)
                previewBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            var display = previewBitmap;
            var bounds = new Int32Rect(0, 0, width, height);
            int byteCount = checked(width * height * 4);
            bool mixed = AudioMix.NeedsMix(snap);
            await using var windows = mixed && snap.Length > 60 ? new PreviewAudio(snap, start, ct) : null;
            ct.ThrowIfCancellationRequested();

            // Every enqueued frame holds one of these buffers. There is no
            // per-frame allocation on the large object heap during playback.
            using var available = new BlockingCollection<SKBitmap>();
            int capacity = Math.Clamp(36 * 1024 * 1024 / byteCount, 2, 12);
            var pool = new List<SKBitmap>(capacity);
            // The producer writes into a free slot. A slot stays exclusively
            // owned by the UI until WritePixels or a deliberate frame drop.
            for (int i = 0; i < capacity; ++i)
            {
                var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                pool.Add(bitmap); available.Add(bitmap);
            }
            var queue = Channel.CreateUnbounded<PreviewFrame>(new() { SingleReader = true, SingleWriter = true });
            var producer = Task.Run(() => ProducePreview(snap, start, width, height, fps, queue.Writer, available, ct));
            try
            {
                int current = snap.Map(start).Index;
                if (windows != null) await windows.Advance();
                else
                {
                    string? mix = mixed ? await PreviewMix(snap, ct) : null;
                    ct.ThrowIfCancellationRequested();
                    OpenAudio(snap, snap.Clips[current], mix);
                }
                var clock = new Stopwatch();
                double stalled = 0;
                while (await queue.Reader.WaitToReadAsync(ct))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!queue.Reader.TryRead(out var frame)) continue;
                    try
                    {
                        double t = frame.Number / (double)fps;
                        if (!clock.IsRunning) clock.Start();
                        double remaining = t + stalled - clock.Elapsed.TotalSeconds;
                        if (remaining > .001) await Task.Delay(TimeSpan.FromSeconds(remaining), ct);
                        ct.ThrowIfCancellationRequested();
                        if (!ReferenceEquals(doc, p) || !ReferenceEquals(playback, src) || !playing) return;
                        // Drop obsolete buffered frames after a busy UI tick.
                        // If the decoder itself is behind, rebase once so a slow
                        // machine continues showing pictures instead of starving.
                        if (remaining < -.05 && queue.Reader.TryPeek(out _)) continue;
                        bool resync = remaining < -.12;
                        if (resync) stalled -= remaining;
                        var clip = snap.Clips[frame.ClipIndex];
                        if (frame.ClipIndex != current)
                        {
                            if (!mixed && (frame.ClipIndex != current + 1 || !CanContinueAudio(snap.Clips[current], clip)))
                            {
                                OpenAudio(snap, clip, null);
                                resync = true;
                            }
                            current = frame.ClipIndex;
                        }
                        if (windows != null && start + t >= windows.End - .000001)
                        {
                            double waiting = clock.Elapsed.TotalSeconds;
                            await windows.Advance();
                            ct.ThrowIfCancellationRequested();
                            stalled += clock.Elapsed.TotalSeconds - waiting;
                            resync = true;
                        }
                        display.WritePixels(bounds, frame.Bitmap.GetPixels(), byteCount, frame.Bitmap.RowBytes);
                        if (!ReferenceEquals(still.Source, display)) still.Source = display;
                        if (inspectorPreview != null && !ReferenceEquals(inspectorPreview.Source, display)) inspectorPreview.Source = display;
                        double lead = snap.Source(clip)?.AudioLead ?? snap.AudioLead;
                        if (windows != null) windows.Sync(start + t, frame.Number == 0 || resync);
                        else SyncAudio(!mixed ? frame.Source + lead : start + t, frame.Number == 0 || resync);
                        SetTime(start + t, false);
                    }
                    finally { available.Add(frame.Bitmap); }
                }
                double tail = snap.Length - start + stalled - clock.Elapsed.TotalSeconds;
                if (tail > .001) await Task.Delay(TimeSpan.FromSeconds(tail), ct);
                if (!ct.IsCancellationRequested && ReferenceEquals(doc, p)) SetTime(p.Length, false);
            }
            finally
            {
                src.Cancel();
                try { await producer; }
                finally { foreach (var bitmap in pool) bitmap.Dispose(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { if (ReferenceEquals(playback, src)) ShowToast(e.Message); }
        finally { if (ReferenceEquals(playback, src)) PausePlayer(); }
    }
}
