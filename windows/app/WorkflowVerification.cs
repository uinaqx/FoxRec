using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static void VerifyReadAhead(string screen, CancellationToken ct)
    {
        // Use two independent pipes. Keep both buffers in rotation through
        // long runs, short exact cuts, switching back to synchronous reads,
        // a deliberately short tail and an in-flight cancellation.
        using var serial = new Decoder(screen, .05, 768, 432, 60, ct, limit: 90);
        using var parallel = new Decoder(screen, .05, 768, 432, 60, ct, limit: 90);
        var surfaces = new HashSet<IntPtr>();
        for (int i = 0; i < 90; ++i)
        {
            if (i is 26 or 58)
            {
                Check(parallel.CrossGap(4d / 60, 60), "read-ahead cut");
                for (int n = 0; n < 4; ++n) Check(serial.Next(), "reference gap");
                i += 4;
            }
            Check(serial.Next() && parallel.Next(i is < 40 or >= 46), "unexpected decode end");
            surfaces.Add(parallel.Frame.GetPixels());
            Check(serial.Frame.GetPixelSpan().SequenceEqual(parallel.Frame.GetPixelSpan()), $"read-ahead pixels {i}");
        }
        Check(surfaces.Count == 2 && !parallel.Next(true) && !parallel.Next() && !serial.Next() &&
            serial.Frame.GetPixelSpan().SequenceEqual(parallel.Frame.GetPixelSpan()), "invalid read-ahead tail or allocation");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var stopped = new Decoder(screen, 0, 1280, 720, 60, cancel.Token);
        Check(stopped.Next(true), "could not start cancellable decoder");
        cancel.Cancel();
        try { stopped.Next(); throw new InvalidOperationException("read-ahead ignored cancellation"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        stopped.Dispose();
    }

    static void VerifyPrimaryCamera(string folder, CancellationToken ct)
    {
        using (var source = new SKBitmap(8, 8))
        using (var destination = new SKBitmap(8, 8))
        using (var canvas = new SKCanvas(destination))
        {
            foreach (var level in new[] { 0, 16, 64, 128, 192, 240, 255 })
            {
                source.Erase(new SKColor((byte)level, (byte)level, (byte)level));
                foreach (var intensity in new[] { 0d, .01, .2, .7, 1d })
                {
                    using var filter = CameraProfile.Brighten(intensity);
                    using var paint = new SKPaint { ColorFilter = filter };
                    canvas.DrawBitmap(source, 0, 0, paint);
                    var sample = destination.GetPixel(3, 3);
                    double expected = level + (255 - level) * intensity * 46 / 255;
                    Check(Math.Abs(sample.Red - expected) <= 1 && sample.Red == sample.Green && sample.Green == sample.Blue,
                        $"camera exposure {level} at {intensity} was {sample}");
                }
            }
        }
        var dir = Directory.CreateDirectory(Path.Combine(folder, "camera-primary")).FullName;
        var path = Path.Combine(dir, "screen.mp4");
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i",
            "color=c=0xc0201d:size=320x180:rate=30:duration=1,drawbox=x=160:y=0:w=160:h=180:c=0x1933b2:t=fill",
            "-c:v", "libx264", "-crf", "16", path], ct);
        var original = File.ReadAllBytes(path);
        new CameraProfile(720, true, .45, .7).Save(dir, true);
        var p = Project.Open(Project.Create(dir, recorded: true).ProjectFile);
        Check(p.Clips[0] is { PrimaryCamera: true, Scene: { CameraMirror: true, CameraBeauty: .45, CameraLight: .7, Padding: 0 } },
            "primary camera appearance did not survive recovery");
        using var shown = Media.RenderStillBitmap(p, .2, 180, ct);
        var a = shown.GetPixel(50, 90); var b = shown.GetPixel(250, 90);
        Check(a.Blue > a.Red + 70 && b.Red > b.Blue + 70 && b.Green > 50, $"camera appearance, mirror and brightness {a} / {b}");
        var output = Path.Combine(dir, "edited.mp4");
        Media.Export(p, output, 180, 30, false, ct, _ => { });
        using var check = new Decoder(output, 0, 320, 180, 30, ct);
        Check(check.Next() && Math.Abs(check.Frame.GetPixel(50, 90).Blue - a.Blue) < 7 &&
            Math.Abs(check.Frame.GetPixel(250, 90).Red - b.Red) < 7, "primary camera export disagrees with preview");
        var scene = p.Clips[0].Scene;
        scene.CameraMirror = false; scene.CameraLight = scene.CameraBeauty = 0;
        using var reset = Media.RenderStillBitmap(p, .2, 180, ct);
        Check(reset.GetPixel(50, 90).Red > 170 && reset.GetPixel(50, 90).Green < 42 &&
            reset.GetPixel(250, 90).Blue > 145 && File.ReadAllBytes(path).SequenceEqual(original), "reset changed original camera video");
        VerifyVideoInset(folder, dir, ct);
    }

    static void VerifyCameraTransitions(string folder, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(Path.Combine(folder, "camera-transitions")).FullName;
        var camera = Path.Combine(dir, "camera.mp4");
        // White turns gray while hidden. Resuming a stale decoder would bring back white.
        Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i",
            "nullsrc=size=64x64:rate=30:duration=2,geq=lum='if(lt(N,30),235,126)':cb=128:cr=128",
            "-c:v", "libx264", "-crf", "0", camera], ct);
        File.Copy(camera, Path.Combine(dir, "screen.mp4"));
        var p = Project.Create(dir);
        var scene = new Scene { ScreenHidden = true, Background = "#000000", CameraFullscreen = true, CameraIntro = false };
        var clip = new Clip(0, 2, 1, scene);
        p.Clips = [clip];
        p.Effects =
        [
            new() { Kind = EffectKind.Camera, Start = .2, End = 1.4,
                Scene = scene with { CameraHidden = true, CameraEnterDuration = .4, CameraExitDuration = .2 } },
            new() { Kind = EffectKind.Camera, Start = 1.6, End = 1.8, Scene = scene with { CameraHidden = true } },
            new() { Kind = EffectKind.Camera, Start = 1.9, End = 2, Scene = scene with { CameraOpacity = 0 } }
        ];
        p.Save();

        static int Level(SKBitmap frame) => frame.GetPixel(32, 32).Red;
        var playback = new List<int>();
        using (var composer = new Composer(p))
            Media.Frames(p, clip, 0, 60, 64, 64, 30, composer, ct, (frame, _) => playback.Add(Level(frame)));
        Check(playback.Count == 60, "camera playback frame count");
        for (int i = 7; i <= 18; i++) Check(playback[i] < playback[i - 1], $"camera fade out at frame {i}");
        for (int i = 37; i <= 42; i++) Check(playback[i] > playback[i - 1], $"camera fade in at frame {i}");
        // Check absolute levels too: preview and export share the same streaming sampler.
        foreach (var (i, expected) in new[] { (5, 255), (6, 255), (12, 127), (18, 0), (30, 0), (36, 0),
            (39, 64), (42, 128), (47, 128), (48, 0), (53, 0), (54, 128), (57, 0) })
        {
            using var still = Media.RenderStillBitmap(p, i / 30d, 64, ct);
            Check(Math.Abs(Level(still) - expected) <= 3 && Math.Abs(playback[i] - Level(still)) <= 1,
                $"camera frame {i}: expected {expected}, still {Level(still)}, playback {playback[i]}");
        }
        var file = Path.Combine(dir, "fades.mp4");
        Media.Export(p, file, 64, 30, false, ct, _ => { });
        using var movie = new Decoder(file, 0, 64, 64, 30, ct);
        for (int i = 0; i < playback.Count; i++)
            Check(movie.Next() && Math.Abs(Level(movie.Frame) - playback[i]) <= 5, $"camera export mismatch at frame {i}");

        p.Effects.Clear();
        scene.CameraHidden = true;
        using var hidden = Media.RenderStillBitmap(p, .4, 64, ct);
        Check(Level(hidden) == 0, "fully hidden clip leaked a cached camera frame");
    }

    // This suite is also runnable against the Windows assembly using a Linux
    // .NET host with native Skia and FFmpeg. It does not initialize WPF or WGC.
    internal static int Workflow(string example, string folder, string? cameraReference = null)
    {
        if (!Directory.Exists(example) || Directory.Exists(folder)) return 2;
        Directory.CreateDirectory(folder);
        var log = new List<string>();
        var ct = CancellationToken.None;
        void Pass(string message)
        {
            log.Add("PASS " + message);
            File.WriteAllLines(Path.Combine(folder, "workflow.txt"), log);
        }
        try
        {
            VerifyPixelPipe();
            Pass(CheckDocks());
            string video = Path.Combine(folder, "素材 test.mp4");
            Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i", "testsrc2=size=180x320:rate=30:duration=1.5", "-f", "lavfi",
                "-i", "sine=frequency=440:sample_rate=48000:duration=1.5", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", video], ct);
            CheckDogTracks(folder, video, example, ct);
            Pass("DogSC per-segment gain and mute, linked and detached sound, clip and source crops, frame overrides, recording overlays and asset bin");
            Pass("DogSC original video inset and mask, recording frame and sticker main style through promotion and demotion");
            CheckCutAppearance(folder, video);
            Pass("240 ms card geometry and 360 ms camera handoff, short cuts, incoming crop, continuous silhouette, manual pause and 25 matching poses");
            Pass("native I420 and NV12 planes, BT.709 range, SIMD tail, checked stride and capacity");
            Pass(VerifyContinuousCorners());
            VerifyReadAhead(Path.Combine(example, "screen.mp4"), ct);
            Pass("two alternating read-ahead buffers, 82 exact frames, two 4-frame cuts, mode changes, EOF and cancellation");
            Pass(VerifyStationaryScreen(folder, ct));
            VerifyJitteredRecording(folder, ct);
            VerifyFrameAudit(folder, ct);
            Pass("decoded frame audit on jittered MP4, CFR duplicates, VFR holds, single frames, corrupt clocks, privacy and cancellation");
            Pass("overlay catch-up retained all 60 requested frames through 120 skipped ticks in one decoder, plus reverse and fractional seeks");
            Pass("40 warm frame steps match cold decodes byte for byte, including backward, off-grid, keyframe and end of track, with a separate 2x cut check");
            Pass("60 FPS jitter, all 180 preview frames, six reverse seeks and all 150 ranged MP4 frames in order");
            Pass("6.567 ms final picture preserved in preview, direct seek, fixed and variable MP4 without extending OUT");
            VerifyVariable(folder, ct);
            Pass("VFR H.264 and HEVC, one-frame flash, duplicate cut, 12 seconds in one picture, captions, privacy boundaries, single pixel, mismatched track rejection and cancellation");
            Check(new VideoOutput(999, 13, false, 42).Valid() == new VideoOutput(), "invalid export defaults");
            var largeCanvas = new Project { Width = 7680, Height = 4320 };
            Check(ExportProfile.Default.Dimensions(largeCanvas, 0) == (4096, 2304) &&
                new ExportProfile(true, 1).Dimensions(largeCanvas, 0) == (7680, 4320) &&
                largeCanvas.Size(0) == (7680, 4320), "H.264 output adaptation changed requested size");
            largeCanvas.Ratio = "9:16"; largeCanvas.Height = 7680;
            Check(ExportProfile.Default.Dimensions(largeCanvas, 0) == (2304, 4096), "vertical H.264 output adaptation");
            var cropped = new Project { Width = 1920, Height = 1080, Clips = [new(0, 1, 1,
                new() { CropLeft = .25, CropRight = .25, CropTop = .1, CropBottom = .1 })] };
            Check(cropped.Size(0) == (960, 864), "native crop bounds");
            cropped.Ratio = "16:9";
            Check(cropped.Size(0) == (960, 540), "requested aspect enlarged the source");
            cropped.Clips.Add(new(1, 2, 1, new()));
            Check(cropped.Size(0) == (1920, 1080), "clip crop changed a multi-layout canvas");
            var options = new AssistantOptions(Model: "user-model.2", Effort: "high");
            string[] codex = options.Arguments("codex", "plan.txt"), claude = options.Arguments("claude", "plan.txt");
            Check(codex.Contains("read-only") && codex.Contains("user-model.2") && codex[^1] == "-" &&
                codex.Contains("model_reasoning_effort=\"high\"") && claude.Contains("--effort") && claude.Contains("high") &&
                claude.Contains("--tools") && claude.Contains("") &&
                !(options with { Model = "--alias", Effort = "full" }).Arguments("claude", "").Contains("--model") &&
                !options.Arguments("agy", "").Contains("--model"), "invalid assistant CLI arguments");
            Pass("output defaults and landscape/portrait 4096 limit, offline assistant model and effort options");
            VerifyPromptScript();
            Pass("script layout, caret, off-script speech, retakes, duplicate cues, Mandarin and English alignment");
            SKBitmap view;
            using (var producer = new SKBitmap(230, 114))
            {
                producer.Erase(SKColors.Lime);
                producer.SetImmutable();
                view = producer.SharePixels();
                Check(view.GetPixels() == producer.GetPixels(), "cached frame pixels were copied");
            }
            using (view) Check(view.GetPixel(111, 33) == SKColors.Lime, "frame was released before the draw");
            Pass("shared immutable frame survives cache eviction without copying pixels");

            Pass(CheckPeaks(folder, ct));
            Pass("waveform contour on light and dark stages, display gain, compact bounds, viewport seams and audio fades");
            Pass(VerifyRetouch(cameraReference));
            VerifyPrimaryCamera(folder, ct);
            Pass("camera-only mirror, smoothing, brightness, DogSC mask and camera order, continuous video inset, reset, export and untouched source");
            VerifyColor(folder, ct);
            Pass("color controls, alpha, unmodified bypass, independent image and screen grades and all frames around timed effect boundaries");
            VerifyRecentProjects(folder, ct);
            Pass("pinned and external projects, damaged and legacy manifests, recovery race protection and history removal");
            VerifyCameraTransitions(folder, ct);
            Pass("camera fade out/in, hidden frames, zero-duration cuts and still/playback/export parity");
            Pass(CheckCameraSampling(folder, ct));
            CheckSolidCards(folder, ct);
            Pass("black and solid cards, original-clock cut proposals, ripple of voice, captions and markers, reopen and full export");
            Pass("single-take placement, 30 empty frames with camera and sound, direct zoom and 90 checked frames at 60 FPS");
            CheckEdgeFrames(folder, ct);
            Pass("60 FPS first and last frame survive cutting, save and reopen, complete export and two-frame export");
            Pass("MCP pages for 50000 captions, bounded replies, IDs and metadata only, manual caption protection and reviewable edits");
            Pass("MCP reviewed PNG and M4A, import selection, scoped words, pauses, waveform permissions, captions and media validation");
            if (Environment.GetEnvironmentVariable("FOXREC_TEST_PUBLIC_MEDIA") == "1")
                Pass("MCP reviewed HTTPS image download of the public FoxRec icon");
            VerifyCameraLetterbox(folder, ct);
            Pass("camera aperture, dark and damaged frames, grey padding, source scope, bypass, undo and 30 exported frames");

            var original = Project.Open(Path.Combine(example, "project.dogscwin"));
            var files = new[] { "screen.mp4", "system.wav", "pointer.csv" };
            foreach (var f in files) File.Copy(Path.Combine(example, f), Path.Combine(folder, f));
            var p = Project.Create(folder);
            p.Clips = [new(0, 4, 1, new Scene { AutoZoom = false })];
            p.Ratio = "16:9"; p.AudioLead = original.AudioLead;
            VerifyFrameCache(p);
            Pass("one reusable shadow for each moving background, including alpha over Aurora and animated grid");
            Pass("72 cached versus direct pixel renders plus 72 translucent, independent frame radii, title, shadow, bezel, wallpaper reload, color and animation");
            Pass("72 opaque projected renders, perspective, corners and rotated crop match uncached pixels");
            VerifyScreenMotion(p);
            Pass("independent zoom and 3D, projection, parallax, transitions, indexed hit tests and freeze");
            VerifyLinkedTiming(p);
            Pass("linked camera and screen layouts, independent split IDs, 170 frames of camera, screen and zoom continuity");
            Pass(CheckVersions(p, folder));
            Pass(VerifyOriginal(p, Guid.Empty, Path.Combine(folder, "原画含音轨.mp4"), true, ct));
            CheckTransfers(p, folder, video, ct);
            Pass("separate system and microphone WAVs with bit-exact mix, sync points, independent trim, split, reattach and archive");
            Pass("main and overlay round trips, detached and linked audio, editable HTML, keyframes, speech sync and project merging");
            CheckChapterExport(p, folder, ct);
            Pass("frame-aligned MP4 chapters, M4A CLI, clipped bilingual SRT, Unicode, duplicate names and atomic cancellation");
            Pass(CheckVoiceProcessing(p, folder, ct));
            CheckZoom(p, folder);
            Pass("six zoom curves, custom tangent fallback, asymmetric exit, editable click groups, stop button, speed and cut continuity");
            CheckPointerMotion(folder);
            Pass("cursor click anchoring, 240 Hz spring, direction, idle jump, four motion styles and 17 cursor glyphs");
            CheckMotionData(p, folder, ct);
            Pass("DogSC motion sound envelopes, mono and stereo sample banks, timestamps, camera slot framing and adjacent cuts");
            CheckPresets(p);
            Pass("portable scene with embedded video and sticker, selected clips, preserved mix and sync, cancellation and rollback");
            CheckOpening(p);
            Pass("opening participants, 27 element/style/easing combinations, minimum duration and identical pixels after splitting");
            CheckSchedule(p);
            Pass("indexed cuts and overlap precedence match reference over 1024 clips, 800 effects and three sources");
            CheckLayerMotion(p);
            Pass("source-locked privacy mask through crop, tilt and zoom, keyframes, transitions and continuous suppression");
            VerifyDelivery(p, folder, ct);
            Pass("VFR and fixed-rate video match every PCM sample of the audio-only range");
            Pass("selected MP4 across a speed change, GIF, PNG, encoder choice, safe overwrite and six mid/last-frame cancellations");
            VerifyMicSync(p, folder, ct);
            Pass("microphone sync anchors, offset interpolation, range mix and exact sample count");
            CheckCaptionTools(p);
            Pass("WebVTT, split-language export, number-safe cleanup, fonts, caption entrance, cached raster and 50k cue seek");
            var samples = Subtitles.Parse("\uFEFF1\r\n00:00:00,100 --> 00:00:01,050\r\n开始录制\r\nStart recording\r\n\r\n2\n00:00:02.000 --> 00:00:04.5\n继续编辑\n", 4);
            var roundTrip = Subtitles.Parse(Subtitles.Format(samples), 4);
            Check(samples.Count == 2 && roundTrip.Count == 2 && roundTrip[0].Text == "开始录制\nStart recording" && roundTrip[1].End == 4, "bilingual SRT");
            Check(Subtitles.Timestamp(25 * 3600 + 65.786) == "25:01:05,786", "long timestamp");
            try { Subtitles.Parse("00:00:10,001 --> 00:00:09,000\nbad", 16); throw new Exception("accepted invalid SRT"); } catch (InvalidDataException) { }
            p.Captions = samples;
            p.Captions[0] = p.Captions[0] with { Edited = true };
            Check(Subtitles.Merge(p.Captions, [new(.1, 1, "auto")]).Single().Text == samples[0].Text, "preserve manual edits");
            var after = p.Snapshot();
            after.Split(1.5); after.ReconcileTiming(p);
            Check(after.Captions.Count == 2, "split fragmented cue");
            after.Clips[1] = after.Clips[1] with { Speed = 2 };
            after.ReconcileTiming(p);
            Check(Math.Abs(after.Captions[1].Start - 1.75) < .0001 && Math.Abs(after.Captions[1].End - 2.75) < .0001, "retimed cue");
            var independent = p.Snapshot();
            independent.Split(1.5); independent.ReconcileTiming(p); independent.CompleteEdit();
            var prior = independent.Snapshot();
            independent.Clips[0] = independent.Clips[0] with { End = 2.4 };
            independent.ReconcileTiming(prior);
            Check(independent.Captions.Count == 2 && Math.Abs(independent.Captions[1].Start - 2.9) < .0001, "extended split stole a cue from next clip");
            independent.Effects.Add(new EffectSpan { Kind = EffectKind.Canvas, Start = 2.5, End = 3 });
            independent.Clips[1] = independent.Clips[1] with { Speed = 2 };
            Check(independent.SnapTimes().Any(t => Math.Abs(t - 3.15) < .00001), "source effect snap did not account for speed");
            var rippled = p.Snapshot();
            rippled.Layers.Add(new Layer { Start = .5, End = 3.8, Text = "Lower third" });
            var before = rippled.Snapshot();
            Check(rippled.RemoveRange(1, 2), "ripple range");
            rippled.ReconcileTiming(before);
            Check(rippled.Length == 3 && rippled.Captions[1].Start == 1 && rippled.Layers.Count == 2 && rippled.Layers[1].Offset == 1.5, "ripple alignment");
            Check(!rippled.RemoveRange(0, 3), "refuse empty primary");
            var hold = p.Snapshot();
            int freeze = hold.Freeze(1.5, .5); hold.ReconcileTiming(p);
            Check(freeze == 1 && hold.Clips.Count == 3 && hold.Length == 4.5 && hold.Clips[2].Start == 1.5 &&
                  hold.Clips[1].Sample(.2) == 1.5 && hold.Captions[1].Start == 2.5, "hold retained footage");
            using (var frame1 = Media.RenderStillBitmap(hold, 1.55, 240, ct))
            using (var frame2 = Media.RenderStillBitmap(hold, 1.95, 240, ct))
                Check(frame1.Bytes.SequenceEqual(frame2.Bytes), "freeze was not static");
            Pass("SRT, manual corrections, split, ripple, speed and silent freeze mapping");

            var edit = EditPlan.Parse("""
                {"summary":"review","operations":[{"kind":"correct","cue":1,"text":"replace"},
                {"kind":"translate","cue":2,"text":"Edit"},{"kind":"title","text":"Hello","start":0.1,"end":1.0},
                {"kind":"zoom","start":0.1,"end":1.7,"amount":1.8,"x":0.25,"y":0.75},
                {"kind":"cut","start":1.2,"end":1.5}]}
                """, p);
            var changed = p.Snapshot(); edit.Apply(changed);
            Check(changed.Captions[0].Text == p.Captions[0].Text && changed.Captions[1].Text.EndsWith("\nEdit") &&
                Math.Abs(changed.Length - 3.7) < .0001 && changed.Layers.Count == 1 && changed.Effects.Count == 1, "edit plan");
            changed.Restore(p.Snapshot());
            Check(changed.Length == 4 && changed.Layers.Count == 0 && changed.Captions.Count == 2, "restore project state");
            var helper = p.Snapshot();
            helper.Markers = []; helper.MarkerLabels = [];
            var local = LocalPlans.Build(helper, "标题 入门\nmarker Chapter 1\n3d 1.6\n马赛克", .1, (.2, 1.6));
            local.Apply(helper);
            Check(helper.Layers.Any(l => l.Kind == "title" && l.Text == "入门" && l.Start == .2 && l.End == 1.6) &&
                helper.Layers.Any(l => l.Kind == "pixelate" && !l.Animated) && helper.Effects.Any(e => e.Scene.MotionMode == "screen3D" && e.Scene.PushIn) &&
                helper.VisibleMarkers().Single() is { Name: "Chapter 1", Time: .2 }, "local commands with selected range");
            helper.Captions = [new(.08, .35, "嗯"), new(.55, .81, "uh") { Edited = true }, new(1, 1.45, "开始了！"),
                new(1.65, 2.2, "开始了。"), new(2.4, 3, "嗯嗯"), new(3.3, 3.6, "准备")];
            var repeated = LocalPlans.Repetitions(helper, true);
            Check(repeated.Operations.Count == 2 && repeated.Operations[0].Start == 1 && repeated.Operations[1].Start == 2.4, "duplicate review protected edits");
            repeated.Apply(helper);
            Check(helper.Captions.Any(c => c.Edited && c.Text == "uh") && helper.Captions.Any(c => c.Text == "开始了。") &&
                helper.MarkerTimes().Any() && Math.Abs(helper.Length - 2.95) < .0001, "local repeat ripple");
            try { LocalPlans.Build(p, "zoom NaN", 0, null); throw new Exception("invalid local zoom"); } catch (InvalidDataException) { }
            Pass("range-aware offline editing, 3D push, named chapters, full-strength mosaic, duplicate and filler review");
            try { EditPlan.Parse("""{"operations":[{"kind":"run"}]}""", p); throw new Exception("unknown operation"); } catch (InvalidDataException) { }
            try { EditPlan.Parse("""{"operations":[{"kind":"cut","start":0,"end":4}]}""", p); throw new Exception("cut everything"); } catch (InvalidDataException) { }
            var cuts = Speech.Pauses([new(.1, .7, "hello", ""), new(2.1, 3.75, "world", "")], 4, .9);
            Check(cuts.Count == 1 && cuts[0].Start > .7 && cuts[0].End < 2.1, "speech margins");
            Pass("assistant edit validation, protected manual changes, pause margins and undo state");

            const string words = "大家好我们先来介绍录屏工具接着一起剪辑视频并导出成片";
            var pieces = words.Select(_ => "▁x").ToArray();
            var wordTimes = Enumerable.Range(0, words.Length).Select(i => i * .15f + (i >= 12 ? .34f : 0)).ToArray();
            var timestamps = Subtitles.MandarinTimes(words, pieces, wordTimes);
            var timed = Speech.Cues([new(.4, 5.4, words, "", timestamps)], 6);
            Check(timed.Count == 2 && timed[0].Text + timed[1].Text == words &&
                Math.Abs(timed[1].Start - (.4 + wordTimes[12])) < .00001 && timed[0].End == timed[1].Start,
                "split did not follow spoken timestamps");
            var bilingual = Speech.Cues([new(.4, 5.4, words, "Keep the translation together.", timestamps)], 6);
            Check(bilingual.Count == 1 && Subtitles.NeedsReview(bilingual[0]) &&
                Subtitles.MandarinTimes(words, pieces, null) == null, "unreliable caption segmentation");
            var originalCue = new Caption(0, 3, "点击开始，完成录制。\nClick to record, then stop.");
            var (part1, part2) = Subtitles.Divide(originalCue, 1.5);
            Check(part1.Text == "点击开始，\nClick to record," && Subtitles.Join(part1, part2).Text == originalCue.Text, "bilingual clause boundaries");
            Pass("timed Mandarin segmentation, long bilingual cue review and reversible clause edits");

            CheckSoundScore(p, folder, ct);
            Pass("17 stereo presets, overlapping events, 440/880 Hz hard pan, silence, limiter, reproducibility and preview cleanup");
            var narration = p.Snapshot();
            narration.Clips[0].Scene.SystemMuted = true;
            using (var media = new Imports(narration, ct))
            {
                foreach (var (key, _) in AudioCreation.Styles)
                {
                    var sound = media.CreateAudio(new(key, .35));
                    var bytes = File.ReadAllBytes(narration.Asset(sound.File)!);
                    Check(bytes.Length == 44 + 4 * .35 * AudioCreation.SampleRate && bytes.Skip(44).Any(b => b != 0), "empty sound " + key);
                }
                var soundPlan = EditPlan.Parse("""
                    {"summary":"Audio test","operations":[
                      {"kind":"sound","start":0,"end":0.3,"text":"pop","amount":1.2},
                      {"kind":"narrate","start":0.32,"text":"开始录制，欢迎使用录屏软件。"},
                      {"kind":"level"},{"kind":"duck"}]}
                    """, narration);
                soundPlan.Apply(narration, media);
                Check(narration.Layers.Count == 2 && narration.Layers[1].AudioRole == "voice" && narration.Layers[0].AudioRole == "effect", "generated layers");
                narration.Layers[0].FadeIn = .03; narration.Layers[0].FadeOut = .1;
                AudioMix.Render(narration, Path.Combine(folder, "narration.m4a"), folder, narration.Length, ct);
                using var transcriptTask = Job("audio_analyze_edits", new { revision = "v1", language = "zh", includeWaveform = true, includeWords = true }, narration);
                transcriptTask.Start();
                transcriptTask.Execute(narration, media, [], null, ct).GetAwaiter().GetResult();
                transcriptTask.Complete("v1");
                var detected = transcriptTask.Transcript!.Evidence.Speech;
                Check(Result(transcriptTask, "waveform").GetProperty("items").EnumerateArray().Any(bin => bin.GetProperty("peakDbFS").GetDouble() > -60) &&
                    Result(transcriptTask, "words").GetProperty("total").GetInt32() > 0, "MCP voice analysis");
                Pass("MCP measured speech waveform and timed tokens from an offline Mandarin voice");
                string transcript = string.Concat(detected.Select(s => s.Text));
                Check(transcript.Contains("录制") || transcript.Contains("软件"), "could not re-transcribe narration " + transcript);
                File.WriteAllText(Path.Combine(folder, "transcript.txt"), transcript);
                Pass("generated effects, audio fades, offline Mandarin narration, speech mix and local ASR");
                VerifyLivePrompt(folder, ct);
                Pass("on-device voice following from a growing simulated microphone track without replaying old audio");
            }
            var lesson = p.Snapshot();
            var localPlan = EditPlan.SpeechEdit(lesson, [new(.15, 1.12, "auto", ""), new(2.63, 3.8, "完成录制", "Recording complete")], .9, true);
            Check(localPlan.Operations.Count == 2, "automatic editing changed manual cues");
            localPlan.Apply(lesson);
            Check(lesson.Captions.Count == 2 && lesson.Captions[0].Edited && lesson.Captions[1].Text.EndsWith("Recording complete") &&
                Math.Abs(lesson.Length - 2.82) < .001 && Math.Abs(lesson.Captions[1].Start - 1.45) < .001, "combined edit timing");
            var partial = p.Snapshot();
            new EditPlan("selective", [new("caption", 2.2, 3, "第二条")])
                { RefreshCaptions = true, PartialCaptions = true }.Apply(partial);
            Check(partial.Captions.Count == 2 && partial.Captions[1].Text == "第二条", "selective caption edit");
            partial.Captions[0] = partial.Captions[0] with { Edited = false };
            new EditPlan("selective", [new("caption", .1, .65, "第一条")])
                { RefreshCaptions = true, PartialCaptions = true }.Apply(partial);
            Check(partial.Captions.Count == 2 && partial.Captions[0].Text == "第一条" &&
                partial.Captions[1].Text == "第二条", "deselected existing caption lost");
            Pass("combined pause removal, selective bilingual cues and manual correction protection");

            var span = new EffectSpan { Kind = EffectKind.Motion, Start = .3, End = 3.3,
                Scene = new Scene { AutoZoom = false, PushIn = true, Zoom = 2, Tilt = 16, FocusX = .73 } };
            p.Effects.Add(span);
            using (var composer = new Composer(p))
            {
                var early = composer.InspectCamera(.4); var middle = composer.InspectCamera(1.8); var late = composer.InspectCamera(3.2);
                Check(early.Span > .97 && middle.Span is > .69 and < .73 && late.Span < .52 && late.Tilt > 15, "slow push curve");
            }
            var pasted = p.Snapshot();
            int copy = pasted.PasteClip(2.6, pasted.Clips[0], pasted.Effects);
            pasted.Effects[^1].Scene.Zoom = 3;
            Check(pasted.Clips.Count == 3 && pasted.SceneAt(pasted.Clips[copy], .6).Zoom == 3 && pasted.SceneAt(pasted.Clips[0], .6).Zoom == 2, "duplicate independent effects");
            var append = p.Snapshot();
            using (var batch = new Imports(append, ct)) { batch.AppendProject(original.ProjectFile); batch.Commit(); }
            using (var secondImport = new Imports(append, ct))
            {
                var matched = secondImport.AppendProject(original.ProjectFile);
                Check(matched == append.Sources.Single().Id && append.Clips.Count == 3, "duplicate recording project");
            }
            Check(append.Sources.Count == 1 && append.Clips.Count == 3 && append.Source(append.Clips[1])!.AudioLead == original.AudioLead &&
                append.SceneAt(append.Clips[1], .65).Zoom == original.SceneAt(original.Clips[0], .65).Zoom, "source isolation");
            Check(append.SceneAt(append.Clips[2], 5.75).Background == "#493A75" && append.Track(append.Clips[1], "system.wav") != append.Track(append.Clips[0], "system.wav"), "secondary tracks and effects");
            using (var b = Media.RenderStillBitmap(append, 8.5, 270, ct)) Check(b.Width == 480 && b.Height == 270, "appended take preview");
            Pass("DogSC slow push, independently pasted clips, multiple recordings, separate effect groups and tracks");

            // Known grayscale levels at 0, 0.1, 0.8, 1.5 and 1.9 seconds.
            // Backward seeks must not jump to the next timestamp. At 100x the
            // first output sample must still use the frame containing the cut.
            string vfr = Path.Combine(folder, "不等帧率 test.mp4");
            Tools.Run(["-v", "error", "-nostdin", "-f", "lavfi", "-i",
                "nullsrc=size=64x64:rate=10:duration=2,geq=lum=32+10*N:cb=128:cr=128",
                "-vf", "select='eq(n,0)+eq(n,1)+eq(n,8)+eq(n,15)+eq(n,19)'", "-fps_mode", "vfr",
                "-c:v", "libx264", "-crf", "0", "-g", "10", vfr], ct);
            foreach (var (at, rate, expected) in new[] { (.81, 30d, 112), (.71, 30d, 30), (.13, .3, 30), (1.99999, 30d, 240) })
            {
                using var decode = new Decoder(vfr, at, 64, 64, rate, ct);
                Check(decode.Next() && Math.Abs(decode.Frame.GetPixel(2, 2).Red - expected) <= 4, $"VFR seek at {at} ({rate} fps)");
            }
            using (var decode = new Decoder(vfr, .71, 64, 64, 2, ct))
                foreach (var expected in new[] { 30, 112, 193 })
                    Check(decode.Next() && Math.Abs(decode.Frame.GetPixel(2, 2).Red - expected) <= 4, "VFR stream sampling");
            Pass("variable-frame-rate reverse seeks, 100x motion sampling and final frame");

            var cutsTest = p.Snapshot();
            cutsTest.Clips = Enumerable.Range(0, 100).Select(i => new Clip(i * .02, (i + 1) * .02, 1, new())).ToList();
            foreach (double offset in new[] { 0d, .113 })
            {
                int total = (int)Math.Ceiling((2 - offset) * 30);
                using var contiguous = new Media.FrameSequence();
                using var uncut = new Decoder(vfr, offset, 64, 64, 30, ct);
                Decoder? firstRead = null;
                int frames = 0;
                foreach (var range in Media.Ranges(cutsTest, offset, total, 30))
                {
                    var reader = contiguous.Get(vfr, range.Source, 64, 64, 30, range.Count, ct);
                    firstRead ??= reader;
                    Check(firstRead == reader && range.FrameIndex == frames && range.Count == 1, "contiguous source was reopened");
                    Check(uncut.Next() && reader.Next() && uncut.Frame.Bytes.SequenceEqual(reader.Frame.Bytes), "cut changed footage");
                    frames++;
                }
                Check(frames == total, "clip boundary rounding changed duration");
                Check(contiguous.Get(vfr, .15, 64, 64, 30, 1, ct) != firstRead, "discontinuity reused a stale decoder");
            }
            Pass("100 subframe cuts, nonzero start and uninterrupted primary decoder matched uncut pixels");

            var dog = Directory.CreateDirectory(Path.Combine(folder, "演示.dogscproject"));
            string originalAsset = Path.Combine(dog.FullName, "take.mp4");
            File.Copy(video, originalAsset);
            File.WriteAllText(Path.Combine(dog.FullName, "points.jsonl"), """
                {"time":0.1,"location":{"x":0.4,"y":0.85},"kind":"move"}
                {"time":0.3,"location":{"x":0.4,"y":0.85},"kind":"leftClick","cursorAssetID":"system.pointing-hand"}
                """);
            const string manifest = """
                {"version":28,"title":"DogSC 多段工程","cameraContentCrop":{"x":0,"y":0.1,"width":1,"height":0.8},
                "exportSettings":{"frameRate":30,"resolution":"1440p","videoCodec":"hevc","quality":"maximum"},
                "media":{"screen":{"relativePath":"take.mp4"},
                "camera":{"relativePath":"take.mp4","sourceStartTime":0.1,"startOffset":0.15,
                    "syncAnchors":[{"sourceTime":0.5,"offset":0.05},{"sourceTime":1.2,"offset":0.02}]},
                "microphone":{"relativePath":"take.mp4","startOffset":0.08,"syncAnchors":[{"sourceTime":0.7,"offset":0.02}]},"pointerEvents":{"relativePath":"points.jsonl"}},
                "canvas":{"aspectRatio":"9:16","screenFrame":"browserDark","screenFrameBrowserAddress":"example","padding":54,
                    "screenFrameTitle":"window","insetOpacity":0.42,"screenFrameToolbarScale":1.27,
                    "screenFrameContentCornerRadius":24,"screenFrameOuterCornerRadius":59},
                "openingSequence":{"isEnabled":true,"preset":"侧滑","duration":2.4,"stagger":0.34,"motionCurve":"gentle",
                    "includedElements":["摄像头","屏幕"],"elementOrder":["摄像头","屏幕","贴图"]},
                "motion":{"defaultZoomEasing":"五次平滑","screenSpringMass":4.2,"screenSpringDamping":51},
                "cursorStyle":{"size":1.1,"clickEffectStyle":"glow"},"recordingMarkers":[{"sourceTime":0.25}],
                "timeline":{"sourceSequence":{"kind":"edited","segments":[{"sourceStart":0,"sourceDuration":0.6,"playbackRate":1},
                {"sourceStart":0.8,"sourceDuration":0.6,"playbackRate":2}]},"subtitleCues":[{"timing":{"startTime":0.1,"duration":0.4},"text":"演示","secondaryText":"Demo"}],
                "subtitleStyle":{"fontScale":0.035,"bottomMargin":0.07,"backgroundOpacity":0.9,"showsSecondary":false,
                  "textColor":"#FFCC11","font":"mono","fontFamily":"Consolas","bold":true,"entrance":"rise"},
                "cameraMotionClips":[{"groupID":"2fb32c23-7ac4-4841-9a7f-eba3a9f8d6d0","timing":{"startTime":0.1,"duration":0.45,"leadInDuration":0.2,"returnDuration":0.1},
                  "target":{"layout":{"kind":"fullscreen"},"size":0.7,"position":{"x":0.3,"y":0.4},"opacity":0.8}}],
                "screenMotionClips":[{"groupID":"2fb32c23-7ac4-4841-9a7f-eba3a9f8d6d0","timing":{"startTime":0.1,"duration":0.35,"leadInDuration":0.1,"returnDuration":0.05},
                  "target":{"position":{"x":0.65,"y":0.32},"scale":0.8,"rotationX":-14,"rotationY":8,"rotationZ":7.5,"perspective":1.2},
                  "origin":"automatic","dynamicTilt":true}],
                "zoomClips":[{"startTime":0.1,"endTime":0.45,"scale":1.6,"paceMode":"缓缓推进","easing":"自定义曲线",
                  "customCurve":{"x1":0.1,"x2":0.4,"y1":0.6,"y2":0.7}},
                  {"startTime":0.12,"endTime":0.48,"scale":2,"origin":"automatic","target":"overlayVideo","focus":{"x":0.4,"y":0.35}}]}}
                """;
            var manifestPath = Path.Combine(dog.FullName, "project.json");
            File.WriteAllText(manifestPath, manifest);
            var converted = DogPackage.Import(manifestPath, Path.Combine(folder, "converted"), ct);
            var importedExport = new VideoOutput(1440, 30, true, 2);
            Check(converted.Effects.Single(e => e.IsScreenMotion).Scene is
                { Zoom: .8, TiltY: -14, Tilt: 8, Roll: 7.5, Perspective: 1.2, DynamicTilt: true, FollowCursor: true },
                "DogSC screen motion state");
            Check(converted.Partner(converted.Effects.Single(e => e.IsScreenMotion))?.Kind == EffectKind.Camera,
                "DogSC linked layout did not survive import");
            Check(converted.Effects.Single(e => e.IsVideoZoom).Scene is { Zoom: 2, FollowCursor: false, FocusY: .35 } &&
                converted.Effects[0].End > .44 && converted.SceneAt(converted.Clips[0], .15).Zoom == 1.6,
                "DogSC independent overlay zoom changed the screen track");
            Check(converted.VideoExport == importedExport && converted.Snapshot().VideoExport == importedExport &&
                Project.Open(converted.ProjectFile).VideoExport == importedExport, "DogSC export settings did not round-trip");
            Check(converted.Clips.Count == 2 && Math.Abs(converted.Length - .9) < 1e-6 &&
                converted.CameraContentCrop == new CameraCrop(0, .1, 1, .8) &&
                converted.Captions.Single().Text == "演示\nDemo" && converted.Effects[0].Scene.PushIn &&
                converted.Ratio == "9:16" && converted.Clips[0].Scene.MockupStyle == "browserDark" &&
                converted.Clips[0].Scene is { FrameTitle: "window", BrowserAddress: "example", BorderOpacity: .42,
                    FrameDetail: { Toolbar: 1.27, ContentRadius: 24, OuterRadius: 59 } } &&
                converted.MarkerTimes().Single() == .25 && new PointerTrack(converted.Folder).At(.3).P.Buttons == 1 &&
                File.Exists(Path.Combine(converted.Folder, "mic.wav")) && File.Exists(Path.Combine(converted.Folder, "camera.mp4")) &&
                File.ReadAllText(manifestPath) == manifest, "DogSC conversion");
            Check(converted.Clips[0].Scene.ZoomEasing is { Preset: "quintic", Mass: 4.2, Damping: 51 } &&
                converted.Effects[0].Scene.ZoomEasing is { Preset: "custom", X1: .1, X2: .4, Y1: .6, Y2: .7 }, "imported zoom curve");
            Check(converted.Opening is { Enabled: true, Curve: "gentle", Duration: 2.4, Stagger: .34, Preset: "sideSlide" } &&
                converted.Opening.Order[0] == "camera" && converted.Opening.Included.Length == 2, "imported opening timing");
            Check(converted.CaptionStyle is { ShowTranslation: false, BottomAligned: true, Bold: true, Entrance: "rise",
                Font: "mono", FontFamily: "Consolas", Color: "#FFCC11" }, "DogSC imported caption style");
            Check(Math.Abs(converted.MicCorrection(Guid.Empty, .35).Shift - .01) < .0001, "DogSC microphone sync");
            var shift = converted.CameraCorrection(Guid.Empty, .25);
            Check(Math.Abs(shift.Shift - .025) < .0001 && Math.Abs(shift.Rate - 1.1) < .0001 &&
                Math.Abs(converted.CameraCorrection(Guid.Empty, 1.3).Shift - .02) < .0001, "camera sync anchors");
            var startPose = CameraLayout.At(converted, converted.Clips[0], .1, 270, 480, .75);
            var midPose = CameraLayout.At(converted, converted.Clips[0], .2, 270, 480, .75);
            var endPose = CameraLayout.At(converted, converted.Clips[0], .4, 270, 480, .75);
            Check(startPose.Box.Width < midPose.Box.Width && midPose.Box.Width < endPose.Box.Width &&
                Math.Abs(endPose.Box.Width - 270) < .001 && Math.Abs(endPose.Opacity - .8) < .001, "camera transition");
            using (var portrait = Media.RenderStillBitmap(converted, .3, 270, ct))
                Check(portrait.Width == 270 && portrait.Height == 480, "portrait import preview");
            try { DogPackage.Resolve(dog.FullName, "../screen.mp4"); throw new Exception("escaped package"); } catch (InvalidDataException) { }
            Pass("read-only DogSC v28 package import, mixed media, markers, clicks, camera sync and bilingual captions");

            var insertDog = Directory.CreateDirectory(Path.Combine(folder, "插入动效.dogscproject"));
            File.Copy(video, Path.Combine(insertDog.FullName, "screen.mp4"));
            Tools.Run(["-v", "error", "-nostdin", "-i", video, "-frames:v", "1", Path.Combine(insertDog.FullName, "image.png")], ct);
            File.WriteAllText(Path.Combine(insertDog.FullName, "title.html"), """
                <meta name="dogsc-duration" content="2"><script id="dogsc-params" type="application/json">{"title":"Demo"}</script>
                <script type="application/json" id="dogsc-sound">[{"at":0.02,"type":"air","volume":0.7}]</script>
                <script id="dogsc-camera-slot" type="application/json">{"x":0.1,"y":0.15,"width":0.3,"height":0.4,"aspect":1.777778,"radius":0.5,"aboveGraphics":true}</script>
                <span data-param="title">Demo</span>
                """);
            File.WriteAllText(Path.Combine(insertDog.FullName, "project.json"), """
                {"version":28,"media":{"screen":{"relativePath":"screen.mp4"}},
                "canvas":{"aspectRatio":"16:9","backgroundSource":{"kind":"projectVideo","relativePath":"screen.mp4"}},
                "timeline":{"sourceSequence":{"kind":"edited","segments":[
                    {"sourceStart":0,"sourceDuration":1.2,"media":{"path":"clock.mp4","imagePath":"image.png","usesFrameStyle":true}},
                    {"sourceStart":0,"sourceDuration":1.4,"media":{"path":"clock.mp4","motionPath":"title.html","properties":{"title":{"string":{"_0":"编辑标题"}},"visible":{"boolean":{"_0":true}}},
                    "elementEdits":{"param:title":{"dx":21.5,"dy":-3,"fontWeight":600,"image":"image.png","rotation":5,"fill":"#321ABC","opacity":0.8},"#external":{"image":"/private/not-in-package.png"}}}}]},
                "animationClips":[{"timing":{"startTime":0,"duration":0.6},"sourcePath":"title.html","timeOffset":0.2,
                    "cameraSlot":{"x":0.2,"y":0.2,"width":0.4,"height":0.4,"radius":0.1,"aspect":1.77778,"aboveGraphics":false},
                    "soundtrack":{"path":"screen.mp4","volume":0.46,"fadeIn":0.16,"fadeOut":0.25}}],
                "stickerClips":[{"timing":{"startTime":0,"duration":1},"relativePath":"image.png","width":0.22,"cornerRadius":18,
                    "rotationDegrees":11,"animation":"slideTopLeft","exitAnimation":"pop","animationCurve":"gentle","borderWidth":3,"layerIndex":4}],
                "mosaicClips":[{"timing":{"startTime":0.3,"duration":0.45},"sourceRect":{"x":0.32,"y":0.12,"width":0.3,"height":0.28},
                    "style":"spotlight","spotlightDimming":0.46,"transitionStyle":"smooth"}],
                "audioClips":[{"timing":{"startTime":0,"duration":0.5},"sourcePath":"screen.mp4","kind":"effect","fadeIn":0.1,"fadeOut":0.2}]}}
                """);
            Check(DogPackage.HasMotions(insertDog.FullName), "failed to detect motion scripts");
            var inserts = DogPackage.Import(insertDog.FullName, Path.Combine(folder, "inserts"), ct);
            var motionAsset = inserts.Assets.First(a => a.Kind == "html");
            Check(inserts.Clips.Count == 2 && inserts.Clips.All(c => c.Frozen) && Math.Abs(inserts.Length - 2.6) < .001 &&
                inserts.Clips[0].OverlayOrigin?.Kind == "image" && inserts.Clips[1].OverlayOrigin?.Kind == "html" &&
                inserts.VisualCompanions(inserts.Clips[1], 1.2).Any(l => l.Kind == "html") &&
                inserts.Layers.Count(l => l.Kind == "html") == 2 && inserts.Layers.Any(l => l.AudioRole == "effect" && l.FadeOut == .2) &&
                motionAsset.Fields?["title"] == "编辑标题" && motionAsset.Rendered == null && File.Exists(inserts.Asset(motionAsset.File)),
                "deferred scene inserts");
            Check(motionAsset.HasAudio && motionAsset.CameraSlot is { AboveGraphics: true } &&
                inserts.Layers.Any(l => l.Kind == "html" && l.BehindCamera && Math.Abs(l.Volume - .65) < .001) &&
                inserts.Layers.Any(l => l.Kind == "html" && l.SlotOverride is { AboveGraphics: false } && l.DetachedAudio != null && l.Muted) &&
                inserts.Layers.Any(l => l.AudioRole == "effect" && l.Kind == "audio" && l.Volume == .46 && l.FadeOut == .25), "separate soundtrack import");
            Check(motionAsset.Fields?["visible"] == "1" && motionAsset.ElementEdits?["param:title"] is
                { Dx: 21.5, Dy: -3, Scale: 1, FontWeight: 600, ImageId: Guid picture, Rotation: 5, Fill: "#321ABC", Opacity: .8 } &&
                inserts.AssetById(picture)?.Kind == "image" && motionAsset.ElementEdits["#external"].ImageId == null,
                "motion edits and package image reference");
            Check(inserts.Layers.Any(l => l.Kind == "image" && l.Rotation == 11 && l.CornerPixels == 18 &&
                l.Entrance == "slideTopLeft" && l.Exit == "pop" && l.BorderWidth == 3 && l.AnimationCurve == "gentle") &&
                inserts.Layers.Any(l => l.Kind == "spotlight" && l.SourceAttached && l.Animated && l.SpotlightDimming == .46),
                "DogSC sticker and spotlight import");
            var another = original.Snapshot();
            using (var merge = new Imports(another, ct))
            {
                merge.AppendProject(inserts.ProjectFile);
                var remapped = another.Assets.First(a => a.Kind == "html").ElementEdits!["param:title"];
                Check(remapped.ImageId != motionAsset.ElementEdits!["param:title"].ImageId &&
                    another.AssetById(remapped.ImageId!.Value)?.Kind == "image", "motion image remapping");
                another.Validate();
            }
            Pass("motion properties, local image edits, external image isolation, merging projects without running scripts");
            Check(inserts.VideoBackground(inserts.Clips[0].Scene.BackgroundImage) != null, "background video not linked");
            using (var insertPreview = Media.RenderStillBitmap(inserts, .8, 270, ct))
                Check(insertPreview.Width == 480 && Media.TryFastStill(inserts, .8, 270) != null, "video background preview cache");
            try { Media.ValidateMedia(inserts, false); throw new Exception("deferred motion exported"); } catch (IOException) { }
            Pass("primary image, looping video background, audio fades, deferred HTML, editable parameters and missing-render guard");

            var film = p.Snapshot();
            film.Clips[0] = film.Clips[0] with { End = 1.1 };
            film.Captions.RemoveAt(1);
            film.Layers.Add(new Layer { Kind = "title", Text = "FoxRec · 录屏与剪辑", Start = 0, End = .95, Y = .22, Animated = true, Color = "#FFD698" });
            film.Layers.Add(new Layer { Kind = "blur", X = .25, Start = 0, End = .5, Shape = "rect" });
            film.Layers.Add(new Layer { Kind = "spotlight", X = .4, Start = .5, End = 1, Shape = "circle" });
            using (var batch = new Imports(film, ct))
            {
                var asset = batch.ImportAsset(video);
                Check(batch.ImportAsset(video).Id == asset.Id && film.Assets.Count == 1, "duplicate video");
                Check(asset.HasAudio && asset.Height == 320 && asset.Width == 180, "video import");
                var overlay = new Layer { Start = .1, End = .95, AssetId = asset.Id, Kind = "video", X = .79, Y = .5, Shape = "circle", Size = .22 };
                film.Layers.Add(overlay);
                film.ToggleLayerAudio(overlay);
                Check(overlay.Muted && film.Layers[^1].Kind == "audio" && overlay.DetachedAudio == film.Layers[^1].Id, "audio detachment");
                film.ToggleLayerAudio(overlay);
                Check(!overlay.Muted && film.Layers.Count == 4, "reattach audio");
                film.ToggleLayerAudio(overlay);
                batch.AppendVideo(video);
                batch.Commit();
            }
            Check(Imports.Inspect(video, ct).CanRemux, "plain MP4 should not be transcoded");
            CheckPhoneMedia(folder, ct);
            Pass("phone display matrix, 30000/1001 fps, portrait decoded pixels and square-pixel conversion");
            using (var inputFrames = new Decoder(video, 0, 180, 320, 30, ct))
            using (var importedFrames = new Decoder(film.Track(film.Clips[^1], "screen.mp4"), 0, 180, 320, 30, ct))
                for (int i = 0; i < 45; ++i)
                    Check(inputFrames.Next() && importedFrames.Next() &&
                        inputFrames.Frame.GetPixelSpan().SequenceEqual(importedFrames.Frame.GetPixelSpan()), "changed remux frame " + i);
            Pass("MP4 fast import preserves all 45 frames, duplicate files and projects reuse existing records");
            film.Sources[^1].Markers.Add(.4);
            Check(Math.Abs(film.MarkerTimes().Last() - 1.5) < .001, "source markers");
            Check(film.Clips.Count == 2 && File.Exists(film.Track(film.Clips[1], "system.wav")), "video audio extraction");
            Pass(VerifyOriginal(film, film.Clips[1].SourceId, Path.Combine(folder, "second-original.mp4"), false, ct));
            film.Clips[1] = film.Clips[1] with { Speed = 1.5 };
            film.Freeze(1.1, .4);
            File.Copy(video, Path.Combine(folder, "camera.mp4"));
            File.Copy(Path.Combine(folder, "system.wav"), Path.Combine(folder, "mic.wav"));
            var scene = film.Clips[0].Scene;
            scene.CameraShape = "circle"; scene.CameraZoom = 1.65; scene.CameraPanX = .7; scene.CameraLight = .25; scene.CameraBeauty = .4;
            scene.CameraLead = .08; scene.CameraX = .15; scene.CameraY = .58; scene.CameraIntro = false;
            film.DuckMusic = true; film.NormalizeVoice = true;
            film.Title = "演示 · Mixed media"; film.Save();
            var reopened = Project.Open(film.ProjectFile);
            Check(reopened.Assets.Count == 1 && reopened.Layers.Count == 5 && reopened.Captions.Count == 1 && reopened.Clips[1].Frozen, "project reopen");
            Check(!Project.IsLocalFile("../outside.png") && !Project.IsLocalFile(@"..\file.png") && !Project.IsLocalFile("C:foo"), "invalid asset path");
            Check(Media.ProtectedFile(film, film.Track(film.Clips[^1], "screen.mp4")) && Media.ProtectedFile(film, film.Asset(film.Assets[0].File)!), "protect source media");
            var archive = Path.Combine(folder, "archive");
            Media.ExportRaw(reopened, archive, ct, _ => { });
            var restored = Project.Open(Path.Combine(archive, "project.foxrec"));
            Check(restored.Layers.Count == reopened.Layers.Count && File.Exists(restored.LayerFile(restored.Layers[^1])), "portable source folder");
            Pass("video, camera, detach/reattach, overlays, caption, local asset paths and raw project round-trip");

            Check(ExportProfile.Default.VideoRate(1920, 1080, 30) == 8_000_000 &&
                new ExportProfile(true, 0).VideoRate(3840, 2160, 60) == 24_750_000 &&
                new ExportProfile(false, 2).VideoRate(1280, 720, 30) == 7_500_000, "bitrate ladder");
            var vertical = p.Snapshot();
            vertical.Ratio = "9:16"; Check(vertical.Size(1080) == (1080, 1920), "portrait");
            vertical.Ratio = "4:5"; Check(vertical.Size(1080) == (1080, 1350), "social");
            vertical.Ratio = "21:9"; Check(vertical.Size(2160).W == 3840, "ultrawide cap");
            string mp4 = Path.Combine(folder, "layers.mp4");
            double done = 0;
            Media.ExportWithProfile(restored, mp4, 360, 30, false, new(true, 1), ct, n => done = n);
            var info = Tools.Probe(mp4);
            Check(done == 1 && info.W == 640 && info.H == 360 && Math.Abs(info.Seconds - film.Length) < .055, "HEVC duration");
            var preview = Media.Still(restored, .6, 360, ct);
            File.WriteAllBytes(Path.Combine(folder, "layers.png"), preview);
            Check(Media.TryFastStill(restored, .6, 360)?.SequenceEqual(preview) == true, "cached video frame differs from original");
            var linked = restored.Snapshot();
            var sourceVideo = linked.Sources.Last();
            var reference = new ProjectAsset(Guid.NewGuid(), "source", "screen.mp4", "video", sourceVideo.Duration, sourceVideo.Width, sourceVideo.Height, false) { RecordingId = sourceVideo.Id };
            linked.Assets.Add(reference); linked.Layers.Add(new Layer { Kind = "video", AssetId = reference.Id, Start = .2, End = .55 });
            var linkedDir = Path.Combine(folder, "linked");
            Media.ExportRaw(linked, linkedDir, ct, _ => { });
            string linkedFile = Path.Combine(linkedDir, "project.foxrec");
            var reloaded = Project.Open(linkedFile);
            Check(File.Exists(reloaded.LayerFile(reloaded.Layers.Last())), "linked source not exported");
            var merged = restored.Snapshot();
            using (var import = new Imports(merged, ct))
            {
                import.AppendProject(linkedFile);
                merged.Validate();
                Check(merged.Assets.Last().RecordingId != sourceVideo.Id && File.Exists(merged.LayerFile(merged.Layers.Last())), "linked source not remapped");
            }
            Pass("video cache exactly matches still, linked recording survives archive and merge");
            using var still = SKBitmap.Decode(preview);
            using var movie = new Decoder(mp4, .6, still.Width, still.Height, 30, ct);
            Check(movie.Next(), "layered video");
            long diff = 0, samplesCompared = 0;
            for (int y = 0; y < still.Height; y += 2)
                for (int x = 0; x < still.Width; x += 2)
                {
                    var a = movie.Frame.GetPixel(x, y); var b = still.GetPixel(x, y);
                    diff += Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue);
                    samplesCompared += 3;
                }
            double mae = diff / (double)samplesCompared;
            Check(mae < 12, $"layered preview parity {mae}");
            string broken = Path.Combine(folder, "preserved.mp4");
            File.WriteAllText(broken, "keep");
            restored.Clips[0].Scene.Sticker = "no-such-sticker.png";
            try { Media.Export(restored, broken, 360, 30, false, ct, _ => { }); throw new Exception("missing overlay ignored"); } catch (IOException) { }
            Check(File.ReadAllText(broken) == "keep", "missing sticker overwrote destination");
            Pass($"HEVC, target bitrates, custom ratios, speech ducking, loudness, media safety, preview parity MAE {mae:F2}");
            return 0;
        }
        catch (Exception ex)
        {
            log.Add(ex.ToString()); File.WriteAllLines(Path.Combine(folder, "workflow.txt"), log); return 1;
        }
    }
}
