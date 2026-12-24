using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using static DogSC.L;

namespace DogSC;

// Each part keeps its own timing, duration and stereo position. The preview
// and the asset added to the project use exactly the same score.
internal sealed class SoundPalette : StackPanel
{
    readonly List<SoundEvent> parts = [new("chime")];
    readonly (string Key, string Label)[] presets = SoundSynth.Styles;
    int selected;
    internal SoundPalette() => Build();

    string Label(SoundEvent part) => presets.First(s => s.Key == part.Type).Label;
    internal SoundScore Score => new(parts.Count == 1 ? Label(parts[0]) :
        Text($"组合音效 · {parts.Count} 层", $"Sound mix · {parts.Count} layers"), parts.ToArray(), true);

    internal void AddPart()
    {
        if (parts.Count >= 256) return;
        parts.Add(new("whoosh", Math.Min(51.95, parts[selected].At + .15)));
        selected = parts.Count - 1;
        Build();
    }

    void Build()
    {
        Children.Clear();
        var part = parts[selected];
        var selector = new ComboBox { Height = 32, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(selector, Text("音效层", "Sound layer"));
        AutomationProperties.SetAutomationId(selector, "sound.layer");
        foreach (var (sound, index) in parts.Select((s, i) => (s, i)))
            selector.Items.Add($"{index + 1}    {Label(sound)}");
        selector.SelectedIndex = selected;
        selector.SelectionChanged += (_, _) =>
        {
            if (selector.SelectedIndex < 0 || selector.SelectedIndex == selected) return;
            selected = selector.SelectedIndex; Build();
        };
        var layers = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        void Right(Button button) { DockPanel.SetDock(button, Dock.Right); layers.Children.Add(button); }
        var remove = DS.PillButton(Text("移除", "Remove"), () =>
        {
            parts.RemoveAt(selected);
            selected = Math.Min(selected, parts.Count - 1); Build();
        }, "trash", id: "sound.remove");
        remove.IsEnabled = parts.Count > 1;
        remove.Margin = new Thickness(8, 0, 0, 0);
        Right(remove);
        var add = DS.PillButton(Text("添加一层", "Add layer"), AddPart, "plus", id: "sound.layer.add");
        add.IsEnabled = parts.Count < 256;
        Right(add);
        layers.Children.Add(selector);
        Children.Add(layers);
        var choices = new StackPanel();
        foreach (var group in new[] { presets[..4], presets[4..7], presets[7..10], presets[10..13], presets[13..] })
        {
            var controls = DS.Segmented(group.Select(item => (item.Key, item.Label, (string?)null)).ToArray(), part.Type, v =>
            {
                parts[selected] = parts[selected] with { Type = v, Duration = null, Pitch = null };
                Build();
            });
            controls.Margin = new Thickness(0, 0, 0, 5);
            choices.Children.Add(controls);
        }

        static FrameworkElement Pair(FrameworkElement left, FrameworkElement right)
        {
            left.Margin = new Thickness(0, 0, 5, 0); right.Margin = new Thickness(5, 0, 0, 0);
            var grid = new UniformGrid { Rows = 1, Columns = 2 };
            grid.Children.Add(left); grid.Children.Add(right);
            return grid;
        }
        double hz = SoundSynth.Frequency(part.Type);
        var timing = Pair(
            DS.BarSlider(Text("开始时间", "Start"), part.At, 0, 51.95, .01, v => $"{v:0.00} s",
                v => parts[selected] = parts[selected] with { At = v }),
            DS.BarSlider(Text("时长", "Duration"), part.Length, .04, 8, .01, v => $"{v:0.00} s",
                v => parts[selected] = parts[selected] with { Duration = v }));
        var mix = Pair(
            DS.BarSlider(Text("音高", "Pitch"), (part.Pitch ?? hz) / hz, .5, 2, .05, v => $"{v:0.00}×",
                v => parts[selected] = parts[selected] with { Pitch = hz * v }),
            DS.BarSlider(Text("音量", "Gain"), part.Volume, 0, 1.5, .01, v => $"{v:P0}",
                v => parts[selected] = parts[selected] with { Volume = v }));
        var pan = DS.BarSlider(Text("声像", "Pan"), part.Pan, -1, 1, .05,
            v => Math.Abs(v) < .001 ? Text("居中", "Centre") :
                (v < 0 ? Text("左", "L") : Text("右", "R")) + $" {Math.Abs(v):P0}",
            v => parts[selected] = parts[selected] with { Pan = v });
        Children.Add(DS.Section(Text("音效", "Sound effect"), [choices, timing, mix, pan]));
    }
}
