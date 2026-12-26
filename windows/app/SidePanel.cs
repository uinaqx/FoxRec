using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    const string VideoFilter = "Video|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.gif";
    const string AssetFilter = "Media|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.gif;*.mp3;*.m4a;*.aac;*.wav;*.flac;*.ogg;*.html;*.htm;*.dmhtml";
    const string DragAsset = "FoxRec.AssetId";
    string sideMode = "media";
    bool library;
    string assetSearch = "", assetType = "";
    Guid? selectedLayer, selectedCue, focusedAsset;
    Layer? ActiveLayer => doc?.Layers.Find(l => l.Id == selectedLayer);
    Caption? ActiveCue => doc?.Captions.Find(c => c.Id == selectedCue);
    readonly Dictionary<string, double> sideOffsets = new();
    ScrollViewer? sideScroll;
    void ClearSecondarySelection()
    {
        ClearGroup();
        selectedLayer = null; selectedCue = null; selectedEffect = null;
        layerOutline.Visibility = Visibility.Collapsed;
        HideQuickEditor();
        ClearRange();
    }
    void ResetSidePanel()
    {
        ClearSecondarySelection();
        copiedGroup = null; copiedItems = null;
        focusedAsset = null; copiedClip = null; copiedLayer = null; copiedCue = null;
        sideOffsets.Clear(); assetSearch = ""; sideScroll = null; assetType = "";
        captionQuery = ""; longCaptionsOnly = false;
        ResetPictures(); pictureJobs = new();
        ResetAssistant();
    }
    void OpenSide(string mode)
    {
        sidebarOpen = true;
        if (sideScroll != null) sideOffsets[sideMode] = sideScroll.VerticalOffset;
        sideScroll = null;
        static int Order(string key) => key == "media" ? 0 : key == "captions" ? 1 : 2;
        int direction = Order(mode) - Order(sideMode);
        if (sideMode != mode) StopAudition();
        sideMode = mode; ArrangeWorkspace(); RenderSidePanel();
        if (direction != 0 && sideScroll != null) SurfaceMotion.Reveal(sideScroll, direction);
    }

    static TextBox Input(string text, string name, bool multiline = false)
    {
        var box = new TextBox
        {
            Text = text, FontSize = 12.5, Foreground = DS.PrimaryText, Background = DS.PanelRaised,
            BorderBrush = DS.Hairline, BorderThickness = new Thickness(1), Padding = new Thickness(8, 6, 8, 6),
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center, AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            ToolTip = name, MinHeight = multiline ? 76 : 30, MaxHeight = multiline ? 156 : 34
        };
        AutomationProperties.SetName(box, name);
        return box;
    }
    static DockPanel Heading(string title, params FrameworkElement[] actions)
    {
        var header = new DockPanel { Height = 36, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var action in actions.Reverse()) { DockPanel.SetDock(action, Dock.Right); header.Children.Add(action); }
        var label = DS.Text(title, 13, DS.PrimaryText, FontWeights.SemiBold);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.ToolTip = title;
        header.Children.Add(label); return header;
    }
    void RenderSidePanel()
    {
        if (sideScroll != null) sideOffsets[sideMode] = sideScroll.VerticalOffset;
        sideScroll = null;
        sidePanel.Children.Clear(); mediaTiles = null;
        if (sidePanel.Visibility != Visibility.Visible) return;
        FrameworkElement? mediaFooter = null;
        var bar = new DockPanel { Margin = new Thickness(8, 5, 6, 5) };
        var hide = Tool("layout", Text("收起侧栏", "Collapse sidebar"), _ => { sidebarOpen = false; ArrangeWorkspace(); RememberPanes(); });
        DockPanel.SetDock(hide, Dock.Right); bar.Children.Add(hide);
        if (sideMode == "media" && doc != null)
        {
            var import = Tool("plus", Text("导入素材", "Import media"), _ => PickAssets());
            AutomationProperties.SetAutomationId(import, "media.import");
            DockPanel.SetDock(import, Dock.Right); bar.Children.Add(import);
            var bottom = BrowserTools(); DockPanel.SetDock(bottom, Dock.Bottom);
            // Mount the footer after the header so their separators span the whole panel.
            mediaFooter = bottom;
        }
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (mode, label) in new[] { ("media", Text("素材", "Media")), ("captions", Text("字幕", "Captions")), ("ai", "AI") })
        {
            bool active = mode == sideMode;
            var tab = SwiftViews.Hit(label, "editor.side." + mode, new Border
            {
                Height = 29, Padding = new Thickness(9, 0, 9, 0), CornerRadius = new CornerRadius(6), Background = active ? DS.ControlWell : Brushes.Transparent,
                Child = DS.Text(label, 12, active ? DS.PrimaryText : DS.SecondaryText, active ? FontWeights.SemiBold : FontWeights.Medium)
            }, _ => OpenSide(mode));
            tabs.Children.Add(tab);
        }
        bar.Children.Add(new Viewbox { Child = tabs, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left });
        var top = new Border { BorderBrush = DS.Hairline, BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
        DockPanel.SetDock(top, Dock.Top); sidePanel.Children.Add(top);
        if (mediaFooter != null) sidePanel.Children.Add(mediaFooter);
        if (doc != null && sideMode == "ai" && operation == null && proposal == null)
        {
            var prompt = handoff is { Pending: true } job ? ReviewActions(job) : ComposePrompt(); DockPanel.SetDock(prompt, Dock.Bottom); sidePanel.Children.Add(prompt);
        }
        var body = new StackPanel { Margin = new Thickness(11, 7, 11, 10) };
        sideScroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        sidePanel.Children.Add(sideScroll);
        if (doc == null)
        {
            body.Children.Add(DS.PillButton(Text("从视频新建项目", "New from video"), ImportNewVideo, "film"));
            body.Children.Add(DS.PillButton(Text("打开项目…", "Open project…"), Pick, "folder"));
        }
        else if (sideMode == "media") MediaPanel(body);
        else if (sideMode == "captions") CaptionPanel(body);
        else AssistantPanel(body);
        sideScroll.ScrollToVerticalOffset(sideOffsets.GetValueOrDefault(sideMode));
    }

    void MediaPanel(StackPanel body)
    {
        if (doc == null) return;
        var d = doc;
        var files = new List<string>();
        try
        {
            if (Directory.Exists(Imports.Library))
                foreach (string file in Directory.EnumerateFiles(Imports.Library).OrderBy(Path.GetFileName))
                    try { Imports.Kind(file); files.Add(file); } catch (InvalidDataException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowToast(ex.Message); }
        int total = d.Sources.Count + 1 + d.Assets.Count(a => a.InBin && !a.RecordingId.HasValue);
        body.Children.Add(DS.Segmented([(false, Text($"本项目 {total}", $"Project {total}"), (string?)null),
            (true, Text($"素材库 {files.Count}", $"Library {files.Count}"), (string?)null)], library, value => { StopAudition(); chosenAssets.Clear(); library = value; RevealMedia(); }));
        var filters = new WrapPanel { Margin = new Thickness(0, 8, 0, 7) };
        foreach (var (key, label) in new[] { ("", Text("全部", "All")), ("video", Text("视频", "Video")), ("image", Text("图片", "Image")),
                     ("audio", Text("音频", "Audio")), ("html", Text("动效", "Motion")) })
        {
            filters.Children.Add(SwiftViews.Hit(label, "media.filter." + key, new Border
            {
                Height = 24, Padding = new Thickness(5, 0, 5, 0), CornerRadius = new CornerRadius(5), Background = key == assetType ? DS.ControlWell : Brushes.Transparent,
                Child = DS.Text(label, 11, key == assetType ? DS.PrimaryText : DS.SecondaryText, FontWeights.Medium)
            }, _ => { StopAudition(); chosenAssets.Clear(); assetType = key; RevealMedia(); }));
        }
        body.Children.Add(filters);
        if (assetType == "html")
        {
            var templates = DS.PillButton(Text("浏览动效模板", "Motion templates"), MotionGallery, "sparkle", id: "motion.gallery");
            templates.Margin = new Thickness(0, 0, 0, 8);
            body.Children.Add(templates);
        }
        var filter = Input(assetSearch, Text("搜索素材", "Search media"));
        var well = new Grid { Height = 30 };
        filter.Background = Brushes.Transparent; filter.BorderThickness = new Thickness(); filter.Padding = new Thickness(0);
        var hint = DS.Text(Text("搜索素材", "Search media"), 11.5, DS.TertiaryText);
        hint.IsHitTestVisible = false;
        well.Children.Add(filter); well.Children.Add(hint);
        var search = new DockPanel();
        var folder = Tool("folder", Text("打开文件夹", "Open folder"), _ => FileLocations.OpenFolder(library ? Imports.Library : d.Folder));
        DockPanel.SetDock(folder, Dock.Right); search.Children.Add(folder);
        var glass = views.Icon("search", 12, DS.TertiaryText);
        glass.Margin = new Thickness(9, 0, 6, 0);
        search.Children.Add(glass); search.Children.Add(well);
        body.Children.Add(new Border { Background = DS.ControlWell, CornerRadius = new CornerRadius(6), Child = search, Margin = new Thickness(0, 0, 0, 7) });
        var list = mediaTiles = new WrapPanel { ItemWidth = mediaList ? 210 : tileSize };
        list.SizeChanged += (_, _) => { if (mediaTiles == list) SizeMediaTiles(); };
        body.Children.Add(list);
        var empty = new Border();
        body.Children.Add(empty);
        bool Matches(string kind, string name) => (assetType.Length == 0 || assetType == kind) && name.Contains(assetSearch, StringComparison.CurrentCultureIgnoreCase);
        void Populate()
        {
            list.Children.Clear(); sourcePictures.Clear(); assetFrames.Clear(); visibleAssets.Clear();
            hint.Visibility = assetSearch.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (library)
            {
                foreach (var path in files)
                {
                    string kind;
                    try { kind = Imports.Kind(path); } catch (InvalidDataException) { continue; }
                    if (!Matches(kind, Path.GetFileName(path))) continue;
                    var name = Path.GetFileName(path);
                    var art = PreviewHolder(kind switch { "audio" => "waveform", "html" => "code", "image" => "photoAdd", _ => "film" });
                    if (kind is "image" or "video") LoadMediaPicture(art, new(Guid.NewGuid(), name, name, kind, 0, 0, 0, false), path);
                    void Copy() => ImportFiles([path], false);
                    list.Children.Add(BrowserCard(name, Path.GetExtension(name).TrimStart('.').ToUpperInvariant(), "media.library." + name, art, Copy, () => [
                        (Text("复制到此项目", "Copy into this project"), Copy),
                        (Text("从素材库移除", "Remove from library"), () => ShelveFavorite(path)),
                        (Text("在文件夹中显示", "Show in folder"), () => FileLocations.OpenFolder(Imports.Library))
                    ], listen: kind == "audio" ? path : null, libraryPath: path, help: Text("复制到此项目", "Copy into this project"),
                        monitor: kind == "html" ? null : () => PreviewSource(path, kind, name, Text("加入项目", "Import"), Copy)));
                }
            }
            else
            {
                foreach (var source in ProjectRecordings(d).Where(r => Matches("video", r.Name)))
                    list.Children.Add(RecordingCard(d, source));
                foreach (var a in d.Assets.Where(a => a.InBin && !a.RecordingId.HasValue && Matches(a.Kind, a.Name)))
                {
                    var icon = a.Kind switch { "audio" => "waveform", "image" => "photoAdd", "html" => "code", _ => "film" };
                    string path = d.Asset(a.File)!;
                    bool missing = !File.Exists(path);
                    bool deferred = !missing && a.Kind == "html" && !File.Exists(d.Asset(a.Rendered));
                    void ActivateAsset()
                    {
                        if (missing) PickAssets(a.Id);
                        else if (deferred) ImportFiles([path], false, a.Id, a.Fields);
                        else NewLayer(a.Kind, a);
                    }
                    List<(string, Action)> Actions()
                    {
                        var items = new List<(string, Action)>
                        {
                            (Text("重新连接…", "Relink…"), () => PickAssets(a.Id)),
                            (Text("加入素材库", "Save to library"), () => AddFavorite(a)),
                            (Text("在项目中显示", "Show in folder"), () => FileLocations.OpenFolder(d.Folder))
                        };
                        if (!missing && !deferred && a.Kind is "video" or "image" or "html")
                        {
                            items.Add((Text("插入主轨到播放头", "Insert on main at playhead"), () => InsertVisual(a, CursorTime)));
                            items.Add((Text("追加到主轨", "Append to main track"), () => InsertVisual(a, d.Length)));
                        }
                        if (a.Kind is "video" or "image")
                        {
                            items.Add((Text("设为当前片段背景", "Use as clip background"), () =>
                            {
                                if (Index < 0 || missing || operation != null) return;
                                ClearSecondarySelection();
                                var scene = d.Clips[Index].Scene;
                                CommitScene(() => { scene.Material = null; scene.BackgroundImage = a.File; }, true);
                                ShowInspector("画面", "背景");
                            }));
                        }
                        items.Insert(0, (missing ? Text("重新连接…", "Relink…") : Text("添加到播放头", "Add at playhead"), ActivateAsset));
                        if (missing) items.RemoveAt(1);
                        if (a.Kind == "audio" && !missing) items.Add((Text("试听或停止", "Play or stop audio"), () => Audition(path)));
                        items.Add((Text("重命名…", "Rename…"), () => RenameMedia(a.Name, name =>
                            d.Assets[d.Assets.IndexOf(a)] = a with { Name = name }, true)));
                        bool multiple = chosenAssets.Contains(a.Id) && chosenAssets.Count > 1;
                        items.Add((multiple ? Text("移除所选素材", "Remove selected") : Text("从素材箱移除", "Remove from bin"),
                            () => SetInBin(multiple ? chosenAssets : [a.Id], false)));
                        return items;
                    }
                    var preview = PreviewHolder(icon);
                    if (!missing && a.Kind != "audio" && (a.Kind == "html" ? d.Asset(a.Rendered) : path) is string artwork)
                        LoadMediaPicture(preview, a, artwork);
                    var detail = missing ? Text("需要重新连接", "Relink media") : deferred ? Text("单击渲染", "Click to render") :
                        a.Duration > 0 ? Timecode(a.Duration) : a.Width > 0 ? $"{a.Width} × {a.Height}" : "HTML";
                    var help = a.Name + "\n" + (deferred ? Text("单击确认并渲染此动效", "Click to review and render this motion") :
                        Text("单击添加，Ctrl 或 Shift 多选，右键查看更多", "Click to add. Ctrl or Shift to select. Right-click for options."));
                    list.Children.Add(BrowserCard(a.Name, detail, "media.item." + a.Id, preview, ActivateAsset, Actions,
                        a.Id, missing || deferred ? null : DragAsset, a.Id, a.Kind == "audio" && !missing ? path : null,
                        missing ? null : () => AddFavorite(a), help: help, missing: missing,
                        monitor: missing || deferred ? null : () => PreviewSource(
                            a.Kind == "html" ? d.Asset(a.Rendered)! : path, a.Kind, a.Name, Text("添加到播放头", "Add here"), ActivateAsset)));
                }
            }
            empty.Child = list.Children.Count != 0 ? null : DS.InfoNote("search", assetSearch.Length > 0
                ? Text("没有匹配的素材", "No matching media") : library
                    ? Text("在项目素材上点击收藏，即可跨项目复用。", "Bookmark a project asset to use it in other projects.")
                    : Text("拖入文件或点顶部的加号导入素材。", "Drop files here or use + to import media."));
        }
        filter.TextChanged += (_, _) => { assetSearch = filter.Text; chosenAssets.Clear(); Populate(); };
        Populate();
        if (library)
        {
            if (removedFavorite.HasValue) body.Children.Add(DS.PillButton(Text("撤销移出素材库", "Undo library removal"), RestoreFavorite, "undo"));
            return;
        }
        var actions = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(DS.PillButton(Text("合并录屏或视频", "Append recording or video"), AppendRecording, "film", id: "media.append"));
        actions.Children.Add(DS.PillButton(Text("添加文字", "Add text"), () => NewLayer("title"), "pencil"));
        foreach (FrameworkElement action in actions.Children) action.Margin = new Thickness(0, 0, 0, 6);
        body.Children.Add(actions);
        var effects = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (kind, label) in new[] { ("spotlight", Text("聚光", "Spotlight")), ("blur", Text("模糊", "Blur")), ("pixelate", Text("马赛克", "Pixelate")) })
            effects.Children.Add(DS.PillButton(label, () => NewLayer(kind)));
        foreach (FrameworkElement item in effects.Children) item.Margin = new Thickness(0, 0, 4, 5);
        body.Children.Add(effects);
        var audio = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 5, 0, 0) };
        var sfx = DS.PillButton(Text("音效", "SFX"), () => SoundDialog(), "waveform", id: "media.sound");
        sfx.Margin = new Thickness(0, 0, 4, 0); audio.Children.Add(sfx);
        audio.Children.Add(DS.PillButton(Text("配音", "Voice"), () => SoundDialog(true), "microphone", id: "media.narrate"));
        body.Children.Add(audio);
    }

    void EnableDrop()
    {
        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DragRecording) && !e.Data.GetDataPresent(DragAsset) && !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = operation == null ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true;
        };
        PreviewDrop += (_, e) =>
        {
            if (operation != null) return;
            var pointer = e.GetPosition(timelineScroll);
            bool inTimeline = doc != null && timelineScroll.IsVisible && pointer.X >= 0 && pointer.Y >= 0 &&
                pointer.X < timelineScroll.ViewportWidth && pointer.Y < timelineScroll.ViewportHeight;
            bool onTrack = inTimeline && OnMainRow(e.GetPosition(primaryTrack));
            double at = inTimeline ? OutputAt(e.GetPosition(filmTracks).X) : CursorTime;
            if (doc != null && e.Data.GetData(DragRecording) is string key && Guid.TryParse(key, out var take) &&
                ProjectRecordings(doc).FirstOrDefault(r => r.Id == take) is { } source)
            {
                if (inTimeline) SeekTimeline(at, false);
                AddRecording(source, !onTrack, at); e.Handled = true;
            }
            else if (e.Data.GetData(DragAsset) is string raw && Guid.TryParse(raw, out var id) && doc?.AssetById(id) is { } a)
            {
                if (inTimeline) SeekTimeline(at, false);
                if (onTrack && a.Kind is "video" or "image" or "html")
                    InsertVisual(a, at);
                else NewLayer(a.Kind, a);
                e.Handled = true;
            }
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            {
                e.Handled = true;
                if (DogPackage.IsPackage(paths[0])) ImportDogSC(paths[0]);
                else if (Imports.IsProject(paths[0]) && (doc == null || !inTimeline)) Open(paths[0]);
                else if (doc == null) CreateFromVideo(paths[0]);
                else if (Path.GetExtension(paths[0]).ToLowerInvariant() is ".srt" or ".vtt") LoadSrt(paths[0]);
                else
                {
                    ImportFiles(paths, onTrack || paths.Any(Imports.IsProject),
                        insertAt: onTrack && paths.All(f => !Imports.IsProject(f)) ? at : null);
                }
            }
        };
    }

    void PickAssets(Guid? replace = null)
    {
        if (doc == null) { ImportNewVideo(); return; }
        var picker = new OpenFileDialog { Filter = AssetFilter, Multiselect = replace == null };
        if (picker.ShowDialog(this) == true) ImportFiles(picker.FileNames, false, replace);
    }

    void AppendRecording()
    {
        var pick = new OpenFileDialog { Filter = "FoxRec & video|*.foxrec;*.dogscwin;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.gif", Multiselect = true };
        if (pick.ShowDialog(this) == true) ImportFiles(pick.FileNames, true);
    }

    void ImportNewVideo()
    {
        var pick = new OpenFileDialog { Filter = VideoFilter };
        if (pick.ShowDialog(this) == true) CreateFromVideo(pick.FileName);
    }

    async void CreateFromVideo(string path)
    {
        if (operation != null) return;
        PausePlayer();
        using var src = operation = new CancellationTokenSource();
        try
        {
            if (Imports.Kind(path) != "video") throw new InvalidDataException(Text("请选择视频。", "Choose a video."));
            ShowToast(Text("正在准备视频，按 Esc 取消…", "Preparing video. Esc cancels."));
            string folder = Path.Combine(Root, $"{DateTime.Now:yyyy-MM-dd HH-mm-ss-fff}-{Guid.NewGuid().ToString("N")[..6]}");
            var p = await Task.Run(() => Imports.NewVideo(path, folder, src.Token));
            operation = null; Load(p);
        }
        catch (OperationCanceledException) { ShowToast(Text("已取消导入", "Import cancelled")); }
        catch (Exception e) { Error(e); }
        finally { if (operation == src) operation = null; }
    }

    async void ImportFiles(string[] paths, bool append, Guid? replace = null, Dictionary<string, string>? fields = null, double? insertAt = null)
    {
        if (doc == null || operation != null) return;
        if (paths.Any(HtmlMotion.IsPage) && MessageBox.Show(this,
            Text("仅导入可信的动效。渲染时会启动独立的 Edge 或 Chrome 进程并在离线框架中运行页面脚本。继续？",
                 "Import trusted motion graphics only. Rendering runs page scripts in an offline frame in a separate Edge or Chrome process. Continue?"),
            "FoxRec", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var original = doc; var next = original.Snapshot();
        int first = next.Clips.Count;
        Guid? previouslyImported = null;
        PausePlayer();
        using var src = operation = new CancellationTokenSource();
        using var batch = new Imports(next, src.Token);
        try
        {
            ShowToast(Text("正在导入，按 Esc 取消…", "Importing. Esc cancels."));
            Guid? last = null;
            await Task.Run(() =>
            {
                foreach (string file in paths)
                {
                    src.Token.ThrowIfCancellationRequested();
                    if (Imports.IsProject(file)) previouslyImported = batch.AppendProject(file);
                    else if (append && Imports.Kind(file) == "video") batch.AppendVideo(file);
                    else if (append && Imports.Kind(file) == "image") batch.AppendImage(file);
                    else last = batch.ImportAsset(file, replace, fields).Id;
                }
                if (insertAt is double at && next.Clips.Count > first)
                {
                    var added = next.Clips.Skip(first).ToList();
                    next.Clips.RemoveRange(first, added.Count);
                    foreach (var c in added) { next.InsertAt(at, c); at += c.Length; }
                    first = next.Map(insertAt.Value).Index;
                    next.ReconcileTiming(original);
                }
                next.Validate();
            }, src.Token);
            src.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(doc, original)) return;
            operation = null;
            ClearSecondarySelection();
            focusedAsset = last; assetType = ""; assetSearch = ""; library = false;
            if (paths.Length == 1 && previouslyImported is Guid old)
            {
                int index = original.Clips.FindIndex(c => c.SourceId == old);
                if (index >= 0) { SetTime(original.Begin(index), true); QueueStill(true); }
                OpenSide("media");
                if (sourcePictures.TryGetValue(old, out var card)) card.BringIntoView();
                ShowToast(Text("已定位到现有录屏", "Located the existing recording"));
                return;
            }
            double previous = doc.Length;
            Change(() => doc.Restore(next), append && next.Clips.Count > first ? first : null, retime: false);
            if (insertAt > previous) KeepTimeScale(previous);
            batch.Commit();
            OpenSide("media");
            ShowToast(Text($"已导入 {paths.Length} 个文件", $"Imported {paths.Length} files"));
        }
        catch (OperationCanceledException) { ShowToast(Text("已取消导入", "Import cancelled")); }
        catch (Exception e) { Error(e); }
        finally { if (operation == src) operation = null; }
    }
    void AddFavorite(ProjectAsset asset)
    {
        if (doc?.Asset(asset.File) is string path) AddFavoriteFile(path, asset.Name);
    }
    async void AddFavoriteFile(string path, string name)
    {
        if (operation != null) return;
        using var src = operation = new CancellationTokenSource();
        try
        {
            await Task.Run(() => Imports.ToLibrary(path, name, src.Token));
            ShowToast(Text("已加入素材库", "Saved to library")); RenderSidePanel();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Error(e); }
        finally { if (operation == src) operation = null; }
    }
}
