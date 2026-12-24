using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using static DogSC.Tools;
using static DogSC.L;

namespace DogSC;

// Optional post-processing is confined to the microphone and layers explicitly
// marked as voice. Original audio files and background beds remain untouched.
public sealed record VoiceProcessing
{
    public bool Enabled { get; init; }
    public double HighPass { get; init; } = 80;
    public double NoiseReduction { get; init; } = 8;
    public double NoiseFloor { get; init; } = -48;
    public double Presence { get; init; } = 1.5;
    public double Compression { get; init; } = 2;
    public double DeEss { get; init; } = .15;
    internal static readonly VoiceProcessing Speech = new() { Enabled = true };
    internal static readonly VoiceProcessing Meeting = new()
    {
        Enabled = true, HighPass = 105, NoiseReduction = 15, NoiseFloor = -40, Presence = 2.5, Compression = 2.5, DeEss = .2
    };
    internal static readonly VoiceProcessing Podcast = new()
    {
        Enabled = true, HighPass = 65, NoiseReduction = 5, NoiseFloor = -53, Presence = 2, Compression = 3.5, DeEss = .25
    };
    internal VoiceProcessing Normalize() => this with
    {
        HighPass = Math.Clamp(HighPass, 0, 180), NoiseReduction = Math.Clamp(NoiseReduction, 0, 30),
        NoiseFloor = Math.Clamp(NoiseFloor, -70, -25), Presence = Math.Clamp(Presence, -6, 6),
        Compression = Math.Clamp(Compression, 1, 8), DeEss = Math.Clamp(DeEss, 0, 1)
    };
    internal static string Filters(VoiceProcessing? options, bool level, long samples)
    {
        var chain = new List<string>();
        if (options?.Enabled == true)
        {
            var p = options.Normalize();
            if (p.HighPass >= 1) chain.Add($"highpass=f={N(p.HighPass)}:p=2");
            if (p.NoiseReduction > .01)
            {
                // At 48 kHz afftdn buffers two 600-sample hops. Flush the
                // final FFT window and remove the 25 ms lead before ducking.
                chain.Add($"apad=pad_len=2400,afftdn=nr={N(p.NoiseReduction)}:nf={N(p.NoiseFloor)}:gs=4," +
                    $"atrim=start_sample=1200:end_sample={samples + 1200},asetpts=PTS-STARTPTS");
            }
            if (Math.Abs(p.Presence) > .01) chain.Add($"equalizer=f=3000:t=q:w=1:g={N(p.Presence)}");
            if (p.DeEss > .001) chain.Add($"deesser=i={N(p.DeEss)}:m=0.5:f=0.5");
            if (p.Compression > 1.001)
                chain.Add($"acompressor=threshold=0.125:ratio={N(p.Compression)}:attack=10:release=180:makeup=1.25");
        }
        if (level) chain.Add("dynaudnorm=f=100:g=5:p=0.92:m=6");
        return chain.Count == 0 ? "anull" : string.Join(",", chain);
    }
}

internal sealed partial class Editor
{
    bool showVoiceDetails;
    void VoiceControls(Project project)
    {
        var current = project.Voice ?? new VoiceProcessing();
        void Apply(VoiceProcessing value) => CommitScene(() => project.Voice = value.Normalize(), true);
        var items = new List<UIElement> { DS.ToggleRow(Text("人声增强", "Enhance voice"), current.Enabled,
            on => Apply(current with { Enabled = on })) };
        if (current.Enabled)
        {
            var key = current == VoiceProcessing.Speech ? "speech" : current == VoiceProcessing.Meeting ? "meeting" :
                current == VoiceProcessing.Podcast ? "podcast" : "";
            items.Add(DS.Segmented([("speech", Text("口播", "Speech"), (string?)null),
                ("meeting", Text("会议", "Meeting"), null), ("podcast", Text("播客", "Podcast"), null)], key,
                v => Apply(v switch { "meeting" => VoiceProcessing.Meeting, "podcast" => VoiceProcessing.Podcast, _ => VoiceProcessing.Speech }), true));
            items.Add(DS.BarSlider(Text("降噪", "Denoise"), current.NoiseReduction, 0, 30, 1, v => $"{v:0} dB",
                n => Apply(current with { NoiseReduction = n })));
        }
        inspector.Children.Add(DS.Section(Text("麦克风与人声轨 · 全片", "Mic and voice tracks · project"), [..items]));
        if (!current.Enabled) return;
        inspector.Children.Add(DS.Disclosure(Text("人声细调", "Fine-tune voice"), $"{current.HighPass:0} Hz  ·  {current.Compression:0.#}×",
            () => DS.Section(null, [
                DS.BarSlider(Text("低切", "Low cut"), current.HighPass, 0, 180, 5, n => $"{n:0} Hz",
                    n => Apply(current with { HighPass = n })),
                DS.BarSlider(Text("噪声底", "Noise floor"), current.NoiseFloor, -70, -25, 1, n => $"{n:0} dB",
                    n => Apply(current with { NoiseFloor = n })),
                DS.BarSlider(Text("清晰度", "Presence"), current.Presence, -6, 6, .5, n => $"{n:+0.#;-0.#;0} dB",
                    n => Apply(current with { Presence = n })),
                DS.BarSlider(Text("去齿音", "De-ess"), current.DeEss, 0, 1, .05, n => $"{n:P0}",
                    n => Apply(current with { DeEss = n })),
                DS.BarSlider(Text("压缩比", "Compression"), current.Compression, 1, 8, .25, n => $"{n:0.##}×",
                    n => Apply(current with { Compression = n }))
            ], false), showVoiceDetails, v => showVoiceDetails = v));
    }
}
