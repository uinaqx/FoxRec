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
    async Task<string> PreviewMix(Project snap, CancellationToken ct, ExportInterval? cycle = null)
    {
        string key = AudioMix.PreviewKey(snap);
        if (cycle is { } range) key += $"|{range.Start:R}:{range.End:R}";
        if (previewMixKey == key && cachedPreviewMix is { } hit && File.Exists(hit)) return hit;
        InvalidateMix();
        var destination = Path.Combine(Path.GetTempPath(), $"FoxRec-{Guid.NewGuid():N}.wav");
        var work = Directory.CreateTempSubdirectory("FoxRec-audio-");
        try
        {
            string preparing = L.Text("正在准备混音…", "Preparing audio mix…");
            ShowToast(preparing);
            await Task.Run(() => AudioMix.Render(snap, destination, work.FullName, cycle?.Duration ?? snap.Length, ct, cycle?.Start ?? 0), ct);
            ct.ThrowIfCancellationRequested();
            if (toastText.Text == preparing) { toastTimer.Stop(); toastBorder.Visibility = Visibility.Collapsed; }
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
        StopPreviewStats();
        bool wasPlaying = playing; playing = false; reviewLoop = null; syncAudition = null;
        playback?.Cancel(); playback = null; CloseAudio();
        if (wasPlaying && refreshUi)
        {
            RefreshTransport(); SelectAt(seek.Value); RefreshLayerOutline();
            if (waitingForPicture || SettingsStore.PreviewHeight == -1 && doc != null && previewBitmap is { } frame &&
                (frame.PixelWidth, frame.PixelHeight) != doc.Size(0))
                QueueStill();
        }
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
    readonly record struct PreviewFrame(int Number, int ClipIndex, double Source, SKBitmap Bitmap, int Copies);

    // Render a small, bounded number of frames ahead of the UI. Decoding and
    // starting the next clip never block the WPF dispatcher or its media clock.
    static void ProducePreview(Project snap, double start, int width, int height, int fps, int count, bool looping, bool retain,
        ChannelWriter<PreviewFrame> frames, BlockingCollection<SKBitmap> available, PreviewTiming clock, CancellationToken ct)
    {
        try
        {
            int bytes = checked(width * height * 4);
            do
            {
                using var composer = new Composer(snap);
                using var sequence = new Media.FrameSequence();
                foreach (var range in Media.Ranges(snap, start, count, fps))
                {
                    ct.ThrowIfCancellationRequested();
                    var clip = snap.Clips[range.ClipIndex];
                    bool held = !retain && Media.HoldRange(snap, clip, start + range.FrameIndex / (double)fps, range.Count, fps);
                    Media.Frames(snap, clip, range.Source, held ? 1 : range.Count, width, height, fps, composer, ct, (image, n) =>
                    {
                        if (image.Width != width || image.Height != height || image.ByteCount < bytes)
                            throw new IOException("Unexpected preview frame size");
                        double source = range.Source + n * clip.Speed / fps;
                        if (!frames.TryWrite(new(range.FrameIndex + n, range.ClipIndex, source, image, held ? range.Count : 1)))
                            throw new OperationCanceledException(ct);
                    }, range.ClipIndex, sequence, () => available.Take(ct),
                        n => !looping && n > 0 && n < range.Count - 1 && clock.Skip(range.FrameIndex + n, fps));
                }
            } while (looping && !retain && !ct.IsCancellationRequested);
            frames.TryComplete();
        }
        catch (Exception ex) { frames.TryComplete(ex); }
    }

    static bool CanContinueAudio(Clip previous, Clip next) =>
        previous.SourceId == next.SourceId && previous.Frozen == next.Frozen &&
        Math.Abs(previous.End - next.Start) < .000001 && previous.Speed == next.Speed &&
        previous.Scene.SystemMuted == next.Scene.SystemMuted && previous.Scene.MicMuted == next.Scene.MicMuted &&
        previous.Scene.SystemVolume == next.Scene.SystemVolume && previous.Scene.MicVolume == next.Scene.MicVolume;

    void Play() => PlayAt(SettingsStore.PreviewFps);

    ExportInterval? reviewLoop;
    int reviewPasses;
    void ToggleLoop()
    {
        if (doc == null || operation != null || Index < 0) return;
        if (reviewLoop != null) { PausePlayer(); return; }
        var (a, b) = Range ?? SelectedMainRange();
        a = Math.Clamp(a, 0, doc.Length); b = Math.Clamp(b, a, doc.Length);
        if (b <= a) return;
        PausePlayer(false);
        SetTime(a);
        PlayAt(SettingsStore.PreviewFps, new ExportInterval(a, b));
    }

    double? syncAudition;
    async void PlayAt(int requestedFps, ExportInterval? cycle = null, double? returnTo = null, int? previewHeight = null)
    {
        if (previewSleeping || doc == null || operation != null) return;
        ClearFuture();
        EndCanvasTransition();
        EndSkim();
        if (playing) { PausePlayer(); return; }
        StopAudition();
        stillTask?.Cancel();
        var p = doc;
        var snap = p.Snapshot();
        using var src = new CancellationTokenSource();
        var ct = src.Token;
        playback = src;
        bool repeat = cycle != null && returnTo == null;
        syncAudition = returnTo;
        reviewLoop = repeat ? cycle : null; reviewPasses = 0;
        playing = true;
        layerOutline.Visibility = Visibility.Collapsed;
        HideQuickEditor();
        RefreshTransport();
        try
        {
            int fps = PreviewTiming.Rate(requestedFps, sourceFps);
            ResetPreviewStats();
            previewTarget = fps;
            double start = cycle?.Start ?? (seek.Value >= snap.Length - 1.0 / fps ? 0 : seek.Value);
            double stop = cycle?.End ?? snap.Length;
            int count = ExportInterval.CoveringFrames(stop - start, fps);
            int selectedHeight = previewHeight ?? SettingsStore.PreviewHeight;
            var (width, height) = snap.Size(selectedHeight);
            if (selectedHeight == -1)
            {
                var monitor = reviewDisplay ?? still;
                var dpi = VisualTreeHelper.GetDpi(monitor);
                (width, height) = PreviewTiming.Fit((width, height), monitor.ActualWidth * dpi.DpiScaleX,
                    monitor.ActualHeight * dpi.DpiScaleY, fps);
            }
            if (previewBitmap == null || previewBitmap.PixelWidth != width || previewBitmap.PixelHeight != height)
                previewBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            var display = previewBitmap;
            var bounds = new Int32Rect(0, 0, width, height);
            int byteCount = checked(width * height * 4);
            // A loop uses a bounded mix ending at OUT, including when playback
            // has only a single unmixed WAV. No sound beyond OUT can leak in.
            bool mixed = cycle != null || AudioMix.NeedsMix(snap);
            await using var windows = mixed && (cycle?.Duration ?? snap.Length) > 60
                ? new PreviewAudio(snap, start, ct, cycle?.End) : null;
            ct.ThrowIfCancellationRequested();

            // Every enqueued frame holds one of these buffers. There is no
            // per-frame allocation on the large object heap during playback.
            using var available = new BlockingCollection<SKBitmap>();
            bool retain = repeat && count <= 120 && (long)count * byteCount <= 48 * 1024 * 1024;
            var saved = retain ? new List<PreviewFrame>(count) : null;
            int capacity = retain ? count : Math.Clamp(36 * 1024 * 1024 / byteCount, 2, 12);
            var pool = new List<SKBitmap>(capacity);
            // The producer writes into a free slot. A slot stays exclusively
            // owned by the UI until WritePixels or a deliberate frame drop.
            for (int i = 0; i < capacity; ++i)
            {
                var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                pool.Add(bitmap); available.Add(bitmap);
            }
            var queue = Channel.CreateUnbounded<PreviewFrame>(new() { SingleReader = true, SingleWriter = true });
            using var clock = new PreviewTiming(ct);
            // The producer spends most of its time reading a pipe or waiting
            // for a recycled slot. Keep worker threads available to WPF and
            // short audio preparation jobs on low-core-count computers.
            var producer = Task.Factory.StartNew(() => ProducePreview(snap, start, width, height, fps, count, repeat, retain,
                queue.Writer, available, clock, ct), CancellationToken.None,
                TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
            try
            {
                int current = snap.Map(start).Index;
                if (windows != null) await windows.Advance();
                else
                {
                    string? mix = mixed ? await PreviewMix(snap, ct, cycle) : null;
                    ct.ThrowIfCancellationRequested();
                    OpenAudio(snap, snap.Clips[current], mix);
                }
                int replay = 0;
                bool first = true;
                while (saved?.Count == count || await queue.Reader.WaitToReadAsync(ct))
                {
                    ct.ThrowIfCancellationRequested();
                    PreviewFrame frame;
                    if (saved?.Count == count)
                    {
                        frame = saved[replay];
                        replay = (replay + 1) % count;
                    }
                    else
                    {
                        if (!queue.Reader.TryRead(out frame)) continue;
                        saved?.Add(frame);
                    }
                    try
                    {
                        double t = frame.Number / (double)fps;
                        bool starting = first;
                        if (frame.Number == 0)
                        {
                            if (!first)
                            {
                                await clock.Until(Math.Max(stop - start, 1d / fps));
                                if (windows != null) await windows.Advance();
                                ct.ThrowIfCancellationRequested();
                            }
                            first = false;
                            if (ReferenceEquals(playback, src)) reviewPasses++;
                            if (!starting) clock.Align(0);
                        }
                        await clock.Until(t);
                        ct.ThrowIfCancellationRequested();
                        if (!ReferenceEquals(doc, p) || !ReferenceEquals(playback, src) || !playing) return;
                        // Drop obsolete buffered frames after a busy UI tick.
                        // If the decoder itself is behind, rebase once so a slow
                        // machine continues showing pictures instead of starving.
                        double behind = clock.Elapsed - t;
                        if (behind > 1.5 / fps && queue.Reader.TryPeek(out var next) && next.Number > frame.Number &&
                            next.Number / (double)fps <= clock.Elapsed) continue;
                        bool resync = behind > .12;
                        if (resync) clock.Align(t);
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
                            await windows.Advance();
                            ct.ThrowIfCancellationRequested();
                            clock.Align(t);
                            resync = true;
                        }
                        display.WritePixels(bounds, frame.Bitmap.GetPixels(), byteCount, frame.Bitmap.RowBytes);
                        if (!ReferenceEquals(still.Source, display)) still.Source = display;
                        PreviewPictureReady();
                        if (showPreviewStats) SubmitPreview(frame.Number);
                        if (inspectorPreview != null && !ReferenceEquals(inspectorPreview.Source, display)) inspectorPreview.Source = display;
                        if (starting)
                        {
                            // Let WPF lay out and submit the first surface
                            // before starting either clock. The bounded
                            // producer can fill its other slots meanwhile.
                            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
                            ct.ThrowIfCancellationRequested();
                            if (!ReferenceEquals(doc, p) || !ReferenceEquals(playback, src) || !playing) return;
                            clock.Align(0);
                        }
                        double lead = snap.Source(clip)?.AudioLead ?? snap.AudioLead;
                        if (windows != null) windows.Sync(start + t, frame.Number == 0 || resync);
                        else SyncAudio(!mixed ? frame.Source + lead : cycle == null ? start + t : t, frame.Number == 0 || resync);
                        SetTime(start + t, false);
                        // A held frame stays on screen. Only the transport and
                        // independent sound tracks advance. Keep one queue slot
                        // even on hour-long holds, with no duplicate uploads.
                        for (int n = 1; n < frame.Copies; n++)
                        {
                            double tick = (frame.Number + n) / (double)fps;
                            await clock.Until(tick);
                            ct.ThrowIfCancellationRequested();
                            if (!ReferenceEquals(doc, p) || !ReferenceEquals(playback, src) || !playing) return;
                            if (windows != null)
                            {
                                bool boundary = start + tick >= windows.End - .000001;
                                if (boundary) { await windows.Advance(); ct.ThrowIfCancellationRequested(); clock.Align(tick); }
                                windows.Sync(start + tick, boundary);
                            }
                            else if (mixed) SyncAudio(cycle == null ? start + tick : tick, false);
                            SetTime(start + tick);
                            n = Math.Max(n, Math.Min(frame.Copies - 1, (int)(clock.Elapsed * fps) - frame.Number));
                            if (showPreviewStats) SubmitPreview(frame.Number + n, holding: true);
                        }
                    }
                    finally { if (!retain) available.Add(frame.Bitmap); }
                }
                await clock.Until(stop - start);
                if (!ct.IsCancellationRequested && ReferenceEquals(doc, p)) SetTime(returnTo ?? p.Length, false);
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
        finally
        {
            if (ReferenceEquals(playback, src))
            {
                PausePlayer();
                if (returnTo != null && ReferenceEquals(doc, p)) QueueStill(true);
            }
        }
    }
}
