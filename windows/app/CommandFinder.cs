using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    sealed record FinderItem(string Id, string Title, string Key, string Index, Action? Run, Caption? Cue = null);

    // Accept plain seconds, mm:ss.s, h:mm:ss.s and signed relative jumps.
    // Do not treat 1:70 or out-of-range timecodes as valid destinations.
    static double? FindTime(string query, double now, double end)
    {
        query = query.Trim().Replace('：', ':').Replace(',', '.').Replace('−', '-');
        if (query.Length == 0) return null;
        bool relative = query[0] is '+' or '-';
        double sign = query[0] == '-' ? -1 : 1;
        string[] parts = (relative ? query[1..] : query).Split(':');
        if (parts.Length > 3) return null;
        double value = 0;
        for (int i = 0; i < parts.Length; ++i)
        {
            if (!double.TryParse(parts[i], i == parts.Length - 1 ? NumberStyles.AllowDecimalPoint : NumberStyles.None,
                CultureInfo.InvariantCulture, out double amount) || !double.IsFinite(amount) ||
                amount < 0 || i != 0 && amount >= 60) return null;
            value = value * 60 + amount;
        }
        value = relative ? now + sign * value : value;
        return value >= 0 && value <= end ? value : null;
    }

    List<FinderItem> FinderCommands()
    {
        var items = new List<FinderItem>();
        void Add(string id, string cn, string en, string key, Action run, string tags = "") =>
            items.Add(new(id, Text(cn, en), key, $"{cn} {en} {key} {tags}", run));
        if (doc is { } p && Index >= 0)
        {
            Add("capture", "录制详情与帧率", "Recording details and frame rate", "",
                () => ShowRecordingDetails(p.Clips[Index].SourceId), "掉帧 重复帧 fps 60 lost dropped repeated frames diagnostics");
            Add("inspect.source", "逐帧检查原片", "Inspect decoded source frames", "",
                () => InspectSourceFrames(p.Clips[Index].SourceId), "帧率 帧间隔 重复帧 时间戳 60 fps duplicates holds jitter PTS VFR");
            Add("frame", "复制当前帧到剪贴板", "Copy frame to clipboard", "Ctrl+Shift+C", CopyCurrentFrame, "截图 screenshot");
            Add("export", "导出视频", "Export video", "Ctrl+E", () => ExportDialog(), "mp4 HEVC H.264 4k");
            Add("loop", "循环播放选区或片段", "Loop range or clip", "Ctrl+L", ToggleLoop, "repeat");
            Add("stats", "显示或隐藏预览统计", "Show or hide preview stats", "Ctrl+Shift+F", TogglePreviewStats, "跳帧 fps wpf");
            var clip = p.Clips[Index];
            if (!clip.Frozen && !clip.PrimaryCamera && System.IO.File.Exists(p.Track(clip, "camera.mp4")))
                Add("sync.camera", "摄像头同步轨", "Camera sync lane", "", () => ToggleSyncLane(clip, false), "口型 drift lip sync");
            if (!clip.Frozen && System.IO.File.Exists(p.Track(clip, "mic.wav")))
                Add("sync.mic", "麦克风同步轨", "Microphone sync lane", "", () => ToggleSyncLane(clip, true), "声音 延迟 drift audio");
            Add("split", "在播放头处分割", "Split at playhead", "S", SplitSelection, "切割 cut");
            Add("zoom", "添加缩放运镜", "Add zoom motion", "Z",
                () => ZoomScreen(new Point(still.ActualWidth / 2, still.ActualHeight / 2), 120), "滚轮 放大 手动 wheel zoom at playhead");
            if (ExamplePath() != null)
                Add("practice", "练习拖动和运镜", "Practice moving and zooming", "", OpenPractice, "教程 示例 滚轮 tutorial sample");
            if (!clip.IsGap)
                Add("place", "移动片段到指定时间", "Move clip to time", "", () => MoveToDialog(Index), "位置 移动片段 拖动 放置 place position");
            if (p.Clips.Any(c => c.IsGap))
                Add("close.gaps", "合拢全部空白", "Close all gaps", "", () => CloseSpaces(true), "删除空白 remove empty time");
            if (p.FrontVideo(seek.Value) != null)
                Add("videozoom", "放大叠加视频", "Zoom overlay video", "", () => AddEffect(EffectKind.Motion, videoZoom: true));
            Add("3d", "添加 3D 运镜", "Add 3D screen motion", "", () => AddEffect(EffectKind.Motion, threeD: true), "透视 perspective tilt");
            Add("marker", "添加标记", "Add marker", "M", AddMarker, "chapter 章节");
            Add("freeze", "定格画面", "Freeze frame", "F", FreezeSelection);
            Add("fit", "时间线缩放至全片", "Fit timeline", "Ctrl+0", () => ZoomAt(1));
            Add("timeline.frames", "逐帧刻度与全片视图", "Toggle frame view", "Shift+Z", FrameView, "precision zoom timeline");
            Add("restore", "恢复默认工作区", "Reset workspace layout", "", ResetPanes, "轨道 track");
            Add("full", "全屏预览", "Full-screen preview", "F11", FullScreenReview);
            Add("in", "设置入点", "Set in point", "I", () => MarkRange(true));
            Add("out", "设置出点", "Set out point", "O", () => MarkRange(false));
            if (Range != null) Add("clear", "清除范围", "Clear range", "", ClearRange);
            Add("titles", "添加文字", "Add text", "", () => NewLayer("title"));
            Add("blur", "添加模糊", "Add blur", "", () => NewLayer("blur"), "隐私 privacy");
            Add("mosaic", "添加马赛克", "Add pixelation", "", () => NewLayer("pixelate"), "打码 隐私 privacy mosaic");
            Add("focus", "添加聚光", "Add spotlight", "", () => NewLayer("spotlight"), "focus");
            Add("captions", "打开字幕面板", "Show captions", "", () => OpenSide("captions"), "subtitles");
            Add("caption", "添加字幕", "Add caption", "", NewCaption, "subtitle");
            Add("srt", "导入字幕", "Import captions", "", ImportSrt, "SRT subtitles");
            Add("ai", "打开剪辑助手", "Show editing assistant", "Ctrl+K", () => OpenSide("ai"), "ai");
            Add("motion", "动效模板", "Motion templates", "", MotionGallery, "HTML");
            Add("assets", "导入素材", "Import media", "Ctrl+I", () => PickAssets());
            Add("merge", "合并录屏或视频", "Append recording or video", "Ctrl+Alt+I", AppendRecording, "merge");
            Add("clip", "导出选中主片段范围", "Export selected clips", "Alt+X", () => ExportDialog(selectedClips: true));
            Add("gif", "导出 GIF", "Export GIF", "", () => ExportDialog("gif"), "动图");
            Add("png", "保存当前帧", "Save current frame", "Ctrl+Shift+E", () => ExportDialog("frame"), "导出 图片 PNG export screenshot");
            Add("audio", "导出音频", "Export audio", "", () => ExportDialog("audio"), "M4A");
            Add("wave-scope", includeSoundLanes ? "主轨波形仅显示片段声音" : "主轨波形包含独立音轨",
                includeSoundLanes ? "Show clip audio only in primary waveform" : "Include audio lanes in primary waveform",
                "", () => ShowSoundLanes(!includeSoundLanes), "waveform voiceover 配音 旁白 音频 波形");
            Add("source", "导出原始工程", "Export source project", "", () => ExportDialog("source"), "backup 备份");
            Add("original", "原片快速导出", "Quick original MP4", "", () =>
                SaveTake(ProjectRecordings(p).First(take => take.Id == p.Clips[Index].SourceId)), "无损 转封装 remux stream copy");
            Add("save", "保存项目", "Save project", "Ctrl+S", () => { if (FlushSave(true)) ShowToast(Text("项目已保存", "Saved")); });
            Add("versions", "项目历史版本", "Project versions", "", RestoreVersion, "历史记录 history");
            Add("tour", "编辑器分步引导", "Editor tour", "F1", GuideEditor);
        }
        Add("open", "打开项目", "Open project", "Ctrl+O", Pick);
        Add("recent", "搜索最近项目", "Search recent projects", "Ctrl+Shift+O", () => BrowseRecent(this));
        Add("new", "新录制", "New recording", "", Record, "录屏 capture");
        Add("import", "从视频新建项目", "Create project from video", "", ImportNewVideo);
        Add("inspect.file", "逐帧检查视频文件…", "Inspect frames in a video file…", "", InspectOtherVideo,
            "导出 成片 MP4 MOV 帧率 重复帧 时间戳 fps 60 duplicates holds jitter PTS VFR");
        Add("dogsc", "导入 DogSC 工程", "Import DogSC project", "", PickDogSC);
        Add("settings", "打开设置", "Open settings", "Ctrl+,", OpenSettings, "偏好 preferences");
        Add("keys", "快捷键速查", "Shortcuts", "Ctrl+/", Shortcuts, "keyboard");
        return items;
    }

    // Keep the result list small in the visual tree. Filter the original text
    // directly, including second-language lines, without building an index on disk.
    List<FinderItem> FindCommands(List<FinderItem> commands, string input)
    {
        var result = new List<FinderItem>();
        string query = input.Trim();
        if (query.Length == 0) return commands;
        if (doc != null && FindTime(query, seek.Value, doc.Length) is double at)
            result.Add(new("jump", Text("跳至 ", "Jump to ") + Timecode(at), "", "", () => JumpTo(at)));
        string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Match(string s)
        {
            foreach (var term in terms) if (!s.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
        result.AddRange(commands.Where(c => Match(c.Index)).OrderByDescending(c =>
            c.Key.Equals(query, StringComparison.OrdinalIgnoreCase) || c.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase)));
        if (doc == null) return result;
        if (doc.MarkerLabels.Count > 0)
            foreach (var marker in doc.VisibleMarkers())
                if (marker.Name.Length > 0 && Match(marker.Name))
                    result.Add(new("mark", Text("标记", "Marker") + "  ·  " + marker.Name, Timecode(marker.Time), "", () => JumpTo(marker.Time)));
        foreach (var cue in doc.Captions)
            if (!string.IsNullOrEmpty(cue.Text) && Match(cue.Text))
                result.Add(new("cue", cue.Text, "", "", null, cue));
        return result;
    }

    sealed class Finder
    {
        internal readonly Window Window;
        internal readonly TextBox Filter;
        readonly Editor owner;
        readonly List<FinderItem> commands;
        readonly StackPanel list = new();
        readonly TextBlock count = DS.Text("", 11, DS.SecondaryText);
        List<FinderItem> hits = [];
        int selection;
        readonly int rows;
        internal FinderItem? Chosen { get; private set; }
        internal FinderItem? Selected => hits.Count == 0 ? null : hits[selection];

        internal Finder(Editor editor)
        {
            owner = editor;
            commands = owner.FinderCommands();
            var root = new StackPanel { Margin = new Thickness(14), Background = DS.PanelSurface };
            rows = Math.Clamp((int)((SystemParameters.WorkArea.Height - 210) / 40), 3, 9);
            Window = Dialog(editor, Text("搜索命令、标记和字幕", "Find commands, markers and captions"), root,
                Math.Min(560, SystemParameters.WorkArea.Width - 20));
            Filter = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = DS.PrimaryText,
                FontSize = 16, CaretBrush = DS.PrimaryText, Padding = new Thickness(10, 9, 5, 9), MaxLength = 128 };
            AutomationProperties.SetAutomationId(Filter, "finder.query");
            AutomationProperties.SetName(Filter, Window.Title);
            var field = new DockPanel();
            field.Children.Add(views.Icon("search", 16, DS.SecondaryText));
            DockPanel.SetDock(count, Dock.Right);
            field.Children.Add(count);
            var search = new Grid();
            search.Children.Add(Filter);
            var hint = DS.Text(Text("搜索命令、标记、字幕，或输入时间", "Find commands, markers, captions or a time"), 14, DS.SecondaryText);
            hint.Margin = new Thickness(12, 0, 0, 0);
            hint.IsHitTestVisible = false;
            hint.TextTrimming = TextTrimming.CharacterEllipsis;
            search.Children.Add(hint);
            field.Children.Add(search);
            root.Children.Add(new Border { Padding = new Thickness(13, 2, 13, 2), Background = DS.PanelRaised,
                BorderBrush = DS.Highlight, BorderThickness = new Thickness(1.2), CornerRadius = new CornerRadius(10), Child = field });
            list.Margin = new Thickness(0, 8, 0, 8);
            root.Children.Add(list);
            var tip = DS.Text(Text("↑ ↓ 选择    Enter 执行    Esc 退出       跳转时间可输入 1:23 或 +5",
                "↑ ↓ Select    Enter Run    Esc Close      Jump by entering 1:23 or +5"), 11.5, DS.SecondaryText);
            tip.TextWrapping = TextWrapping.Wrap;
            tip.Margin = new Thickness(4, 4, 4, 0);
            root.Children.Add(tip);
            Filter.TextChanged += (_, _) =>
            {
                hint.Visibility = Filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Refresh();
            };
            Window.Loaded += (_, _) => Filter.Focus();
            Window.PreviewKeyDown += (_, e) => { if (Handle(e.Key)) e.Handled = true; };
            Refresh();
        }
        internal bool Handle(Key key)
        {
            switch (key)
            {
                case Key.Escape: Window.Close(); return true;
                case Key.Enter: Accept(); return true;
                case Key.Up: Move(-1); return true;
                case Key.Down: Move(1); return true;
                case Key.PageUp: Move(-rows); return true;
                case Key.PageDown: Move(rows); return true;
                default: return false;
            }
        }
        void Accept()
        {
            if (Selected == null) return;
            Chosen = Selected;
            Window.Close();
        }
        void Move(int delta)
        {
            if (hits.Count == 0) return;
            selection = Math.Clamp(selection + delta, 0, hits.Count - 1);
            Draw();
        }
        void Refresh()
        {
            hits = owner.FindCommands(commands, Filter.Text);
            list.Height = Math.Clamp(hits.Count, 2, rows) * 40;
            selection = 0;
            Draw();
        }
        void Draw()
        {
            list.Children.Clear();
            count.Text = hits.Count == 0 ? "0" : $"{selection + 1} / {hits.Count}";
            if (hits.Count == 0)
            {
                var empty = DS.Text(Text("未找到匹配项", "No matches"), 13, DS.SecondaryText);
                empty.Margin = new Thickness(12);
                list.Children.Add(empty); return;
            }
            int first = selection / rows * rows;
            for (int i = first; i < Math.Min(hits.Count, first + rows); ++i)
            {
                var item = hits[i]; int index = i;
                var row = new DockPanel { Margin = new Thickness(12, 0, 12, 0) };
                string key = item.Cue != null ? Timecode(item.Cue.Start) : item.Key;
                if (key.Length > 0)
                {
                    var shortcut = DS.Text(key, 12, DS.SecondaryText);
                    shortcut.Margin = new Thickness(12, 0, 0, 0);
                    DockPanel.SetDock(shortcut, Dock.Right);
                    row.Children.Add(shortcut);
                }
                var label = DS.Text(item.Title.ReplaceLineEndings("  ·  "), 13.5, DS.PrimaryText,
                    selection == i ? FontWeights.SemiBold : FontWeights.Normal);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                row.Children.Add(label);
                var b = SwiftViews.Hit(item.Title, $"finder.{item.Id}.{index}", new Border
                {
                    Height = 38, Margin = new Thickness(0, 1, 0, 1), CornerRadius = new CornerRadius(8),
                    Background = selection == i ? DS.CoralFill : Brushes.Transparent, Child = row
                }, _ => { selection = index; Accept(); });
                b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                b.Focusable = false;
                list.Children.Add(b);
            }
        }
    }

    void FindCommand()
    {
        if (recording || operation != null) return;
        PausePlayer();
        var before = doc;
        var finder = new Finder(this);
        finder.Window.ShowDialog();
        if (before != doc || operation != null || recording || !IsVisible) return;
        if (finder.Chosen?.Cue is { } cue)
        {
            if (doc?.Captions.Contains(cue) == true) { JumpTo(cue.Start); SelectCue(cue, false); }
        }
        else finder.Chosen?.Run?.Invoke();
    }
}
