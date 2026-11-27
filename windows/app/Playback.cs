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
    void PausePlayer()
    {
        bool wasPlaying=playing; playing = false;
        if(wasPlaying)RefreshTransport();
        playback?.Cancel(); playback = null; CloseAudio();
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
            var audio = new MediaPlayer();
            audio.Open(new Uri(path)); audio.SpeedRatio = clip.Speed; audio.Volume = Math.Clamp(vol, 0, 1); soundPlayers.Add(audio);
        }
    }
    void SyncAudio(double source, bool first)
    {
        if (source < 0) return;
        foreach (var audio in soundPlayers)
        {
            if (!audio.NaturalDuration.HasTimeSpan || source >= audio.NaturalDuration.TimeSpan.TotalSeconds) continue;
            if (startedAudio.Add(audio) || first || Math.Abs(audio.Position.TotalSeconds - source) > .12)
            {
                audio.Position = TimeSpan.FromSeconds(source); audio.Play();
            }
        }
    }
    async void Play()
    {
        if (doc == null || operation != null) return;
        if (playing) { PausePlayer(); return; }
        stillTask?.Cancel(); var p = doc;
        var src = new CancellationTokenSource(); playback = src; playing = true; RefreshTransport();
        var start = seek.Value >= p.Length - .035 ? 0 : seek.Value;
        var (index, firstSource) = p.Map(start);
        var (width, height) = p.Size(SettingsStore.PreviewHeight);
        var display = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        var bounds = new Int32Rect(0, 0, width, height);
        try
        {
            using var composer = new Composer(p);
            for (int i = index; i < p.Clips.Count; i++)
            {
                src.Token.ThrowIfCancellationRequested();
                var clip = p.Clips[i]; double source = i == index ? firstSource : clip.Start;
                double timeline = p.Begin(i) + (source - clip.Start) / clip.Speed;
                const int fps = 30; int count = Math.Max(1, (int)Math.Ceiling((clip.End - source) / clip.Speed * fps - .000001));
                OpenAudio(p, clip); var clock = new Stopwatch();
                await Task.Run(() => Media.Frames(p, clip, source, count, width, height, fps, composer, src.Token, (frame, n) =>
                {
                    if (n == 0) clock.Start();
                    double t = n / (double)fps;
                    double delay = t - clock.Elapsed.TotalSeconds;
                    if (delay > .001) src.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(delay));
                    src.Token.ThrowIfCancellationRequested();
                    if (n != 0 && n < count - 1 && clock.Elapsed.TotalSeconds - t > .08) return;
                    Dispatcher.Invoke(() =>
                    {
                        if (src.IsCancellationRequested) return;
                        display.WritePixels(bounds, frame.GetPixels(), frame.ByteCount, frame.RowBytes);
                        still.Source = display; SyncAudio(source + t * clip.Speed + p.AudioLead, n == 0);
                        SetTime(timeline + t, true);
                    });
                }, i), src.Token);
                src.Token.ThrowIfCancellationRequested(); CloseAudio();
            }
            SetTime(p.Length, true);
        }
        catch (Exception e) { if (!src.IsCancellationRequested) ShowToast(e.Message); }
        finally { if (playback == src) PausePlayer(); src.Dispose(); }
    }
}