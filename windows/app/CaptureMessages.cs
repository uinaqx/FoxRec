using System;
using System.IO;
using System.Linq;

namespace DogSC;

internal static class CaptureMessages
{
    // Keep native diagnostics intact on disk. Show the most useful action
    // in the selected UI language, including when an audio device changes.
    internal static string Explain(string line)
    {
        line = line.Trim();
        if (L.English) return line;
        if (line.StartsWith("mic: ") || line.StartsWith("system: ") || line.StartsWith("camera: "))
        {
            int colon = line.IndexOf(':');
            string label = line[..colon] switch { "mic" => "麦克风", "system" => "系统声音", _ => "摄像头" };
            string detail = line[(colon + 1)..].Trim();
            if (detail.StartsWith("device interrupted")) return label + "连接中断，正在重新连接同一设备。";
            if (detail == "device reconnected.") return label + "已重新连接。";
            return label + " · " + Explain(detail);
        }
        return line switch
        {
            "Windows Graphics Capture unavailable. Select compatibility mode for monitor or region capture." =>
                "系统屏幕捕获不可用。显示器和区域录制可以改用兼容模式。",
            "No frames from Windows Graphics Capture" => "系统未返回画面，请检查目标窗口是否最小化或受保护。",
            "Selected application audio unavailable. Other applications were not recorded." =>
                "无法启动所选应用录音。未录制其他应用的声音。请检查 Windows 音频服务或关闭系统声音后重试。",
            "Selected window has changed. Choose the window again." => "窗口已变更，请重新选择要录制的窗口。",
            "Explorer could not hide all requested desktop items." => "资源管理器未能隐藏全部指定项目，请检查桌面。",
            "Capture source closed. Recording saved." => "录制来源已关闭，已保存现有内容。",
            "Recording saved. Windows graphics cleanup is still pending." => "录制已保存，Windows 图形服务尚未完成清理。",
            "GPU colour self-test did not match. Using CPU conversion." => "显卡颜色校验未通过，已改用 CPU 转换。",
            "GPU colour conversion unavailable. Using CPU conversion." => "显卡颜色转换不可用，已改用 CPU。",
            "GPU colour readback failed. Using CPU conversion." => "显卡回读失败，已用 CPU 处理同一帧并继续录制。",
            "Monitor layout changed. Recording stopped and saved." => "显示器布局已变化，录制已停止并保存。",
            "Invalid source rectangle" or "Region no longer fits this display" => "区域已超出显示器范围，请重新框选。",
            "Low disk space. Recording stopped and saved." => "剩余磁盘空间不足，已停止录制并保存。",
            "Unable to save pointer data. Check disk space." => "无法保存光标数据，请检查磁盘空间。",
            "No screen frames were recorded." => "没有录到画面，请重新选择来源。",
            "NV12 input unavailable. Trying RGB32." => "当前编码器不支持 NV12 输入，已改用 RGB32 固定采样。",
            "HEVC encoder unavailable. Using H.264 for this recording." => "HEVC 不可用，本次录制已使用 H.264。",
            "Windows video encoder unavailable. Recording with software encoding." => "Windows 视频编码器不可用，已启用软件编码。",
            "Desktop copy failed. Check the selected monitor." => "无法读取桌面，请检查已选显示器。",
            "Selected camera unavailable" or "No frames from the camera" or "No camera recording was produced" or "Empty camera stream." =>
                "摄像头没有返回画面，请检查设备、系统隐私设置或其他应用是否正在占用摄像头。",
            "Camera disconnected. Captured frames saved." or "Camera read failed. Captured frames saved." => "摄像头连接中断，已保留录到的画面。",
            "Unsupported camera format" => "暂不支持这台摄像头的输出格式。",
            "Camera format changed. Saved previous frames." => "摄像头格式发生变化，已保存此前画面。",
            "Camera stopped sending frames." or "Camera stream ended." => "摄像头停止传输画面。",
            "Cannot finalize camera.mp4. Camera footage retained as camera-recording.mp4." => "请在工程文件夹查看已保留的 camera-recording.mp4。",
            "Missing tools/ffmpeg.exe" => "缺少 tools\\ffmpeg.exe，请完整解压安装包。",
            "Video encoder startup timed out." => "视频编码器启动超时，请检查系统负载。",
            "Video encoder finalization timed out." or "Capture finalize timed out. Check the recovered recording." =>
                "录制收尾超时，请在最近项目中检查可恢复的录制。",
            "Pause clock file is busy. Capture timing is preserved." => "计时文件暂时被占用，采集器仍按实际时间录制。",
            _ when line.EndsWith("See encoder.log.", StringComparison.Ordinal) => "视频编码失败，详细信息见工程目录中的 encoder.log。",
            _ => line
        };
    }

    internal static bool MayOfferDesktopRetry(string kind, bool compatibility, bool started, string reason) =>
        kind == "monitor" && !compatibility && !started &&
        (reason.Contains("Windows Graphics Capture unavailable", StringComparison.Ordinal) ||
         reason.Contains("No frames from Windows Graphics Capture", StringComparison.Ordinal) ||
         reason.Contains(" HRESULT ", StringComparison.Ordinal));

    internal static string Report(string folder)
    {
        string path = Path.Combine(folder, "capture.log");
        try
        {
            if (!File.Exists(path)) return "";
            return string.Join(Environment.NewLine, File.ReadLines(path).Where(line => !string.IsNullOrWhiteSpace(line)).TakeLast(3));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }
}
