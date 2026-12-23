using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    BridgeRequest? handoff;
    SpeechEvidence? evidence;
    CancellationTokenSource? reviewOperation;

    void RevokeReview()
    {
        evidence = null;
        reviewOperation?.Cancel();
        if (handoff?.Running != true) handoff?.Dispose();
        handoff = null;
    }

    void ReviewRevisionChanged()
    {
        evidence = null;
        if (handoff == null || handoff.Running) return;
        bool shared = handoff.Ready;
        RevokeReview();
        if (shared && proposal == null) assistantMessage = "";
        if (sideMode == "ai") RenderSidePanel();
    }

    string QueueReview(string name, JsonElement args)
    {
        if (handoff is { Pending: true } or { Running: true }) throw new InvalidOperationException("A request is awaiting review.");
        var next = new BridgeRequest(name, args, doc!, revision, seek.Value);
        handoff?.Dispose(); handoff = next;
        OpenSide("ai");
        sideScroll?.ScrollToTop();
        return next.PendingReply();
    }

    bool ShowReviewCard(StackPanel body)
    {
        if (handoff is not { Pending: true } request) return false;
        var info = DS.Text(request.Summary, 12, DS.PrimaryText);
        info.TextWrapping = TextWrapping.Wrap;
        info.TextTrimming = TextTrimming.None;
        info.ToolTip = request.Name;
        var items = new List<UIElement> { info };
        if (request.FramePng is byte[] preview)
        {
            try
            {
                using var stream = new MemoryStream(preview, writable: false);
                var thumbnail = new System.Windows.Media.Imaging.BitmapImage();
                thumbnail.BeginInit();
                thumbnail.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                thumbnail.DecodePixelWidth = 520;
                thumbnail.StreamSource = stream;
                thumbnail.EndInit();
                thumbnail.Freeze();
                items.Add(new Image { Source = thumbnail, MaxHeight = 210, Stretch = System.Windows.Media.Stretch.Uniform });
                items.Add(DS.Text(Text("仅本机预览，尚未共享", "Local preview · not shared"), 11, DS.Highlight));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
            {
                request.Decline(failed: true);
                body.Children.Add(DS.InfoNote("shield", Text("预览已失效，请重新请求。", "Preview expired. Request a new frame.")));
                return true;
            }
        }
        if (request.Code is string code)
        {
            var source = Input(code, Text("动效源码", "Motion source"), true);
            source.IsReadOnly = true;
            items.Add(source);
            items.Add(DS.InfoNote("shield", Text("仅允许可信代码。将启动独立浏览器，在离线框架内执行脚本。",
                "Approve trusted code only. Scripts run in an offline frame in a separate browser.")));
        }
        if (request.Name is "audio_export" or "canvas_snapshot" or "html_preview")
            items.Add(DS.InfoNote("shield", Text("将向请求方提供临时文件的路径。路径可能含 Windows 用户名。对方可以复制内容。",
                "The client will receive a temporary file path which may contain your Windows user name. The client can copy this file.")));
        else if (request.IsSpeech)
            items.Add(DS.InfoNote("shield", Text("只共享本次请求的识别结果。外部助手可以保存或转发这些信息。",
                "The client can save or forward the approved speech data.")));
        body.Children.Add(DS.Section(Text("MCP 请求", "MCP request"), items.ToArray()));
        body.Children.Add(DS.PillButton(Text("关闭本机协作", "Turn off local MCP"), () => ToggleBridge(false), id: "assistant.review.revoke"));
        return true;
    }

    FrameworkElement ReviewActions(BridgeRequest request)
    {
        var actions = new Grid { Margin = new Thickness(10, 7, 10, 8) };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        var decline = DS.PillButton(Text("拒绝", "Decline"), () =>
        {
            if (handoff != request || !request.Pending) return;
            request.Decline(); assistantMessage = Text("已拒绝请求。", "Request declined."); RenderSidePanel();
        }, id: "assistant.review.decline");
        decline.Margin = new Thickness(0, 0, 5, 0);
        actions.Children.Add(decline);
        string action = request.Name switch
        {
            "media_import" => Text("选择文件…", "Choose files…"),
            "image_download" or "sound_download" => Text("下载并导入", "Download & import"),
            "html_create" => Text("渲染并插入", "Render & insert"),
            "html_update" => Text("运行并替换", "Run & replace"),
            "html_preview" when request.Code != null => Text("运行并共享", "Run & share"),
            "subtitles_align_to_speech" => Text("生成校时建议", "Suggest timing"),
            "canvas_snapshot" when request.FramePng == null => Text("本机预览", "Preview"),
            _ => Text("仅共享这一次", "Share once")
        };
        bool preview = request.Name == "canvas_snapshot" && request.FramePng == null;
        var accept = DS.PillButton(action, () =>
        {
            if (preview && request.FramePng != null) return;
            _ = AcceptReview(request);
        }, variant: preview ? "primary" : "quiet", id: preview ? "assistant.review.preview" : "assistant.review.accept");
        Grid.SetColumn(accept, 1); actions.Children.Add(accept);
        return actions;
    }

    async Task AcceptReview(BridgeRequest request)
    {
        if (!request.Pending || handoff != request || doc == null || bridge == null || operation != null ||
            pendingUndo != null || timelineDrag != null || recording || proposal != null || request.Revision != revision) return;
        var current = doc;
        var active = bridge;
        using var cancel = operation = reviewOperation = new CancellationTokenSource();
        try
        {
            request.Start();
            if (request.FramePng != null)
            {
                await request.WriteApprovedFrame(cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                if (handoff != request || bridge != active || request.Revision != revision) throw new OperationCanceledException();
                request.Complete(revision);
                assistantMessage = Text("已共享预览中的截图。", "The reviewed frame is now shared.");
                return;
            }
            string[] picked = [];
            if (request.Name == "media_import")
            {
                var picker = new OpenFileDialog { Multiselect = true, Filter = AssetFilter };
                if (picker.ShowDialog(this) != true) { request.Decline(); return; }
                picked = picker.FileNames;
            }
            cancel.Token.ThrowIfCancellationRequested();
            PausePlayer();
            var next = doc.Snapshot();
            using var imports = new Imports(next, cancel.Token);
            assistantMessage = Text("正在处理已确认的请求…", "Processing approved request…");
            RenderSidePanel();
            var cached = evidence;
            await Task.Run(() => request.Execute(next, imports, picked, cached, cancel.Token), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (handoff != request || active != bridge || current != doc || request.Revision != revision ||
                pendingUndo != null || timelineDrag != null || recording) throw new OperationCanceledException();
            operation = null;
            if (request.Name == "canvas_snapshot")
            {
                request.ReviewFrame();
                assistantMessage = "";
                sideScroll?.ScrollToTop();
                return;
            }
            if (request.Writes)
            {
                ClearSecondarySelection();
                Change(() => doc.Restore(next), retime: false);
                if (!ReferenceEquals(doc.Assets, next.Assets)) throw new IOException(Text("无法更新工程。", "Could not update the project."));
                imports.Commit();
            }
            request.Complete(revision);
            if (request.Transcript != null) evidence = request.Transcript.Evidence;
            if (request.Proposal != null) PublishBridgePlan(request.Proposal);
            else assistantMessage = request.Name == "subtitles_align_to_speech"
                ? Text("无需调整字幕时间。", "No timing changes needed.")
                : request.Writes ? Text("已更新项目素材。按 Ctrl+Z 撤销。", "Media updated. Undo with Ctrl+Z.")
                : Text("本次共享已就绪。关闭协作或继续编辑会清除结果。", "Shared result ready. Turn off MCP or edit to clear it.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested || handoff != request || request.Revision != revision)
        {
            request.Decline();
            if (handoff == request) assistantMessage = Text("已取消", "Cancelled");
        }
        catch (Exception error)
        {
            request.Decline(failed: true);
            // Only the editor shows error details. No file paths or service
            // responses are reflected through the local client protocol.
            if (handoff == request) assistantMessage = error.Message;
        }
        finally
        {
            if (handoff != request) request.Dispose();
            if (operation == cancel) operation = null;
            if (reviewOperation == cancel) reviewOperation = null;
            if (current == doc && IsLoaded) RenderSidePanel();
        }
    }
}
