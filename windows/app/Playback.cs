using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DogSC;

internal sealed partial class Editor
{
    readonly HashSet<MediaPlayer> startedAudio = [];
    void CloseAudio()
    {
        foreach (var player in soundPlayers) player.Close();
        soundPlayers.Clear(); startedAudio.Clear();
    }
    void PausePlayer(bool refreshUi = true)
    {
        bool wasPlaying = playing; playing = false;
        playback?.Cancel(); playback = null; CloseAudio();
        if (wasPlaying && refreshUi) { RefreshTransport(); SelectAt(seek.Value); }
    }
    void OpenAudio(Project project, Clip clip)
    {
        CloseAudio();
        foreach (string name in new[] { "system.wav", "mic.wav" })
        {
            string path = Path.Combine(project.Folder, name);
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
    async void Play()
    {
        if (doc == null || operation != null) return;
        if (playing) { PausePlayer(); return; }
        stillTask?.Cancel(); var p = doc; var snap = p.Snapshot();
        var src = new CancellationTokenSource(); var ct = src.Token;
        playback = src; playing = true; RefreshTransport();
        var start = seek.Value >= snap.Length - .035 ? 0 : seek.Value;
        var (index, firstSource) = snap.Map(start);
        var (width, height) = snap.Size(SettingsStore.PreviewHeight);
        if (previewBitmap == null || previewBitmap.PixelWidth != width || previewBitmap.PixelHeight != height)
            previewBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        var display = previewBitmap;
        var bounds = new Int32Rect(0, 0, width, height);
        int byteCount = width * height * 4;
        int stride = width * 4;
        var uiBuf = new byte[byteCount];
        int uiPending = 0;
        try
        {
            using var composer = new Composer(snap);
            for (int i = index; i < snap.Clips.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var clip = snap.Clips[i]; double source = i == index ? firstSource : clip.Start;
                double timeline = snap.Begin(i) + (source - clip.Start) / clip.Speed;
                const int fps = 30; int count = Math.Max(1, (int)Math.Ceiling((clip.End - source) / clip.Speed * fps - .000001));
                OpenAudio(snap, clip); var clock = new Stopwatch();
                await Task.Run(() => Media.Frames(snap, clip, source, count, width, height, fps, composer, ct, (frame, n) =>
                {
                    if (n == 0) clock.Start();
                    double t = n / (double)fps;
                    double delay = t - clock.Elapsed.TotalSeconds;
                    if (delay > .001) ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(delay));
                    ct.ThrowIfCancellationRequested();
                    if (n != 0 && n < count - 1 && clock.Elapsed.TotalSeconds - t > .08) return;
                    if (Interlocked.Exchange(ref uiPending, 1) != 0) return;
                    if (frame.Width != width || frame.Height != height || frame.ByteCount < byteCount)
                    {
                        Volatile.Write(ref uiPending, 0);
                        return;
                    }
                    System.Runtime.InteropServices.Marshal.Copy(frame.GetPixels(), uiBuf, 0, byteCount);
                    double audioSrc = source + t * clip.Speed + snap.AudioLead;
                    double headT = timeline + t;
                    bool isFirst = n == 0;
                    Dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            if (ct.IsCancellationRequested || !ReferenceEquals(doc, p) || !playing || !ReferenceEquals(playback, src)) return;
                            display.WritePixels(bounds, uiBuf, stride, 0);
                            if (!ReferenceEquals(still.Source, display)) still.Source = display;
                            if (inspectorPreview != null && !ReferenceEquals(inspectorPreview.Source, display)) inspectorPreview.Source = display;
                            SyncAudio(audioSrc, isFirst);
                            SetTime(headT, false);
                        }
                        catch (Exception ex)
                        {
                            if (!ct.IsCancellationRequested) ShowToast(ex.Message);
                            PausePlayer();
                        }
                        finally { Volatile.Write(ref uiPending, 0); }
                    });
                }, i), ct);
                ct.ThrowIfCancellationRequested(); CloseAudio();
            }
            if (!ct.IsCancellationRequested && ReferenceEquals(doc, p)) SetTime(p.Length, false);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!ct.IsCancellationRequested) ShowToast(e.Message); }
        finally { if (playback == src) PausePlayer(); src.Dispose(); }
    }
}