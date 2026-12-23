using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DogSC;

internal static partial class Verification
{
    static void CheckBridgeTools(Project source)
    {
        var p = source.Snapshot();
        string revision = Guid.NewGuid().ToString("N");
        static void Reject(Action act)
        {
            try { act(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Invalid bridge operation was accepted");
        }
        JsonElement Read(string name, object input)
        {
            var args = JsonSerializer.SerializeToElement(input);
            if (name != "read_timeline") BridgeCatalog.CheckArguments(name, args);
            var json = BridgeCatalog.Read(name, args, p, revision, .45);
            Check(!json.Contains("screen.mp4") && !json.Contains("card-") && LocalBridge.Fits(json), "paths or payload size");
            return JsonSerializer.Deserialize<JsonElement>(json);
        }
        EditPlan Plan(string name, object input)
        {
            var args = JsonSerializer.SerializeToElement(input);
            BridgeCatalog.CheckArguments(name, args);
            return BridgeCatalog.Propose(name, args, p);
        }

        var clips = Read("timeline_get", new { offset = 0, limit = 1 });
        Check(clips.GetProperty("nextOffset").GetInt32() == 1 && clips.GetProperty("revision").GetString() == revision,
            "missing page cursor");
        var id = clips.GetProperty("items")[0].GetProperty("id").GetGuid();
        Check(id == p.Clips[0].Lineage && Read("timeline_inspect", new { ids = new[] { id } })
            .GetProperty("items").GetArrayLength() == 1, "inspect by stable clip ID");
        Check(Read("settings_get", new { }).GetProperty("ratio").GetString() == p.Ratio, "settings");
        Check(Read("project_summary", new { }).GetProperty("counts").GetProperty("clips").GetInt32() == p.Clips.Count,
            "project summary");
        Reject(() => Read("timeline_get", new { revision = "stale" }));
        Reject(() => Read("subtitles_get", new { offset = -1 }));
        Reject(() => Read("timeline_inspect", new { limit = 201 }));
        Check(Plan("timeline_remove", new { revision, ids = new[] { id } }).Operations.Single().End == p.Clips[0].Length,
            "clip removal span");
        Reject(() => Plan("timeline_remove", new { revision, ids = new[] { id, id } }));
        Reject(() => Plan("timeline_cut", new { revision, ranges = new[] { new { start = .1, end = .5 }, new { start = .2, end = .6 } } }));
        Check(Plan("timeline_insert_black", new { revision, start = .5 }).Operations.Single() is { Amount: 2, Kind: "solid" },
            "insert black proposal");
        var cue = p.Captions[0];
        p.Captions[0] = cue with { Text = "Original\nKeep translation" };
        var captions = Plan("subtitles_update_text", new { revision, cues = new[] { new { id = cue.Id, text = "Revised" } } });
        captions.Apply(p);
        Check(p.Captions[0].Text == "Revised\nKeep translation", "caption update lost translation");
        p.Captions[0] = cue with { Edited = true };
        Reject(() => Plan("subtitles_update_text", new { revision, cues = new[] { new { id = cue.Id, text = "Overwrite" } } }));

        var photo = p.Assets.First(a => a.Kind == "image");
        var voice = p.Assets.First(a => a.Kind == "audio");
        var movie = new ProjectAsset(Guid.NewGuid(), "Confidential title", "screen.mp4", "video", p.Duration, p.Width, p.Height, false)
            { RecordingId = Guid.Empty };
        p.Assets.Add(movie);
        var list = Read("media_list", new { });
        Check(!list.GetRawText().Contains(movie.Name) && list.GetRawText().Contains(movie.Id.ToString()), "private media metadata");
        Reject(() => Plan("timeline_add_sticker", new { revision, start = 0, end = .5, assetId = photo.Id, path = "file" }));
        Reject(() => Plan("timeline_add_audio", new { revision, start = 0, end = .5, assetId = Guid.NewGuid() }));
        Reject(() => Plan("timeline_add_video", new { revision, start = 0, end = .5, assetId = voice.Id }));
        Plan("timeline_add_sticker", new { revision, start = .5, end = 1, assetId = photo.Id, opacity = .4, width = .23 }).Apply(p);
        Check(p.Layers[^1] is { Kind: "image", Opacity: .4, Size: .23 }, "sticker placement");
        Plan("timeline_add_video", new { revision, start = .2, end = 1, assetId = movie.Id }).Apply(p);
        Check(p.Layers[^1] is { Kind: "video", Muted: true }, "silent video placement");
        Plan("timeline_add_audio", new { revision, start = .1, end = .3, assetId = voice.Id, volume = .55, kind = "music" }).Apply(p);
        Check(p.Layers[^1] is { Kind: "audio", Volume: .55 }, "music placement");
        Plan("highlight_add", new { revision, start = .25, end = .45, x = .3, y = .2, width = .4, height = .6, style = "blur" }).Apply(p);
        Check(p.Layers[^1] is { Kind: "blur", Size: .4, Height: .6, X: .5, Y: .5 }, "mask coordinates");
        foreach (string tool in new[] { "zoom_add", "motion3d_add" })
        {
            Plan(tool, new { revision, start = .1, end = .4, scale = 1.75 }).Apply(p);
            Check(p.Effects[^1].Scene.Zoom == 1.75, "zoom scale");
        }
        p.Validate();
        var studio = p.Snapshot();
        Check(Read("app_help", new { topic = "motion" }).GetProperty("instructions").GetString()!.Contains("html_create"),
            "no template help");
        Check(Read("template_read", new { }).GetProperty("templates").GetArrayLength() == 10, "template catalog");
        var template = Read("template_read", new { path = "step", includeSource = true });
        Check(template.GetProperty("fields").TryGetProperty("title", out _) &&
            template.GetProperty("source").GetString()!.Contains("dogsc-params"), "no packaged template details");
        Reject(() => Read("template_read", new { path = "..\\secret.html" }));
        var design = Plan("html_create", new { revision, templatePath = "step", start = .2, duration = .8, name = "</script>Plain title" });
        Check(!MotionTemplate.Design(design.Operations.Single(), true).Source.Contains("</script>Plain title"), "unescaped graphic");
        Reject(() => Plan("html_create", new { revision, templatePath = "step", start = 0, name = "Title", html = "script" }));
        Reject(() => Plan("html_create", new { revision, templatePath = "missing", start = 0, name = "Title" }));
        Reject(() => Plan("settings_set", new { revision, patch = new { projectFolder = "C:" } }));
        Reject(() => Plan("settings_set", new { revision, patch = new { ratio = "9:0" } }));
        Reject(() => Plan("settings_set", new { revision, patch = new { captions = "false" } }));
        Reject(() => Plan("subtitles_style", new { revision, bottomMargin = 1.05 }));
        Reject(() => Plan("subtitles_style", new { revision }));
        var settings = Plan("settings_set", new { revision, patch = new { ratio = "9:16", normalizeVoice = true,
            captions = true, duckMusic = true } });
        Check(settings.Operations.Count == 4 && studio.Ratio == p.Ratio, "setting before approval");
        settings.Apply(studio);
        Check(studio.Ratio == "9:16" && studio.NormalizeVoice && studio.DuckMusic && studio.CaptionStyle.Visible, "project patch");
        var custom = studio.CaptionStyle.Color = "#3584E4";
        Plan("subtitles_style", new { revision, fontScale = .037, backgroundOpacity = .23, bottomMargin = .06,
            showsSecondary = false }).Apply(studio);
        Check(Math.Abs(studio.CaptionStyle.Scale * .046 - .037) < 1e-8 && studio.CaptionStyle.Backdrop == .23 &&
            studio.CaptionStyle.Color == custom && studio.CaptionStyle.BottomAligned && !studio.CaptionStyle.ShowTranslation &&
            Math.Abs(studio.CaptionStyle.Y - .94) < 1e-8, "lost custom style");
        var fixedCue = p.Captions[0];
        Reject(() => Plan("subtitles_set", new { revision, cues = new[] { new { start = fixedCue.Start, end = fixedCue.End, text = "changed" } } }));
        Reject(() => Plan("subtitles_set", new { revision, cues = new[] { new { start = .3, end = .2, text = "bad" } } }));
        Reject(() => Plan("subtitles_set", new { revision, cues = new[] { new { id = Guid.NewGuid(), start = .3, end = .5, text = "bad" } } }));
        Plan("subtitles_set", new { revision, cues = new[] { new { start = .01, end = .35, text = "开始", secondary = "Start" } } }).Apply(studio);
        Check(studio.Captions.Count == 2 && studio.Captions[0].Text == "开始\nStart" && studio.Captions[1] == fixedCue,
            "manual cue not retained during replacement");
        Check(Read("media_list", new { kind = "audio" }).GetProperty("items").EnumerateArray()
            .All(el => el.GetProperty("kind").ValueEquals("audio")), "media filter");
        Reject(() => Plan("sound_create", new { revision, name = "test", events = new[] { new { type = "tone", pitch = 9 } } }));
        Reject(() => Plan("sound_create", new { revision, name = "test", events = new[] { new { type = "click", path = "audio" } } }));
        Reject(() => Plan("sound_create", new { revision, name = "../test", events = new[] { new { type = "click" } } }));
        Reject(() => Plan("sound_create", new { revision, name = "test", start = p.Length - .01, events = new[] { new { type = "boom" } } }));
        using (var batch = new Imports(studio, CancellationToken.None))
        {
            var count = studio.Layers.Count;
            var events = new[] { new { type = "hit", at = 0.0, pan = -.8 }, new { type = "chime", at = .2, pan = .7 } };
            Plan("sound_create", new { revision, name = "Chord", events }).Apply(studio, batch);
            Check(studio.Layers.Count == count && studio.Assets[^1].Name == "Chord.wav", "bin-only sound");
            Plan("sound_create", new { revision, name = "Sequence", events, start = .15, volume = .6 }).Apply(studio, batch);
            Check(studio.Layers.Count == count + 1 && studio.Layers[^1] is { Start: .15, AudioRole: "effect", Volume: .6 } &&
                Math.Abs(studio.Layers[^1].End - 2.2) < 1e-6, "sound placement");
            studio.Validate();
        }
        CheckPointerPages(source.Snapshot(), revision);
        CheckTimelineProposals(p.Snapshot());
        Reject(() => EditPlan.Parse("""{"summary":"x","operations":[{"kind":"setting","option":{"key":"ratio","ratio":"1:1"}}]}""", p));

        p.Captions = Enumerable.Range(0, 50000).Select(i => new Caption(i * .25, i * .25 + .2, $"长字幕 {i}\nTest {i}")).ToList();
        Check(Read("read_timeline", new { }).GetProperty("paged").GetBoolean(), "large timeline needs paging");
        var tail = Read("subtitles_get", new { offset = 49998, limit = 10, revision });
        Check(tail.GetProperty("nextOffset").ValueKind == JsonValueKind.Null &&
            tail.GetProperty("items")[1].GetProperty("secondary").GetString() == "Test 49999", "last caption page");
        p.Captions = Enumerable.Range(0, 200).Select(i => new Caption(i, i + .5, new string('片', 5000))).ToList();
        int next = Read("subtitles_get", new { limit = 200, revision }).GetProperty("nextOffset").GetInt32();
        Check(next is > 0 and < 200, "oversized page not split");
    }

    static void CheckTimelineProposals(Project p)
    {
        const string revision = "test";
        var voice = p.Layers.First(l => l.Kind == "audio") with { Start = 1.1, End = 1.4, Speed = 1, Offset = 0 };
        var photo = p.Layers.First(l => l.Kind == "image");
        var movie = p.Layers.First(l => l.Kind == "video");
        var motion = p.Effects[^1];
        var cue = new Caption(1.1, 1.7, "Follow this source");
        p.Clips = [new(0, 3, 1, new())];
        p.Layers = [photo, movie, voice];
        p.Captions = [cue, new Caption(2.1, 2.4, "Keep") { Edited = true }];
        EditPlan Plan(string name, object input)
        {
            // A proposal outlives the JSON-RPC request that created it.
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(input));
            BridgeCatalog.CheckArguments(name, doc.RootElement);
            return BridgeCatalog.Propose(name, doc.RootElement, p);
        }
        static void Refuse(Action call)
        {
            try { call(); throw new Exception("An invalid timeline patch was accepted."); }
            catch (InvalidDataException) { }
        }
        EditPlan Update(params object[] changes) => Plan("timeline_update", new { revision, changes });
        var main = p.Clips[0].Lineage;
        var speed = new { id = main, patch = new { source = new { start = .1, end = 2.9, speed = 2 }, micVolume = .7 } };
        var audio = new { id = voice.Id, patch = new { volume = .23, fadeIn = .02 } };
        var picture = new { id = photo.Id, patch = new { x = .73, y = .27, opacity = .56, width = .45 } };
        var video = new { id = movie.Id, patch = new { maskShape = "圆角矩形", maskCornerRadius = .08, cameraMode = "pictureInPicture" } };
        var zoom = new { id = motion.Id, patch = new { scale = 2.3, x = .2, y = .6, enterDuration = .22 } };
        var caption = new { id = cue.Id, patch = new { start = 1.2, end = 1.8 } };
        Refuse(() => Update(speed, speed));
        Refuse(() => Update(speed, new { id = Guid.NewGuid(), patch = new { width = .2 } }));
        Refuse(() => Update(new { id = main, patch = new { source = new { speed = 0 } } }));
        Refuse(() => Update(new { id = main, patch = new { source = new { end = 60 } } }));
        Refuse(() => Update(new { id = voice.Id, patch = new { width = .45 } }));
        Refuse(() => Update(new { id = p.Captions[^1].Id, patch = new { start = 2.2 } }));
        Refuse(() => Update(new { id = cue.Id, patch = new { end = 2.3 } }));
        Refuse(() => Plan("timeline_remove", new { revision, ids = new[] { p.Captions[^1].Id } }));
        var proposal = Update(speed, audio, picture, video, zoom, caption);
        Check(p.Clips.Single().Speed == 1 && photo.X != .73 && p.Captions[0].Start == 1.1 && motion.Scene.Zoom != 2.3,
            "timeline mutated before review");
        var partial = p.Snapshot();
        (proposal with { Operations = [proposal.Operations[1]] }).Apply(partial);
        Check(partial.Clips[0].Speed == 1 && partial.Layers[2].Volume == .23, "skipped change applied");
        var modified = p.Snapshot();
        proposal.Apply(modified); modified.Validate();
        var reversed = p.Snapshot();
        Update(caption, zoom, video, picture, audio, speed).Apply(reversed);
        reversed.Validate();
        Check(modified.Captions.SequenceEqual(reversed.Captions) &&
            modified.Layers.Select(l => (l.Id, l.Start, l.End, l.Volume, l.Speed)).SequenceEqual(
                reversed.Layers.Select(l => (l.Id, l.Start, l.End, l.Volume, l.Speed))) &&
            modified.Clips[0].Speed == reversed.Clips[0].Speed, "batch ordering changed secondary timing");
        Check(Math.Abs(modified.Length - 1.4) < 1e-6 && modified.Clips[0].Scene.MicVolume == .7, "main source edit");
        Check(Math.Abs(modified.Captions[0].Start - .55) < .000001 &&
            Math.Abs(modified.Captions[0].End - .85) < .000001 && modified.Captions[1].Edited, "edited subtitles lost during ripple");
        var result = modified.Layers.Single(l => l.Id == voice.Id);
        Check(Math.Abs(result.Start - .5) < .000001 && result.Speed == 2 && result.Volume == .23 && result.FadeIn == .02,
            "sound timing and gain after ripple");
        Check(modified.Layers.Single(l => l.Id == photo.Id) is { X: .73, Y: .27, Opacity: .56, Size: .45 } &&
            modified.Layers.Single(l => l.Id == movie.Id) is { BehindCamera: true, Radius: .16 }, "visual patch lost");
        Check(modified.Effects[^1].Scene is { Zoom: 2.3, FocusX: .2, FocusY: .6, EnterDuration: .22 }, "motion patch");
        var remove = Plan("timeline_remove", new { revision, ids = new[] { motion.Id, voice.Id, cue.Id } });
        remove.Apply(p);
        Check(!p.Effects.Any(e => e.Id == motion.Id) && !p.Layers.Any(l => l.Id == voice.Id) && p.Captions.Single().Edited,
            "mixed secondary removal");
    }

    static void CheckPointerPages(Project p, string revision)
    {
        string csv = Path.Combine(p.Folder, "pointer.csv");
        using (var f = new StreamWriter(new FileStream(csv, FileMode.CreateNew, FileAccess.Write)))
        {
            f.WriteLine("time,x,y,buttons,visible,shape");
            f.WriteLine("0,0.1,0.1,0,1,arrow");
            f.WriteLine("0.4,0.3,0.4,0,1,arrow");
            f.WriteLine("0.5,0.3,0.4,1,1,hand");
            f.WriteLine("0.6,0.3,0.4,0,1,arrow");
            f.WriteLine("0.9,0.9,0.9,1,0,hand");
            f.WriteLine("1.0,0,0,0,0,hand");
            f.WriteLine("1.25,0.8,0.2,1,1,hand");
        }
        try
        {
            p.Clips = [new(0, 1, 2, new()), new Clip(0, .5, 1, new()) { FreezeFrame = .5 },
                new(.25, 2, 1, new() { CursorOffset = .25 })];
            JsonElement Page(object options)
            {
                var args = JsonSerializer.SerializeToElement(options);
                BridgeCatalog.CheckArguments("pointer_events", args);
                var json = BridgeCatalog.Pointers(p, revision, args).GetAwaiter().GetResult();
                Check(!json.Contains("pointer.csv") && !json.Contains("hand"), "unneeded pointer metadata");
                return JsonSerializer.Deserialize<JsonElement>(json);
            }
            var result = Page(new { revision, limit = 2 });
            var events = result.GetProperty("items");
            Check(events.GetArrayLength() == 2 && result.GetProperty("nextOffset").GetInt32() == 2 &&
                events[0].GetProperty("time").GetDouble() == .25 && events[1].GetProperty("time").GetDouble() == 1,
                "click retime, duplication or hold");
            var end = Page(new { revision, offset = 2 }).GetProperty("items");
            Check(end.GetArrayLength() == 1 && end[0].GetProperty("time").GetDouble() == 1.75, "second pointer page");
            var moves = Page(new { revision, from = .1, to = .25, kinds = new[] { "move", "click" } }).GetProperty("items");
            Check(moves.GetArrayLength() == 1 && moves[0].GetProperty("time").GetDouble() == .2 &&
                moves[0].GetProperty("kind").ValueEquals("move"), "movement bounds");
            try { Page(new { revision = "old" }); throw new Exception("stale cursor page"); }
            catch (InvalidDataException) { }
        }
        finally { Composer.ReleasePointer(p.Folder); File.Delete(csv); }
    }

    internal static async Task CheckStdioTools(string revision)
    {
        // Real JSON-RPC client over stdin/stdout, routed to this test's isolated project.
        using var controller = new Process { StartInfo = new ProcessStartInfo(Environment.ProcessPath!, "--mcp")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        } };
        if (!controller.Start()) throw new IOException("Could not start bridge");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            async Task<JsonElement> Call(int id, string method, object args)
            {
                var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = args });
                await controller.StandardInput.WriteLineAsync(request);
                await controller.StandardInput.FlushAsync();
                var line = await controller.StandardOutput.ReadLineAsync(timeout.Token);
                if (line == null) throw new IOException("Bridge closed");
                var response = JsonSerializer.Deserialize<JsonElement>(line);
                Check(response.GetProperty("id").GetInt32() == id, "bridge response ID");
                return response.GetProperty("result");
            }
            await Call(1, "initialize", new { protocolVersion = "2025-06-18" });
            var tools = (await Call(2, "tools/list", new { })).GetProperty("tools").EnumerateArray()
                .Select(tool => tool.GetProperty("name").GetString()).ToArray();
            Check(tools.Distinct().Count() == 2 + BridgeCatalog.Definitions.Count &&
                tools.Contains("timeline_insert_black") && tools.Contains("read_timeline") && tools.Contains("pointer_events") &&
                tools.Contains("sound_create") && tools.Contains("html_create") && tools.Contains("subtitles_set"), "incomplete MCP tools");
            Check(tools.Length == 39 && new[] { "media_import", "image_download", "sound_download", "html_update", "html_preview",
                "canvas_snapshot", "audio_transcribe", "audio_analyze_edits", "subtitles_set_from_words", "subtitles_align_to_speech",
                "audio_export", "review_result" }.All(tools.Contains), "MCP media and analysis tools");
            var result = await Call(3, "tools/call", new { name = "project_summary", arguments = new { } });
            Check(result.GetProperty("content")[0].GetProperty("text").GetString()!.Contains(revision), "bridge selected wrong timeline");
            var ask = await Call(4, "tools/call", new { name = "canvas_snapshot", arguments = new { revision, view = "source", time = 0 } });
            var pending = ask.GetProperty("content")[0].GetProperty("text").GetString()!;
            var job = JsonSerializer.Deserialize<JsonElement>(pending);
            Check(job.GetProperty("status").GetString() == "pending" && !pending.Contains(".png"), "unapproved client snapshot");
            var poll = await Call(5, "tools/call", new { name = "review_result", arguments = new { requestId = job.GetProperty("requestId").GetString() } });
            string reply = poll.GetProperty("content")[0].GetProperty("text").GetString()!;
            Check(reply.Contains("pending") && !reply.Contains(".png"), "premature path in review_result");
            controller.StandardInput.Close();
            await controller.WaitForExitAsync(timeout.Token);
            Check(controller.ExitCode == 0, "bridge exit");
        }
        finally { Tools.Kill(controller); }
    }
}
