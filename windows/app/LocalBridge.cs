using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static DogSC.L;

namespace DogSC;

// Session-only bridge. The editor creates the pipe only after the user opts in.
// Project media stays private. Separate review is required for each
// temporary export, speech analysis, import and external motion page.
internal sealed class LocalBridge : IDisposable
{
    static readonly string PipeName = "FoxRec-Editor-" + Process.GetCurrentProcess().SessionId;
    const int Maximum = 2 * 1024 * 1024;
    internal static bool Fits(string text) => JsonSerializer.SerializeToUtf8Bytes(new { result = text }).Length <= Maximum;
    readonly CancellationTokenSource lifetime = new();
    readonly NamedPipeServerStream pipe;
    public LocalBridge(Func<string, Task<string>> handle)
    {
        pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _ = Serve(handle);
    }
    public void Dispose()
    {
        lifetime.Cancel(); pipe.Dispose(); lifetime.Dispose();
    }
    static async Task<string> Read(Stream stream, CancellationToken token)
    {
        var length = new byte[4];
        await stream.ReadExactlyAsync(length, token);
        int n = BitConverter.ToInt32(length);
        if (n <= 0 || n > Maximum) throw new InvalidDataException("Invalid message length");
        var data = new byte[n];
        await stream.ReadExactlyAsync(data, token);
        return Encoding.UTF8.GetString(data);
    }
    static async Task Write(Stream stream, string message, CancellationToken token)
    {
        byte[] data = Encoding.UTF8.GetBytes(message);
        if (data.Length > Maximum) throw new InvalidDataException("Message too long");
        await stream.WriteAsync(BitConverter.GetBytes(data.Length), token);
        await stream.WriteAsync(data, token);
        await stream.FlushAsync(token);
    }
    async Task Serve(Func<string, Task<string>> handle)
    {
        var token = lifetime.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                string request = await Read(pipe, timeout.Token).ConfigureAwait(false);
                string response;
                try { response = JsonSerializer.Serialize(new { result = await handle(request).ConfigureAwait(false) }); }
                catch (Exception e) { response = JsonSerializer.Serialize(new { error = e.Message }); }
                if (Encoding.UTF8.GetByteCount(response) > Maximum)
                    response = JsonSerializer.Serialize(new { error = "Response too large. Request a smaller page." });
                await Write(pipe, response, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException) { }
            finally
            {
                try { if (pipe.IsConnected) pipe.Disconnect(); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        }
    }

    internal static async Task<string> Request(string json)
    {
        using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        try { await client.ConnectAsync(1200, timeout.Token); }
        catch (TimeoutException) { throw new IOException("Enable MCP in the active FoxRec project's AI panel."); }
        await Write(client, json, timeout.Token);
        using var response = JsonDocument.Parse(await Read(client, timeout.Token));
        if (response.RootElement.TryGetProperty("error", out var error)) throw new InvalidDataException(error.GetString());
        return response.RootElement.GetProperty("result").GetString()!;
    }

    internal static int RunStdio()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var schemas = JsonSerializer.Deserialize<JsonElement[]>("""
            [
              {"name":"read_timeline","description":"Read the active FoxRec timeline, segment and caption times, playhead and revision. No file paths or media.",
               "inputSchema":{"type":"object","properties":{},"additionalProperties":false}},
              {"name":"propose_edits","description":"Send an edit proposal for human review. The editor applies nothing until confirmed. Use the revision from read_timeline. All times are seconds on the unedited timeline. For sound, use text click/tick/pop/ding/whoosh/swoosh_down/riser/hit/boom/glitch/chime/shimmer/tone/typing/shutter/rise/bell, start, end and amount for pitch. Narrate speaks plain text at start. For editable graphics use kind graphic with start, end (0.4 to 20 s), style and title in text. Optional subtitle, badge, #RRGGBB accent. No scripts.",
               "inputSchema":{"type":"object","required":["revision","summary","operations"],"properties":{
                 "revision":{"type":"string"},"summary":{"type":"string"},
                 "operations":{"type":"array","items":{"type":"object","required":["kind"],"properties":{
                   "kind":{"type":"string","enum":["solid","graphic","cut","zoom","3d","marker","title","spotlight","blur","pixelate","caption","translate","correct","duck","level","sound","narrate"]},
                   "start":{"type":"number"},"end":{"type":"number"},"amount":{"type":"number","description":"For solid cards, duration in seconds, 0.05 to 3600. Use accent for #RRGGBB, default black."},"text":{"type":"string"},
                   "style":{"type":"string","enum":["step","lower","keys","chapter","idea","stat","quote","presenter","countdown","end"]},
                   "subtitle":{"type":"string"},"badge":{"type":"string"},"accent":{"type":"string"},
                   "cue":{"type":"integer","minimum":1},"x":{"type":"number","minimum":0,"maximum":1},"y":{"type":"number","minimum":0,"maximum":1}
                 }}}}}}
            ]
            """)!.Concat(BridgeCatalog.Definitions.Values).ToArray();
        bool initialized = false;
        while (input.ReadLine() is { } line)
        {
            object? id = null;
            void Reply(object value) => output.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result = value }));
            void Fail(int code, string message) => output.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message } }));
            try
            {
                if (line.Length > Maximum) { Fail(-32600, "Message too long"); continue; }
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("id", out var rid)) continue;
                id = rid.Clone();
                string method = root.GetProperty("method").GetString() ?? "";
                var args = root.TryGetProperty("params", out var request) ? request : default;
                if (method == "initialize")
                {
                    string? requested = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("protocolVersion", out var v) ? v.GetString() : null;
                    string version = requested is "2024-11-05" or "2025-03-26" or "2025-06-18" ? requested : "2025-11-25";
                    Reply(new { protocolVersion = version, capabilities = new { tools = new { } }, serverInfo = new { name = "FoxRec", version = "1.0" } });
                    initialized = true;
                }
                else if (method == "ping") Reply(new { });
                else if (!initialized) Fail(-32600, "Initialize first");
                else if (method == "tools/list") Reply(new { tools = schemas });
                else if (method == "tools/call")
                {
                    try
                    {
                        string result = Request(args.GetRawText()).GetAwaiter().GetResult();
                        Reply(new { content = new[] { new { type = "text", text = result } } });
                    }
                    catch (Exception e) { Reply(new { isError = true, content = new[] { new { type = "text", text = e.Message } } }); }
                }
                else Fail(-32601, "Method not found");
            }
            catch (JsonException) { Fail(-32700, "Parse error"); }
            catch (Exception) { Fail(-32600, "Invalid request"); }
        }
        return 0;
    }
}

internal sealed partial class Editor
{
    LocalBridge? bridge;
    bool sharePointer;
    string revision = Guid.NewGuid().ToString("N");

    void ToggleBridge(bool enable)
    {
        RevokeReview(); bridge?.Dispose(); bridge = null; sharePointer = false;
        if (enable)
        {
            try
            {
                bridge = new LocalBridge(json => Dispatcher.InvokeAsync(() => HandleBridge(json)).Task.Unwrap());
                ShowToast(Text("已允许本机会话访问时间线。", "Local timeline sharing enabled."));
            }
            catch (Exception e) { Error(e); }
        }
        RenderSidePanel();
    }
    async Task<string> HandleBridge(string request)
    {
        if (bridge == null || doc == null)
            throw new InvalidOperationException("Editor is not ready.");
        using var message = JsonDocument.Parse(request);
        string tool = message.RootElement.GetProperty("name").GetString() ?? "";
        var args = message.RootElement.TryGetProperty("arguments", out var options) ? options : JsonSerializer.SerializeToElement(new { });
        if (tool is not ("read_timeline" or "propose_edits")) BridgeCatalog.CheckArguments(tool, args);
        if (tool == "review_result")
        {
            if (handoff == null || !handoff.Running && handoff.Revision != revision)
                throw new InvalidDataException("Missing or expired request.");
            return handoff.Read(args);
        }
        if (operation != null || recording || pendingUndo != null || timelineDrag != null)
            throw new InvalidOperationException("Editor is not ready.");
        if (tool == "pointer_events")
        {
            if (!sharePointer) throw new InvalidOperationException("Cursor sharing is off. Enable it separately in the MCP section.");
            var active = bridge;
            string current = revision;
            var contents = await BridgeCatalog.Pointers(doc, current, args);
            if (!sharePointer || !ReferenceEquals(active, bridge) || current != revision || operation != null ||
                pendingUndo != null || timelineDrag != null || recording)
                throw new InvalidDataException("Project or sharing permissions changed. Request a new page.");
            return contents;
        }
        if (tool is "read_timeline" or "project_summary" or "timeline_get" or "timeline_inspect" or
            "subtitles_get" or "settings_get" or "media_list" or "app_help" or "template_read")
            return BridgeCatalog.Read(tool, args, doc, revision, seek.Value);
        if (args.GetProperty("revision").GetString() != revision) throw new InvalidDataException("Timeline changed. Read the timeline again.");
        if (proposal != null) throw new InvalidOperationException("A proposal is already pending review.");
        if (handoff?.Pending == true) throw new InvalidOperationException("A request is awaiting review.");
        if (tool == "html_create")
        {
            args = BridgeCatalog.AnchorMotion(args, handoff, revision);
            if (args.TryGetProperty("html", out _) || args.TryGetProperty("placement", out var target) && target.ValueEquals("main"))
                return QueueReview(tool, args);
        }
        if (BridgeRequest.Recognizes(tool)) return QueueReview(tool, args);
        var result = tool switch
        {
            "propose_edits" => EditPlan.Parse(args.GetRawText(), doc),
            "subtitles_set_from_words" => BridgeCatalog.FromWords(handoff, args, doc, revision),
            _ => BridgeCatalog.Propose(tool, args, doc)
        };
        return PublishBridgePlan(result);
    }

    string PublishBridgePlan(EditPlan result)
    {
        if (result.Operations.Count == 0) throw new InvalidDataException("Empty proposal.");
        proposal = result;
        appliedRevision = null; appliedUndo = null;
        lastEngine = "MCP"; lastRequest = Text("复核本机 MCP 方案", "Review local MCP proposal"); shownTurn = null;
        assistantMessage = Text("来自本机 MCP 客户端 · ", "Local MCP proposal · ") + result.Summary;
        proposalBase = JsonSerializer.SerializeToUtf8Bytes(doc, FastUndoJson);
        OpenSide("ai");
        return "Pending user review in FoxRec.";
    }
}
