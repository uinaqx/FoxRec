using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

// Native device messages are append-only. Read every completed line so that
// an unrelated camera message never hides an earlier microphone failure.
internal sealed class CaptureJournal
{
    long offset;
    internal string[] Read(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return [];
            if (file.Length < offset) offset = 0;
            if (file.Length == offset) return [];
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            input.Position = offset;
            byte[] bytes = new byte[Math.Clamp(input.Length - offset, 0, 65536)];
            int length = input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length == 0) return [];
            int consumed = Array.LastIndexOf(bytes, (byte)'\n', length - 1) + 1;
            if (consumed == 0)
            {
                if (length == 65536) offset += length;
                return [];
            }
            offset += consumed;
            return Encoding.UTF8.GetString(bytes, 0, consumed).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}

internal sealed class MicrophoneNotice
{
    const long NoActivation = 0x08000000, ToolWindow = 0x80;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetExtendedStyle(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetExtendedStyle(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(System.Drawing.Point point, uint flags);

    internal enum State { Normal, Reconnecting, Lost }
    internal static State? Parse(string message) => message switch
    {
        "mic: device reconnected." => State.Normal,
        _ when message.StartsWith("mic: device interrupted", StringComparison.Ordinal) => State.Reconnecting,
        _ when message.StartsWith("mic: ", StringComparison.Ordinal) => State.Lost,
        _ => null
    };

    internal Window? Card { get; private set; }
    State current;
    internal void Dismiss()
    {
        var window = Card;
        Card = null;
        window?.Close();
    }

    internal void Show(State state)
    {
        if (current == state) return;
        current = state;
        Dismiss();
        if (state == State.Normal) return;
        bool retry = state == State.Reconnecting;
        string title = retry ? Text("麦克风连接中断", "Microphone disconnected") :
            Text("麦克风录音已停止", "Microphone recording stopped");
        string detail = retry
            ? Text("画面仍在录制。正在重连同一支麦克风，断开期间的讲话可能丢失。", "Video continues. Reconnecting to the same microphone. Speech during the interruption may be missing.")
            : Text("录制继续，后续讲话不会录入。请保存当前录制，检查设备和麦克风权限后再录。", "Recording continues without new microphone audio. Save this take and check the device and microphone permissions before recording again.");
        var body = new StackPanel { Width = 310 };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(SwiftViews.Shared.Icon("microphone", 17, DS.DestructiveInk));
        var subject = DS.Text(title, 15, DS.PrimaryText, FontWeights.SemiBold);
        subject.Margin = new Thickness(8, 0, 0, 0); head.Children.Add(subject); body.Children.Add(head);
        var info = DS.Text(detail, 12.5, DS.SecondaryText);
        info.TextWrapping = TextWrapping.Wrap; info.Margin = new Thickness(0, 9, 0, 12); body.Children.Add(info);
        var close = DS.PillButton(Text("知道了", "Dismiss"), Dismiss, id: "recorder.mic.dismiss");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        body.Children.Add(close);
        var surface = new Border { Child = body, CornerRadius = new CornerRadius(18), Padding = new Thickness(18),
            Background = DS.PanelSurface, BorderBrush = DS.Hairline, BorderThickness = new Thickness(1),
            Effect = DS.SoftShadow(), Margin = new Thickness(10) };
        var notice = new Window { Title = title, FontFamily = App.InterfaceFont,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false,
            Topmost = true, AllowsTransparency = true, Background = Brushes.Transparent, WindowStartupLocation = WindowStartupLocation.Manual,
            SizeToContent = SizeToContent.WidthAndHeight, Left = -31000, Top = -31000, Content = surface };
        AutomationProperties.SetAutomationId(notice, "recorder.mic.notice");
        AutomationProperties.SetName(notice, title + ". " + detail);
        AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Assertive);
        notice.Closed += (_, _) => { if (ReferenceEquals(Card, notice)) Card = null; };
        try
        {
            var handle = new WindowInteropHelper(notice).EnsureHandle();
            const int extendedStyle = -20;
            SetExtendedStyle(handle, extendedStyle, new IntPtr(GetExtendedStyle(handle, extendedStyle).ToInt64() | NoActivation | ToolWindow));
            if ((GetExtendedStyle(handle, extendedStyle).ToInt64() & NoActivation) == 0 ||
                !Desktop.SetWindowDisplayAffinity(handle, 0x11))
            {
                // The recording bar still carries the warning. Never put
                // a second, unprotected alert on a captured display.
                notice.Close();
                return;
            }
            var monitor = MonitorFromPoint(System.Windows.Forms.Cursor.Position, 2);
            var target = new Desktop.Source("", "monitor", monitor, default);
            notice.Loaded += (_, _) => Desktop.PositionOverlay(notice, target, topCenter: true);
            Card = notice;
            notice.Show();
            UIElementAutomationPeer.CreatePeerForElement(notice)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or COMException)
        {
            if (notice.IsVisible) notice.Close();
            Card = null;
        }
    }
}
