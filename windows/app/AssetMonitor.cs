using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SkiaSharp;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    AssetMonitor? sourcePreview;

    void CloseSourcePreview()
    {
        if (sourcePreview is not { } previous) return;
        sourcePreview = null;
        previous.Dispose();
        stageHost.Children.Remove(previous);
    }

    void PreviewSource(string path, string kind, string title, string action, Action insert)
    {
        if (doc is not { } project || operation != null || cropSurface != null) return;
        if (!File.Exists(path)) { ShowToast(Text("找不到素材文件", "Media file missing")); return; }
        StopAudition();
        PausePlayer();
        var monitor = sourcePreview = new AssetMonitor(this, path, kind, title, action, () =>
        {
            CloseSourcePreview();
            if (operation == null && doc == project) insert();
        });
        Grid.SetRowSpan(monitor, 2);
        stageHost.Children.Add(monitor);
        monitor.Focus();
        monitor.Open();
    }

    // A source preview owns its clock, decode job and audio player. It never
    // moves the programme playhead or mutates the timeline before insertion.
    sealed class AssetMonitor : Grid, IDisposable
    {
        readonly string file, kind;
        readonly TextBlock status = DS.Text("", 11.5, DS.SecondaryText);
        readonly TextBlock clock = DS.Text("", 11.5, DS.SecondaryText, FontWeights.SemiBold);
        readonly Image image = new() { Stretch = Stretch.Uniform };
        readonly Slider slider;
        readonly Button play, insert;
        readonly StackPanel transport;
        readonly Grid picture = new() { ClipToBounds = true };
        readonly CancellationTokenSource lifetime = new();
        readonly DispatcherTimer ticker = new() { Interval = TimeSpan.FromMilliseconds(40) };
        readonly Stopwatch elapsed = new();
        CancellationTokenSource? reader;
        MediaPlayer? player;
        WriteableBitmap? display;
        bool moving, closed, syncing, hasAudio, audioReady;
        int width, height;
        double fps = 30, anchor, duration;
        internal bool Ready { get; private set; }
        internal double Position => slider.Value;
        internal bool Playing => moving;
        internal ImageSource? Picture => image.Source;

        internal AssetMonitor(Editor host, string path, string type, string title, string action, Action use)
        {
            file = path; kind = type;
            Focusable = true; Background = host.stageHost.Background;
            AutomationProperties.SetAutomationId(this, "media.monitor");
            RowDefinitions.Add(new() { Height = GridLength.Auto });
            RowDefinitions.Add(new());
            RowDefinitions.Add(new() { Height = GridLength.Auto });
            var header = new DockPanel { Margin = new Thickness(12, 8, 12, 6) };
            var exit = DS.PillButton(Text("返回时间线", "Timeline"), host.CloseSourcePreview, "chevronLeft", id: "media.monitor.close");
            DockPanel.SetDock(exit, Dock.Left); header.Children.Add(exit);
            insert = DS.PillButton(action, use, "plus", "primary", "media.monitor.insert");
            insert.IsEnabled = false; DockPanel.SetDock(insert, Dock.Right); header.Children.Add(insert);
            var label = DS.Text(title, 12.5, DS.PrimaryText, FontWeights.SemiBold);
            label.TextTrimming = TextTrimming.CharacterEllipsis; label.ToolTip = title;
            label.TextAlignment = TextAlignment.Center; label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(10, 0, 10, 0);
            header.Children.Add(label); Children.Add(header);
            picture.Margin = new Thickness(16, 0, 16, 0);
            Grid.SetRow(picture, 1); picture.Children.Add(image); Children.Add(picture);

            Button Control(string name, string icon, string text, Action action)
            {
                var result = host.Tool(icon, text, _ => action());
                AutomationProperties.SetAutomationId(result, "media.monitor." + name);
                return result;
            }
            var footer = new StackPanel { Margin = new Thickness(16, 4, 16, 7) };
            Grid.SetRow(footer, 2); Children.Add(footer);
            slider = new Slider
            {
                Style = (Style)Application.Current.FindResource("TimelineScale"), IsMoveToPointEnabled = true,
                MinWidth = 40, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed
            };
            AutomationProperties.SetName(slider, Text("素材播放位置", "Media preview position"));
            AutomationProperties.SetAutomationId(slider, "media.monitor.seek");
            slider.ValueChanged += (_, _) => { if (!syncing && Ready) Seek(slider.Value); };
            footer.Children.Add(slider);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            transport = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
            play = Control("play", "play", Text("播放或暂停素材", "Play or pause media"), Toggle);
            transport.Children.Add(Control("previous", "previousFrame", Text("上一帧", "Previous frame"), () => Step(-1)));
            transport.Children.Add(play);
            transport.Children.Add(Control("next", "nextFrame", Text("下一帧", "Next frame"), () => Step(1)));
            clock.Margin = new Thickness(8, 0, 10, 0); clock.VerticalAlignment = VerticalAlignment.Center;
            transport.Children.Add(clock); row.Children.Add(transport);
            status.Text = Text("正在读取素材…", "Opening media…"); status.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(status);
            footer.Children.Add(new Viewbox { Child = new Border { Child = row, Background = DS.PanelSurface, CornerRadius = new CornerRadius(18),
                Padding = new Thickness(10, 3, 10, 3), MinHeight = 34 }, StretchDirection = StretchDirection.DownOnly });
            ticker.Tick += (_, _) =>
            {
                if (!moving) return;
                var t = anchor + elapsed.Elapsed.TotalSeconds;
                if (t >= duration) PauseAtEnd();
                else UpdateTime(t);
            };
            picture.MouseLeftButtonDown += (_, e) => { e.Handled = true; Toggle(); };
            PreviewKeyDown += (_, e) =>
            {
                switch (e.Key)
                {
                    case Key.Escape: host.CloseSourcePreview(); break;
                    case Key.Space: Toggle(); break;
                    case Key.Left: Step(-1); break;
                    case Key.Right: Step(1); break;
                    case Key.Home: Seek(0); break;
                    case Key.End: Seek(duration); break;
                    default: return;
                }
                e.Handled = true;
            };
        }

        internal async void Open()
        {
            var ct = lifetime.Token;
            try
            {
                if (kind == "image")
                {
                    var still = await Task.Run(() =>
                    {
                        using var codec = SKCodec.Create(file) ?? throw new InvalidDataException("Invalid image");
                        int w = codec.Info.Width, h = codec.Info.Height;
                        if (w <= 0 || h <= 0 || (long)w * h > 100_000_000) throw new InvalidDataException("Image too large");
                        var size = codec.GetScaledDimensions(Math.Min(1f, 1920f / Math.Max(w, h)));
                        using var bitmap = SKBitmap.Decode(codec, new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul))
                            ?? throw new IOException("Image decoder failed");
                        return (Frame: ToPreviewImage(bitmap), w, h);
                    }, ct);
                    if (closed) return;
                    image.Source = still.Frame;
                    status.Text = $"{still.w} × {still.h}";
                    Ready = insert.IsEnabled = true;
                    return;
                }
                var info = await Task.Run(() => Imports.Inspect(file, ct), ct);
                if (closed) return;
                hasAudio = info.Audio;
                duration = info.Duration;
                slider.Maximum = duration;
                slider.Visibility = transport.Visibility = Visibility.Visible;
                if (kind == "audio")
                {
                    if (!hasAudio) throw new InvalidDataException("No audio");
                    status.Text = Text("音频", "Audio");
                    fps = 1;
                    var icon = SwiftViews.Shared.Icon("waveform", 52, DS.SecondaryText);
                    picture.Children.Add(icon);
                    Ready = insert.IsEnabled = true;
                    UpdateTime(0);
                    var peaks = await Task.Run(() => ReadAudioPeaks(file, duration, ct), ct);
                    if (closed) return;
                    picture.Children.Remove(icon);
                    ShowWaveform(peaks);
                    return;
                }
                var video = await Task.Run(() => Tools.Probe(file, ct), ct);
                if (closed) return;
                fps = double.IsFinite(video.Fps) ? Math.Clamp(video.Fps, 1, 240) : 30;
                if (video.W < 2 || video.H < 2) throw new InvalidDataException("No video");
                double scale = Math.Min(1, Math.Min(1280d / video.W, 720d / video.H));
                width = Math.Max(2, (int)(video.W * scale) & ~1);
                height = Math.Max(2, (int)(video.H * scale) & ~1);
                status.Text = $"{video.W} × {video.H}   ·   {fps:0.##} FPS";
                Seek(0);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { if (!closed) Failed(e); }
        }

        void ShowWaveform(float[] peaks)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                int n = Math.Min(260, peaks.Length);
                for (int i = 0; i < n; ++i)
                {
                    double head = .5;
                    for (int j = i * peaks.Length / n; j < (i + 1) * peaks.Length / n; ++j)
                        head = Math.Max(head, 45 * Math.Sqrt(peaks[j]));
                    context.BeginFigure(new Point(3 * i, 50 - head), false, false);
                    context.LineTo(new Point(3 * i, 50 + head), true, false);
                }
                picture.Children.Add(new Viewbox
                {
                    Child = new System.Windows.Shapes.Path { Width = n * 3, Height = 100, Data = geometry, Stroke = DS.TealInk,
                        StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }
                });
            }
        }

        void UpdateTime(double value)
        {
            syncing = true;
            slider.Value = Math.Clamp(value, 0, duration);
            syncing = false;
            clock.Text = Timecode(slider.Value) + "  /  " + Timecode(duration);
        }

        void Failed(Exception e)
        {
            Stop();
            status.Foreground = DS.DestructiveInk;
            status.Text = Text("无法预览此素材", "Preview unavailable");
            status.ToolTip = e.Message;
        }

        void StartClock()
        {
            elapsed.Restart(); ticker.Start();
            if (!hasAudio) return;
            try
            {
                if (player == null)
                {
                    var sound = player = new MediaPlayer { Volume = .85 };
                    sound.MediaOpened += (_, _) =>
                    {
                        if (closed || sound != player) return;
                        audioReady = true;
                        if (moving) { sound.Position = TimeSpan.FromSeconds(Position); sound.Play(); }
                    };
                    sound.MediaFailed += (_, _) =>
                    {
                        if (closed || sound != player) return;
                        if (kind == "audio") Stop();
                        status.Text = Text("无法试听声音", "Audio unavailable");
                        sound.Close(); player = null; audioReady = false;
                    };
                    sound.Open(new Uri(file));
                }
                else if (audioReady)
                {
                    player.Position = TimeSpan.FromSeconds(anchor);
                    player.Play();
                }
            }
            catch (Exception e) { Failed(e); }
        }

        void Stop()
        {
            reader?.Cancel();
            reader = null;
            ticker.Stop(); elapsed.Reset();
            if (moving) play.Content = views.Icon("play", 15.5, DS.SecondaryText);
            moving = false;
            if (audioReady) player?.Pause();
        }

        void PauseAtEnd()
        {
            Stop(); UpdateTime(duration);
        }

        internal void Step(int direction) => Seek(Position + direction / fps);

        internal void Seek(double position, bool start = false)
        {
            if (closed || duration <= 0) return;
            Stop();
            UpdateTime(position);
            anchor = Position;
            moving = start;
            if (moving) play.Content = views.Icon("pause", 15.5, DS.SecondaryText);
            if (kind == "audio") { if (moving) StartClock(); return; }
            Decode(anchor, start);
        }

        void Toggle()
        {
            if (closed || !Ready || duration <= 0) return;
            if (moving) { Seek(Position); return; }
            Seek(Position >= duration - .001 ? 0 : Position, true);
        }

        async void Decode(double at, bool run)
        {
            using var request = reader = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var ct = request.Token;
            try
            {
                // Coalesce drag samples. Never queue a bitmap for every tick.
                if (!run && Ready) await Task.Delay(65, ct);
                double rate = run ? Math.Min(30, fps) : fps;
                double offset = Math.Min(at, Math.Max(0, duration - 1 / fps));
                await Task.Run(async () =>
                {
                    using var decoder = new Decoder(file, offset, width, height, rate, ct, alpha: kind == "html", single: !run);
                    var watch = new Stopwatch();
                    for (int n = 0; !ct.IsCancellationRequested && decoder.Next(); ++n)
                    {
                        double wait = n / rate - watch.Elapsed.TotalSeconds;
                        if (wait > .001) await Task.Delay(TimeSpan.FromSeconds(wait), ct);
                        if (wait < -.08 && n > 0) continue;
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (closed || reader != request || ct.IsCancellationRequested) return;
                            display ??= new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
                            display.WritePixels(new Int32Rect(0, 0, width, height), decoder.Frame.GetPixels(),
                                decoder.Frame.ByteCount, decoder.Frame.RowBytes);
                            image.Source = display;
                            Ready = insert.IsEnabled = true;
                            if (run && n == 0) StartClock();
                        }, DispatcherPriority.Render, ct).Task;
                        if (!run) break;
                        if (n == 0) watch.Restart();
                    }
                }, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { if (reader == request && !closed && !ct.IsCancellationRequested) Failed(e); }
            finally { if (reader == request) reader = null; }
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            Stop(); lifetime.Cancel(); lifetime.Dispose();
            player?.Close(); player = null;
            image.Source = display = null;
        }
    }
}
