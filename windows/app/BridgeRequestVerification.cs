using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace DogSC;

internal static partial class Verification
{
    static BridgeRequest Job(string name, object args, Project p)
    {
        var options = JsonSerializer.SerializeToElement(args);
        BridgeCatalog.CheckArguments(name, options);
        return new(name, options, p, "v1", .3);
    }

    static JsonElement Result(BridgeRequest job, string section = "", int offset = 0, int limit = 100)
    {
        var query = new Dictionary<string, object> { ["requestId"] = job.Id, ["offset"] = offset, ["limit"] = limit };
        if (section.Length > 0) query["section"] = section;
        var args = JsonSerializer.SerializeToElement(query);
        BridgeCatalog.CheckArguments("review_result", args);
        string message = job.Read(args);
        Check(LocalBridge.Fits(message), "oversized review result");
        return JsonSerializer.Deserialize<JsonElement>(message);
    }

    static void RejectReview(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid review operation was accepted.");
    }

    static void CheckReviewJobs(Project p, CancellationToken ct)
    {
        const string revision = "v1";
        using var batch = new Imports(p, ct);
        void Run(BridgeRequest job, SpeechEvidence? evidence = null, params string[] picked)
        {
            job.Start();
            job.Execute(p, batch, picked, evidence, ct).GetAwaiter().GetResult();
            if (job.Name == "canvas_snapshot")
            {
                Check(!File.Exists(job.PreviewPath) && job.FramePng != null, "unapproved snapshot on disk");
                job.ReviewFrame();
                job.Start();
                job.WriteApprovedFrame(ct).GetAwaiter().GetResult();
            }
            job.Complete(revision);
        }

        using (var ask = Job("media_import", new { revision, paths = new[] { @"C:\private\unavailable.png" } }, p))
        {
            int previous = p.Assets.Count;
            Check(!ask.Summary.Contains("private") && Result(ask).GetProperty("status").GetString() == "pending", "unreviewed path");
            RejectReview(() => ask.Read(JsonSerializer.SerializeToElement(new { requestId = "other" })));
            var picked = p.Asset(p.Assets.First(a => a.Kind == "audio").File)!;
            Run(ask, null, picked);
            var reply = Result(ask);
            Check(reply.GetProperty("result").GetProperty("items")[0].GetProperty("kind").GetString() == "audio" &&
                !reply.GetRawText().Contains(".wav") && p.Assets.Count is > 0 && p.Assets.Count <= previous + 1, "picker did not own selection");
        }
        foreach (var mode in new[] { "source", "canvas" })
        {
            string path;
            using (var ask = Job("canvas_snapshot", new { revision, time = mode == "source" ? p.Length : 1.45, view = mode, maxDimension = 320 }, p))
            {
                Run(ask);
                var result = Result(ask).GetProperty("result");
                path = result.GetProperty("path").GetString()!;
                using var bitmap = SKBitmap.Decode(path);
                Check(bitmap.Width <= 320 && bitmap.Height <= 320 && bitmap.GetPixel(80, 60) is { Alpha: 255 }, "PNG handoff geometry");
                if (mode == "canvas") Check(bitmap.GetPixel(80, 60) == new SKColor(255, 0, 34), "handed off the wrong cut");
            }
            Check(!File.Exists(path), "PNG survived revocation");
        }
        using (var ask = Job("audio_export", new { revision, from = .3, to = 2.5 }, p))
        {
            Run(ask);
            string file = Result(ask).GetProperty("result").GetProperty("path").GetString()!;
            var meta = Imports.Inspect(file, ct);
            Check(meta.Audio && meta.Width == 0 && Math.Abs(meta.Duration - 2.2) < .05, "M4A export interval");
        }
        RejectReview(() => Job("canvas_snapshot", new { revision, path = "secret.png" }, p));
        RejectReview(() => Job("audio_export", new { revision, from = 2, to = .5 }, p));
        RejectReview(() => Job("audio_export", new { revision, path = @"C:\screen.mp4" }, p));
        RejectReview(() => Job("html_preview", new { revision, id = Guid.NewGuid(), html = "<body>" }, p));
        RejectReview(() => Job("html_update", new { revision, id = "missing", html = "<body>" }, p));
        RejectReview(() => Job("canvas_snapshot", new { revision = "old" }, p));
        RejectReview(() => Job("media_import", new { revision, paths = new[] { "file\nname" } }, p));

        var segments = new List<Speech.Segment> { new(.12, .61, "开始", "", [.03, .24]),
            new(1.2, 1.7, "Hello world", ""), new(2.2, 2.8, "Hello world", "") };
        var mock = new SpeechEvidence(revision, "auto", segments, null);
        using var words = Job("audio_transcribe", new { revision }, p);
        Run(words, mock);
        var first = Result(words, "words", 0, 2);
        var w = first.GetProperty("items");
        Check(first.GetProperty("nextOffset").GetInt32() == 2 && w[0].GetProperty("timing").GetString() == "ctc" &&
            Math.Abs(w[1].GetProperty("s").GetDouble() - .36) < .0001, "CTC timing");
        var english = Result(words, "words", 2).GetProperty("items")[0];
        Check(english.GetProperty("timing").GetString() == "estimated" && english.GetProperty("breakBefore").GetBoolean(), "estimated time break");
        var speechAnchor = new { analysisId = words.Id, word = 3, localTime = .2 };
        var anchored = JsonSerializer.SerializeToElement(new { revision, name = "Hello", speechAnchor, templatePath = "lower", duration = .8 });
        BridgeCatalog.CheckArguments("html_create", anchored);
        var timed = BridgeCatalog.AnchorMotion(anchored, words, revision);
        var layout = BridgeCatalog.Propose("html_create", timed, p);
        Check(Math.Abs(layout.Operations.Single().Start - 1) < .0001, "speech-timed motion lost local beat");
        RejectReview(() => BridgeCatalog.AnchorMotion(anchored, words, "old"));
        RejectReview(() => BridgeCatalog.AnchorMotion(JsonSerializer.SerializeToElement(new { start = 1, speechAnchor, html = "test" }), words, revision));
        var arguments = JsonSerializer.SerializeToElement(new { revision, analysisId = words.Id, cues = new object[]
        {
            new { from = 1, to = 2, secondary = "Start", holdToNext = true }, new { from = 3, to = 4 }
        } });
        var original = p.Snapshot();
        original.Captions = [new Caption(2.9, 3.1, "Later"), new Caption(3.2, 3.56, "Edited") { Edited = true }];
        BridgeCatalog.CheckArguments("subtitles_set_from_words", arguments);
        var plan = BridgeCatalog.FromWords(words, arguments, original, revision);
        Check(original.Captions.Count == 2, "unapproved transcript changed captions");
        plan.Apply(original);
        Check(original.Captions.Count == 4 && original.Captions[0].Text == "开始\nStart" &&
            original.Captions[0].End == 1.2 && original.Captions[1].Text == "Hello world" &&
            original.Captions[2].Text == "Later" && original.Captions[3].Edited, "word alignment, manual or out-of-range captions");
        RejectReview(() => BridgeCatalog.FromWords(words, arguments, original, "expired"));
        RejectReview(() => BridgeCatalog.FromWords(words, JsonSerializer.SerializeToElement(new { revision, analysisId = words.Id, cues = new[] { new { from = 1, to = 4 } } }), original, revision));
        using var edits = Job("audio_analyze_edits", new { revision, from = .4, to = 3.1 }, p);
        Run(edits, mock);
        Check(Result(edits, "phrases").GetProperty("total").GetInt32() == 2 &&
            Result(edits, "repeats").GetProperty("total").GetInt32() == 1 &&
            Result(edits, "joins").GetProperty("total").GetInt32() > 0 &&
            Result(edits, "pauses").GetProperty("total").GetInt32() > 0, "speech range or review sections");
        RejectReview(() => Result(edits, "words"));
        RejectReview(() => Result(edits, "waveform"));
        original.Captions = [new Caption(0, 1, "Trim"), new Caption(1, 1.9, "Keep") { Edited = true }];
        var alignment = BridgeRequest.Alignment(original, segments);
        Check(alignment?.Operations.Count == 1, "speech alignment manual protection");
        alignment!.Apply(original);
        Check(original.Captions[0].Start > .04 && original.Captions[0].End < .75 && original.Captions[1].Start == 1 &&
            original.Captions[1].End == 1.9 && original.Captions[1].Edited, "wrong speech adjustment");

        CheckReviewFiles(p, ct).GetAwaiter().GetResult();
        if (Environment.GetEnvironmentVariable("FOXREC_TEST_PUBLIC_MEDIA") == "1")
        {
            const string host = "https://raw.githubusercontent.com/uinaqx/FoxRec/1cba58aaf523550259f4824f505a2ca499745b15/";
            using var online = Job("image_download", new { revision, url = host + "docs/images/foxrec-icon.png", sourceURL = "https://github.com/uinaqx/FoxRec" }, p);
            Run(online);
            var meta = Result(online).GetProperty("result");
            Check(meta.GetProperty("kind").GetString() == "image" && meta.GetProperty("width").GetInt32() > 0, "public test icon");
        }
    }

    static async Task CheckReviewFiles(Project project, CancellationToken ct)
    {
        foreach (var address in new[] { "127.0.0.1", "10.1.2.3", "100.64.0.1", "172.25.2.3", "192.168.100.1", "169.254.0.1",
            "0.0.0.0", "198.19.2.3", "::1", "::ffff:127.0.0.1", "fe80::1", "fc00::2", "2001:db8::1", "2002::1", "224.1.2.3" })
            Check(!BridgeDownload.Public(IPAddress.Parse(address)), "private or reserved address " + address);
        Check(BridgeDownload.Public(IPAddress.Parse("1.1.1.1")) && BridgeDownload.Public(IPAddress.Parse("2606:4700:4700::1111")), "public address");
        foreach (var url in new[] { "http://media.example/foo", "https://127.0.0.1/clip", "file:///secret", "https://user@media.example/clip",
            "https://host.local/", "https://media.example:9090/image", "https://media.example/foo\nbar" })
            RejectReview(() => BridgeDownload.Address(url));
        const string revision = "v1", url1 = "https://media.example/sound.wav", sourceURL = "https://media.example/artist/";
        RejectReview(() => Job("sound_download", new { revision, url = url1, sourceURL, licenseURL = "https://media.example/cc0" }, project));
        RejectReview(() => Job("image_download", new { revision, url = url1, sourceURL, name = "../outside" }, project));
        using var image = Job("image_download", new { revision, url = "https://media.example/pic.png", sourceURL }, project);
        using var sound = Job("sound_download", new { revision, url = url1, sourceURL, licenseURL = "https://creativecommons.org/publicdomain/zero/1.0/" }, project);
        var tmp = Directory.CreateTempSubdirectory("FoxRec-verify-media-");
        try
        {
            var vector = Path.Combine(tmp.FullName, "sample.svg");
            File.WriteAllText(vector, """<svg xmlns="http://www.w3.org/2000/svg"><script>bad</script></svg>""");
            RejectReview(() => BridgeDownload.CheckSvg(vector));
            File.WriteAllText(vector, """<svg xmlns="http://www.w3.org/2000/svg"><path d="M1,1 L4,4"/></svg>""");
            BridgeDownload.CheckSvg(vector);
            using var input = new SKBitmap(70, 25);
            input.Erase(SKColors.Orange);
            using var png = input.Encode(SKEncodedImageFormat.Png, 95);
            using var stream = new MemoryStream(png.ToArray());
            var dest = await BridgeDownload.ImportStream(image, tmp.FullName, stream, ct);
            using var decoded = SKBitmap.Decode(dest);
            Check(decoded.Width == 70 && decoded.GetPixel(10, 10) == SKColors.Orange, "download image conversion");
            string generated = project.Asset(project.Assets.First(a => a.Kind == "audio").File)!;
            await using var raw = File.OpenRead(generated);
            string wave = await BridgeDownload.ImportStream(sound, tmp.CreateSubdirectory("audio").FullName, raw, ct);
            Check(Imports.Inspect(wave, ct).Audio && PeakIndex.Read(wave, ct)?.Audible == true, "sound conversion");
            using var wrong = new MemoryStream(Encoding.UTF8.GetBytes("<html>not audio</html>"));
            try { await BridgeDownload.ImportStream(sound, tmp.CreateSubdirectory("bad").FullName, wrong, ct); throw new Exception("HTML treated as audio"); }
            catch (InvalidDataException) { }
        }
        finally { tmp.Delete(true); }
    }
}
