using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static DogSC.L;

namespace DogSC;

internal sealed class RecordingDetails
{
    internal sealed record Section(string Title, List<(string Label, string Value)> Rows);
    internal List<Section> Sections { get; } = [];
    internal CadenceSpan[] Cadence { get; } = [];
    internal int Fps { get; }
    internal string Summary => string.Join(Environment.NewLine + Environment.NewLine, Sections.Select(section =>
        section.Title + Environment.NewLine + string.Join(Environment.NewLine, section.Rows.Select(r => r.Label + "  " + r.Value))));

    // Diagnostics are optional. Never paste the raw metadata of a project
    // into the clipboard. A corrupt sidecar must not block normal editing.
    static JsonElement Read(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > 16384 || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return default;
            using var json = JsonDocument.Parse(File.ReadAllBytes(file), new() { MaxDepth = 3 });
            return json.RootElement.Clone();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return default; }
    }
    static double Number(JsonElement data, string key) => data.ValueKind == JsonValueKind.Object &&
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var number) && number is >= 0 and < 1e15 ? number : 0;
    static string Label(JsonElement data, string key) => data.ValueKind == JsonValueKind.Object &&
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    static string Yes(bool value) => value ? Text("有", "Yes") : Text("无", "No");

    internal RecordingDetails(string folder, RecordingSource source)
    {
        bool Found(string file) => File.Exists(Path.Combine(folder, file));
        string seconds = Text("秒", "s");
        var version = typeof(Editor).Assembly.GetName().Version?.ToString(3);
        Sections.Add(new(Text("原始素材", "Original media"), [
            ("FoxRec", $"{version}  ·  {RuntimeInformation.ProcessArchitecture}"),
            (Text("尺寸和时长", "Frame size and length"), $"{source.Width} × {source.Height}  ·  {Editor.Timecode(source.Duration)}"),
            (Text("摄像头 / 光标", "Camera / pointer"), $"{Yes(Found("camera.mp4"))} / {Yes(Found("pointer.csv"))}"),
            (Text("系统声 / 麦克风", "System / microphone"), $"{Yes(Found("system.wav"))} / {Yes(Found("mic.wav"))}")
        ]));
        var video = Read(Path.Combine(folder, "capture-stats.json"));
        double duration = Number(video, "seconds");
        if (duration > .001 && Number(video, "submitted") is > 0 and var submitted)
        {
            string backend = Label(video, "source") switch { "gdi" => "GDI", "wgc" => "WGC", _ => "—" };
            string encoder = Label(video, "writer") switch { "ffmpeg" => "FFmpeg", "media-foundation" => "Media Foundation", _ => "—" };
            Sections.Add(new(Text("视频采集", "Video capture"), [
                (Text("采集与写入", "Capture and writer"), $"{backend}  ·  {encoder}"),
                (Text("平均提交 / 目标", "Submitted / target"), $"{submitted / duration:0.00} / {Number(video, "targetFps"):0} FPS"),
                (Text("提交帧数 / 采样数", "Submitted / sampled frames"), $"{submitted:0} / {Number(video, "samples"):0}"),
                (Text("画面更新 / 尺寸变化", "Source updates / resizes"), $"{Number(video, "updated"):0} / {Number(video, "resizes"):0}"),
                (Text("有效时长", "Active time"), $"{duration:0.000} {seconds}")
            ]));
            var stats = Sections[^1].Rows;
            bool Counter(string key, out long count)
            {
                count = 0;
                return video.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.Number &&
                    n.TryGetInt64(out count) && count is >= 0 and <= int.MaxValue;
            }
            if (Counter("inputWidth", out var iw) && Counter("inputHeight", out var ih) &&
                Counter("outputWidth", out var ow) && Counter("outputHeight", out var oh) &&
                (iw != ow || ih != oh) && ow == source.Width && oh == source.Height)
                stats.Add((Text("录制区域 → 写入尺寸", "Capture area → saved size"), $"{iw} × {ih} → {ow} × {oh}"));
            if (Label(video, "pixelFormat") is "nv12" or "rgb32" or "i420")
                stats.Add((Text("编码器输入", "Encoder input"), Label(video, "pixelFormat").ToUpperInvariant()));
            bool adaptive = Label(video, "timing") == "source";
            long omitted = 0;
            if ((!adaptive || Counter("omitted", out omitted)) && Counter("missed", out long skipped) &&
                Counter("writerDropped", out long lost) && Counter("samples", out long samples) &&
                samples - lost - omitted == submitted)
            {
                stats.Add((Text("画面时序", "Frame timing"), !adaptive ? Text("固定采样", "Fixed sampling")
                    : backend == "GDI" ? Text("合并静止帧 · VFR", "Merged desktop samples · VFR")
                    : Text("跟随源画面 · VFR", "Source timing · VFR")));
                if (adaptive && Counter("checkpoints", out long checkpoints))
                {
                    stats.Add((Text("省去重复帧 / 恢复帧", "Omitted / recovery frames"), $"{omitted} / {checkpoints}"));
                    if (Counter("updated", out long updates) && Counter("identical", out long identical) &&
                        updates >= identical && updates - identical + checkpoints == submitted + lost)
                    {
                        long pictures = updates - identical;
                        stats.Add((Text("内容帧 / 每秒变化", "Content frames / changes per second"),
                            $"{pictures} / {Math.Max(0, pictures - 1) / duration:0.00}"));
                        stats.Add((Text("相同更新 / 未更新", "Identical / no update"), $"{identical} / {Math.Max(0, samples - updates)}"));
                    }
                }
                stats.Add((Text("漏采 / 写入队列丢弃", "Missed / queue drops"), $"{skipped} / {lost}"));
                if (Counter("targetFps", out var rate) && rate is 30 or 60 && skipped + lost <= int.MaxValue)
                {
                    Fps = (int)rate;
                    Cadence = CadenceSpan.Load(folder, Fps, (int)samples, (int)submitted, (int)(skipped + lost));
                }
                if (Counter("buffersAllocated", out var allocations) && allocations > 0 && Counter("buffersReused", out var reused))
                    stats.Add((Text("缓冲区分配 / 复用", "Buffers allocated / reused"), $"{allocations} / {reused}"));
                if (backend == "WGC" && Counter("held", out var held) && held <= samples && Counter("lateArrivals", out var waited))
                {
                    stats.Add((Text("画面更新率", "Source updates"), $"{Number(video, "updated") / duration:0.00} / s"));
                    stats.Add((Text("等待到新画面 / 无更新", "Late updates / no updates"), $"{waited} / {held}"));
                    if (Counter("mapped", out var countMapped) && countMapped > 0 && countMapped == Number(video, "updated"))
                    {
                        if (Counter("gpuConverted", out var accelerated) && accelerated <= countMapped)
                            stats.Add((Text("GPU 转换 / 总回读", "GPU converted / total reads"), $"{accelerated} / {countMapped}"));
                        if (Counter("overlapped", out var pipelined) && pipelined > 0 && Counter("prefetched", out var prepared) && prepared >= pipelined)
                            stats.Add((Text("交错回读 / 预取", "Overlapped / prefetched"), $"{pipelined} / {prepared}"));
                        if (Number(video, "gpuTrialMs") is > 0 and var gpu && Number(video, "cpuTrialMs") is > 0 and var cpu)
                            stats.Add((Text("录前测速 · GPU / CPU", "Before capture · GPU / CPU"), $"{gpu:0.##} / {cpu:0.##} ms"));
                        if (video.TryGetProperty("gpuFallback", out var fallback) && fallback.ValueKind == JsonValueKind.True)
                            stats.Add((Text("转换路径", "Colour conversion"), Text("已切回 CPU", "Switched to CPU")));
                        string Cost(string key) => $"{Number(video, key + "Ms"):0.##} / " +
                            (Number(video, key + "P95Ms") >= 50 ? "≥50" : $"{Number(video, key + "P95Ms"):0.##}") + " ms";
                        stats.Add((Text("画面回读 · 均值 / P95", "Readback · mean / P95"), Cost("readback")));
                        stats.Add((Text("像素处理 · 均值 / P95", "Pixel processing · mean / P95"), Cost("convert")));
                    }
                }
                if (Counter("slowWrites", out var slow))
                    stats.Add((Text("跨帧写入次数 / 最长用时", "Slow submissions / longest"), $"{slow} / {Number(video, "maxWriteMs"):0.##} ms"));
                if (Number(video, "resourceSamples") > 0)
                    stats.Add((Text("采集进程 / 系统 CPU 峰值", "Recorder / system CPU peak"), $"{Number(video, "cpuPeak"):0.#}% / {Number(video, "systemCpuPeak"):0.#}%"));
                if (Counter("peakMiB", out var memory) && memory > 0)
                    stats.Add((Text("采集进程内存峰值", "Peak recorder memory"), $"{memory} MiB"));
            }
            if (backend == "GDI" && video.TryGetProperty("desktopRetries", out var count) &&
                count.ValueKind == JsonValueKind.Number && count.TryGetInt64(out var retries) && retries >= 0 && retries <= Number(video, "samples") &&
                video.TryGetProperty("desktopChangedOnRetry", out var fresh) && fresh.ValueKind == JsonValueKind.Number &&
                fresh.TryGetInt64(out var changed) && changed >= 0 && changed <= retries)
            {
                stats.Add((Text("桌面重读 / 采样点变化", "Desktop retries / changed samples"), $"{retries} / {changed}"));
                if (Counter("desktopSettling", out long waiting) && waiting <= retries &&
                    Counter("desktopChangedOnSettle", out long settled) && settled <= waiting)
                    stats.Add((Text("等待桌面刷新 / 再次变化", "Waited for desktop / changed again"), $"{waiting} / {settled}"));
            }
        }
        foreach (var (name, title) in new[] { ("mic", Text("麦克风", "Microphone")), ("system", Text("系统声", "System audio")) })
        {
            var data = Read(Path.Combine(folder, name + "-stats.json"));
            double rate = Number(data, "rate"), output = Number(data, "outputFrames"), input = Number(data, "inputFrames");
            if (rate is < 8000 or > 384000 || output < 1) continue;
            string gap = input == 0 ? "—" : $"{Math.Min(1, (Number(data, "deviceZeroFrames") + Number(data, "silentFrames")) / input):P2}";
            Sections.Add(new(title, [
                (Text("输出", "Output"), $"{rate / 1000:0.###} kHz  ·  {output / rate:0.000} {seconds}"),
                (Text("设备静音或零值", "Silent or zero input"), gap),
                (Text("补齐 / 裁去", "Inserted / trimmed"), $"{1000 * Number(data, "insertedFrames") / rate:0.#} / {1000 * Number(data, "discardedFrames") / rate:0.#} ms"),
                (Text("数据中断 / 时间戳异常", "Discontinuities / clock errors"), $"{Number(data, "discontinuities"):0} / {Number(data, "timestampErrors"):0}"),
                (Text("最长包间隔", "Longest packet interval"), $"{Number(data, "maxPacketGapMs"):0.#} ms")
            ]));
            if (name == "system" && Label(data, "scope") is "application" or "device")
                Sections[^1].Rows.Add((Text("录音范围", "Audio scope"), Label(data, "scope") == "application"
                    ? Text("所选应用及其子进程", "Selected app and children") : Text("输出设备全部声音", "All device audio")));
            if (data.TryGetProperty("firstPacketMs", out var wait) && wait.ValueKind == JsonValueKind.Number &&
                wait.TryGetDouble(out var ms) && ms is >= 0 and < 1e10)
                Sections[^1].Rows.Add((Text("首包等待", "First packet wait"), $"{ms:0.#} ms"));
            if (data.TryGetProperty("leadingPaddingFrames", out var pad) && pad.ValueKind == JsonValueKind.Number &&
                pad.TryGetInt64(out var frames) && frames >= 0 && frames <= output)
                Sections[^1].Rows.Add((Text("音轨开头补齐", "Leading padding"), $"{1000d * frames / rate:0.#} ms"));
        }
    }
}

internal sealed partial class Editor
{
    FrameworkElement SourceSummary(Clip clip)
    {
        var source = doc!.Source(clip);
        var name = DS.Text(source?.Name ?? doc.DisplayTitle, 12, DS.PrimaryText, FontWeights.Medium);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var line = new DockPanel();
        var arrow = views.Icon("chevron", 10, DS.SecondaryText);
        DockPanel.SetDock(arrow, Dock.Right); line.Children.Add(arrow);
        var stack = new StackPanel();
        stack.Children.Add(name);
        stack.Children.Add(DS.Text($"{source?.Width ?? doc.Width} × {source?.Height ?? doc.Height}  ·  {Timecode(source?.Duration ?? doc.Duration)}", 11, DS.SecondaryText));
        line.Children.Add(stack);
        var button = SwiftViews.Hit(Text("录制详情", "Recording details"), "editor.source.details", line, _ => ShowRecordingDetails(clip.SourceId));
        button.ToolTip = Text("查看原始素材、帧率和音频诊断", "Show source, frame rate and audio diagnostics");
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return button;
    }

    void ShowRecordingDetails(Guid id)
    {
        if (doc == null) return;
        var source = ProjectRecordings(doc).FirstOrDefault(s => s.Id == id);
        if (source == null) return;
        PausePlayer();
        var report = new RecordingDetails(doc.SourceFolder(id), source);
        var root = new StackPanel { Margin = new Thickness(20), Background = DS.PanelSurface };
        var heading = DS.Text(source.Name, 17, DS.PrimaryText, FontWeights.SemiBold);
        heading.TextTrimming = TextTrimming.CharacterEllipsis; heading.Margin = new Thickness(0,0,0,12);
        root.Children.Add(heading);
        var rows = new StackPanel();
        var scroll = new ScrollViewer { Content = rows, MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 220, 180, 550),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        root.Children.Add(scroll);
        var dialog = Dialog(this, Text("录制详情", "Recording details"), root, Math.Min(486, SystemParameters.WorkArea.Width - 24));
        var inspect = DS.PillButton(Text("逐帧检查原片", "Inspect decoded frames"),
            () => { dialog.Close(); InspectSourceFrames(id); }, "film", id: "details.inspect");
        inspect.Margin = new Thickness(0, 0, 0, 10);
        inspect.ToolTip = Text("解码原片，检查重复帧和时间戳", "Check adjacent repeats and timestamps in the original");
        rows.Children.Add(inspect);
        if (report.Cadence.Length > 0)
        {
            var chart = new CadenceChart(report.Cadence, report.Fps, span =>
            {
                if (span.EditTime(doc, id, report.Fps) is { } time) { dialog.Close(); JumpTo(time); }
                else MessageBox.Show(dialog, Text("该时段已被裁掉，或只在叠加轨中使用。",
                    "This section is trimmed out or used only in an overlay."), "FoxRec", MessageBoxButton.OK, MessageBoxImage.Information);
            });
            rows.Children.Add(chart.Panel());
        }
        foreach (var section in report.Sections)
        {
            var values = new List<UIElement>();
            foreach (var (label, value) in section.Rows)
            {
                var line = new DockPanel();
                var data = DS.Text(value, 12.5, DS.PrimaryText, FontWeights.Medium);
                data.MaxWidth = 208; data.TextTrimming = TextTrimming.CharacterEllipsis; data.ToolTip = value;
                DockPanel.SetDock(data, Dock.Right); line.Children.Add(data);
                var key = DS.Text(label, 12, DS.SecondaryText);
                key.TextWrapping = TextWrapping.Wrap; line.Children.Add(key);
                values.Add(line);
            }
            rows.Children.Add(DS.Section(section.Title, [..values]));
        }
        rows.Children.Add(DS.InfoNote("info", report.Sections.Count == 1
            ? Text("此素材没有录制统计。导入的视频和旧版录制可能仅有媒体信息。", "No capture counters. Imports and older recordings may only have media information.")
            : Text("静止时会沿用上一帧，更新率不等于写入帧率。漏采指错过的采样时点，写入队列丢弃指编码跟不上时被替换的帧。设备静音也会产生零值。",
                "Static content can reuse an image. Missed counts sampling deadlines. Queue drops count images replaced before encoding. Silent devices can send zeroes.")));
        var footer = new DockPanel { Margin = new Thickness(0,12,0,0) };
        var close = DS.PillButton(Text("关闭", "Close"), dialog.Close, variant: "primary", id: "details.close");
        close.Width = 88; DockPanel.SetDock(close, Dock.Right); footer.Children.Add(close);
        var copy = DS.PillButton(Text("复制技术摘要", "Copy diagnostics"), () =>
        {
            try { Clipboard.SetText(report.Summary); dialog.Close(); ShowToast(Text("摘要已复制", "Diagnostics copied")); }
            catch (Exception ex) { Error(ex); }
        }, "paste", id: "details.copy");
        copy.ToolTip = Text("仅复制统计数据，不含素材名称、设备名称和路径", "Only counters and format information. Names and paths are excluded.");
        copy.Margin = new Thickness(0,0,10,0);
        copy.Width = 145;
        footer.Children.Add(copy);
        footer.Children.Add(DS.PillButton(Text("原片快速导出…", "Quick original MP4…"),
            () => { dialog.Close(); SaveTake(source); }, "download", id: "details.original"));
        root.Children.Add(footer);
        dialog.PreviewKeyDown += (_,e) => { if (e.Key == Key.Escape) dialog.Close(); };
        dialog.ShowDialog();
    }
}
