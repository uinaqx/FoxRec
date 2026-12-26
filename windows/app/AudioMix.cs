using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using static DogSC.Tools;

namespace DogSC;

// Build the same 48 kHz mix for playback, audio-only export and the movie.
// Small batches keep long projects below the Windows process argument limit.
internal static class AudioMix
{
    const int Rate = 48000;
    static long Samples(double time) => Math.Max(0, (long)Math.Round(Rate * time));
    static string Tempo(double value)
    {
        var filters = new List<string>();
        while (value > 2) { filters.Add("atempo=2"); value /= 2; }
        while (value < .5) { filters.Add("atempo=0.5"); value *= 2; }
        if (Math.Abs(value - 1) > .00000001) filters.Add("atempo=" + N(value));
        return filters.Count == 0 ? "" : string.Join(",", filters) + ",";
    }
    internal static bool NeedsMix(Project p) => p.Voice?.Enabled == true || p.NormalizeVoice || p.DuckMusic || p.MicrophoneAnchors.Count != 0 ||
        p.Clips.Any(c => c.Scene.MicVolume > 1 || c.Scene.SystemVolume > 1 || Math.Abs(c.Speed - 1) > .000001 && !c.Frozen) ||
        AudibleLayers(p).Any();

    // A recording demoted to an overlay uses the original two input files.
    // Their clocks and roles stay separate, including piecewise mic drift
    // correction. A simple recording-card overlay is silent by default.
    static IEnumerable<(Layer Layer, string Path, Layer Envelope)> AudibleLayers(Project p)
    {
        foreach (var item in p.Layers)
        {
            if (item.Kind is not ("audio" or "video" or "html") || item.Muted || item.Frozen) continue;
            var asset = p.AssetById(item.AssetId);
            if (asset?.HasAudio == true && p.LayerFile(item) is { } path)
            {
                yield return (item, path, item);
                continue;
            }
            if (asset?.RecordingId is not Guid id || item.MainStyle is not { } link || link.SourceId != id || item.Kind != "video") continue;
            double lead = id == Guid.Empty ? p.AudioLead : p.Sources.First(s => s.Id == id).AudioLead;
            var scene = link.Scene;
            string system = Path.Combine(p.SourceFolder(id), "system.wav"), mic = Path.Combine(p.SourceFolder(id), "mic.wav");
            if (!scene.SystemMuted && File.Exists(system))
                yield return (item with { Offset = item.Offset + lead, Volume = scene.SystemVolume * item.Volume, AudioRole = "music" }, system, item);
            if (scene.MicMuted || !File.Exists(mic)) continue;
            double at = item.Start;
            foreach (double end in p.MicrophoneAnchors.Where(a => a.SourceId == id)
                .Select(a => item.Start + (a.Time - item.Offset) / item.Speed)
                .Where(end => end > item.Start && end < item.End).Order().Append(item.End))
            {
                double sample = item.Sample(at);
                var (shift, rate) = p.MicCorrection(id, sample);
                if (rate > .000001 && end > at)
                    yield return (item with { Start = at, End = end, Offset = sample + lead + shift,
                        Speed = item.Speed * rate, Volume = item.Volume * scene.MicVolume, AudioRole = "voice" }, mic, item);
                at = end;
            }
        }
    }

    // Cache by audible inputs. Changing a color, caption, camera mask or
    // focus point must not force a long recording to be mixed again.
    internal static string PreviewKey(Project project)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? Stamp(string? path)
        {
            if (path == null) return null;
            if (files.TryGetValue(path, out string? found)) return found;
            var f = new FileInfo(path);
            return files[path] = f.Exists ? $"{path}|{f.Length}|{f.LastWriteTimeUtc.Ticks}" : path + "|absent";
        }
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            project.DuckMusic, project.NormalizeVoice, project.MicrophoneAnchors,
            speech = project.Voice?.Enabled == true ? project.Voice : null,
            clips = project.Clips.Select(c => new
            {
                c.Start, c.End, c.Speed, c.Frozen, c.Scene.MicMuted, c.Scene.MicVolume, c.Scene.SystemMuted, c.Scene.SystemVolume,
                offset = project.Source(c)?.AudioLead ?? project.AudioLead,
                mic = Stamp(project.Track(c, "mic.wav")), system = Stamp(project.Track(c, "system.wav"))
            }),
            audio = AudibleLayers(project).Select(pair =>
            {
                var l = pair.Layer;
                return new { l.Start, l.End, l.Offset, l.Speed, l.Volume, l.FadeIn, l.FadeOut, l.AudioRole, media = Stamp(pair.Path) };
            })
        });
    }

    // Partition on the original microphone clock. The system track always
    // uses the uncorrected time, including after a ripple, split or retime.
    static IEnumerable<Clip> Slices(Project p, double start, double end)
    {
        double head = 0;
        var points = p.MicrophoneAnchors.ToLookup(a => a.SourceId);
        foreach (var clip in p.Clips)
        {
            if (head >= end) yield break;
            double from = clip.Start + Math.Max(0, start - head) * clip.Speed;
            double to = Math.Min(clip.End, clip.Start + (end - head) * clip.Speed);
            head += clip.Length;
            if (to - from < .000001) continue;
            if (!clip.Frozen)
                foreach (var anchor in points[clip.SourceId])
                {
                    if (anchor.Time <= from + .000001 || anchor.Time >= to - .000001) continue;
                    yield return clip with { Start = from, End = anchor.Time };
                    from = anchor.Time;
                }
            yield return clip with { Start = from, End = to };
        }
    }

    // An edit to picture timing can split the main track hundreds of
    // times without changing a single audio sample. Join those sections
    // before building FFmpeg inputs, retaining every sync anchor and cut.
    internal static List<Clip> Sections(Project p, double start, double end)
    {
        var result = new List<Clip>();
        var anchors = p.MicrophoneAnchors.Select(a => (a.SourceId, a.Time)).ToHashSet();
        foreach (var c in Slices(p, start, end))
        {
            if (result.Count > 0 && result[^1] is { } a && a.SourceId == c.SourceId &&
                !a.Frozen && !c.Frozen && Math.Abs(a.End - c.Start) < 1e-8 && a.Speed == c.Speed &&
                a.Scene.MicMuted == c.Scene.MicMuted && a.Scene.SystemMuted == c.Scene.SystemMuted &&
                a.Scene.MicVolume == c.Scene.MicVolume && a.Scene.SystemVolume == c.Scene.SystemVolume &&
                !anchors.Contains((c.SourceId, c.Start)))
                result[^1] = a with { End = c.End };
            else result.Add(c);
        }
        return result;
    }

    // For a single filter graph, let FFmpeg mix the tracks alongside the
    // composited video. This runs the same resampling, drift correction,
    // fades and peak limiter without a temporary AAC file or a second mux.
    internal static List<string> ForVideo(Project p, string work, double duration, CancellationToken ct, double start)
    {
        string file = Path.Combine(work, "mix.m4a");
        var args = new List<string>();
        Render(p, file, work, duration, ct, start, args);
        if (args.Count == 0) args.AddRange(["-i", file, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "copy"]);
        return args;
    }

    internal static void Render(Project p, string output, string work, double duration, CancellationToken ct, double start = 0,
        List<string>? video = null)
    {
        ct.ThrowIfCancellationRequested();
        var clips = Sections(p, start, start + duration);
        if (clips.Count == 0) throw new InvalidDataException("Empty audio interval");
        var parts = new List<string>();
        var layers = AudibleLayers(p).ToArray();
        bool pcm = output.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);
        double head = start;
        for (int first = 0; first < clips.Count;)
        {
            ct.ThrowIfCancellationRequested();
            int stop = first;
            double end = head;
            long argsLength = 0;
            while (stop < clips.Count && stop - first < 32)
            {
                var clip = clips[stop];
                argsLength += p.SourceFolder(clip.SourceId).Length * 2L + 160;
                if (argsLength > 16000 && stop > first) break;
                end += clip.Length; stop++;
            }
            string name = $"audio{parts.Count:D6}.wav";
            string file = Path.Combine(work, name);
            bool single = first == 0 && stop == clips.Count;
            bool alongside = single && video != null;
            var args = alongside ? video! : new List<string> { "-nostdin", "-v", "error", "-y" };
            args.AddRange(["-filter_complex_threads", "2"]);
            var graph = new List<string>();
            int inputs = alongside ? 1 : 0; // index zero belongs to the raw video pipe
            int AddInput(string path, double at, double length)
            {
                args.AddRange(["-ss", N(Math.Max(0, at)), "-t", N(Math.Max(.001, length)), "-i", path]);
                return inputs++;
            }
            void AddTrack(string path, string label, double at, double seconds, double speed, double gain, long samples)
            {
                if (gain < .001 || !File.Exists(path) || at + seconds <= 0 || speed <= .000001 || seconds <= .000001)
                {
                    graph.Add($"anullsrc=r={Rate}:cl=stereo,atrim=end_sample={samples},asetpts=PTS-STARTPTS[{label}]");
                    return;
                }
                int index = AddInput(path, at, seconds);
                var delay = at < 0 ? $"adelay={Samples(-at)}S:all=1," : "";
                graph.Add($"[{index}:a:0]aresample={Rate},aformat=sample_fmts=fltp:channel_layouts=stereo," +
                    $"asetpts=PTS-STARTPTS,{delay}{Tempo(speed)}volume={N(Math.Clamp(gain, 0, 2))},apad,atrim=end_sample={samples},asetpts=PTS-STARTPTS[{label}]");
            }
            double begin = head;
            string refs = "";
            for (int i = first; i < stop; ++i)
            {
                var c = clips[i]; var s = c.Scene;
                double lead = p.Source(c)?.AudioLead ?? p.AudioLead;
                long samples = Math.Max(1, Samples(begin + c.Length) - Samples(begin));
                AddTrack(p.Track(c, "system.wav"), $"s{i}", c.Start + lead, c.End - c.Start, c.Speed, c.Frozen || s.SystemMuted ? 0 : s.SystemVolume, samples);
                var (shift, rate) = p.MicCorrection(c.SourceId, c.Start);
                AddTrack(p.Track(c, "mic.wav"), $"m{i}", c.Start + lead + shift, (c.End - c.Start) * rate,
                    c.Speed * rate, c.Frozen || s.MicMuted ? 0 : s.MicVolume, samples);
                refs += $"[s{i}][m{i}]";
                begin += c.Length;
            }
            graph.Add($"{refs}concat=n={stop-first}:v=0:a=2[system][mic]");
            long batchSamples = Math.Max(1, single ? Samples(duration) : Samples(end) - Samples(head));
            string beds = "[system]", voices = "[mic]";
            int count = 1, voiceCount = 1, overlay = 0;
            foreach (var (layer, path, envelope) in layers)
            {
                double a = Math.Max(layer.Start, head), b = Math.Min(layer.End, end);
                if (b <= a || layer.Volume < .001) continue;
                int id = overlay++;
                AddTrack(path, $"raw{id}", layer.Sample(a), (b - a) * layer.Speed, layer.Speed, layer.Volume, Math.Max(1, Samples(b) - Samples(a)));
                string fades = "";
                double fadeIn = Math.Clamp(layer.FadeIn, 0, envelope.End - envelope.Start);
                double fadeOut = Math.Clamp(layer.FadeOut, 0, envelope.End - envelope.Start);
                if (fadeIn > 0 || fadeOut > 0)
                {
                    fades = $"asetpts=PTS+{N(a - envelope.Start)}/TB,";
                    if (fadeIn > 0) fades += $"afade=t=in:st=0:d={N(fadeIn)},";
                    if (fadeOut > 0) fades += $"afade=t=out:st={N(envelope.End - envelope.Start - fadeOut)}:d={N(fadeOut)},";
                    fades += "asetpts=PTS-STARTPTS,";
                }
                graph.Add($"[raw{id}]{fades}adelay={Samples(a) - Samples(head)}S:all=1,apad,atrim=end_sample={batchSamples}[layer{id}]");
                if (layer.AudioRole == "voice") { voices += $"[layer{id}]"; voiceCount++; }
                else { beds += $"[layer{id}]"; count++; }
            }
            graph.Add($"{beds}amix=inputs={count}:duration=first:normalize=0[bed]");
            graph.Add($"{voices}amix=inputs={voiceCount}:duration=first:normalize=0[spoken]");
            string voice = VoiceProcessing.Filters(p.Voice, p.NormalizeVoice, batchSamples);
            if (p.DuckMusic)
            {
                graph.Add($"[spoken]{voice},asplit=2[voice][key]");
                graph.Add("[bed][key]sidechaincompress=threshold=0.022:ratio=8:attack=18:release=400[under]");
            }
            else
            {
                graph.Add($"[spoken]{voice}[voice]");
                graph.Add("[bed]anull[under]");
            }
            graph.Add($"[under][voice]amix=inputs=2:duration=longest:normalize=0,alimiter=limit=0.96:latency=1,apad,atrim=end_sample={batchSamples}[mix]");
            string filter = Path.Combine(work, "mix.txt");
            File.WriteAllText(filter, string.Join(";\n", graph));
            if (alongside) args.AddRange(["-map", "0:v:0"]);
            args.AddRange(["-filter_complex_script", filter, "-map", "[mix]", "-ac", "2", "-ar", "48000"]);
            if (alongside)
            {
                args.AddRange(["-c:a", "aac", "-b:a", ExportProfile.AudioRate.ToString()]);
                return;
            }
            // The common case needs no intermediate WAV and no second
            // process to concatenate a single file.
            if (single && !pcm)
                args.AddRange(["-c:a", "aac", "-b:a", ExportProfile.AudioRate.ToString(), "-movflags", "+faststart"]);
            else args.AddRange(["-c:a", "pcm_s16le", "-rf64", "auto"]);
            args.Add(single ? output : file);
            ExportActivity.EncodeAudio(args, ct);
            if (single) return;
            parts.Add($"file '{name}'");
            first = stop; head = end;
        }
        string list = Path.Combine(work, "mix.ffconcat");
        File.WriteAllLines(list, parts);
        var encode = new List<string>
        {
            "-nostdin", "-v", "error", "-y", "-f", "concat", "-safe", "1", "-i", list,
            "-af", $"apad,atrim=end_sample={Math.Max(1, Samples(duration))},asetpts=PTS-STARTPTS"
        };
        if (output.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            encode.AddRange(["-c:a", "pcm_s16le", "-rf64", "auto"]);
        else encode.AddRange(["-c:a", "aac", "-b:a", ExportProfile.AudioRate.ToString(), "-movflags", "+faststart"]);
        encode.Add(output); ExportActivity.EncodeAudio(encode, ct);
    }
}
