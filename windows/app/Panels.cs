using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    static Window Dialog(Window owner, string title, FrameworkElement content, double width = 455) => new()
    {
        Title = title, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        ResizeMode = ResizeMode.NoResize, Width = width, SizeToContent = SizeToContent.Height,
        Content = content, ShowInTaskbar = false, Background = DS.PanelSurface, FontFamily = App.InterfaceFont
    };

    void Inspect(bool preserveScroll = false)
    {
        double savedScroll = preserveScroll ? inspectorScroll.VerticalOffset : 0;
        inspector.Children.Clear(); if (doc == null || Index < 0) return;
        RefreshTabStrip(); inspectorPreview = null;
        var c = doc.Clips[Index]; var s = ActiveEffect?.Scene ?? c.Scene;
        void Edit(Action fn) => CommitScene(fn, rebuildInspector: true);
        void EditSoft(Action fn) => CommitScene(fn, rebuildInspector: false);
        void Live(Action fn) => PreviewScene(fn);

        string scopeLabel = ActiveEffect != null
            ? (ActiveEffect.Kind == EffectKind.Motion ? Text(s.MotionMode == "screen3D" ? "屏幕 3D 片段" : "缩放片段", s.MotionMode == "screen3D" ? "Screen 3D" : "Zoom clip") : Text("效果片段", "Effect clip"))
            : tabKey switch
            {
                "运镜" => Text(s.MotionMode == "screen3D" ? "屏幕 3D" : "缩放", s.MotionMode == "screen3D" ? "Screen 3D" : "Zoom"),
                "摄像头" => Text("全片基础布局", "Base layout"),
                _ => Text("全片", "Project")
            };

        inspector.Children.Add(DS.InspectorHeader(SwiftViews.Local(tabKey), scopeLabel));

        void ImportAsset(StackPanel target, string name, string prefix, Action<string> set)
        {
            target.Children.Add(DS.PillButton(name, () =>
            {
                if (doc == null) return;
                var d = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.webp" }; if (d.ShowDialog() != true) return;
                var asset = prefix + "-" + Guid.NewGuid().ToString("N") + Path.GetExtension(d.FileName);
                try { File.Copy(d.FileName, Path.Combine(doc.Folder, asset)); Edit(() => set(asset)); } catch (Exception ex) { Error(ex); }
            }, icon: "photoAdd"));
        }

        if (tabKey == "画面")
        {
            inspector.Children.Add(FrameNavigation());
            inspectorPreview = new Image { Source = still.Source, Height = 104, Stretch = Stretch.Uniform, Effect = DS.SoftShadow(10, 3, .14) };
            inspector.Children.Add(new Border
            {
                Background = DS.CardFill, CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 14),
                Child = inspectorPreview
            });

            if (frameKey == "背景")
            {
                var bgItems = new List<UIElement> { MaterialPicker(s, Edit) };
                if (materialKey == "自定")
                {
                    var actions = new StackPanel();
                    ImportAsset(actions, Text("选择背景图片…", "Choose background image…"), "background", v => { s.Material = null; s.BackgroundImage = v; });
                    if (s.BackgroundImage != null)
                    {
                        var rm = DS.PillButton(Text("移除背景图片", "Remove background image"), () => Edit(() => s.BackgroundImage = null), variant: "destructive");
                        rm.Margin = new Thickness(0, 8, 0, 0);
                        actions.Children.Add(rm);
                    }
                    bgItems.Add(actions);
                }
                inspector.Children.Add(DS.Section(Text("背景素材", "Background"), bgItems.ToArray()));
            }
            else if (frameKey == "布局")
            {
                inspector.Children.Add(DS.Section(Text("画面与外观", "Appearance"), [
                    DS.KnobRow(
                        DS.DialKnob(Text("边距", "Padding"), s.Padding * 100, 0, 35, 1, v => $"{v:0}%", v => EditSoft(() => s.Padding = v / 100), 40, v => Live(() => s.Padding = v / 100)),
                        DS.DialKnob(Text("圆角", "Radius"), s.Radius * 1000, 0, 120, 2, v => $"{v:0}px", v => EditSoft(() => s.Radius = v / 1000), 40, v => Live(() => s.Radius = v / 1000)),
                        DS.DialKnob(Text("描边", "Border"), s.BorderWidth, 0, 24, 1, v => $"{v:0}px", v => EditSoft(() => s.BorderWidth = v), 40, v => Live(() => s.BorderWidth = v)),
                        DS.DialKnob(Text("阴影", "Shadow"), s.Shadow ? s.ShadowStrength * 100 : 0, 0, 100, 5, v => $"{v:0}%", v => EditSoft(() => { s.Shadow = v > 0; s.ShadowStrength = v / 100; }), 40, v => Live(() => { s.Shadow = v > 0; s.ShadowStrength = v / 100; }))
                    ),
                    DS.BarSlider(Text("裁切", "Crop"), s.Crop, 0, .4, .01, v => $"{Math.Round(v * 100):0}%", v => EditSoft(() => s.Crop = v), onPreview: v => Live(() => s.Crop = v))
                ]));

                inspector.Children.Add(DS.Section(Text("画布比例", "Aspect ratio"), [
                    DS.Segmented<string>(
                        [("Source", Text("原始", "Auto"), null), ("16:9", "16:9", null), ("9:16", "9:16", null), ("1:1", "1:1", null), ("4:3", "4:3", null)],
                        doc.Ratio, v => Edit(() => doc.Ratio = v), insideTile: true)
                ]));

                var stickerPanel = new StackPanel();
                ImportAsset(stickerPanel, Text("添加贴图…", "Add sticker…"), "sticker", v => s.Sticker = v);
                if (s.Sticker != null)
                {
                    var sz = DS.BarSlider(Text("贴图大小", "Sticker size"), s.StickerSize, .02, 1, .01, v => $"{Math.Round(v * 100):0}%", v => Edit(() => s.StickerSize = v));
                    var sx = DS.BarSlider(Text("贴图 X", "Sticker X"), s.StickerX, 0, 1, .01, v => $"{Math.Round(v * 100):0}%", v => Edit(() => s.StickerX = v));
                    var sy = DS.BarSlider(Text("贴图 Y", "Sticker Y"), s.StickerY, 0, 1, .01, v => $"{Math.Round(v * 100):0}%", v => Edit(() => s.StickerY = v));
                    sz.Margin = sx.Margin = sy.Margin = new Thickness(0, 8, 0, 0);
                    stickerPanel.Children.Add(sz); stickerPanel.Children.Add(sx); stickerPanel.Children.Add(sy);
                    var rm = DS.PillButton(Text("移除贴图", "Remove sticker"), () => Edit(() => s.Sticker = null), variant: "destructive");
                    rm.Margin = new Thickness(0, 8, 0, 0);
                    stickerPanel.Children.Add(rm);
                }
                inspector.Children.Add(DS.Section(Text("叠加贴图", "Sticker"), [stickerPanel]));
            }
            else if (frameKey == "样机")
            {
                string currentMockup = !string.IsNullOrEmpty(s.MockupStyle) ? s.MockupStyle : (s.Frame ? "dark" : "");
                var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(-3, 0, -3, 0) };
                void MockCard(string key, string name, Action<Border> decorate)
                {
                    bool active = currentMockup == key;
                    var mini = new Border { Height = 58, CornerRadius = new CornerRadius(7), Background = SwiftViews.ColorBrush("#1A2332"), ClipToBounds = true };
                    decorate(mini);
                    var card = new StackPanel();
                    card.Children.Add(new Border { BorderThickness = new Thickness(active ? 2 : 1), BorderBrush = active ? DS.Accent : DS.Hairline, CornerRadius = new CornerRadius(9), Padding = new Thickness(3), Child = mini });
                    var cap = DS.Text(name, 11.5, active ? DS.PrimaryText : DS.SecondaryText, active ? FontWeights.SemiBold : FontWeights.Normal);
                    cap.HorizontalAlignment = HorizontalAlignment.Center; cap.Margin = new Thickness(0, 5, 0, 0);
                    card.Children.Add(cap);
                    var btn = SwiftViews.Hit(name, "mockup." + (key == "" ? "none" : key), card, _ => Edit(() => { s.MockupStyle = key; s.Frame = key != ""; }));
                    btn.HorizontalContentAlignment = HorizontalAlignment.Stretch; btn.Margin = new Thickness(3);
                    grid.Children.Add(btn);
                }
                MockCard("", Text("无样机", "None"), b => b.Child = new Border { Margin = new Thickness(8), CornerRadius = new CornerRadius(4), Background = SwiftViews.ColorBrush("#3A4B63") });
                MockCard("window", Text("简洁窗框", "Window"), b =>
                {
                    var win = new DockPanel { Margin = new Thickness(6) };
                    var bar = new StackPanel { Orientation = Orientation.Horizontal, Height = 10, Background = SwiftViews.ColorBrush("#F3F4F6") };
                    foreach (var hex in new[] { "#FF5F56", "#FFBD2E", "#27C93F" })
                        bar.Children.Add(new System.Windows.Shapes.Ellipse { Width = 3.5, Height = 3.5, Fill = SwiftViews.ColorBrush(hex), Margin = new Thickness(2.5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                    DockPanel.SetDock(bar, Dock.Top); win.Children.Add(bar);
                    win.Children.Add(new Border { Background = SwiftViews.ColorBrush("#4B6584") });
                    b.Child = new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = win };
                });
                MockCard("dark", Text("深色样机", "Bezel"), b => b.Child = new Border
                {
                    Margin = new Thickness(6), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(3),
                    BorderBrush = SwiftViews.ColorBrush("#181A1F"), Background = SwiftViews.ColorBrush("#3A4B63")
                });
                inspector.Children.Add(DS.Section(Text("样机外框", "Device mockup"), [grid]));
            }
        }
        else if (tabKey == "开场")
        {
            var items = new List<UIElement>
            {
                DS.ToggleRow(Text("启用开场", "Enable opening"), s.Intro, v => Edit(() => s.Intro = v))
            };
            if (s.Intro)
            {
                items.Add(DS.Segmented(
                    [("converge", Text("汇聚", "Converge"), "arrowDownRight"), ("sideSlide", Text("侧滑", "Slide"), "swap"), ("light3D", Text("轻 3D", "Light 3D"), "cube")],
                    s.OpeningPreset, v => Edit(() => s.OpeningPreset = v), insideTile: true));
                items.Add(DS.BarSlider(Text("总时长", "Duration"), s.OpeningDuration, .2, 3, .05, v => v.ToString("0.##") + "s", v => Edit(() => s.OpeningDuration = v)));
                items.Add(DS.PillButton(Text("预览开场", "Preview opening"), () => { SetTime(0, true); if (!playing) Play(); }, icon: "play"));
            }
            inspector.Children.Add(DS.Section(Text("全局开场", "Opening sequence"), items.ToArray()));
        }
        else if (tabKey == "运镜")
        {
            void EditMotion(Action<Scene> fn, bool rebuild = true) => CommitScene(() => fn(EnsureMotionEffectForEdit().Scene), rebuildInspector: rebuild);
            void LiveMotion(Action<Scene> fn) => PreviewScene(() => fn(EnsureMotionEffectForEdit().Scene));

            bool is3D = s.MotionMode == "screen3D";
            if (!is3D)
            {
                if (ActiveEffect != null)
                {
                    var followSeg = DS.Segmented(
                        [(true, Text("跟随光标", "Follow cursor"), (string?)null), (false, Text("手动定位", "Manual focus"), (string?)null)],
                        s.FollowCursor, v => EditMotion(ms => { ms.FollowCursor = v; ms.AutoZoom = false; }));
                    followSeg.Margin = new Thickness(0, 0, 0, 10);
                    inspector.Children.Add(followSeg);
                }
                else
                {
                    string modeKey = s.FollowCursor ? "follow" : (s.AutoZoom ? "auto" : "manual");
                    var followSeg = DS.Segmented(
                        [("auto", Text("自动点击", "Auto click"), (string?)null), ("follow", Text("跟随光标", "Follow"), (string?)null), ("manual", Text("手动/关", "Manual"), (string?)null)],
                        modeKey, m =>
                        {
                            if (m == "auto") Edit(() => { s.AutoZoom = true; s.FollowCursor = false; });
                            else if (m == "follow") EditMotion(ms => { ms.AutoZoom = false; ms.FollowCursor = true; if (ms.Zoom < 1.05) ms.Zoom = SettingsStore.ManualFocusZoom; });
                            else Edit(() => { s.AutoZoom = false; s.FollowCursor = false; });
                        });
                    followSeg.Margin = new Thickness(0, 0, 0, 10);
                    inspector.Children.Add(followSeg);
                }

                inspector.Children.Add(DS.ZoomFocusMap(still.Source, s.FocusX, s.FocusY,
                    (fx, fy) => EditMotion(ms => { ms.FocusX = fx; ms.FocusY = fy; ms.AutoZoom = false; ms.FollowCursor = false; if (ms.Zoom < 1.05) ms.Zoom = 1.4; }), out inspectorPreview,
                    (fx, fy) => LiveMotion(ms => { ms.FocusX = fx; ms.FocusY = fy; ms.AutoZoom = false; ms.FollowCursor = false; if (ms.Zoom < 1.05) ms.Zoom = 1.4; })));

                if (s.FollowCursor)
                    inspector.Children.Add(DS.InfoNote("cursorMotion", Text("缩放镜头平滑跟踪录制鼠标 · 拖动焦点可切换为手动定位", "Zoom smoothly follows recorded cursor · drag focus to lock manually")));
                else if (s.AutoZoom)
                    inspector.Children.Add(DS.InfoNote("cursorMotion", Text("录制鼠标位置 · 调整焦点切换为手动定位", "Follows recorded cursor · drag focus to switch to manual")));
            }

            inspector.Children.Add(DS.Section(Text("运镜类型", "Motion type"), [
                DS.Segmented(
                    [("zoom", Text("缩放", "Zoom"), "target"), ("screen3D", Text("屏幕 3D", "Screen 3D"), "cube")],
                    s.MotionMode, v =>
                    {
                        if (v == "screen3D" || ActiveEffect != null)
                            EditMotion(ms => { ms.MotionMode = v; if (v == "screen3D" && Math.Abs(ms.Tilt) < 0.1 && Math.Abs(ms.TiltY) < 0.1) ms.Tilt = 10; });
                        else
                            Edit(() => s.MotionMode = v);
                    }, insideTile: true)
            ]));

            if (!is3D)
            {
                double spanDur = ActiveEffect != null ? Math.Max(.2, ActiveEffect.End - ActiveEffect.Start) : Math.Max(.2, c.Length);
                double relTime = ActiveEffect != null ? doc.Map(seek.Value).Source - ActiveEffect.Start : seek.Value - doc.Begin(Index);
                bool timingPromotes = ActiveEffect != null || s.Zoom > 1.02;
                var curveItems = new List<UIElement>
                {
                    DS.ZoomEnvelope(Math.Max(1.05, s.Zoom), s.EnterDuration, s.ExitDuration, spanDur, relTime,
                        (z, en, ex) => EditMotion(ms => { ms.Zoom = z; ms.EnterDuration = en; ms.ExitDuration = ex; })),
                    DS.KnobRow(
                        DS.DialKnob(Text("放大", "Zoom"), s.Zoom, 1, 6, .05, v => v.ToString("0.##") + "×",
                            v => EditMotion(ms => ms.Zoom = v), onPreview: v => LiveMotion(ms => ms.Zoom = v)),
                        DS.DialKnob(Text("进入", "Enter"), s.EnterDuration, 0, 3, .05, v => v.ToString("0.##") + "s",
                            v => { if (timingPromotes) EditMotion(ms => ms.EnterDuration = v); else Edit(() => s.EnterDuration = v); },
                            onPreview: v => { if (timingPromotes) LiveMotion(ms => ms.EnterDuration = v); else Live(() => s.EnterDuration = v); }),
                        DS.DialKnob(Text("退出", "Exit"), s.ExitDuration, 0, 3, .05, v => v.ToString("0.##") + "s",
                            v => { if (timingPromotes) EditMotion(ms => ms.ExitDuration = v); else Edit(() => s.ExitDuration = v); },
                            onPreview: v => { if (timingPromotes) LiveMotion(ms => ms.ExitDuration = v); else Live(() => s.ExitDuration = v); })
                    )
                };
                var applyAll = DS.PillButton(Text("将倍率应用到全部缩放", "Apply zoom to all"), () => Edit(() =>
                {
                    foreach (var ef in doc.Effects.Where(e => e.Kind == EffectKind.Motion)) ef.Scene.Zoom = s.Zoom;
                    for (int i = 0; i < doc.Clips.Count; i++)
                        if (doc.Clips[i].Scene.Zoom > 1.01) doc.Clips[i].Scene.Zoom = s.Zoom;
                }), icon: "layers");
                curveItems.Add(applyAll);
                inspector.Children.Add(DS.Section(Text("缩放曲线", "Zoom curve"), curveItems.ToArray()));
            }
            else
            {
                inspector.Children.Add(DS.Section(Text("空间姿态", "3D attitude"), [
                    DS.TiltPad(s.Tilt, s.TiltY, (tx, ty) => EditMotion(ms => { ms.Tilt = tx; ms.TiltY = ty; }, rebuild: false), (tx, ty) => LiveMotion(ms => { ms.Tilt = tx; ms.TiltY = ty; })),
                    DS.BarSlider(Text("目标大小", "Scale"), s.Zoom, 1, 4, .05, v => v.ToString("0.##") + "×", v => EditMotion(ms => ms.Zoom = v, rebuild: false), onPreview: v => LiveMotion(ms => ms.Zoom = v)),
                    DS.ToggleRow(Text("聚焦虚化", "Focus blur"), s.FocusBlur, v => EditMotion(ms => ms.FocusBlur = v, rebuild: false))
                ]));
            }
        }
        else if (tabKey == "光标")
        {
            var styleItems = new List<UIElement>
            {
                DS.Segmented(
                    [("Recorded", Text("录制", "Recorded"), (string?)null), ("Arrow", Text("箭头", "Arrow"), (string?)null), ("Dot", Text("圆点", "Dot"), (string?)null), ("Hidden", Text("隐藏", "Hidden"), (string?)null)],
                    s.Cursor, v => Edit(() => s.Cursor = v), insideTile: true)
            };
            if (s.Cursor != "Hidden")
            {
                styleItems.Add(DS.BarSlider(Text("大小", "Size"), s.CursorScale, .25, 4, .05, v => v.ToString("0.##") + "×", v => Edit(() => s.CursorScale = v)));
                styleItems.Add(DS.ToggleRow(Text("静止后隐藏", "Hide when idle"), s.HideIdle, v => Edit(() => s.HideIdle = v)));
            }
            inspector.Children.Add(DS.Section(Text("光标样式", "Cursor style"), styleItems.ToArray()));
            if (s.Cursor != "Hidden")
            {
                var clickItems = new List<UIElement> { DS.ToggleRow(Text("点击反馈", "Click feedback"), s.Clicks, v => Edit(() => s.Clicks = v)) };
                if (s.Clicks)
                {
                    var colors = new WrapPanel();
                    foreach (var hex in new[] { "#5BDBF2", "#FF5F56", "#F7C548", "#B5E655", "#FFFFFF", "#1F1F1F" })
                    {
                        bool active = string.Equals(s.ClickColor, hex, StringComparison.OrdinalIgnoreCase);
                        var sw = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = SwiftViews.ColorBrush(hex), BorderBrush = active ? DS.Accent : DS.Hairline, BorderThickness = new Thickness(active ? 2.5 : 1) };
                        var b = SwiftViews.Hit(hex, "click." + hex, sw, _ => Edit(() => s.ClickColor = hex));
                        b.Margin = new Thickness(0, 0, 6, 0); colors.Children.Add(b);
                    }
                    clickItems.Add(colors);
                }
                inspector.Children.Add(DS.Section(Text("点击反馈", "Click feedback"), clickItems.ToArray()));
                inspector.Children.Add(DS.Disclosure(Text("时间对齐", "Timing alignment"), $"{s.CursorOffset * 1000:+0;-0;0} ms", () =>
                {
                    var p = new StackPanel();
                    p.Children.Add(DS.BarSlider(Text("光标偏移", "Cursor offset"), s.CursorOffset, -2, 2, .01, v => $"{v * 1000:+0;-0;0} ms", v => Edit(() => s.CursorOffset = v)));
                    var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                    row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                    var b1 = DS.PillButton(Text("提前 100 ms", "+100 ms"), () => Edit(() => s.CursorOffset = Math.Clamp(s.CursorOffset + .1, -2, 2)));
                    var b2 = DS.PillButton(Text("延后 100 ms", "-100 ms"), () => Edit(() => s.CursorOffset = Math.Clamp(s.CursorOffset - .1, -2, 2)));
                    var b3 = DS.PillButton("", () => Edit(() => s.CursorOffset = 0), icon: "refresh");
                    b1.Margin = new Thickness(0, 0, 6, 0); b2.Margin = new Thickness(0, 0, 6, 0);
                    Grid.SetColumn(b1, 0); Grid.SetColumn(b2, 1); Grid.SetColumn(b3, 2);
                    row.Children.Add(b1); row.Children.Add(b2); row.Children.Add(b3);
                    p.Children.Add(row);
                    return p;
                }));
            }
        }
        else if (tabKey == "摄像头")
        {
            inspector.Children.Add(DS.Section(null, [DS.ToggleRow(Text("显示摄像头", "Show camera"), !s.CameraHidden, v => Edit(() => s.CameraHidden = !v))]));
            if (!s.CameraHidden)
            {
                inspector.Children.Add(DS.Section(Text("位置与形状", "Position & shape"), [
                    DS.Segmented(
                        [("TL", Text("左上", "TL"), (string?)null), ("TR", Text("右上", "TR"), (string?)null), ("BL", Text("左下", "BL"), (string?)null), ("BR", Text("右下", "BR"), (string?)null)],
                        s.CameraCorner, v => Edit(() => s.CameraCorner = v), insideTile: true),
                    DS.Segmented(
                        [("rounded", Text("圆角矩形", "Rounded"), "shapeRounded"), ("circle", Text("圆形", "Circle"), "shapeCircle")],
                        s.CameraShape, v => Edit(() => s.CameraShape = v), insideTile: true)
                ]));
                inspector.Children.Add(DS.Section(Text("外观", "Appearance"), [
                    DS.KnobRow(
                        DS.DialKnob(Text("大小", "Size"), s.CameraSize * 100, 8, 60, 1, v => $"{v:0}%", v => Edit(() => s.CameraSize = v / 100)),
                        DS.DialKnob(Text("圆角", "Roundness"), s.CameraRoundness * 100, 0, 100, 5, v => $"{v:0}%", v => Edit(() => s.CameraRoundness = v / 100))
                    ),
                    DS.ToggleRow(Text("镜像摄像头", "Mirror camera"), s.CameraMirror, v => Edit(() => s.CameraMirror = v)),
                    DS.ToggleRow(Text("摄像头出场动画", "Camera entrance"), s.CameraIntro, v => Edit(() => s.CameraIntro = v))
                ]));
            }
        }
        else
        {
            bool hasSys = File.Exists(Path.Combine(doc.Folder, "system.wav"));
            bool hasMic = File.Exists(Path.Combine(doc.Folder, "mic.wav"));
            var mixer = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            mixer.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            mixer.ColumnDefinitions.Add(new() { Width = new GridLength(8) });
            mixer.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var sysStrip = DS.MixerStrip(Text("系统声音", "System"), "speaker", hasSys, s.SystemVolume, s.SystemMuted,
                v => Edit(() => s.SystemVolume = v), m => Edit(() => s.SystemMuted = m));
            var micStrip = DS.MixerStrip(Text("麦克风", "Mic"), "microphone", hasMic, s.MicVolume, s.MicMuted,
                v => Edit(() => s.MicVolume = v), m => Edit(() => s.MicMuted = m));
            Grid.SetColumn(sysStrip, 0); Grid.SetColumn(micStrip, 2);
            mixer.Children.Add(sysStrip); mixer.Children.Add(micStrip);
            inspector.Children.Add(mixer);

            inspector.Children.Add(DS.Disclosure(Text("音画同步", "Audio sync"), $"{doc.AudioLead * 1000:+0;-0;0} ms", () =>
                DS.BarSlider(Text("声音提前（秒）", "Audio advance (s)"), doc.AudioLead, -1, 1, .005, v => $"{v * 1000:+0;-0;0} ms", v => Edit(() => doc.AudioLead = v))));

            var markers = MarkerTimes().ToArray();
            if (markers.Length > 0)
            {
                var list = new StackPanel();
                foreach (double marker in markers)
                {
                    var btn = DS.PillButton(TimeSpan.FromSeconds(marker).ToString(@"mm\:ss\.ff"), () => seek.Value = marker, icon: "bookmark");
                    btn.Margin = new Thickness(0, 0, 0, 4); list.Children.Add(btn);
                }
                inspector.Children.Add(DS.Section(Text("录制标记", "Recording markers"), [list]));
            }
        }
        EffectControls();
        if (preserveScroll) Dispatcher.BeginInvoke(() => inspectorScroll.ScrollToVerticalOffset(savedScroll));
    }

    void ExportDialog()
    {
        if (doc == null || operation != null) return; PausePlayer(); FlushSave();
        var d = doc;
        string outputKind = "video"; // "video" | "audio" | "source"
        int resolutionIndex = 1; // 0=Source, 1=1080p, 2=1440p, 3=4K
        int fpsValue = 30;
        string folder = SettingsStore.ExportFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string baseName = SanitizeFileName(d.DisplayTitle);
        string? completedPath = null;
        CancellationTokenSource? localCts = null;
        bool closeAfterCancel = false;

        var root = new StackPanel { Width = 760, Background = DS.PanelSurface };
        var win = Dialog(this, Text("导出作品", "Export"), root, 760);
        win.Closing += (_, e) =>
        {
            if (localCts != null)
            {
                closeAfterCancel = true;
                localCts.Cancel();
                e.Cancel = true;
            }
        };

        var header = new DockPanel { Margin = new Thickness(24, 20, 20, 14) };
        var closeBtn = SwiftViews.Hit(Text("关闭", "Close"), "export.close", views.Icon("close", 13, DS.SecondaryText), _ => win.Close());
        closeBtn.Width = closeBtn.Height = 28;
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(DS.Text(Text("导出作品", "Export project"), 18, DS.PrimaryText, FontWeights.SemiBold));
        var sub = DS.Text(d.DisplayTitle, 12, DS.TertiaryText); sub.Margin = new Thickness(10, 3, 0, 0);
        titleRow.Children.Add(sub);
        header.Children.Add(titleRow);
        root.Children.Add(header);

        var cols = new Grid { Margin = new Thickness(24, 0, 24, 16) };
        cols.ColumnDefinitions.Add(new() { Width = new GridLength(365) });
        cols.ColumnDefinitions.Add(new() { Width = new GridLength(16) });
        cols.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var leftHost = new StackPanel();
        var rightHost = new Border { Background = DS.CardFill, CornerRadius = new CornerRadius(16), Padding = new Thickness(14), VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(leftHost, 0); Grid.SetColumn(rightHost, 2);
        cols.Children.Add(leftHost); cols.Children.Add(rightHost);
        root.Children.Add(cols);

        var footerHost = new Border { Margin = new Thickness(24, 0, 24, 20) };
        root.Children.Add(footerHost);

        var nameBox = new TextBox
        {
            Text = baseName, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            FontSize = 13, FontWeight = FontWeights.Medium, Foreground = DS.PrimaryText, VerticalAlignment = VerticalAlignment.Center
        };
        nameBox.TextChanged += (_, _) => { baseName = SanitizeFileName(nameBox.Text); completedPath = null; };

        var progressBar = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = DS.ControlWell, ClipToBounds = true };
        var progressFill = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = DS.Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        progressBar.Child = progressFill;
        var progressLabel = DS.Text("", 11.5, DS.SecondaryText);
        var progressPct = DS.Text("0%", 11.5, DS.PrimaryText, FontWeights.SemiBold);

        static void Detach(FrameworkElement el)
        {
            switch (el.Parent)
            {
                case Panel p: p.Children.Remove(el); break;
                case Decorator dec: dec.Child = null; break;
                case ContentControl cc: cc.Content = null; break;
            }
        }

        void Rebuild()
        {
            Detach(nameBox);
            Detach(progressBar);
            Detach(progressLabel);
            Detach(progressPct);
            leftHost.Children.Clear();
            leftHost.IsEnabled = localCts == null;
            string ext = outputKind == "audio" ? ".m4a" : outputKind == "video" ? ".mp4" : "";

            // Destination card
            var destCard = new StackPanel();
            var nameRow = new DockPanel { Height = 34, Margin = new Thickness(6, 0, 6, 0) };
            var extLbl = DS.Text(ext, 12, DS.TertiaryText); DockPanel.SetDock(extLbl, Dock.Right);
            nameRow.Children.Add(extLbl); nameRow.Children.Add(nameBox);
            destCard.Children.Add(nameRow);
            destCard.Children.Add(new Border { Height = 1, Background = DS.Hairline, Margin = new Thickness(4, 2, 4, 2) });
            var folderRow = new DockPanel { Height = 34, Margin = new Thickness(6, 0, 6, 0) };
            var fIcon = views.Icon("folder", 14, DS.SecondaryText); fIcon.Margin = new Thickness(0, 0, 8, 0);
            var chev = views.Icon("chevron", 10, DS.TertiaryText);
            DockPanel.SetDock(fIcon, Dock.Left); DockPanel.SetDock(chev, Dock.Right);
            folderRow.Children.Add(fIcon); folderRow.Children.Add(chev);
            var pathTxt = DS.Text(folder, 12, DS.SecondaryText); pathTxt.TextTrimming = TextTrimming.CharacterEllipsis;
            folderRow.Children.Add(pathTxt);
            var pickFolder = SwiftViews.Hit(Text("选择保存位置", "Choose folder"), "export.folder", folderRow, _ =>
            {
                var dlg = new OpenFolderDialog { InitialDirectory = Directory.Exists(folder) ? folder : null };
                if (dlg.ShowDialog(win) == true) { folder = dlg.FolderName; SettingsStore.ExportFolder = folder; completedPath = null; Rebuild(); }
            });
            pickFolder.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            destCard.Children.Add(pickFolder);
            leftHost.Children.Add(DS.Section(Text("文件", "File"), [destCard]));

            leftHost.Children.Add(DS.Section(Text("导出内容", "Output"), [
                DS.Segmented(
                    [("video", Text("视频成片", "Video"), "film"), ("audio", Text("仅音频", "Audio"), "waveform"), ("source", Text("原始素材", "Raw"), "folder")],
                    outputKind, v => { outputKind = v; completedPath = null; Rebuild(); }, insideTile: true)
            ], boxed: false));

            if (outputKind == "video")
            {
                var resLbl = DS.Text(Text("分辨率", "Resolution"), 12, DS.SecondaryText); resLbl.Margin = new Thickness(2, 0, 0, 4);
                var fpsLbl = DS.Text(Text("帧率", "Frame rate"), 12, DS.SecondaryText); fpsLbl.Margin = new Thickness(2, 6, 0, 4);
                leftHost.Children.Add(DS.Section(Text("规格", "Specifications"), [
                    resLbl,
                    DS.Segmented([(0, Text("原始素材", "Source"), (string?)null), (1, "1080p", (string?)null), (2, "1440p", (string?)null), (3, "4K", (string?)null)],
                        resolutionIndex, v => { resolutionIndex = v; completedPath = null; Rebuild(); }, insideTile: true),
                    fpsLbl,
                    DS.Segmented([(30, "30 FPS", (string?)null), (60, "60 FPS", (string?)null)],
                        fpsValue, v => { fpsValue = v; completedPath = null; Rebuild(); }, insideTile: true)
                ]));
            }
            else if (outputKind == "audio")
            {
                leftHost.Children.Add(DS.InfoNote("waveform", Text("导出剪辑后的系统声音与麦克风混音（AAC / M4A）。", "Exports the edited system audio and microphone mix as M4A.")));
            }
            else
            {
                leftHost.Children.Add(DS.InfoNote("folder", Text("将录制的原始屏幕、摄像头、音轨与指针文件复制到新目录。", "Copies raw captured screen, camera, audio, and pointer files to a folder.")));
            }

            // Right summary card
            var summary = new StackPanel();
            var previewBox = new Border
            {
                Height = 164, CornerRadius = new CornerRadius(10), Background = SwiftViews.ColorBrush("#181A1F"),
                ClipToBounds = true, Margin = new Thickness(0, 0, 0, 12)
            };
            if (outputKind == "audio")
            {
                var audioGraphic = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                audioGraphic.Children.Add(views.Icon("waveform", 34, Brushes.White));
                var m4a = DS.Text("M4A", 12, SwiftViews.ColorBrush("#B0FFFFFF")); m4a.HorizontalAlignment = HorizontalAlignment.Center; m4a.Margin = new Thickness(0, 6, 0, 0);
                audioGraphic.Children.Add(m4a);
                previewBox.Child = audioGraphic;
            }
            else previewBox.Child = new Image { Source = still.Source, Stretch = Stretch.Uniform };
            summary.Children.Add(previewBox);

            int heightPx = new[] { 0, 1080, 1440, 2160 }[resolutionIndex];
            var (outW, outH) = d.Size(heightPx);
            void Row(string k, string v)
            {
                var r = new DockPanel { Height = 26 };
                var val = DS.Text(v, 12, DS.PrimaryText, FontWeights.Medium); DockPanel.SetDock(val, Dock.Right);
                r.Children.Add(val); r.Children.Add(DS.Text(k, 12, DS.SecondaryText));
                summary.Children.Add(r);
            }
            Row(Text("格式", "Format"), outputKind == "video" ? "MP4 (H.264 / AAC)" : outputKind == "audio" ? "M4A (AAC)" : Text("原始文件", "Source files"));
            if (outputKind == "video")
            {
                Row(Text("分辨率", "Resolution"), $"{outW} × {outH}");
                Row(Text("帧率", "Frame rate"), $"{fpsValue} fps");
            }
            Row(Text("时长", "Duration"), TimeSpan.FromSeconds(d.Length).ToString(@"mm\:ss\.ff"));
            rightHost.Child = summary;

            // Footer
            var fStack = new StackPanel();
            if (localCts != null)
            {
                var pTop = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                DockPanel.SetDock(progressPct, Dock.Right);
                pTop.Children.Add(progressPct); pTop.Children.Add(progressLabel);
                var pCard = new Border { Background = DS.CardFill, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12) };
                var pc = new StackPanel(); pc.Children.Add(pTop); pc.Children.Add(progressBar); pCard.Child = pc;
                fStack.Children.Add(pCard);
            }
            var fRow = new DockPanel();
            if (completedPath != null && localCts == null)
            {
                var doneLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var okIcon = views.Icon("checkCircle", 16, SwiftViews.ColorBrush("#52B830")); okIcon.Margin = new Thickness(0, 0, 6, 0);
                doneLeft.Children.Add(okIcon); doneLeft.Children.Add(DS.Text(Text("导出完成", "Export complete"), 13, DS.PrimaryText, FontWeights.Medium));
                var btns = new StackPanel { Orientation = Orientation.Horizontal };
                var reveal = DS.PillButton(Text("在资源管理器中显示", "Show in Explorer"), () =>
                {
                    if (File.Exists(completedPath)) Process.Start("explorer.exe", $"/select,\"{completedPath}\"");
                    else if (Directory.Exists(completedPath)) Process.Start(new ProcessStartInfo(completedPath) { UseShellExecute = true });
                }, icon: "folder");
                reveal.Margin = new Thickness(0, 0, 8, 0);
                btns.Children.Add(reveal);
                btns.Children.Add(DS.PillButton(Text("完成", "Done"), () => win.Close(), variant: "primary"));
                DockPanel.SetDock(btns, Dock.Right);
                fRow.Children.Add(btns); fRow.Children.Add(doneLeft);
            }
            else
            {
                double estMb = outputKind == "audio" ? d.Length * 192 / 8192.0 : d.Length * (outW * (double)outH * fpsValue * 0.09 / 1_000_000.0) / 8.0;
                var est = DS.Text(outputKind == "source" ? "" : Text($"预计大小 · 约 {Math.Max(0.1, estMb):0.0} MB", $"Estimated · ~{Math.Max(0.1, estMb):0.0} MB"), 11.5, DS.TertiaryText);
                var btns = new StackPanel { Orientation = Orientation.Horizontal };
                if (localCts == null)
                {
                    var cancelBtn = DS.PillButton(Text("取消", "Cancel"), () => win.Close());
                    cancelBtn.Margin = new Thickness(0, 0, 8, 0);
                    btns.Children.Add(cancelBtn);
                    btns.Children.Add(DS.PillButton(Text("开始导出", "Export"), StartExport, icon: "share", variant: "primary"));
                }
                else
                {
                    btns.Children.Add(DS.PillButton(Text("取消导出", "Cancel export"), () => localCts?.Cancel(), icon: "stop", variant: "primary"));
                }
                DockPanel.SetDock(btns, Dock.Right);
                fRow.Children.Add(btns); fRow.Children.Add(est);
            }
            fStack.Children.Add(fRow);
            footerHost.Child = fStack;
        }

        async void StartExport()
        {
            if (localCts != null) return;
            if (outputKind == "source")
            {
                try
                {
                    var destDir = Path.Combine(folder, (string.IsNullOrWhiteSpace(baseName) ? "FoxRec" : baseName) + "-original");
                    Directory.CreateDirectory(destDir);
                    foreach (var name in new[] { "screen.mp4", "camera.mp4", "system.wav", "mic.wav", "pointer.csv", "markers.txt", "camera.offset" })
                    {
                        var src = Path.Combine(d.Folder, name);
                        if (File.Exists(src)) File.Copy(src, Path.Combine(destDir, name), true);
                    }
                    completedPath = destDir; ShowToast(Text("原始素材已导出", "Source media exported")); Rebuild();
                }
                catch (Exception ex) { Error(ex); }
                return;
            }
            bool audio = outputKind == "audio";
            string target = Path.Combine(folder, (string.IsNullOrWhiteSpace(baseName) ? "FoxRec" : baseName) + (audio ? ".m4a" : ".mp4"));
            if (new[] { d.Media, Path.Combine(d.Folder, "camera.mp4") }.Any(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase)))
            { Error(new IOException(Text("请选择其他文件名以保留项目素材。", "Choose another filename to preserve the source media."))); return; }
            int heightPx = new[] { 0, 1080, 1440, 2160 }[resolutionIndex];
            CancellationTokenSource? cts = null;
            try
            {
                cts = new CancellationTokenSource();
                localCts = cts; operation = cts; closeAfterCancel = false;
                progressLabel.Text = Text("正在导出…", "Exporting…"); progressPct.Text = "0%"; progressFill.Width = 0;
                Rebuild();

                var sw = Stopwatch.StartNew();
                var prog = new Progress<double>(p =>
                {
                    double clamped = Math.Clamp(p, 0, 1);
                    progressPct.Text = $"{Math.Round(clamped * 100):0}%";
                    progressFill.Width = Math.Max(6, progressBar.ActualWidth * clamped);
                    progressLabel.Text = Text($"正在导出…  已用 {sw.Elapsed:mm\\:ss}", $"Exporting…  {sw.Elapsed:mm\\:ss}");
                });
                await Task.Run(() => Media.Export(d, target, heightPx, fpsValue, audio, cts.Token, x => ((IProgress<double>)prog).Report(x)));
                completedPath = target;
                ShowToast(Text("导出完成", "Export complete"));
            }
            catch (Exception ex)
            {
                if (cts == null || !cts.IsCancellationRequested) Error(ex);
                else ShowToast(Text("已取消导出", "Export cancelled"));
            }
            finally
            {
                if (operation == cts) operation = null;
                if (localCts == cts) localCts = null;
                cts?.Dispose();
                if (closeAfterCancel && win.IsLoaded) win.Close();
                else Rebuild();
            }
        }

        Rebuild();
        win.ShowDialog();
    }

    static string SanitizeFileName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((raw ?? "").Where(ch => !invalid.Contains(ch)).ToArray()).Trim();
        return string.IsNullOrEmpty(cleaned) ? "FoxRec" : cleaned;
    }

    async void LoadThumbsIfNeeded()
    {
        thumbs?.Cancel(); if (doc == null) return;
        var cache = Analysis.CacheFor(doc);
        var d = doc; bool waveform = wave;
        if (cache.HasFrames)
        {
            // Instant in-memory zero-PNG strip rendering (<0.5 ms per clip!)
            double w = TrackWidth();
            double total = Math.Max(0.001, d.Length);
            for (int i = 0; i < d.Clips.Count && i < clipViews.Count; i++)
            {
                int px = (int)Math.Clamp(d.Clips[i].Length / total * w, 96, 640);
                clipViews[i].Thumb.Source = cache.RenderClipStripBitmap(d.Clips[i], waveform, px);
            }
            return;
        }
        var src = new CancellationTokenSource(); var ct = src.Token; var snap = d.Snapshot(); thumbs = src;
        try
        {
            await Task.Run(() =>
            {
                cache.EnsureAudio(snap, ct);
                cache.EnsureFrames(snap, ct);
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (ct.IsCancellationRequested || !ReferenceEquals(doc, d)) return;
            double w = TrackWidth();
            double total = Math.Max(0.001, d.Length);
            for (int i = 0; i < d.Clips.Count && i < clipViews.Count; i++)
            {
                int px = (int)Math.Clamp(d.Clips[i].Length / total * w, 96, 640);
                clipViews[i].Thumb.Source = cache.RenderClipStripBitmap(d.Clips[i], wave, px);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!ct.IsCancellationRequested) ShowToast(e.Message); }
        finally { if (thumbs == src) thumbs = null; src.Dispose(); }
    }
}
