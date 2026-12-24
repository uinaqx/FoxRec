using System;
using static DogSC.L;

namespace DogSC;

// Mirror the recorder's two-window / burst policy. Time without new WGC
// content is intentionally absent from this calculation. A static screen
// can stay unchanged for minutes without a single failed capture.
internal sealed class CaptureHealth
{
    internal sealed record Warning(double Duration, int Accepted, int Missed, int Dropped, int Total)
    {
        internal int Recent => Missed + Dropped;
        internal double Fraction => Recent / (double)Math.Max(1, Accepted + Recent);
        internal string Title => Text("录屏出现丢帧", "Video frames missed");
        internal string[] Lines => [
            Text($"最近 {Duration:0.0} 秒漏采 {Missed} 帧，写入队列丢弃 {Dropped} 帧",
                $"Last {Duration:0.0} s · {Missed} missed at capture, {Dropped} dropped in queue"),
            Text($"同期有效采样 {Accepted} 次 · 丢帧比例 {Fraction:P1}",
                $"{Accepted} successful samples · {Fraction:P1} lost"),
            Text($"本次录制累计漏采或丢弃 {Total} 帧", $"{Total} missed or dropped in this recording"),
            Text("静止画面不触发提示。这些计数与录音无关。",
                "Static images do not trigger this warning. Audio is separate."),
            Text("若持续出现，建议降低录制分辨率或选择 30 FPS。", "If this continues, try a smaller region or 30 FPS.")
        ];
    }
    internal Warning? Current { get; private set; }
    int bad, healthy;

    // Each call represents a complete observation window of active time.
    // Ignore isolated misses, but keep the last warning until recovery.
    internal void Observe(double seconds, int sampled, int missed, int dropped, int total)
    {
        int lost = missed + dropped;
        if (lost == 0)
        {
            bad = 0;
            if (Current != null && ++healthy >= 5) { Current = null; healthy = 0; }
            return;
        }
        ++bad;
        healthy = 0;
        int accepted = Math.Max(0, sampled - dropped);
        if (Current != null || bad >= 2 || lost >= 3 || lost >= 2 && lost >= .05 * (accepted + lost))
            Current = new Warning(seconds, accepted, missed, dropped, total);
    }
    internal void Pause() => bad = 0;
}
