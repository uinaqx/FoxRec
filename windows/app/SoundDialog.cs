using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    void SoundDialog(bool narration = false)
    {
        if (doc == null || operation != null) return;
        PausePlayer();
        var original = doc;
        var panel = new StackPanel { Margin = new Thickness(18) };
        string caption = narration ? Text("文字配音", "Narration") : Text("制作音效", "Create a sound");
        var dialog = Dialog(this, caption, panel, 420);
        using var stop = new CancellationTokenSource();
        var ct = stop.Token;
        var player = new SoundPlayer();
        var status = DS.Text("", 11.5, DS.SecondaryText);
        status.TextWrapping = TextWrapping.Wrap; status.MaxHeight = 66;
        status.Margin = new Thickness(0, 3, 0, 8);
        var form = new StackPanel(); panel.Children.Add(form);
        var cue = ActiveCue ?? original.Captions.FirstOrDefault(c => c.Start <= seek.Value && c.End > seek.Value);
        var words = Input(cue?.Text.Split('\n')[0] ?? "", Text("输入要朗读的文字", "Text to read"), true);
        words.MaxLength = 3000;
        int rate = 0;
        double duration = .55, pitch = 1;
        string style = "chime";
        var voices = new ComboBox { MinHeight = 30, MaxDropDownHeight = 220 };
        if (AudioCreation.HasLocalVoice)
        {
            voices.Items.Add(new AudioCreation.VoiceChoice(AudioCreation.LocalVoice, Text("本机中英双语", "Offline Chinese & English")));
            voices.SelectedIndex = 0;
        }
        if (narration)
        {
            form.Children.Add(DS.Section(Text("旁白文字", "Script"), [words], false));
            form.Children.Add(DS.Section(Text("声音", "Voice"), [
                voices, DS.BarSlider(Text("语速", "Rate"), rate, -6, 6, 1, x => $"{x:+0;-0;0}", x => rate = (int)x),
                DS.PillButton(Text("管理 Windows 语音", "Manage Windows voices"), () =>
                {
                    try { Process.Start(new ProcessStartInfo("ms-settings:speech") { UseShellExecute = true }); }
                    catch (Exception e) { status.Text = e.Message; }
                }, "settings")
            ]));
            dialog.Loaded += async (_, _) =>
            {
                words.Focus();
                try
                {
                    var installed = await Task.Run(() => AudioCreation.ListVoices(ct), ct);
                    if (ct.IsCancellationRequested) return;
                    foreach (var voice in installed) voices.Items.Add(voice);
                    if (voices.SelectedIndex < 0 && voices.Items.Count > 0) voices.SelectedIndex = 0;
                }
                catch (OperationCanceledException) { }
                catch (Exception e) { if (voices.Items.Count == 0) status.Text = e.Message; }
            };
        }
        else
        {
            var choices = new StackPanel();
            void Styles()
            {
                choices.Children.Clear();
                foreach (var group in AudioCreation.Styles.Chunk(4))
                {
                    var controls = DS.Segmented(group.Select(item => (item.Key, item.Label, (string?)null)).ToArray(), style,
                        v => { style = v; Styles(); });
                    controls.Margin = new Thickness(0, 0, 0, 5);
                    choices.Children.Add(controls);
                }
            }
            Styles();
            form.Children.Add(DS.Section(Text("音效", "Sound effect"), [choices,
                DS.BarSlider(Text("时长", "Duration"), duration, .1, 4, .05, v => $"{v:0.00} s", v => duration = v),
                DS.BarSlider(Text("音高", "Pitch"), pitch, .5, 2, .05, v => $"{v:0.00}×", v => pitch = v)
            ]));
        }
        panel.Children.Add(status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(actions);
        void StopPreview()
        {
            try { player.Stop(); } catch { }
            player.Stream?.Dispose(); player.Stream = null;
        }
        async void Generate(bool preview)
        {
            if (!form.IsEnabled || !ReferenceEquals(original, doc)) return;
            var voice = voices.SelectedItem as AudioCreation.VoiceChoice;
            if (narration && voice == null) { status.Text = Text("请先选择语音。", "Choose a voice first."); return; }
            var spec = new AudioCreation(narration ? "voice" : style, duration, pitch, words.Text.Trim(), voice?.Name ?? "", rate);
            var next = original.Snapshot();
            using var batch = new Imports(next, ct);
            try
            {
                spec.Validate();
                StopPreview();
                form.IsEnabled = actions.IsEnabled = false;
                status.Text = Text("正在本机生成音频…", "Creating audio locally…");
                var asset = await Task.Run(() => batch.CreateAudio(spec), ct);
                ct.ThrowIfCancellationRequested();
                if (preview)
                {
                    player.Stream = new MemoryStream(await File.ReadAllBytesAsync(next.Asset(asset.File)!, ct));
                    ct.ThrowIfCancellationRequested(); player.Play();
                    status.Text = Text($"试听 · {asset.Duration:0.00} 秒", $"Preview · {asset.Duration:0.00} s");
                    return;
                }
                if (!ReferenceEquals(original, doc)) return;
                var layer = new Layer
                {
                    Kind = "audio", AudioRole = narration ? "voice" : "effect", AssetId = asset.Id,
                    Start = seek.Value, End = seek.Value + asset.Duration, Volume = narration ? 1 : .7
                };
                if (layer.End > next.Length) next.Freeze(next.Length, layer.End - next.Length);
                layer.End = Math.Min(next.Length, layer.End);
                next.Layers.Add(layer); next.Validate();
                ClearSecondarySelection(); selectedLayer = layer.Id;
                Change(() => original.Restore(next), retime: false);
                if (original.AssetById(asset.Id) == null) throw new IOException("Unable to attach generated audio.");
                batch.Commit();
                dialog.DialogResult = true; SelectLayer(layer);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { status.Text = e.Message; }
            finally { if (!ct.IsCancellationRequested) form.IsEnabled = actions.IsEnabled = true; }
        }
        var preview = DS.PillButton(Text("试听", "Preview"), () => Generate(true), "play");
        preview.Margin = new Thickness(0, 0, 8, 0);
        actions.Children.Add(preview);
        actions.Children.Add(DS.PillButton(Text("添加到播放头", "Add at playhead"), () => Generate(false), "plus", "primary", "sound.add"));
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        dialog.Closed += (_, _) => { stop.Cancel(); StopPreview(); player.Dispose(); };
        dialog.ShowDialog();
    }
}
