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
        p.Captions = Enumerable.Range(0, 50000).Select(i => new Caption(i * .25, i * .25 + .2, $"长字幕 {i}\nTest {i}")).ToList();
        Check(Read("read_timeline", new { }).GetProperty("paged").GetBoolean(), "large timeline needs paging");
        var tail = Read("subtitles_get", new { offset = 49998, limit = 10, revision });
        Check(tail.GetProperty("nextOffset").ValueKind == JsonValueKind.Null &&
            tail.GetProperty("items")[1].GetProperty("secondary").GetString() == "Test 49999", "last caption page");
        p.Captions = Enumerable.Range(0, 200).Select(i => new Caption(i, i + .5, new string('片', 5000))).ToList();
        int next = Read("subtitles_get", new { limit = 200, revision }).GetProperty("nextOffset").GetInt32();
        Check(next is > 0 and < 200, "oversized page not split");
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
                tools.Contains("timeline_insert_black") && tools.Contains("read_timeline"), "incomplete MCP tools");
            var result = await Call(3, "tools/call", new { name = "project_summary", arguments = new { } });
            Check(result.GetProperty("content")[0].GetProperty("text").GetString()!.Contains(revision), "bridge selected wrong timeline");
            controller.StandardInput.Close();
            await controller.WaitForExitAsync(timeout.Token);
            Check(controller.ExitCode == 0, "bridge exit");
        }
        finally { Tools.Kill(controller); }
    }
}
