using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

// Read-only importer for RecorderCore's compact DogSC project.json (v23–28).
// Never write into the input package, follow a link, load a system path from
// the manifest, or render scripts without a separate, explicit opt-in.
internal static partial class DogPackage
{
    static readonly Guid Primary = Guid.Parse("00000000-0000-0000-0000-000000000001");
    static JsonElement Get(this JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;
    static JsonElement Or(this JsonElement element, JsonElement fallback) =>
        element.ValueKind == JsonValueKind.Object ? element : fallback;
    static string Str(this JsonElement element, string key, string fallback = "") =>
        element.Get(key).ValueKind == JsonValueKind.String ? element.Get(key).GetString()! : fallback;
    static bool Flag(this JsonElement element, string key, bool fallback = false) =>
        element.Get(key).ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => fallback };
    static double Num(this JsonElement element, string key, double fallback = 0) =>
        element.Get(key) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out double n) && double.IsFinite(n) ? n : fallback;
    static JsonElement[] Items(this JsonElement element, string name) =>
        element.Get(name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().ToArray() : [];
    static ZoomCurve Easing(string name, ZoomCurve basis, JsonElement custom = default) => (basis with
    {
        Preset = name switch
        {
            "线性" or "linear" => "linear", "二次方缓动" or "quadratic" => "quadratic", "三次方缓动" or "cubic" => "cubic",
            "五次平滑" or "quintic" => "quintic", "弹簧" or "spring" => "spring", "自定义曲线" or "custom" => "custom",
            _ => basis.Preset
        },
        X1 = custom.Num("x1", basis.X1), X2 = custom.Num("x2", basis.X2),
        Y1 = custom.Num("y1", basis.Y1), Y2 = custom.Num("y2", basis.Y2)
    }).Normalize();

    static Guid Id(this JsonElement el, string key)
    {
        if (!Guid.TryParse(el.Str(key), out Guid id) || id == Primary) return Guid.Empty;
        return id;
    }
    internal static string Resolve(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains(':') || relative.StartsWith('/') || relative.StartsWith('\\'))
            throw new InvalidDataException("Invalid package path");
        string path = Path.GetFullPath(root);
        foreach (var part in relative.Split('/', '\\'))
        {
            if (!Project.IsLocalFile(part) || part != part.TrimEnd(' ', '.')) throw new InvalidDataException("Invalid package path");
            path = Path.Combine(path, part);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("Linked package media is not supported");
        }
        if (!File.Exists(path)) throw new FileNotFoundException(relative);
        return path;
    }
    internal static bool IsPackage(string path) => Directory.Exists(path) && File.Exists(Path.Combine(path, "project.json")) ||
        Path.GetFileName(path).Equals("project.json", StringComparison.OrdinalIgnoreCase);

    internal static bool HasMotions(string path)
    {
        string root = Directory.Exists(path) ? Path.GetFullPath(path) : Path.GetDirectoryName(Path.GetFullPath(path))!;
        var manifest = Resolve(root, "project.json");
        if (new FileInfo(manifest).Length > 128 * 1024 * 1024) throw new InvalidDataException("Manifest too large");
        using var json = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var timeline = json.RootElement.Get("timeline");
        return timeline.Items("animationClips").Any(c => HtmlMotion.IsPage(c.Str("sourcePath"))) ||
            timeline.Items("mediaAssets").Any(c => HtmlMotion.IsPage(c.Str("path"))) ||
            timeline.Get("sourceSequence").Items("segments").Any(s => s.Get("media").Str("motionPath").Length > 0);
    }
    static Dictionary<string, string> ParameterValues(JsonElement item)
    {
        var values = new Dictionary<string, string>();
        var properties = item.Get("properties");
        if (properties.ValueKind != JsonValueKind.Object) return values;
        foreach (var pair in properties.EnumerateObject().Take(64))
        {
            var value = pair.Value;
            if (value.ValueKind == JsonValueKind.Object)
                foreach (var kind in new[] { "string", "number", "boolean", "color" })
                    if (value.Get(kind).Get("_0") is { ValueKind: not JsonValueKind.Undefined } nested) { value = nested; break; }
            if (value.ValueKind == JsonValueKind.Object) value = value.Get("hexString").ValueKind == JsonValueKind.String ? value.Get("hexString") : value.Get("value");
            if (value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            {
                var field = HtmlMotion.FieldValue(value);
                if (pair.Value.Get("color").ValueKind == JsonValueKind.Object && !field.StartsWith('#')) field = "#" + field;
                values[pair.Name] = field;
            }
        }
        return values;
    }

    static MotionSlot? Slot(JsonElement item) => item.Get("cameraSlot") is { ValueKind: JsonValueKind.Object } data
        ? MotionSlot.Parse(data.GetRawText()) : null;

    // Honour an imported per-placement soundtrack (which may replace the
    // page's score). If a portable copy is unavailable, retain the embedded score.
    static void AttachSound(Project project, Layer motion, JsonElement item, Func<string, ProjectAsset> media, HashSet<string> notes)
    {
        var sound = item.Get("soundtrack").Or(item.Get("transferSound"));
        string name = sound.Str("path", item.Str("soundPath"));
        motion.AudioRole = "effect";
        motion.Volume = Math.Clamp(sound.Num("volume", name.Length > 0 ? 1 : MotionScore.DefaultVolume), 0, 2);
        motion.FadeIn = Math.Max(0, sound.Num("fadeIn"));
        motion.FadeOut = Math.Max(0, sound.Num("fadeOut"));
        if (string.IsNullOrEmpty(name)) return;
        try
        {
            if (Path.IsPathRooted(name) || HtmlMotion.IsPage(name)) throw new InvalidDataException();
            var asset = media(name);
            if (!asset.HasAudio) throw new InvalidDataException();
            var attached = new Layer { Kind = "audio", AssetId = asset.Id, Start = motion.Start, End = motion.End,
                Speed = motion.Speed, Offset = motion.Offset, Volume = motion.Volume, Muted = motion.Muted,
                AudioRole = "effect", FadeIn = motion.FadeIn, FadeOut = motion.FadeOut };
            motion.Muted = true;
            motion.DetachedAudio = attached.Id;
            project.Layers.Add(attached);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            notes.Add(Text("动效独立配乐不可用，请检查音轨 ", "Check the unavailable motion soundtrack ") + Path.GetFileName(name));
        }
    }

    internal static Project Import(string path, string destination, CancellationToken token, bool renderTrustedMotions = false)
    {
        string root = Directory.Exists(path) ? Path.GetFullPath(path) : Path.GetDirectoryName(Path.GetFullPath(path))!;
        var manifest = Resolve(root, "project.json");
        if (new FileInfo(manifest).Length > 128 * 1024 * 1024) throw new InvalidDataException("Manifest too large");
        using var json = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var doc = json.RootElement;
        if (doc.Num("version") is < 23 or > 28) throw new InvalidDataException(Text("仅支持 DogSC 版本号 23 至 28 的工程清单。", "Expected DogSC project schema 23–28."));
        if (Directory.Exists(destination)) throw new IOException("Destination already exists");
        var folder = destination + ".import-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder);
        var notes = new HashSet<string>();
        try
        {
            var cameraAnchors = new List<SyncAnchor>();
            var micAnchors = new List<SyncAnchor>();
            var primaryCameras = new HashSet<Guid>();
            var sources = new Dictionary<Guid, JsonElement>();
            void ConvertTracks(JsonElement take, string dir, Guid recording)
            {
                Directory.CreateDirectory(dir);
                sources.Add(recording, take);
                var media = take.Get("media");
                bool primaryCamera = take.Get("capture").Str("source") is "仅摄像头" or "cameraOnly";
                if (primaryCamera) primaryCameras.Add(recording);
                var screen = media.Get("screen");
                string input = Resolve(root, screen.Str("relativePath", primaryCamera
                    ? media.Get("camera").Str("relativePath", "media/camera-0001.mov") : "media/device-0001.mov"));
                Imports.NormalizeVideo(input, dir, token);
                foreach (string key in new[] { "microphone", "camera" })
                {
                    var reference = media.Get(key);
                    if (reference.ValueKind != JsonValueKind.Object) continue;
                    bool camera = key == "camera";
                    if (camera && primaryCamera) continue;
                    string src = Resolve(root, reference.Str("relativePath"));
                    double start = Math.Max(0, reference.Num("sourceStartTime"));
                    double delay = Math.Max(0, reference.Num("startOffset"));
                    double rate = Math.Clamp(reference.Num("sourceTimeScale", 1), .5, 2);
                    var args = new List<string> { "-v", "error", "-nostdin", "-n", "-ss", Tools.N(start) };
                    if (reference.Num("sourceEndTime") is double end && end > start)
                        args.AddRange(["-t", Tools.N(end - start)]);
                    args.AddRange(["-i", src]);
                    if (camera)
                    {
                        args.AddRange(["-an", "-vf", $"setpts=(PTS-STARTPTS)/{Tools.N(rate)},pad=ceil(iw/2)*2:ceil(ih/2)*2",
                            "-c:v", "libx264", "-preset", "veryfast", "-crf", "16", "-pix_fmt", "yuv420p", Path.Combine(dir, "camera.mp4")]);
                        File.WriteAllText(Path.Combine(dir, "camera.offset"), Tools.N(delay));
                    }
                    else
                    {
                        args.AddRange(["-vn", "-af", $"aresample=48000,atempo={Tools.N(rate)},adelay={Math.Round(delay * 48000)}S:all=1",
                            "-ac", "2", "-ar", "48000", "-c:a", "pcm_s16le", "-rf64", "auto", Path.Combine(dir, "mic.wav")]);
                    }
                    Tools.Run(args, token);
                    foreach (var point in reference.Items("syncAnchors"))
                    {
                        if (camera)
                            cameraAnchors.Add(new(recording, point.Num("sourceTime"), point.Num("offset") / rate));
                        else micAnchors.Add(new(recording, point.Num("sourceTime"), point.Num("offset") / rate));
                    }
                }
                string events = media.Get("pointerEvents").Str("relativePath", "events/pointer.jsonl");
                if (media.Get("pointerEvents").ValueKind == JsonValueKind.Object || File.Exists(Path.Combine(root, "events", "pointer.jsonl")))
                    PointerCsv(Resolve(root, events), Path.Combine(dir, "pointer.csv"), token);
            }
            CameraCrop? CameraBounds(JsonElement source, string dir)
            {
                var input = source.Get("cameraContentCrop");
                if (input.ValueKind == JsonValueKind.Object)
                {
                    var crop = new CameraCrop(input.Num("x"), input.Num("y"), input.Num("width"), input.Num("height"));
                    if (crop.Valid) return crop;
                    notes.Add(Text("无效的摄像头画面范围已忽略。", "Skipped an invalid camera crop."));
                }
                return CameraLetterbox.Detect(Path.Combine(dir, "camera.mp4"), token);
            }
            ConvertTracks(doc, folder, Guid.Empty);
            var p = Project.Create(folder);
            p.SmoothCuts = true;
            if (doc.Get("exportSettings") is { ValueKind: JsonValueKind.Object } output)
                p.VideoExport = new VideoOutput(
                    output.Str("resolution") switch { "720p" => 720, "1080p" => 1080, "1440p" => 1440, "4K" => 2160, _ => 0 },
                    output.Num("frameRate") == 30 ? 30 : 60, output.Str("videoCodec") == "hevc",
                    output.Str("quality") switch { "compact" => 0, "maximum" => 2, _ => 1 });
            p.CameraContentCrop = CameraBounds(doc, folder);
            p.Title = doc.Str("title", Path.GetFileNameWithoutExtension(root));
            var canvas = doc.Get("canvas");
            string ratio = canvas.Str("aspectRatio");
            var custom = canvas.Get("customAspectRatio");
            p.Ratio = ratio == "自定义" ? Tools.N(custom.Num("width", 16)) + ":" + Tools.N(custom.Num("height", 9))
                : ratio.Contains(':') ? ratio : "Source";
            List<double> Markers(Guid id) => doc.Items("recordingMarkers").Where(m => m.Id("sourceID") == id)
                .Select(m => m.Num("sourceTime")).Where(t => t >= 0).Order().ToList();
            p.Markers = Markers(Guid.Empty);
            foreach (var source in doc.Items("additionalSources"))
            {
                var id = source.Id("id");
                if (id == Guid.Empty || p.Sources.Any(a => a.Id == id)) throw new InvalidDataException("Duplicate recording ID");
                string dir = p.SourceFolder(id);
                ConvertTracks(source, dir, id);
                var info = Tools.Probe(Path.Combine(dir, "screen.mp4"));
                p.Sources.Add(new(id, source.Str("name"), info.W, info.H, info.Seconds, 0, Markers(id))
                    { CameraContentCrop = CameraBounds(source, dir) });
            }
            p.CameraAnchors = cameraAnchors.OrderBy(a => a.Time).ToList();
            p.MicrophoneAnchors = micAnchors.OrderBy(a => a.Time).ToList();
            using var batch = new Imports(p, token);
            var localAssets = new Dictionary<string, ProjectAsset>(StringComparer.Ordinal);
            ProjectAsset Media(string relative)
            {
                if (HtmlMotion.IsPage(relative)) throw new InvalidDataException("Import HTML motion separately");
                if (!localAssets.TryGetValue(relative, out var asset))
                    localAssets[relative] = asset = batch.ImportAsset(Resolve(root, relative));
                return asset;
            }
            var editOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            ProjectAsset? Motion(string relative, JsonElement item)
            {
                if (!HtmlMotion.IsPage(relative) || Path.IsPathRooted(relative))
                {
                    notes.Add(Text("未导入外部动效 ", "Skipped external motion ") + Path.GetFileName(relative));
                    return null;
                }
                string file = Resolve(root, relative);
                var fields = ParameterValues(item);
                var edits = new Dictionary<string, MotionEdit>();
                if (item.Get("elementEdits") is { ValueKind: JsonValueKind.Object } elements)
                    foreach (var pair in elements.EnumerateObject())
                    {
                        if (edits.Count >= 256 || pair.Name.Length > 1024) throw new InvalidDataException("Too many motion properties");
                        var edit = pair.Value.Deserialize<MotionEdit>(editOptions);
                        if (edit == null || !edit.Valid) throw new InvalidDataException("Invalid motion element");
                        // DogSC stores replacements as Mac file paths. Only copy a
                        // regular image already inside the supplied project package.
                        Guid? image = null;
                        if (pair.Value.Str("image") is { Length: > 0 } path)
                        {
                            try
                            {
                                if (Imports.Kind(path) != "image") throw new InvalidDataException("Invalid image");
                                image = Media(path).Id;
                            }
                            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
                            {
                                notes.Add(Text("动效中有外部或缺失的图片，请在画面元素中重新选择。", "Relink external or missing motion images in the element editor."));
                            }
                        }
                        edits[pair.Name] = edit with { ImageId = image };
                    }
                string key = relative + "|" + JsonSerializer.Serialize(fields) + "|" + JsonSerializer.Serialize(edits);
                if (localAssets.TryGetValue(key, out var previous)) return previous;
                if (!renderTrustedMotions)
                    notes.Add(Text("HTML 已复制但未执行。选中动效素材并确认渲染后即可预览和导出。", "HTML was copied without running scripts. Select each motion asset and render it before export."));
                return localAssets[key] = batch.ImportAsset(file, fields: fields, deferMotion: !renderTrustedMotions, elementEdits: edits);
            }
            var timeline = doc.Get("timeline");
            var sequence = timeline.Get("sourceSequence");
            var segments = sequence.Items("segments");
            var settings = OccurrenceMix(timeline);
            JsonElement Override(JsonElement segment) => Guid.TryParse(segment.Str("id"), out var id)
                ? settings.GetValueOrDefault(id) : default;
            // Items can be in the media bin without appearing on any track.
            foreach (var entry in timeline.Items("mediaAssets"))
            {
                token.ThrowIfCancellationRequested();
                string relative = entry.Str("path");
                if (string.IsNullOrWhiteSpace(relative)) continue;
                try
                {
                    var asset = HtmlMotion.IsPage(relative) ? Motion(relative, default) : Media(relative);
                    string label = entry.Str("name").Trim();
                    if (asset != null && label.Length is > 0 and <= 256)
                    {
                        int at = p.Assets.FindIndex(a => a.Id == asset.Id);
                        if (at >= 0) p.Assets[at] = asset with { Name = label };
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                {
                    notes.Add(Text("素材栏项目需重新导入 ", "Reimport library item ") + Path.GetFileName(relative));
                }
            }
            var opening = doc.Get("openingSequence");
            if (opening.ValueKind == JsonValueKind.Object)
            {
                string[] Roster(string key)
                {
                    if (opening.Get(key).ValueKind != JsonValueKind.Array) return [..OpeningSequence.Elements];
                    return opening.Items(key).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() switch
                    {
                        "屏幕" or "screen" => "screen", "摄像头" or "camera" => "camera",
                        "贴图" or "stickers" => "stickers", _ => ""
                    }).ToArray();
                }
                p.Opening = new OpeningSequence
                {
                    Enabled = opening.Flag("isEnabled"), Duration = opening.Num("duration", 2.2), Stagger = opening.Num("stagger", .16),
                    Curve = opening.Str("motionCurve", "swift"), Included = Roster("includedElements"), Order = Roster("elementOrder"),
                    Preset = opening.Str("preset") switch { "侧滑" or "sideSlide" => "sideSlide", "聚拢" or "converge" => "converge", _ => "light3D" }
                }.Normalize();
            }
            Scene Appearance(JsonElement segment, JsonElement previous = default, Guid? recording = null)
            {
                var style = segment.Get("sceneStyle");
                var screen = style.Get("canvas").Or(canvas);
                Guid sourceId = recording ?? RecordingId(segment);
                if (!sources.TryGetValue(sourceId, out var source)) throw new InvalidDataException("Unknown recording");
                var insert = previous.Or(segment.Get("media"));
                bool inserted = insert.ValueKind == JsonValueKind.Object;
                bool primary = !inserted && primaryCameras.Contains(sourceId);
                var card = inserted ? insert.Get("screenAppearance") : source.Get("screenAppearance");
                if (style.Get("canvas").ValueKind == JsonValueKind.Object || inserted && FactoryVideoCard(insert, card)) card = screen;
                card = card.Or(screen);
                var camera = style.Get("camera").Or(source.Get("cameraAppearance").Or(doc.Get("camera")));
                var cursor = style.Get("cursor").Or(doc.Get("cursorStyle"));
                var motion = style.Get("motion").Or(doc.Get("motion"));
                var inheritedCrop = inserted ? style.Get("canvas").Get("crop") :
                    sourceId == Guid.Empty ? canvas.Get("crop") : source.Get("crop");
                var crop = segment.Get("crop").Or(inheritedCrop);
                var audio = doc.Get("audio");
                var mix = Override(segment);
                var background = screen.Get("backgroundSource");
                var scene = new Scene
                {
                    AutoZoom = false, Padding = Math.Clamp(screen.Num("padding", 100) / 1080, 0, .35),
                    Radius = card.Num("cornerRadius", 24) / 1080, BorderWidth = card.Num("borderWidth"),
                    BorderColor = card.Str("borderColor", "#FFFFFF"), ShadowStrength = card.Num("shadowStrength", .28),
                    ContentScale = screen.Num("contentScale", 1), ContentX = screen.Get("contentPosition").Num("x", .5), ContentY = screen.Get("contentPosition").Num("y", .5),
                    CropLeft = crop.Num("x"), CropTop = crop.Num("y"), CropRight = Math.Max(0, 1 - crop.Num("x") - crop.Num("width", 1)),
                    CropBottom = Math.Max(0, 1 - crop.Num("y") - crop.Num("height", 1)),
                    FrameTitle = card.Str("screenFrameTitle"),
                    BrowserAddress = card.Str("screenFrameBrowserAddress"),
                    BorderOpacity = Math.Clamp(card.Num("insetOpacity", .125), 0, 1),
                    FrameScale = card.Num("screenFrameScale", 1), MockupStyle = card.Str("screenFrame") switch
                    {
                        "windowLight" => "window", "windowDark" => "windowDark", "browserLight" => "browser", "browserDark" => "browserDark",
                        var f when f.StartsWith("devicePhone") => "phone", var f when f.StartsWith("deviceTablet") => "tablet", _ => ""
                    },
                    Material = background.Str("patternPreset", background.Str("dynamicPreset")) switch
                    {
                        "黑曜石网格" => "obsidianGrid", "工程白网格" => "engineeringWhiteGrid", "暗夜星阵" => "midnightDots",
                        "建筑极简点" => "architecturalDots", "立体等角网" => "isometricMesh", "赛博微流网格" => "cyberDriftGrid",
                        "星辉漫步点阵" => "starfieldDots", "极光流体星云" => "auroraFluid", _ => null
                    },
                    MaterialScale = screen.Num("patternScale", 1), MaterialOpacity = screen.Num("patternOpacity", 1),
                    BackgroundBlur = Math.Clamp(screen.Num("backgroundBlur") / 50, 0, 1),
                    SystemVolume = mix.Num("systemVolume", audio.Num("systemVolume", .82)),
                    MicVolume = mix.Num("microphoneVolume", audio.Num("microphoneVolume", .9)),
                    SystemMuted = mix.Flag("isSystemMuted", audio.Flag("isSystemMuted")),
                    MicMuted = mix.Flag("isMicrophoneMuted", audio.Flag("isMicrophoneMuted")),
                    CameraFullscreen = camera.Flag("isFullscreen", primary), PrimaryInset = primary && !camera.Flag("isFullscreen", true),
                    CameraHidden = camera.Flag("isHidden"), CameraMirror = camera.Flag("isMirrored", true),
                    CameraX = camera.Get("position").Num("x", .96), CameraY = camera.Get("position").Num("y", .47),
                    CameraDocked = true, CameraIntro = false, CameraScaleDuringZoom = Math.Clamp(camera.Num("scaleDuringZoom", .7), .1, 2),
                    CameraSize = camera.Num("size", .29), CameraRoundness = camera.Num("roundness", .5),
                    CameraShadow = camera.Num("shadowStrength", .25), CameraBorder = camera.Num("borderWidth", 3),
                    CameraPanX = camera.Get("contentPosition").Num("x", .5), CameraPanY = camera.Get("contentPosition").Num("y", .5),
                    CameraZoom = camera.Num("contentScale", 1), CameraBeauty = camera.Get("beauty").Num("smoothing"), CameraLight = camera.Get("beauty").Num("whitening"),
                    CameraShape = camera.Str("shape") switch
                    {
                        "圆形" or "circle" => "circle", "纵向" or "vertical" => "portrait",
                        "横向" or "horizontal" or "圆角矩形" => "wide", "原始比例" or "original" => "rounded", _ => "square"
                    },
                    Cursor = cursor.Str("assetID") switch { "system.hidden" => "Hidden", "system.touch-dot" => "Dot", "system.arrow" => "Arrow",
                        "system.pointing-hand" => "hand", "system.crosshair" => "cross", "system.ibeam" => "text",
                        "system.open-hand" => "open", "system.closed-hand" => "grab", "system.not-allowed" => "no", _ => "Recorded" },
                    ZoomEasing = Easing(motion.Str("defaultZoomEasing"), new ZoomCurve
                    {
                        Mass = motion.Num("screenSpringMass", 2.4), Stiffness = motion.Num("screenSpringStiffness", 210),
                        Damping = motion.Num("screenSpringDamping", 42)
                    }),
                    CursorMotion = motion.Str("cursor") switch { "适中" => "medium", "快速" => "rapid", "无" => "none", _ => "smooth" },
                    CursorTilt = cursor.Num("motionTiltStrength", 2), CursorMass = motion.Num("cursorSpringMass", 2.8),
                    CursorStiffness = motion.Num("cursorSpringStiffness", 450), CursorDamping = motion.Num("cursorSpringDamping", 66),
                    CursorScale = cursor.Num("size", 1.25), HideIdle = cursor.Flag("hideWhenIdle"), IdleDelay = cursor.Num("idleDelay", 1.2),
                    Clicks = cursor.Str("clickEffectStyle") != "none", ClickStyle = cursor.Str("clickEffectStyle", "ripple"),
                    ClickColor = cursor.Str("clickColor", "#5BDBF2"), ClickScale = cursor.Num("clickScale", 1),
                    ClickOpacity = cursor.Num("clickOpacity", .82), PressOnClick = cursor.Flag("pressesOnClick", true)
                };
                if (scene.MockupStyle is { Length: > 0 } styleName)
                {
                    var defaults = FrameAppearance.Defaults(styleName);
                    string decoration = card.Str("screenFrame");
                    scene.FrameDetail = new(Math.Clamp(card.Num("screenFrameToolbarScale", defaults.Toolbar), .65, 1.6),
                        Math.Clamp(card.Num("screenFrameOuterCornerRadius", defaults.OuterRadius), 0, 160),
                        Math.Clamp(card.Num("screenFrameContentCornerRadius", defaults.ContentRadius), 0, 160),
                        decoration.EndsWith("Portrait") ? "portrait" : decoration.EndsWith("Landscape") ? "landscape" : "auto");
                }
                if (background.Str("kind") is "projectImage" or "projectVideo") scene.BackgroundImage = Media(background.Str("relativePath")).File;
                else if (background.Str("kind") is "systemImage" or "systemVideo")
                    notes.Add(Text("请在 Windows 重新选择背景。", "Choose a replacement for the original wallpaper or movie."));
                return scene;
            }
            p.Clips.Clear();
            if (sequence.Str("kind") != "edited") p.Clips.Add(new(0, p.Duration, 1, Appearance(default))
                { PrimaryCamera = primaryCameras.Contains(Guid.Empty) });
            foreach (var segment in segments)
            {
                var id = RecordingId(segment);
                var insert = segment.Get("media");
                var scene = Appearance(segment);
                double from = segment.Num("sourceStart"), duration = segment.Num("sourceDuration");
                bool still = false;
                Guid group = Guid.NewGuid();
                Layer? origin = null;
                if (insert.ValueKind == JsonValueKind.Object)
                {
                    if (insert.Str("imagePath") is { Length: > 0 } image)
                    {
                        var picture = Media(image);
                        if (picture.Kind != "image") throw new InvalidDataException("Invalid primary image");
                        id = batch.AddStill(p.Asset(picture.File));
                        origin = new Layer { Kind = "image", AssetId = picture.Id, End = duration, Size = 1, Radius = 0 };
                        still = true;
                    }
                    else if (insert.Str("motionPath") is { Length: > 0 } animation)
                    {
                        id = batch.AddStill(null);
                        still = true;
                        double rate = Math.Clamp(segment.Num("playbackRate", 1), .25, 100);
                        if (Motion(animation, insert) is { } title)
                        {
                            var slot = Slot(insert);
                            var visual = new Layer { Kind = "html", MainGroup = group, Start = p.Length, End = p.Length + duration / rate,
                                AssetId = title.Id, Size = 1, Height = 1, Shape = "rect", Radius = 0, Speed = rate, Offset = from,
                                SlotOverride = slot, BehindCamera = (slot ?? title.CameraSlot)?.AboveGraphics == true };
                            p.Layers.Add(visual);
                            AttachSound(p, visual, insert, Media, notes);
                            origin = visual with { MainGroup = null };
                        }
                    }
                    else
                    {
                        batch.AppendVideo(Resolve(root, insert.Str("path")));
                        id = p.Clips[^1].SourceId;
                        p.Clips.RemoveAt(p.Clips.Count - 1);
                        still = insert.Str("stillRole") is "freeze" or "overlayTail";
                    }
                    if (!insert.Flag("usesFrameStyle") && segment.Get("sceneStyle").ValueKind != JsonValueKind.Object)
                        scene = Unframed(scene);
                    // Swift's associated value is stored under the case name
                    // and "_0". Reuse the already-validated primary asset,
                    // never a second path embedded in the old overlay.
                    string role = origin?.Kind switch { "image" => "sticker", "html" => "animation", _ => "video" };
                    var previous = insert.Get("overlayOrigin").Get(role).Get("_0");
                    if (previous.ValueKind == JsonValueKind.Object && (origin != null || !still))
                    {
                        var asset = origin == null ? RecordingOverlay(p, id) : p.AssetById(origin.AssetId)!;
                        origin = ReadLayer(p, previous, role + "Clips", asset, 0, duration) with
                        {
                            Offset = from, Speed = Math.Clamp(segment.Num("playbackRate", 1), .25, 100),
                            DetachedAudio = origin?.DetachedAudio
                        };
                    }
                }
                double limit = id == Guid.Empty ? p.Duration : p.Sources.Single(x => x.Id == id).Duration;
                double end = still ? from + duration : Math.Min(limit, from + duration);
                if (from < 0 || end <= from || duration <= 0) throw new InvalidDataException("Invalid segment timing");
                double speed = Math.Clamp(segment.Num("playbackRate", 1), .25, 100);
                var mixOverride = Override(segment);
                bool linked = ImportAttachment(p, mixOverride, p.Length, (end - from) / speed, from, speed, group, scene, 1, Media, notes);
                Guid binding = mixOverride.Get("videoAudio").Get("detached").Id("_0");
                if (linked) scene.SystemMuted = scene.MicMuted = true;
                p.Clips.Add(new Clip(from, end, speed, scene)
                    { SourceId = id, Group = group, OverlayOrigin = origin, FreezeFrame = still ? 0 : null,
                        ExternalMix = linked, SoundBinding = binding != Guid.Empty ? new SoundBinding(binding, false, true, true) : null,
                        PlainInsert = insert.ValueKind == JsonValueKind.Object && !insert.Flag("usesFrameStyle"),
                        PrimaryCamera = insert.ValueKind != JsonValueKind.Object && primaryCameras.Contains(id) });
            }
            if (p.Clips.Count == 0) throw new InvalidDataException("Empty DogSC timeline");
            MainTrackLink? PreviousLook(JsonElement item, ProjectAsset asset)
            {
                Guid? source = asset.RecordingId;
                if (item.Get("mainTrackStyle") is not { ValueKind: JsonValueKind.Object } look)
                    return source is Guid recording ? new(recording, Guid.NewGuid(),
                        new Scene { MicMuted = true, AutoZoom = false }, asset.File) : null;
                var scene = Appearance(look, source == null ? look : default, source);
                // Only the visual style is inherited. Do not reopen a mic
                // that was deliberately excluded from the overlay mix.
                scene.MicMuted = true;
                bool plain = source == null && !look.Flag("usesFrameStyle");
                if (plain && look.Get("sceneStyle").ValueKind != JsonValueKind.Object)
                    scene = Unframed(scene);
                return new(source ?? Guid.Empty, Guid.NewGuid(), scene, asset.File,
                    source.HasValue && primaryCameras.Contains(source.Value))
                    { StyleOnly = source == null, PlainInsert = plain };
            }
            ImportTiming(p, timeline, Media, Motion, PreviousLook, notes);
            batch.Commit();
            p.Validate(); p.Save();
            if (notes.Count > 0) File.WriteAllLines(Path.Combine(folder, "import-notes.txt"), notes);
            token.ThrowIfCancellationRequested();
            Directory.Move(folder, destination);
            return Project.Open(Path.Combine(destination, "project.foxrec"));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    static void PointerCsv(string path, string target, CancellationToken ct)
    {
        using var csv = new StreamWriter(target);
        csv.WriteLine("time,x,y,buttons,visible,shape");
        foreach (var line in File.ReadLines(path))
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var json = JsonDocument.Parse(line);
            var e = json.RootElement;
            var pt = e.Get("location");
            if (pt.ValueKind != JsonValueKind.Object) continue;
            int buttons = e.Str("kind") switch { "leftClick" => 1, "rightClick" => 2, _ => 0 };
            string shape = e.Str("cursorAssetID") switch
            {
                "system.ibeam" => "text", "system.crosshair" => "cross",
                "system.pointing-hand" => "hand", "system.open-hand" => "open", "system.closed-hand" => "grab",
                "system.not-allowed" => "no", "system.touch-dot" => "Dot", _ => "arrow"
            };
            int visible = e.Str("cursorAssetID") == "system.hidden" ? 0 : 1;
            string start = $"{Tools.N(e.Num("time"))},{Tools.N(pt.Num("x"))},{Tools.N(pt.Num("y"))}";
            if (buttons != 0) csv.WriteLine($"{start},0,{visible},{shape}");
            csv.WriteLine($"{start},{buttons},{visible},{shape}");
        }
    }

    static bool CameraOnTop(Project project, JsonElement item, string mode, double at)
    {
        if (mode == "pictureInPicture") return true;
        if (mode is "hidden" or "videoInFront") return false;
        if (project.Clips.Count == 0) return true;
        var clip = project.Clips[project.Map(at).Index];
        if (!clip.PrimaryCamera || clip.Scene.PrimaryInset) return true;
        if (mode != "automatic") return false;
        // Older manifests saved the coverage threshold. An explicitly null
        // threshold means the original video never filled the canvas.
        var coverage = item.Get("legacyAutoCoverage");
        var (w, h) = project.Size(0);
        double ratio = w / (double)Math.Max(1, h);
        if (coverage.ValueKind == JsonValueKind.Object)
            return coverage.Num("minimumCanvasAspect", double.PositiveInfinity) <= ratio;
        double width = item.Num("width"), aspect = item.Num("aspect");
        var position = item.Get("position");
        return item.Str("maskShape") is "" or "rectangle" or "矩形" && item.Num("opacity", 1) >= .999 &&
            width > 0 && aspect > 0 && width + .002 >= 1 + 2 * Math.Abs(position.Num("x", .5) - .5) &&
            width * aspect * ratio + .002 >= 1 + 2 * Math.Abs(position.Num("y", .5) - .5);
    }

    static Layer ReadLayer(Project p, JsonElement item, string list, ProjectAsset asset, double a, double b)
    {
        var placement = item.Get("contentPosition");
        bool sticker = list == "stickerClips";
        string entrance = item.Str("animation", sticker ? "pop" : "none");
        string? exit = item.Str("exitAnimation") is { Length: > 0 } effect ? effect : null;
        string camera = item.Str("cameraMode", "original");
        string mask = item.Str("maskShape");
        var slot = asset.Kind == "html" ? Slot(item) : null;
        return new Layer
        {
            AssetId = asset.Id, Kind = list == "audioClips" ? "audio" : asset.Kind, Start = a, End = b, Offset = item.Num("sourceStart", item.Num("timeOffset")),
            Speed = item.Num("playbackRate", 1), Size = item.Num("width", .35), X = item.Get("position").Num("x", .5), Y = item.Get("position").Num("y", .5),
            Shape = mask is "circle" or "圆形" ? "circle" : "original",
            Radius = list == "videoClips" && mask is not ("rounded" or "圆角矩形" or "circle" or "圆形")
                ? 0 : Math.Clamp(item.Num("maskCornerRadius", list == "videoClips" ? .12 : 0) * 2, 0, 1),
            CornerPixels = sticker ? item.Num("cornerRadius", 18) : null,
            Rotation = item.Num("rotationDegrees"), BorderWidth = item.Num("borderWidth"), BorderColor = item.Str("borderColor", "#FFFFFF"),
            ShadowOpacity = item.Num("shadowOpacity", sticker ? .24 : 0), ShadowRadius = item.Num("shadowRadius", 30),
            ShadowOffsetX = item.Num("shadowOffsetX"), ShadowOffsetY = item.Num("shadowOffsetY", 12),
            HidesScreen = item.Flag("hidesScreen"), HidesCamera = item.Flag("hidesCamera") || camera == "hidden",
            SlotOverride = slot,
            BehindCamera = list == "videoClips" && CameraOnTop(p, item, camera, a) ||
                (slot ?? asset.CameraSlot)?.AboveGraphics == true,
            BackdropBlur = item.Num("backdropBlur", sticker ? 20 : 0), BackdropBlurIncludesCamera = item.Flag("backdropBlurIncludesCamera"),
            Animated = entrance != "none" || exit is not (null or "none"),
            Entrance = entrance, Exit = exit, AnimationCurve = item.Str("animationCurve", "swift"),
            EnterDuration = item.Num("enterDuration", .45), ExitDuration = item.Num("exitDuration", .3),
            Opacity = item.Num("opacity", 1), Muted = item.Flag("isMuted"),
            PanX = placement.Num("x", .5), PanY = placement.Num("y", .5), Zoom = item.Num("contentScale", 1),
            FadeIn = item.Num("fadeIn"), FadeOut = item.Num("fadeOut"),
            AudioRole = list == "videoClips" ? "effect" : Role(item),
            AudioOrigin = list == "audioClips" ? DetachedOrigin(p, item) : null,
            Volume = item.Num("volume", 1), Frozen = item.Flag("isFreezeFrame")
        };
    }

    static Scene Unframed(Scene scene) => scene with
    {
        Padding = 0, Radius = 0, Shadow = false, MockupStyle = "", BorderWidth = 0,
        FrameDetail = null, ContentX = .5, ContentY = .5, ContentScale = 1
    };

    static void ImportTiming(Project p, JsonElement timeline, Func<string, ProjectAsset> media,
        Func<string, JsonElement, ProjectAsset?> motionAsset, Func<JsonElement, ProjectAsset, MainTrackLink?> previousLook,
        HashSet<string> notes)
    {
        double length = p.Length;
        (double A, double B) Range(JsonElement item)
        {
            var time = item.Get("timing");
            double a = Math.Max(0, time.Num("startTime"));
            return (a, Math.Min(length, a + time.Num("duration")));
        }
        foreach (var item in timeline.Items("subtitleCues"))
        {
            var (a, b) = Range(item);
            string value = item.Str("text");
            if (item.Str("secondaryText") is { Length: > 0 } alt) value += "\n" + alt;
            if (b > a && value.Length > 0) p.Captions.Add(new Caption(a, b, value) { Edited = true });
        }
        var style = timeline.Get("subtitleStyle");
        var ink = style.Str("textColor", "#FFFFFF");
        if (ink.Length == 6) ink = "#" + ink;
        p.CaptionStyle = CaptionAppearance.Standard() with
        {
            Scale = style.Num("fontScale", .03) / .046, Backdrop = style.Num("backgroundOpacity", 1),
            Color = ink, TranslationColor = ink, Y = 1 - style.Num("bottomMargin", .05),
            Font = style.Str("font", "system"), FontFamily = style.Str("fontFamily") is { Length: > 0 and <= 128 } family ? family : null,
            ShowTranslation = style.Flag("showsSecondary", true), Bold = style.Flag("bold", true), Entrance = style.Str("entrance", "none")
        };
        foreach (var item in timeline.Items("mosaicClips"))
        {
            var (a, b) = Range(item);
            if (b <= a) continue;
            var r = item.Get("sourceRect");
            var curve = item.Str("transitionStyle", "none");
            double width = Math.Clamp(r.Num("width", .3), .01, 1), height = Math.Clamp(r.Num("height", .22), .01, 1);
            p.Layers.Add(new Layer { Kind = item.Str("style") == "spotlight" ? "spotlight" : "blur",
                Start = a, End = b, Size = width, Height = height, SourceAttached = true,
                X = Math.Clamp(r.Num("x", .35), 0, 1 - width) + width / 2, Y = Math.Clamp(r.Num("y", .39), 0, 1 - height) + height / 2,
                Radius = Math.Clamp(item.Num("cornerRadius", .08) * 2, 0, 1), Shape = "rect",
                SpotlightDimming = item.Num("spotlightDimming", .22), Intensity = item.Num("intensity", .55),
                Animated = curve is "linear" or "smooth", Entrance = "fade", AnimationCurve = curve == "linear" ? "linear" : "smooth",
                EnterDuration = item.Num("transitionInDuration", .3), ExitDuration = item.Num("transitionOutDuration", .3) });
        }
        var visualTracks = new[] { "videoClips", "stickerClips", "animationClips", "audioClips" };
        foreach (var (list, item) in visualTracks.SelectMany(key => timeline.Items(key).Select(entry => (key, entry)))
            .OrderBy(pair => pair.entry.Num("layerIndex")).ThenBy(pair => Array.IndexOf(visualTracks, pair.key))
            .ThenBy(pair => pair.entry.Str("id"), StringComparer.OrdinalIgnoreCase))
            {
                var (a, b) = Range(item);
                if (b <= a) continue;
                string path = item.Str("sourcePath", item.Str("relativePath"));
                bool recording = list == "videoClips" && item.Get("recordingSourceID").ValueKind == JsonValueKind.String;
                if (recording && !Guid.TryParse(item.Str("recordingSourceID"), out _))
                    throw new InvalidDataException("Invalid recording overlay ID");
                if (!recording && (string.IsNullOrEmpty(path) || Path.IsPathRooted(path) || HtmlMotion.IsPage(path) && list != "animationClips"))
                { notes.Add(Text("外部素材需重新导入 ", "Reimport external asset ") + Path.GetFileName(path)); continue; }
                var asset = recording ? RecordingOverlay(p, item.Id("recordingSourceID")) :
                    list == "animationClips" ? motionAsset(path, item) : media(path);
                if (asset == null) continue;
                var layer = ReadLayer(p, item, list, asset, a, b);
                if (list != "audioClips") layer = layer with { MainStyle = previousLook(item, asset) };
                p.Layers.Add(layer);
                if (list == "videoClips" && !layer.Frozen && ImportAttachment(p, item, a, b - a, layer.Offset, layer.Speed, null, null,
                    layer.Muted ? 0 : layer.Volume, media, notes)) layer.Muted = true;
                if (asset.Kind == "html") AttachSound(p, layer, item, media, notes);
                if (item.Flag("ducksUnderSpeech")) p.DuckMusic = true;
            }
        static Guid? LayoutLink(JsonElement motion) =>
            Guid.TryParse(motion.Str("groupID"), out var id) && id != Guid.Empty ? id : null;
        static MotionSlice Slice(JsonElement timing, bool zoom, double from, double to,
            double cut, Clip clip, double hold = 0) =>
            new(Math.Max(0, cut - from) * clip.Speed, Math.Max(0, to - (cut + clip.Length)) * clip.Speed,
                Math.Clamp(timing.Num(zoom ? "enterProgressOffset" : "leadInProgressOffset"), 0, 1),
                Math.Clamp(timing.Num(zoom ? "exitProgressOffset" : "returnProgressOffset"), 0, 1),
                Math.Max(0, hold) * clip.Speed, true);
        foreach (var key in new[] { "zoomClips", "screenMotionClips" })
        {
            bool tilt = key == "screenMotionClips";
            double Start(JsonElement item) => tilt ? Range(item).A : item.Num("startTime");
            bool Video(JsonElement item) => !tilt && item.Str("target") == "overlayVideo";
            var ordered = timeline.Items(key).OrderBy(Video).ThenBy(Start).ToArray();
            for (int index = 0; index < ordered.Length; index++)
            {
                var motion = ordered[index];
                bool video = Video(motion);
                var timing = motion.Get("timing");
                var (start, end) = tilt ? Range(motion) : (motion.Num("startTime"), motion.Num("endTime"));
                if (end <= start) continue;
                double exit = Math.Clamp(tilt ? timing.Num("returnDuration") : motion.Num("exitDuration"), 0, 5);
                bool nextOnTrack = index + 1 < ordered.Length && Video(ordered[index + 1]) == video;
                double next = nextOnTrack ? Start(ordered[index + 1]) : length;
                bool joined = nextOnTrack && Math.Abs(next - end) <= 1d / 120;
                if (joined) exit = 0;
                double until = joined || tilt && exit < .0001 ? next : Math.Min(next, end + exit);
                if (!joined && exit > 0) exit = Math.Max(0, until - end);
                var target = tilt ? motion.Get("target") : motion;
                var focus = target.Get(tilt ? "position" : "focus");
                double head = 0;
                foreach (var c in p.Clips)
                {
                    double a = Math.Max(start, head), b = Math.Min(until, head + c.Length);
                    if (b - a > .001)
                        p.Effects.Add(new EffectSpan
                        {
                            Kind = EffectKind.Motion, Group = c.Group, Start = c.Start + (a - head) * c.Speed, End = c.Start + (b - head) * c.Speed,
                            LayoutLink = tilt ? LayoutLink(motion) : null,
                            Timing = Slice(tilt ? timing : motion, !tilt, start, until, head, c, until - end - exit),
                            Scene = c.Scene with
                            {
                                MotionMode = tilt ? "screen3D" : "zoom", Tilt = target.Num("rotationY"), TiltY = target.Num("rotationX"),
                                MovesCard = tilt, Roll = target.Num("rotationZ"), Perspective = target.Num("perspective", .65),
                                DynamicTilt = tilt && motion.Flag("dynamicTilt"),
                                Zoom = target.Num("scale", 1.4), FocusX = focus.Num("x", .5), FocusY = focus.Num("y", .5),
                                ZoomEasing = Easing((tilt ? timing : motion).Str("easing"), c.Scene.ZoomEasing ?? new ZoomCurve(), (tilt ? timing : motion).Get("customCurve")),
                                ZoomOverlay = video, AutoZoom = false, FollowCursor = !video && motion.Str("origin") == "automatic",
                                ClickFocus = !video && motion.Str("origin") == "automatic",
                                EnterDuration = tilt ? timing.Num("leadInDuration", .7) : motion.Num("enterDuration", .7),
                                ExitDuration = exit, PushIn = motion.Str("paceMode") == "缓缓推进"
                            }
                        });
                    head += c.Length;
                }
            }
        }
        var cameraMoves = timeline.Items("cameraMotionClips").OrderBy(item => Range(item).A).ToArray();
        for (int i = 0; i < cameraMoves.Length; ++i)
        {
            var move = cameraMoves[i];
            var timing = move.Get("timing");
            var (start, end) = Range(move);
            var target = move.Get("target");
            var layout = target.Get("layout");
            double leave = Math.Max(0, timing.Num("returnDuration"));
            double next = i + 1 < cameraMoves.Length ? Range(cameraMoves[i + 1]).A : length;
            if (i + 1 < cameraMoves.Length && Math.Abs(next - end) <= 1d / 120) leave = 0;
            leave = Math.Min(leave, Math.Max(0, next - end));
            end = leave > 0 ? Math.Min(next, end + leave) : next;
            double head = 0;
            foreach (var c in p.Clips)
            {
                if (start < head + c.Length && end > head && end > start)
                {
                    var position = target.Get("position");
                    p.Effects.Add(new EffectSpan
                    {
                        Kind = EffectKind.Camera, Group = c.Group,
                        LayoutLink = LayoutLink(move),
                        Timing = Slice(timing, false, start, end, head, c),
                        Start = Math.Max(c.Start, c.Start + (start - head) * c.Speed),
                        End = Math.Min(c.End, c.Start + (end - head) * c.Speed),
                        Scene = c.Scene with
                        {
                            CameraFullscreen = layout.Str("kind") == "fullscreen",
                            CameraShape = layout.Str("shape") switch
                            {
                                "圆形" or "circle" => "circle", "方形" or "square" => "square",
                                "横向" or "horizontal" => "wide", "纵向" or "vertical" => "portrait", _ => "rounded"
                            },
                            CameraX = position.Num("x", .5), CameraY = position.Num("y", .5), CameraSize = target.Num("size", .3),
                            CameraRoundness = target.Num("roundness", .3), CameraOpacity = target.Num("opacity", 1),
                            CameraEnterDuration = timing.Num("leadInDuration", .7), CameraExitDuration = leave,
                            CameraIntro = false, CameraHidden = false
                        }
                    });
                }
                head += c.Length;
            }
        }
    }
}

internal sealed partial class Editor
{
    void PickDogSC()
    {
        var dialog = new OpenFileDialog { Filter = "DogSC (project.json)|project.json", Title = Text("打开 .dogscproject 目录中的 project.json", "Select project.json in the .dogscproject folder") };
        if (dialog.ShowDialog(this) == true) ImportDogSC(dialog.FileName);
    }
    async void ImportDogSC(string path)
    {
        if (operation != null) return;
        PausePlayer();
        using var src = operation = new CancellationTokenSource();
        try
        {
            ShowToast(Text("正在转换 DogSC 工程，按 Esc 取消…", "Converting DogSC project. Esc cancels."));
            string destination = Path.Combine(Root, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff") + "-DogSC");
            bool trusted = false;
            if (await System.Threading.Tasks.Task.Run(() => DogPackage.HasMotions(path), src.Token))
            {
                var answer = System.Windows.MessageBox.Show(this, Text(
                    "该工程包含 HTML 脚本。只对可信来源选择「是」并在独立浏览器中离线渲染。选择「否」仅复制素材，稍后手动渲染。",
                    "This project contains HTML scripts. Choose Yes to render trusted pages offline in an isolated browser, or No to copy them without running them."),
                    "FoxRec", System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No);
                if (answer == System.Windows.MessageBoxResult.Cancel) return;
                trusted = answer == System.Windows.MessageBoxResult.Yes;
            }
            var next = await System.Threading.Tasks.Task.Run(() => DogPackage.Import(path, destination, src.Token, trusted));
            operation = null; Load(next);
            var notes = Path.Combine(next.Folder, "import-notes.txt");
            if (File.Exists(notes)) System.Windows.MessageBox.Show(this, File.ReadAllText(notes), Text("导入说明", "Import notes"));
        }
        catch (OperationCanceledException) { ShowToast(Text("已取消导入", "Import cancelled")); }
        catch (Exception e) { Error(e); }
        finally { if (operation == src) operation = null; }
    }
}
