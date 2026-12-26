using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    static string LayerTitle(string kind) => kind switch
    {
        "video" => Text("叠加视频", "Overlay video"), "audio" => Text("音频", "Audio"),
        "image" => Text("贴图", "Image"), "blur" => Text("局部模糊", "Blur"),
        "pixelate" => Text("马赛克", "Pixelate"), "spotlight" => Text("聚光", "Spotlight"),
        "html" => Text("动效", "Motion graphic"), _ => Text("文字", "Text")
    };
    string LayerName(Layer layer) => layer.Kind == "title" ? layer.Text : doc?.AssetById(layer.AssetId)?.Name ?? LayerTitle(layer.Kind);
    void SelectLayer(Layer layer, bool seekTo = false)
    {
        PausePlayer(); ClearSecondarySelection(); selectedLayer = layer.Id;
        if (seekTo || seek.Value < layer.Start || seek.Value >= layer.End)
            SetTime(layer.Start + Math.Min(.4, (layer.End - layer.Start) * .45), true);
        RefreshClipSelectionVisuals(); Inspect(); DrawLanes(); QueueStill(true);
    }
    void NewLayer(string kind, ProjectAsset? asset = null)
    {
        if (doc == null || operation != null) return;
        double a = future ?? Math.Min(seek.Value, Math.Max(0, doc.Length - .1));
        bool beyond = future != null;
        double oldLength = doc.Length;
        double duration = asset is { Duration: > 0 } ? asset.Duration : 3;
        if (Range is { } r) { a = r.Start; duration = Math.Min(duration, r.End - r.Start); }
        else if (!beyond && (asset == null || duration <= 0 || kind == "image")) duration = Math.Min(duration, doc.Length - a);
        var item = new Layer
        {
            Kind = kind, AssetId = asset?.Id ?? Guid.Empty, Start = a, End = a + duration,
            Size = kind is "video" or "image" ? .32 : kind == "html" ? 1 : .35, Radius = kind == "html" ? 0 : .1,
            Shape = kind is "spotlight" or "pixelate" or "blur" ? "rect" : "original",
            X = kind is "video" or "image" ? .78 : .5, Y = kind is "video" or "image" ? .72 : .5,
            AudioRole = kind == "html" ? "effect" : "music", Volume = kind == "html" ? MotionScore.DefaultVolume : 1,
            BehindCamera = asset?.CameraSlot?.AboveGraphics == true,
            Animated = kind == "title", Text = kind == "title" ? Text("双击编辑文字", "Double-click to edit") : ""
        };
        SettingsStore.Creation.Apply(item);
        ClearSecondarySelection(); selectedLayer = item.Id;
        Change(() =>
        {
            if (asset?.RecordingId != null && doc.AssetById(asset.Id) == null) doc.Assets.Add(asset);
            if (beyond) doc.ExtendTo(item.End);
            else if (item.End > doc.Length + .001) doc.Freeze(doc.Length, item.End - doc.Length);
            item.End = Math.Min(doc.Length, item.End);
            doc.Layers.Add(item);
        }, retime: false);
        if (beyond) KeepTimeScale(oldLength);
        SelectLayer(item, true);
        if (kind == "title") EditLayerText(item);
    }
    void EditLayerText(Layer l)
    {
        var panel = new StackPanel { Margin = new Thickness(20) };
        var win = Dialog(this, Text("编辑文字", "Edit text"), panel, 380);
        var field = Input(l.Text, Text("文字", "Text"), true);
        field.FontSize = 18; panel.Children.Add(field);
        var apply = DS.PillButton(Text("应用", "Apply"), () =>
        {
            if (string.IsNullOrWhiteSpace(field.Text)) return;
            CommitScene(() => l.Text = field.Text.Trim(), true); DrawLanes(); QueueStill(true);
            win.DialogResult = true;
        }, "check", "primary");
        apply.Margin = new Thickness(0, 12, 0, 0); panel.Children.Add(apply);
        win.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) win.Close();
            if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        win.ShowDialog();
    }
    void LayerSpeed(Layer l, double value)
    {
        if (doc == null || l.Frozen || value <= 0) return;
        Change(() =>
        {
            l.End = l.Start + (l.End - l.Start) * l.Speed / value;
            l.Speed = value;
            if (l.End > doc.Length) doc.Freeze(doc.Length, l.End - doc.Length);
            l.End = Math.Min(l.End, doc.Length);
        }, retime: false);
    }
    void InspectLayer(Layer l)
    {
        if (doc == null) return;
        InspectorBackButton();
        var d = doc;
        var asset = d.AssetById(l.AssetId);
        inspector.Children.Add(DS.InspectorHeader(LayerTitle(l.Kind), l.Frozen ? Text("定格", "Hold") : null));
        if (l.AudioOrigin is { } origin && doc.Clips.Any(c => c.SoundBinding?.Group == origin.Group))
        {
            inspector.Children.Add(DS.PillButton(Text("重新关联到原视频", "Reattach to video"), () => LinkSound(origin.Group),
                "link", id: "audio.reattach"));
            inspector.Children.Add(DS.InfoNote("info", Text("重新关联会恢复音画同步，保留修剪、音量和淡入淡出。",
                "Reattaching restores sync and keeps trims, volume and fades.")));
        }
        var hint = DS.Text($"{Timecode(l.Start)} – {Timecode(l.End)}", 11, DS.TertiaryText);
        hint.Margin = new Thickness(3, 0, 0, 8); inspector.Children.Add(hint);
        if (asset != null)
        {
            var name = DS.Text(asset.Name, 12, DS.SecondaryText); name.TextWrapping = TextWrapping.Wrap;
            if (asset.RecordingId == null)
                inspector.Children.Add(DS.Section(null, [name,
                    DS.PillButton(Text("重新连接素材", "Relink media"), () => PickAssets(asset.Id), "link")]));
            else inspector.Children.Add(DS.Section(null, [name]));
        }
        if (l.CanMoveToMain)
            inspector.Children.Add(DS.PillButton(Text("移至主轨", "Move to main track"), () => Promote(l), "layers", id: "visual.toMain"));
        if (l.Kind == "video")
        {
            var zoom = DS.PillButton(Text("添加视频缩放运镜", "Zoom overlay video"),
                () => AddEffect(EffectKind.Motion, videoZoom: true), "search", id: "video.zoom");
            zoom.ToolTip = Text("缩放播放头处最上层的叠加视频，保留内部取景。", "Zoom the front video at the playhead while preserving its framing.");
            zoom.IsEnabled = d.FrontVideo(seek.Value)?.Id == l.Id;
            inspector.Children.Add(zoom);
        }
        if (d.LinkedSound(l) && !l.Frozen)
            inspector.Children.Add(DS.Section(Text("录屏原声", "Recording audio"), [
                DS.BarSlider(Text("音量", "Gain"), l.Volume, 0, 2, .01, n => $"{n:P0}", n => Edit(() => l.Volume = n)),
                DS.ToggleRow(Text("静音", "Mute"), l.Muted, on => Edit(() => l.Muted = on))
            ]));
        void Edit(Action change, bool rebuild = false)
        {
            CommitScene(change, rebuild); DrawLanes();
            if (l.Kind is "video" or "html") QueueStill(true);
        }
        FrameworkElement Slider(string title, double value, double min, double max, Action<double> change)
            => DS.BarSlider(title, value, min, max, .01, v => $"{v * 100:0}%", v => Edit(() => change(v)),
                onPreview: v => PreviewScene(() => change(v)));
        if (l.Kind == "html" && asset != null)
            inspector.Children.Add(DS.PillButton(Text("编辑画面元素", "Edit elements"), () => OpenMotionDesigner(l), "pencil", "primary", "motion.edit"));
        if (l.Kind == "html" && asset != null && (l.SlotOverride ?? asset.CameraSlot) is { } slot)
            inspector.Children.Add(SlotControls(l, asset, slot));
        if (l.Kind == "html" && asset != null && !File.Exists(d.Asset(asset.Rendered)))
        {
            inspector.Children.Add(DS.InfoNote("info", Text("这段 HTML 动效尚未渲染。", "This motion needs rendering.")));
            inspector.Children.Add(DS.PillButton(Text("渲染动效…", "Render motion…"), () =>
                ImportFiles([d.Asset(asset.File)!], false, asset.Id, asset.Fields), "refresh"));
        }
        if (l.Kind == "html" && asset?.Fields is { Count: > 0 } fields)
        {
            var values = new Dictionary<string, string>(fields);
            var settings = new List<UIElement>();
            foreach (var (key, value) in fields)
            {
                var box = Input(value, key);
                box.TextChanged += (_, _) => values[key] = box.Text;
                settings.Add(DS.Text(key, 11, DS.SecondaryText));
                settings.Add(box);
            }
            settings.Add(DS.PillButton(Text("重新渲染此素材", "Render changes"), () =>
                ImportFiles([d.Asset(asset.File)!], false, asset.Id, values), "refresh"));
            inspector.Children.Add(DS.Section(Text("动效参数", "Motion parameters"), settings.ToArray()));
        }
        if (l.Kind == "title")
        {
            var text = DS.Text(l.Text, 14, DS.PrimaryText); text.TextWrapping = TextWrapping.Wrap;
            inspector.Children.Add(DS.Section(null, [text,
                DS.PillButton(Text("编辑文字", "Edit text"), () => EditLayerText(l), "pencil"),
                ColorChoices(Text("文字", "Text"), l.Color, v => Edit(() => l.Color = v, true)),
                TitleControls(l)]));
        }
        if (l.Kind != "audio")
        {
            KeyControls(l);
            var pose = l.Pose(seek.Value);
            void Update(Func<LayerKey, LayerKey> action) => l.SetPose(action(l.Pose(seek.Value)));
            var position = new List<UIElement>
            {
                PositionGrid(l),
                Slider(Text("大小", "Size"), pose.Size, .01, l.Kind == "image" ? 2 : 1, n => Update(p => p with { Size = n })),
                Slider(Text("不透明度", "Opacity"), pose.Opacity, 0, 1, n => Update(p => p with { Opacity = n }))
            };
            if (!l.IsMask)
            {
                position.Add(DS.BarSlider(Text("旋转", "Rotation"), pose.Rotation, -180, 180, 1, n => $"{n:0}°",
                    n => Edit(() => Update(p => p with { Rotation = n })), onPreview: n => PreviewScene(() => Update(p => p with { Rotation = n }))));
                position.Add(DS.ToggleRow(l.Kind == "video" ? Text("摄像头在视频上方", "Camera above video") :
                    Text("放在摄像头下方", "Behind camera"), l.BehindCamera, on => Edit(() => l.BehindCamera = on)));
            }
            else
            {
                position.Add(DS.ToggleRow(Text("跟随录屏运镜", "Attach to recording"), l.SourceAttached, on =>
                    Edit(() => SwitchMaskSpace(l, on), true)));
                if (l.Kind == "spotlight")
                    position.Add(Slider(Text("外围压暗", "Dimming"), l.SpotlightDimming, 0, 1, n => l.SpotlightDimming = n));
                else position.Add(Slider(Text("强度", "Strength"), l.Intensity, 0, 1, n => l.Intensity = n));
            }
            if (l.Kind != "title")
            {
                var shapes = new List<(string, string, string?)> { ("rect", Text("矩形", "Rect"), null), ("circle", Text("圆形", "Circle"), null) };
                if (l.Kind is "video" or "image" or "html") shapes.Insert(0, ("original", Text("原始", "Source"), null));
                position.Add(DS.Segmented(shapes, l.Shape, v => Edit(() => l.Shape = v, true)));
                if (l.Shape == "rect") position.Add(Slider(Text("高度", "Height"), pose.Height, .01, 1, n => Update(p => p with { Height = n })));
                if (l.Shape != "circle")
                {
                    if (l.CornerPixels is double px)
                        position.Add(DS.BarSlider(Text("圆角", "Radius"), px, 0, 180, 1, n => $"{n:0} px", n => Edit(() => l.CornerPixels = n),
                            onPreview: n => PreviewScene(() => l.CornerPixels = n)));
                    else position.Add(Slider(Text("圆角", "Radius"), l.Radius, 0, 1, n => l.Radius = n));
                }
            }
            inspector.Children.Add(DS.Section(Text("布局", "Layout"), position.ToArray()));
            if (l.Kind is "video" or "image")
                inspector.Children.Add(DS.Disclosure(Text("调色", "Color"), GradeName(l.Grade),
                    () => GradePanel(l.Grade, value => l.Grade = value), l.Grade != null));
            LayerStyles(l);
            if (l.Kind is "video" or "image")
                inspector.Children.Add(DS.Section(Text("蒙版取景", "Framing"), [
                    Slider(Text("放大", "Zoom"), l.Zoom, 1, 4, n => l.Zoom = n),
                    DS.ToggleRow(Text("缓缓推进", "Slow push"), l.ZoomIn, v => Edit(() =>
                    {
                        l.ZoomIn = v;
                        if (v && l.Zoom < 1.01) l.Zoom = 1.25;
                    }, true)),
                    Slider(Text("水平取景", "Pan X"), l.PanX, 0, 1, n => l.PanX = n),
                    Slider(Text("垂直取景", "Pan Y"), l.PanY, 0, 1, n => l.PanY = n)
                ]));
            inspector.Children.Add(DS.PillButton(Text("移至最上层", "Bring to front"), () => Change(() => { d.Layers.Remove(l); d.Layers.Add(l); l.BehindCamera = false; }), "layers"));
        }
        if (!l.Frozen && l.Kind is "audio" or "video" or "html")
        {
            inspector.Children.Add(DS.Section(Text("速度", "Speed"), [
                DS.Segmented(new[] { .5, .75, 1, 1.5, 2 }.Select(n => (n, $"{n:0.##}×", (string?)null)).ToArray(), l.Speed, v => LayerSpeed(l, v))
            ]));
            if (l.Kind == "video") inspector.Children.Add(DS.PillButton(Text("在播放头处定格", "Freeze at playhead"), FreezeSelection, "pause"));
            if (asset?.HasAudio == true)
            {
                if (l.DetachedAudio == null)
                {
                    double maxFade = Math.Min(8, l.End - l.Start);
                    inspector.Children.Add(DS.Section(Text("声音", "Audio"), [
                        DS.Segmented([("music", Text("音乐", "Music"), (string?)null), ("effect", Text("音效", "SFX"), (string?)null),
                            ("voice", Text("人声", "Voice"), (string?)null)], l.AudioRole, value => Edit(() => l.AudioRole = value, true)),
                        Slider(Text("音量", "Volume"), l.Volume, 0, 2, n => l.Volume = n),
                        DS.ToggleRow(Text("静音", "Mute"), l.Muted, on => Edit(() => l.Muted = on)),
                        DS.BarSlider(Text("淡入", "Fade in"), Math.Min(l.FadeIn, maxFade), 0, maxFade, .01, n => $"{n:0.00} s", n => Edit(() => l.FadeIn = n)),
                        DS.BarSlider(Text("淡出", "Fade out"), Math.Min(l.FadeOut, maxFade), 0, maxFade, .01, n => $"{n:0.00} s", n => Edit(() => l.FadeOut = n))
                    ]));
                }
                if (l.Kind is "video" or "html")
                    inspector.Children.Add(DS.PillButton(l.DetachedAudio == null ? Text("分离声音", "Detach audio") : Text("重新关联声音", "Reattach audio"),
                        () => Change(() => d.ToggleLayerAudio(l)), "waveform"));
            }
        }
        var remove = DS.PillButton(Text("删除片段", "Delete clip"), Delete, "trash", "destructive");
        remove.Margin = new Thickness(0, 12, 0, 0); inspector.Children.Add(remove);
    }
}
