using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace DogSC;

internal sealed partial class Editor
{
    internal async Task ShowExampleReview(double time)
    {
        var copy = doc!.Snapshot();
        var args = JsonSerializer.SerializeToElement(new { time, maxDimension = 720, revision });
        var request = handoff = new BridgeRequest("canvas_snapshot", args, copy, revision, time);
        request.Start();
        using var batch = new Imports(copy, default);
        await Task.Run(() => request.Execute(copy, batch, [], null, default));
        request.ReviewFrame();
        OpenSide("ai");
        sideScroll?.ScrollToTop();
    }
    internal void ClearExampleReview() => RevokeReview();

    async Task CheckReviewPanel(string output)
    {
        // The stdio client has queued an original-frame request. Refuse it
        // using the live WPF controls, then authorize only a composited frame.
        static async Task<JsonElement> Call(string name, object arguments) =>
            JsonSerializer.Deserialize<JsonElement>(await LocalBridge.Request(JsonSerializer.Serialize(new { name, arguments })));
        if (handoff is not { Pending: true } first || first.Value("view") != "source") throw new Exception("Missing source review");
        ClickUi(this, "assistant.review.decline");
        var refusal = await Call("review_result", new { requestId = first.Id });
        if (refusal.GetProperty("status").GetString() != "declined" || refusal.GetProperty("result").ValueKind != JsonValueKind.Null)
            throw new Exception("Refused snapshot returned content");
        var next = await Call("canvas_snapshot", new { revision, time = .1, maxDimension = 320 });
        var requestId = next.GetProperty("requestId").GetString();
        if (requestId == first.Id || next.GetProperty("status").GetString() != "pending") throw new Exception("No fresh review");
        try { await Call("review_result", new { requestId = first.Id }); throw new Exception("Stale request remained readable"); }
        catch (InvalidDataException) { }
        try { await Call("audio_export", new { revision }); throw new Exception("Pending approval was replaced"); }
        catch (InvalidDataException) { }
        double playhead = seek.Value;
        string savedRevision = revision;
        CaptureUi((System.Windows.FrameworkElement)Content, Path.Combine(output, "mcp-share.png"));
        ClickUi(this, "assistant.review.preview");
        for (int j = 0; reviewOperation != null && j < 400; j++) await Task.Delay(50);
        var local = await Call("review_result", new { requestId });
        if (local.GetProperty("status").GetString() != "pending" || local.GetProperty("result").ValueKind != JsonValueKind.Null ||
            handoff?.FramePng == null || File.Exists(handoff.PreviewPath)) throw new Exception("Local preview leaked or missing " + assistantMessage);
        var reviewed = handoff.FramePng;
        CaptureUi((System.Windows.FrameworkElement)Content, Path.Combine(output, "mcp-preview.png"));
        ClickUi(this, "assistant.review.accept");
        for (int j = 0; reviewOperation != null && j < 400; j++) await Task.Delay(50);
        var response = await Call("review_result", new { requestId });
        if (response.GetProperty("status").GetString() != "ready") throw new Exception("Snapshot failed " + assistantMessage);
        string file = response.GetProperty("result").GetProperty("path").GetString()!;
        if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(reviewed)) throw new Exception("Image changed after review");
        using (var image = SKBitmap.Decode(file))
        {
            if (image.Width > 320 || image.Height > 320 || image.Width < 1 || image.Height < 1 ||
                playhead != seek.Value || revision != savedRevision) throw new Exception("Snapshot size or timeline state");
        }
        ClickUi(this, "assistant.review.clear");
        if (File.Exists(file)) throw new Exception("Snapshot file was retained");
        if (handoff != null || evidence != null) throw new Exception("Snapshot request was retained");
        try { await Call("review_result", new { requestId }); throw new Exception("Revoked snapshot returned content"); }
        catch (InvalidDataException) { }

        // Check two distinct exits after an in-memory preview. Neither a
        // refusal nor disabling the pipe may ever turn it into a disk file.
        foreach (string command in new[] { "assistant.review.decline", "assistant.review.revoke" })
        {
            await Call("canvas_snapshot", new { revision, time = .1, maxDimension = 192 });
            var preview = handoff ?? throw new Exception("Review not available");
            ClickUi(this, "assistant.review.preview");
            for (int j = 0; reviewOperation != null && j < 400; j++) await Task.Delay(50);
            if (!preview.Pending || preview.FramePng == null || preview.PreviewPath == null)
                throw new Exception("Preview did not become ready");
            string target = preview.PreviewPath;
            UpdateLayout();
            var positions = Buttons(this).Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b)
                is "assistant.review.decline" or "assistant.review.accept").Select(b => b.TranslatePoint(new System.Windows.Point(), this)).ToArray();
            if (positions.Length != 2 || Math.Abs(positions[0].Y - positions[1].Y) > 1 ||
                positions.Any(pt => pt.X < 0 || pt.Y < 0 || pt.Y + 31 > ActualHeight))
                throw new Exception("Review choices not visible together");
            ClickUi(this, command);
            if (File.Exists(target) || preview.FramePng != null || Directory.Exists(Path.GetDirectoryName(target)))
                throw new Exception("Refused or revoked preview was retained");
        }
        if (bridge != null || handoff != null) throw new Exception("Review bridge did not close");
        ToggleBridge(true);
        if (bridge == null) throw new Exception("Could not resume local collaboration");
    }
}

internal static partial class Verification
{
    static async Task CheckMotionRequests(string folder, string page, string movie, string source, CancellationToken ct)
    {
        string path = Directory.CreateDirectory(Path.Combine(folder, "reviewed")).FullName;
        Tools.Run(["-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=c=blue:s=320x180:r=30:d=1",
            "-c:v", "libx264", Path.Combine(path, "screen.mp4")], ct);
        var project = Project.Create(path);
        using var batch = new Imports(project, ct);
        var old = batch.ImportAsset(source, fields: new() { ["label"] = "Keep" }, deferMotion: true,
            elementEdits: new() { ["#art"] = new() { Hidden = true } });
        File.Copy(movie, Path.Combine(path, "initial.mov"));
        project.Assets[0] = old with { Rendered = "initial.mov" };
        var layer = new Layer { Kind = "html", Start = .1, End = .5, AssetId = old.Id };
        project.Layers.Add(layer);
        const string revision = "v1";
        using var update = Job("html_update", new { revision, id = layer.Id, html = page.Replace("#2255FF", "#FF6600") }, project);
        update.Start();
        await Task.Run(() => update.Execute(project, batch, [], null, ct), ct);
        update.Complete(revision);
        var after = project.Assets.Single();
        Check(after.File != old.File && after.Id == old.Id && old.Name == after.Name && after.Fields!["label"] == "Keep" &&
            after.Fields["ink"] == "#FF6600" && after.ElementEdits!["#art"].Hidden && File.ReadAllText(project.Asset(old.File)!) == page &&
            layer.Start == .1 && layer.End == .5, "motion identity or user fields lost");
        foreach (bool inline in new[] { false, true })
        {
            using var preview = Job("html_preview", inline ? (object)new { revision, html = page, times = new[] { .0, .25 } }
                : new { revision, id = old.Id, times = new[] { .0, .25 } }, project);
            preview.Start();
            await preview.Execute(project, batch, [], null, ct);
            preview.Complete(revision);
            var frames = Result(preview).GetProperty("result").GetProperty("frames");
            using var start = SKBitmap.Decode(frames[0].GetProperty("path").GetString()!);
            using var end = SKBitmap.Decode(frames[1].GetProperty("path").GetString()!);
            Check(start.Width == 1280 && start.Height == 720 && start.GetPixel(80, 90).Alpha == 255 && end.GetPixel(80, 90).Alpha == 0 &&
                (inline ? start.GetPixel(80, 90).Blue > 240 : start.GetPixel(80, 90).Red > 240), "rendered or inline motion timing");
        }
        using var insert = Job("html_create", new { revision, html = page, start = .65, name = "New title", placement = "main" }, project);
        insert.Start();
        await Task.Run(() => insert.Execute(project, batch, [], null, ct), ct);
        insert.Complete(revision);
        var added = Result(insert).GetProperty("result").GetProperty("assetId").GetGuid();
        Check(added != old.Id && Math.Abs(project.Length - 1.4) < .001 &&
            project.Layers.Any(l => l.MainGroup != null && l.AssetId == added && Math.Abs(l.Start - .65) < .001),
            "motion insertion in the primary track");
        using var image = Job("image_download", new { revision, url = "https://media.example/art.svg", sourceURL = "https://media.example/art" }, project);
        using var data = new MemoryStream(Encoding.UTF8.GetBytes("""<svg viewBox="0 0 100 100" xmlns="http://www.w3.org/2000/svg"><rect width="100" height="100" fill="#20E080"/></svg>"""));
        string png = await BridgeDownload.ImportStream(image, path, data, ct);
        using var vector = SKBitmap.Decode(png);
        Check(vector.GetPixel(640, 360).Green > 200 && vector.GetPixel(20, 20).Alpha == 0, "SVG transparency or color");
    }
}
