using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using static DogSC.L;

namespace DogSC;

// Retain the validated fields, never references into the live document or the
// caller's JsonDocument. Apply a selection of patches to a disposable snapshot.
internal sealed record TimelinePatch(Guid Id, JsonElement Fields)
{
    internal bool Remove => Fields.ValueKind == JsonValueKind.Undefined;
    static InvalidDataException Invalid() => new("Unsupported field for this item, invalid time or protected edit.");

    internal Proposal Change(Project p)
    {
        var details = new List<string>();
        void Note(string zh, string en, string value) => details.Add(Text(zh, en) + " → " + value);
        string Yes(bool enabled) => enabled ? Text("开", "On") : Text("关", "Off");
        Proposal Review(string name, double start, double end) =>
            new Proposal(Remove ? "removeItem" : "patch", start, end,
                string.Join("\n", new[] { name }.Concat(details))) { Change = this };

        int main = p.Clips.FindIndex(c => c.Lineage == Id);
        if (main >= 0)
        {
            if (Remove) throw Invalid();
            var original = p.Clips[main];
            double start = p.Begin(main), a = original.Start, b = original.End, speed = original.Speed;
            var style = original.Scene;
            foreach (var (name, value) in Fields.EnumerateObject().Select(f => (f.Name, f.Value)))
            {
                switch (name)
                {
                    case "source":
                        if (original.Frozen) throw Invalid();
                        if (value.TryGetProperty("start", out var trimIn)) Note("原片入点", "Source in", $"{a = trimIn.GetDouble():0.###} s");
                        if (value.TryGetProperty("end", out var trimOut)) Note("原片出点", "Source out", $"{b = trimOut.GetDouble():0.###} s");
                        if (value.TryGetProperty("speed", out var rate)) Note("速度", "Speed", $"{speed = rate.GetDouble():0.###}×");
                        break;
                    case "systemMuted": Note("系统声静音", "Mute system", Yes(style.SystemMuted = value.GetBoolean())); break;
                    case "micMuted": Note("麦克风静音", "Mute mic", Yes(style.MicMuted = value.GetBoolean())); break;
                    case "systemVolume": Note("系统声", "System audio", $"{style.SystemVolume = value.GetDouble():P0}"); break;
                    case "micVolume": Note("麦克风", "Mic", $"{style.MicVolume = value.GetDouble():P0}"); break;
                    default: throw Invalid();
                }
            }
            if (b > p.Limit(original) + .000001 || b <= a || (b - a) / speed < .01) throw Invalid();
            p.Clips[main] = original with { Start = a, End = b, Speed = speed };
            return Review(Text($"主轨第 {main + 1} 段", $"Main clip {main + 1}"), start, start + original.Length);
        }
        if (p.Layers.FirstOrDefault(l => l.Id == Id) is { } layer)
        {
            double start = layer.Start, end = layer.End;
            string title = layer.Kind switch
            {
                "audio" => Text("声音", "Audio"), "video" => Text("视频", "Video"), "image" => Text("图片", "Image"),
                "html" => Text("动效", "Motion graphic"), "title" => Text("文字", "Title"),
                "blur" => Text("柔化", "Blur"), "pixelate" => Text("马赛克", "Pixelate"), _ => Text("聚光", "Spotlight")
            };
            if (Remove)
            {
                p.Layers.Remove(layer);
                foreach (var other in p.Layers.Where(l => l.DetachedAudio == Id)) other.DetachedAudio = null;
            }
            else
            {
                bool position = layer.Kind != "audio" && layer.Keys is not { Length: > 0 };
                bool audible = layer.DetachedAudio == null && (layer.Kind == "audio" ||
                    layer.Kind is "video" or "html" && p.AssetById(layer.AssetId)?.HasAudio == true);
                foreach (var field in Fields.EnumerateObject())
                {
                    var v = field.Value;
                    switch (field.Name)
                    {
                        case "start": Note("开始", "Start", $"{layer.Start = v.GetDouble():0.###} s"); break;
                        case "end": Note("结束", "End", $"{layer.End = v.GetDouble():0.###} s"); break;
                        case "x" when position: Note("水平位置", "Position X", $"{layer.X = v.GetDouble():P1}"); break;
                        case "y" when position: Note("垂直位置", "Position Y", $"{layer.Y = v.GetDouble():P1}"); break;
                        case "width" when position: Note("宽度", "Width", $"{layer.Size = v.GetDouble():P1}"); break;
                        case "height" when position && layer.Shape == "rect": Note("高度", "Height", $"{layer.Height = v.GetDouble():P1}"); break;
                        case "opacity" when position: Note("不透明度", "Opacity", $"{layer.Opacity = v.GetDouble():P1}"); break;
                        case "volume" when audible: Note("音量", "Volume", $"{layer.Volume = v.GetDouble():P0}"); break;
                        case "muted" when audible: Note("静音", "Mute", Yes(layer.Muted = v.GetBoolean())); break;
                        case "fadeIn" when audible: Note("淡入", "Fade in", $"{layer.FadeIn = v.GetDouble():0.###} s"); break;
                        case "fadeOut" when audible: Note("淡出", "Fade out", $"{layer.FadeOut = v.GetDouble():0.###} s"); break;
                        case "cameraMode" when layer.Kind is "video" or "image" or "html":
                            Note("在相机下方", "Behind camera", Yes(layer.BehindCamera = v.ValueEquals("pictureInPicture")));
                            break;
                        case "maskShape" when layer.Kind is "video" or "image":
                            layer.Shape = v.ValueEquals("圆形") ? "circle" : "original";
                            if (v.ValueEquals("矩形")) { layer.Radius = 0; layer.CornerPixels = null; }
                            if (v.ValueEquals("圆角矩形") && !Fields.TryGetProperty("maskCornerRadius", out _))
                            { layer.Radius = .24; layer.CornerPixels = null; }
                            Note("蒙版", "Mask", v.GetString()!); break;
                        case "maskCornerRadius" when layer.Kind is "video" or "image":
                            if (Fields.TryGetProperty("maskShape", out var shape) ? !shape.ValueEquals("圆角矩形") : layer.Shape == "circle")
                                throw Invalid();
                            layer.CornerPixels = null; layer.Radius = 2 * v.GetDouble();
                            Note("圆角", "Corner radius", $"{v.GetDouble():P1}"); break;
                        default: throw Invalid();
                    }
                }
                if (layer.End > p.Length + .000001 || layer.End - layer.Start < .01 ||
                    (Fields.TryGetProperty("fadeIn", out _) && layer.FadeIn > layer.End - layer.Start) ||
                    (Fields.TryGetProperty("fadeOut", out _) && layer.FadeOut > layer.End - layer.Start)) throw Invalid();
                if (!layer.Frozen && (layer.Kind is "audio" or "video" or "html") &&
                    p.AssetById(layer.AssetId) is { Duration: > 0 } a && layer.Sample(layer.End) > a.Duration + .001 &&
                    layer.End - layer.Start > end - start + .001) throw Invalid();
            }
            return Review(title, start, end);
        }
        if (p.Effects.FirstOrDefault(e => e.Id == Id) is { } effect)
        {
            var s = effect.Scene;
            double start = 0, end = 0;
            foreach (var clip in p.Clips)
            {
                if (clip.Group == effect.Group && clip.End > effect.Start && clip.Start < effect.End)
                {
                    end = start + (Math.Min(clip.End, effect.End) - clip.Start) / clip.Speed;
                    start += (Math.Max(clip.Start, effect.Start) - clip.Start) / clip.Speed;
                    break;
                }
                start += clip.Length;
            }
            if (Remove) p.Effects.Remove(effect);
            else foreach (var f in Fields.EnumerateObject())
            {
                var v = f.Value;
                switch (effect.Kind, f.Name)
                {
                    case (EffectKind.Motion, "scale"): Note("缩放", "Zoom", $"{s.Zoom = v.GetDouble():0.##}×"); break;
                    case (EffectKind.Motion, "x"): Note("焦点 X", "Focus X", $"{s.FocusX = v.GetDouble():P1}"); break;
                    case (EffectKind.Motion, "y"): Note("焦点 Y", "Focus Y", $"{s.FocusY = v.GetDouble():P1}"); break;
                    case (EffectKind.Motion, "enterDuration"): Note("进入", "Enter", $"{s.EnterDuration = v.GetDouble():0.##} s"); break;
                    case (EffectKind.Motion, "exitDuration"): Note("返回", "Return", $"{s.ExitDuration = v.GetDouble():0.##} s"); break;
                    case (EffectKind.Camera, "cameraHidden"): Note("隐藏相机", "Hide camera", Yes(s.CameraHidden = v.GetBoolean())); break;
                    case (EffectKind.Camera, "cameraMirror"): Note("镜像", "Mirror", Yes(s.CameraMirror = v.GetBoolean())); break;
                    case (EffectKind.Pointer, "hideIdle"): Note("静止隐藏", "Hide when idle", Yes(s.HideIdle = v.GetBoolean())); break;
                    case (EffectKind.Pointer, "clicks"): Note("点击反馈", "Show clicks", Yes(s.Clicks = v.GetBoolean())); break;
                    case (EffectKind.Canvas, "shadow"): Note("阴影", "Shadow", Yes(s.Shadow = v.GetBoolean())); break;
                    default: throw Invalid();
                }
            }
            return Review(Text("画面效果", "Effect") + " · " + effect.Kind, start, end);
        }
        int cue = p.Captions.FindIndex(c => c.Id == Id);
        if (cue < 0 || p.Captions[cue].Edited) throw Invalid();
        var item = p.Captions[cue];
        if (Remove) p.Captions.RemoveAt(cue);
        else
        {
            foreach (var f in Fields.EnumerateObject())
                if (f.Name is not ("start" or "end")) throw Invalid();
            double a = Fields.TryGetProperty("start", out var first) ? first.GetDouble() : item.Start;
            double b = Fields.TryGetProperty("end", out var last) ? last.GetDouble() : item.End;
            if (b - a < .01 || b > p.Length) throw Invalid();
            Note("字幕时间", "Caption time", $"{a:0.###} – {b:0.###} s");
            p.Captions[cue] = item with { Start = a, End = b };
        }
        return Review(item.Text.Length > 180 ? item.Text[..180] + "…" : item.Text, item.Start, item.End);
    }

    internal static List<Proposal> Apply(Project p, List<TimelinePatch> updates)
    {
        if (updates.Count == 0) return [];
        // All patches refer to the same output clock. Take edited secondary
        // lanes into the time mapping, including changes in this very batch.
        var previousClips = updates.Any(u => !u.Remove && u.Fields.TryGetProperty("source", out _)) ? p.Clips.ToList() : null;
        // Validate non-primary fields before any source edit changes p.Length.
        // For multiple primary edits work right to left so earlier positions
        // stay fixed. Present the edits in the client's original order.
        var ranks = previousClips?.Select((c, i) => (c.Lineage, i)).ToDictionary(t => t.Lineage, t => t.i);
        var order = Enumerable.Range(0, updates.Count);
        if (ranks != null) order = order.OrderByDescending(i => ranks.GetValueOrDefault(updates[i].Id, int.MaxValue));
        var review = new Proposal[updates.Count];
        foreach (int i in order) review[i] = updates[i].Change(p);
        if (previousClips != null)
        {
            var prior = p.Snapshot();
            prior.Clips = previousClips;
            p.ReconcileTiming(prior);
            if (p.Length < .05 || p.Length > 1e7) throw Invalid();
        }
        var modified = updates.Select(o => o.Id).ToHashSet();
        if (!p.Captions.Any(c => modified.Contains(c.Id))) return review.ToList();
        var sorted = p.Captions.OrderBy(c => c.Start).ToArray();
        for (int i = 1; i < sorted.Length; i++)
            if (sorted[i - 1].End > sorted[i].Start + .000001 && (modified.Contains(sorted[i].Id) || modified.Contains(sorted[i - 1].Id)))
                throw Invalid();
        return review.ToList();
    }
}
