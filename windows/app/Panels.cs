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

    async Task DetectCameraBars(Project project, Clip clip)
    {
        if (operation != null || doc != project || Index < 0) return;
        PausePlayer();
        using var stop = operation = new CancellationTokenSource();
        ShowToast(Text("正在检查摄像头黑边，按 Esc 取消", "Checking camera bars. Esc cancels."));
        try
        {
            var path = project.Track(clip, "camera.mp4");
            var crop = await Task.Run(() => CameraLetterbox.Detect(path, stop.Token, automatic: false), stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (doc != project || operation != stop) return;
            operation = null;
            if (crop == null)
            {
                ShowToast(Text("未检测到稳定黑边，已保留现有取景", "No consistent bars found. Framing unchanged."));
                return;
            }
            CommitScene(() => project.SetCameraAperture(clip, crop), true);
            ShowToast(Text("已调整当前录制的摄像头画面，可撤销", "Camera framing updated for this take. Ctrl+Z to undo."));
        }
        catch (OperationCanceledException) { ShowToast(Text("已取消检测", "Detection cancelled")); }
        catch (Exception ex) { Error(ex); }
        finally { if (operation == stop) operation = null; }
    }

    void Inspect(bool preserveScroll = false)
    {
        zoomReadout = null;
        if (!preserveScroll) HideInspectorValue();
        double savedScroll = preserveScroll ? inspectorScroll.VerticalOffset : 0;
        inspector.Children.Clear(); if (doc == null || Index < 0) return;
        inspectorPreview = null;
        if (!preserveScroll) inspectorScroll.ScrollToTop();
        if (group.Count != 0) { GroupInspector(); return; }
        if (ActiveLayer is { } layer) { tabStrip.Content = null; InspectLayer(layer); return; }
        if (ActiveCue is { } cue) { tabStrip.Content = null; InspectCaption(cue); return; }
        if (doc.Clips[Index].IsGap && ActiveEffect == null) { InspectSpace(doc.Clips[Index]); return; }
        if (overview && ActiveEffect == null) { InspectorOverview(doc.Clips[Index]); return; }
        RefreshTabStrip();
        InspectorBackButton();
        var c = doc.Clips[Index]; var s = ActiveEffect?.Scene ?? c.Scene;
        void Edit(Action fn) => CommitScene(fn, rebuildInspector: true);
        void EditSoft(Action fn) => CommitScene(fn, rebuildInspector: false);
        void Live(Action fn) => PreviewScene(fn);

        string scopeLabel = ActiveEffect != null
            ? (ActiveEffect.Kind == EffectKind.Motion ? Text(s.MotionMode == "screen3D" ? "屏幕 3D 片段" : "缩放片段", s.MotionMode == "screen3D" ? "Screen 3D" : "Zoom clip") : Text("效果片段", "Effect clip"))
            : tabKey switch
            {
                "开场" => Text("全片", "Project"),
                "运镜" => Text(s.MotionMode == "screen3D" ? "屏幕 3D" : "缩放", s.MotionMode == "screen3D" ? "Screen 3D" : "Zoom"),
                _ => doc.Clips.Count == 1 ? Text("全片", "Project") : Text($"第 {doc.MaterialNumber(Index)} 段", $"Clip {doc.MaterialNumber(Index)}")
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
                    var movie = doc.VideoBackground(s.BackgroundImage);
                    if (movie != null) actions.Children.Add(DS.Text(movie.Name, 12, DS.SecondaryText));
                    ImportAsset(actions, Text("选择背景图片…", "Choose background image…"), "background", v => { s.Material = null; s.BackgroundImage = v; });
                    if (doc.Assets.Any(a => a.Kind == "video" && a.RecordingId == null))
                    {
                        var choose = DS.PillButton(Text("选择项目视频…", "Use project video…"), () => { }, "film");
                        choose.Margin = new Thickness(0, 8, 0, 0);
                        choose.Click += (_, _) => Menu(choose, doc.Assets.Where(a => a.Kind == "video" && a.RecordingId == null)
                            .Select(a => (a.Name, (Action)(() => Edit(() => { s.Material = null; s.BackgroundImage = a.File; })))));
                        actions.Children.Add(choose);
                    }
                    if (s.BackgroundImage != null)
                    {
                        var rm = DS.PillButton(Text("移除背景素材", "Remove background media"), () => Edit(() => s.BackgroundImage = null), variant: "destructive");
                        rm.Margin = new Thickness(0, 8, 0, 0);
                        actions.Children.Add(rm);
                    }
                    if (s.BackgroundImage != null) actions.Children.Add(DS.BarSlider(Text("背景模糊", "Background blur"), s.BackgroundBlur, 0, 1, .01, v => $"{v:P0}",
                        v => Edit(() => s.BackgroundBlur = v), onPreview: v => Live(() => s.BackgroundBlur = v)));
                    bgItems.Add(actions);
                }
                inspector.Children.Add(DS.Section(Text("背景素材", "Background"), bgItems.ToArray()));
            }
            else if (frameKey == "布局")
            {
                void SetRadius(double px)
                {
                    if (s.FrameDetail is { } trim) s.FrameDetail = trim with { ContentRadius = px };
                    else s.Radius = px / 1000;
                }
                inspector.Children.Add(DS.Section(Text("画面与外观", "Appearance"), [
                    DS.ToggleRow(Text("显示主画面", "Show main footage"), !s.ScreenHidden, v => Edit(() => s.ScreenHidden = !v)),
                    DS.KnobRow(
                        DS.DialKnob(Text("边距", "Padding"), s.Padding * 100, 0, 35, 1, v => $"{v:0}%", v => EditSoft(() => s.Padding = v / 100), 40, v => Live(() => s.Padding = v / 100)),
                        DS.DialKnob(Text("圆角", "Radius"), s.FrameDetail?.ContentRadius ?? s.Radius * 1000, 0, 160, 2, v => $"{v:0}px", v => EditSoft(() => SetRadius(v)), 40, v => Live(() => SetRadius(v))),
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

                var extraAspect = DS.Segmented<string>(
                    [("3:4", "3:4", null), ("4:5", "4:5", null), ("2.39:1", "2.39:1", null), ("1:2.39", "1:2.39", null)],
                    doc.Ratio, v => Edit(() => doc.Ratio = v));
                var custom = DS.PillButton(Text("自定义宽高比…", "Custom aspect ratio…"), CustomRatio, "aspect");
                inspector.Children.Add(DS.Section(null, [extraAspect, custom], boxed: false));
                FrameworkElement Percent(string title, double value, double max, Action<double> update) =>
                    DS.BarSlider(title, value, 0, max, .005, v => $"{v * 100:0.#}%", v => Edit(() => update(v)), onPreview: v => Live(() => update(v)));
                inspector.Children.Add(DS.Section(Text("裁切边缘", "Crop edges"), [
                    DS.PillButton(Text("在画布上裁切", "Crop on canvas"), OpenCrop, "crop", id: "inspector.crop"),
                    Percent(Text("左", "Left"), s.CropLeft, Math.Max(.01, .98 - s.CropRight), v => s.CropLeft = v),
                    Percent(Text("右", "Right"), s.CropRight, Math.Max(.01, .98 - s.CropLeft), v => s.CropRight = v),
                    Percent(Text("上", "Top"), s.CropTop, Math.Max(.01, .98 - s.CropBottom), v => s.CropTop = v),
                    Percent(Text("下", "Bottom"), s.CropBottom, Math.Max(.01, .98 - s.CropTop), v => s.CropBottom = v),
                    DS.PillButton(Text("重置裁切", "Reset crop"), () => Edit(() => s.Crop = s.CropLeft = s.CropRight = s.CropTop = s.CropBottom = 0), "refresh")
                ]));
                inspector.Children.Add(DS.Section(Text("画面位置", "Screen placement"), [
                    DS.ToggleRow(Text("平滑衔接画框与摄像头", "Smooth frame and camera cuts"),
                        doc.SmoothCuts, v => Edit(() => doc.SmoothCuts = v)),
                    DS.BarSlider(Text("内容缩放", "Scale"), s.ContentScale, .1, 3, .01, v => $"{v:P0}", v => Edit(() => s.ContentScale = v), onPreview: v => Live(() => s.ContentScale = v)),
                    Percent("X", s.ContentX, 1, v => s.ContentX = v), Percent("Y", s.ContentY, 1, v => s.ContentY = v),
                    ColorChoices(Text("描边", "Stroke"), s.BorderColor, value => Edit(() => s.BorderColor = value)),
                    Percent(Text("描边不透明度", "Border opacity"), s.BorderOpacity, 1, v => s.BorderOpacity = v)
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
            else if (frameKey == "调色")
            {
                inspector.Children.Add(GradePanel(s.Grade, grade => s.Grade = grade));
                inspector.Children.Add(DS.InfoNote("layers", Text("只影响主画面。要单独调节图片或视频，请选中叠加轨素材。",
                    "Affects the main footage. Select an image or video overlay to adjust it separately.")));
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
                    var btn = SwiftViews.Hit(name, "mockup." + (key == "" ? "none" : key), card, _ => Edit(() => FrameAppearance.Select(s, key)));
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
                foreach (var (key, name) in new[]
                {
                    ("windows", "Windows"), ("windowDark", Text("深色窗框", "Dark window")), ("browser", Text("浏览器", "Browser")),
                    ("browserDark", Text("深色浏览器", "Dark browser")), ("phone", Text("手机", "Phone")), ("tablet", Text("平板", "Tablet"))
                })
                {
                    MockCard(key, name, mini =>
                    {
                        var row = new DockPanel { Margin = new Thickness(5) };
                        if (key is "phone" or "tablet")
                        {
                            row.Children.Add(new Border
                            {
                                Width = key == "phone" ? 25 : 55, Height = 45, BorderBrush = SwiftViews.ColorBrush("#101013"), BorderThickness = new Thickness(3),
                                Background = SwiftViews.ColorBrush("#5178A0"), CornerRadius = new CornerRadius(key == "phone" ? 7 : 4)
                            });
                        }
                        else
                        {
                            var strip = new Border { Height = key.StartsWith("browser") ? 14 : 10,
                                Background = SwiftViews.ColorBrush(key.EndsWith("Dark") ? "#303138" : "#F4F4F4") };
                            if (key.StartsWith("browser")) strip.Child = new Border { Background = SwiftViews.ColorBrush("#40808080"), Margin = new Thickness(12, 4, 12, 4), CornerRadius = new CornerRadius(3) };
                            if (key == "windows") strip.Child = DS.Text("   –   □   × ", 8, DS.SecondaryText);
                            DockPanel.SetDock(strip, Dock.Top); row.Children.Add(strip);
                            row.Children.Add(new Border { Background = SwiftViews.ColorBrush("#5178A0") });
                        }
                        mini.Child = row;
                    });
                }
                inspector.Children.Add(DS.Section(Text("样机外框", "Device mockup"), [grid]));
                if (currentMockup.Length != 0)
                {
                    var controls = new List<UIElement> {
                        DS.BarSlider(Text("边框倍率", "Frame scale"), s.FrameScale, .4, 2, .05, v => $"{v:0.##}×",
                            v => Edit(() => s.FrameScale = v), onPreview: v => Live(() => s.FrameScale = v))
                    };
                    if (currentMockup != "dark")
                    {
                        FrameAppearance Current() => s.FrameDetail ?? FrameAppearance.Defaults(currentMockup);
                        var detail = Current();
                        FrameworkElement Parameter(string text, double value, double min, double max, double step,
                            Func<double, string> format, Func<FrameAppearance, double, FrameAppearance> adjust)
                        {
                            void Set(double v) => s.FrameDetail = adjust(Current(), v);
                            return DS.BarSlider(text, value, min, max, step, format, v => Edit(() => Set(v)), onPreview: v => Live(() => Set(v)));
                        }
                        if (currentMockup == "phone")
                            controls.Add(DS.Segmented([("auto", Text("自动", "Auto"), (string?)null),
                                ("portrait", Text("竖向", "Portrait"), (string?)null), ("landscape", Text("横向", "Landscape"), (string?)null)],
                                detail.Direction, value => Edit(() => s.FrameDetail = Current() with { Direction = value }), insideTile: true));
                        else if (currentMockup != "tablet")
                            controls.Add(Parameter(Text("工具栏高度", "Toolbar height"), detail.Toolbar, .65, 1.6, .01, v => $"{v:P0}", (d,v) => d with { Toolbar = v }));
                        controls.Add(Parameter(Text("外框圆角", "Outer corners"), detail.OuterRadius, 0, 160, 1, v => $"{v:0} px", (d,v) => d with { OuterRadius = v }));
                        controls.Add(Parameter(Text("内容圆角", "Content corners"), detail.ContentRadius, 0, 160, 1, v => $"{v:0} px", (d,v) => d with { ContentRadius = v }));
                        if (currentMockup is not ("phone" or "tablet"))
                        {
                            bool browser = currentMockup.StartsWith("browser", StringComparison.Ordinal);
                            string label = browser ? Text("浏览器地址", "Browser address") : Text("窗口标题", "Window title");
                            string CurrentTitle() => browser ? s.BrowserAddress ?? s.FrameTitle : s.FrameTitle;
                            var title = Input(CurrentTitle(), label);
                            title.MaxLength = browser ? 240 : 120;
                            title.LostKeyboardFocus += (_, _) =>
                            {
                                if (title.Text != CurrentTitle()) EditSoft(() =>
                                {
                                    if (browser) s.BrowserAddress = title.Text; else s.FrameTitle = title.Text;
                                });
                            };
                            title.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Keyboard.ClearFocus(); e.Handled = true; } };
                            controls.Add(DS.Text(label, 12, DS.SecondaryText)); controls.Add(title);
                        }
                        controls.Add(DS.PillButton(Text("恢复样机默认值", "Reset frame style"), () => Edit(() => FrameAppearance.Select(s, currentMockup)),
                            "refresh", id: "frame.appearance.reset"));
                    }
                    inspector.Children.Add(DS.Section(Text("样机设置", "Frame settings"), [.. controls]));
                }
            }
        }
        else if (tabKey == "开场") OpeningControls(doc);
        else if (tabKey == "运镜")
        {
            if (ActiveEffect == null)
            {
                inspector.Children.Add(DS.PillButton(Text("在播放头放大   Z", "Zoom at playhead   Z"),
                    () =>
                    {
                        if (!ZoomScreen(new Point(still.ActualWidth / 2, still.ActualHeight / 2), 120))
                            ShowToast(Text("请将播放头放在可见主画面上", "Move the playhead to a visible picture."));
                    }, "zoom", "primary", id: "effect.add.Motion"));
                inspector.Children.Add(DS.InfoNote("cursorMotion", Text("把鼠标移到想放大的位置，向上滚动就会生成缩放片段。拖动两端调整时长。",
                    "Scroll up over the spot you want to enlarge. Drag either end of the new zoom to change its duration.")));
            }
            else if (ActiveEffect.DirectZoom && !ActiveEffect.IsIndependentMotion && s.MotionMode == "zoom")
            {
                QuickZoom(ActiveEffect, c);
                inspector.Children.Add(DS.InfoNote("cursorMotion", Text("滚轮调整倍数，拖动画面调整焦点。滚回 1× 可移除这段缩放。",
                    "Scroll to zoom and drag the picture to reframe. Scroll back to 1× to remove this zoom.")));
            }
            void EditMotion(Action<Scene> fn, bool rebuild = true) => CommitScene(() => fn(EnsureMotionEffectForEdit().Scene), rebuildInspector: rebuild);
            void LiveMotion(Action<Scene> fn) => PreviewScene(() => fn(EnsureMotionEffectForEdit().Scene));

            bool is3D = s.MotionMode == "screen3D";
            if (!is3D)
            {
                bool video = ActiveEffect?.IsVideoZoom == true;
                if (ActiveEffect != null && (video || doc.Layers.Any(l => l.Kind == "video")))
                    inspector.Children.Add(DS.Section(Text("缩放对象", "Zoom target"), [
                        DS.Segmented([(false, Text("主画面", "Screen"), (string?)"display"),
                            (true, Text("叠加视频", "Overlay video"), "film")], video, overlay =>
                        {
                            if (video == overlay) return;
                            hiddenRows.Remove(overlay ? "videoZoom" : "Motion"); RememberTracks(); Gutter();
                            EditMotion(ms =>
                            {
                                ms.ZoomOverlay = overlay;
                                if (overlay) ms.AutoZoom = ms.FollowCursor = ms.ClickFocus = false;
                            });
                        }, true)
                    ]));
                if (ActiveEffect != null && !video)
                {
                    var followSeg = DS.Segmented(
                        [(true, Text("跟随光标", "Follow cursor"), (string?)null), (false, Text("手动定位", "Manual focus"), (string?)null)],
                        s.FollowCursor, v => EditMotion(ms => { ms.FollowCursor = v; ms.AutoZoom = false; }));
                    followSeg.Margin = new Thickness(0, 0, 0, 10);
                    inspector.Children.Add(followSeg);
                }
                else if (ActiveEffect == null)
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

                if (ActiveEffect == null && !c.Frozen && File.Exists(doc.Track(c, "pointer.csv")))
                    inspector.Children.Add(DS.PillButton(Text("按点击生成运镜", "Add zooms at clicks"), () => PlanClickZoom(c),
                        icon: "target", id: "zoom.generate"));
                if (ActiveEffect != null && s.FollowCursor)
                    inspector.Children.Add(DS.ToggleRow(Text("稳定点击区域", "Steady click area"), s.ClickFocus,
                        value => EditMotion(ms => ms.ClickFocus = value)));
                void FocusAt(Scene ms, double fx, double fy)
                {
                    ms.FocusX = fx; ms.FocusY = fy; ms.AutoZoom = false; ms.FollowCursor = false;
                    if (ms.Zoom < 1.05) ms.Zoom = 1.4;
                }
                var map = DS.ZoomFocusMap(video ? null : still.Source, s.FocusX, s.FocusY,
                    (fx, fy) => EditMotion(ms => FocusAt(ms, fx, fy)), out var focusImage,
                    (fx, fy) => LiveMotion(ms => FocusAt(ms, fx, fy)));
                if (video) FocusVideo(ActiveEffect!, focusImage);
                else inspectorPreview = focusImage;
                inspector.Children.Add(map);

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
                            EditMotion(ms =>
                            {
                                ms.MotionMode = v; ms.MovesCard = v == "screen3D"; ms.ZoomOverlay = false;
                                if (ms.MovesCard && Math.Abs(ms.Tilt) < 0.1 && Math.Abs(ms.TiltY) < 0.1) ms.Tilt = 10;
                                if (!ms.MovesCard)
                                {
                                    ms.Tilt = ms.TiltY = ms.Roll = 0; ms.DynamicTilt = false;
                                    ms.Zoom = Math.Max(1, ms.Zoom);
                                }
                            });
                        else
                            Edit(() => s.MotionMode = v);
                    }, insideTile: true)
            ]));

            inspector.Children.Add(DS.Section(Text("节奏", "Pace"), [
                DS.Segmented([(false, Text("推进后保持", "Hold"), (string?)null), (true, Text("缓缓推进", "Slow push"), (string?)null)],
                    s.PushIn, v => EditMotion(ms => { ms.PushIn = v; if (v && ms.Zoom <= 1) ms.Zoom = 1.4; }), insideTile: true)
            ]));
            if (!s.PushIn) CurveControls(s);
            if (!is3D)
            {
                double spanDur = ActiveEffect != null ? Math.Max(.2, (ActiveEffect.End - ActiveEffect.Start) / c.Speed) : Math.Max(.2, c.Length);
                double relTime = ActiveEffect != null ? (doc.Map(seek.Value).Source - ActiveEffect.Start) / c.Speed : seek.Value - doc.Begin(Index);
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
                if (s.PushIn)
                {
                    curveItems.Clear();
                    curveItems.Add(DS.BarSlider(Text("结束倍率", "End zoom"), s.Zoom, 1, 6, .05, v => $"{v:0.##}×",
                        v => EditMotion(ms => ms.Zoom = v), onPreview: v => LiveMotion(ms => ms.Zoom = v)));
                }
                var applyAll = DS.PillButton(Text("将倍率应用到全部缩放", "Apply zoom to all"), () => Edit(() =>
                {
                    foreach (var ef in doc.Effects.Where(e => e.Kind == EffectKind.Motion && e.Scene.MotionMode == "zoom")) ef.Scene.Zoom = s.Zoom;
                    for (int i = 0; i < doc.Clips.Count; i++)
                        if (doc.Clips[i].Scene is { MotionMode: "zoom", Zoom: > 1.01 }) doc.Clips[i].Scene.Zoom = s.Zoom;
                    if (interactive) SettingsStore.Creation = SettingsStore.Creation with { Zoom = s.Zoom };
                }), icon: "layers", id: "zoom.applyAll");
                curveItems.Add(applyAll);
                inspector.Children.Add(DS.Section(Text("缩放曲线", "Zoom curve"), curveItems.ToArray()));
            }
            else
            {
                inspector.Children.Add(DS.Section(Text("空间姿态", "3D attitude"), [
                    DS.TiltPad(s.Tilt, s.TiltY, (tx, ty) => EditMotion(ms => { ms.Tilt = tx; ms.TiltY = ty; }, rebuild: false), (tx, ty) => LiveMotion(ms => { ms.Tilt = tx; ms.TiltY = ty; })),
                    DS.BarSlider(Text("目标大小", "Scale"), s.Zoom, s.MovesCard ? .2 : 1, 4, .05, v => v.ToString("0.##") + "×", v => EditMotion(ms => ms.Zoom = v, rebuild: false), onPreview: v => LiveMotion(ms => ms.Zoom = v)),
                    DS.ToggleRow(Text("跟随光标", "Follow cursor"), s.FollowCursor, v => EditMotion(ms => { ms.FollowCursor = v; ms.AutoZoom = false; if (v && ms.Zoom <= 1) ms.Zoom = 1.4; })),
                    DS.ToggleRow(Text("聚焦虚化", "Focus blur"), s.FocusBlur, v => EditMotion(ms => ms.FocusBlur = v)),
                    DS.BarSlider(Text("聚焦范围", "Focus radius"), s.FocusRadius, .03, .7, .01, v => $"{v:P0}", v => EditMotion(ms => ms.FocusRadius = v), onPreview: v => LiveMotion(ms => ms.FocusRadius = v)),
                    DS.BarSlider(Text("虚化强度", "Blur strength"), s.FocusStrength, .05, 1, .01, v => $"{v:P0}", v => EditMotion(ms => ms.FocusStrength = v), onPreview: v => LiveMotion(ms => ms.FocusStrength = v))
                ]));
                if (s.MovesCard)
                {
                    inspector.Children.Add(DS.Section(Text("画面位置与透视", "Position & perspective"), [
                        DS.ZoomFocusMap(still.Source, s.FocusX, s.FocusY,
                            (fx, fy) => EditMotion(ms => { ms.FocusX = fx; ms.FocusY = fy; ms.FollowCursor = false; }), out inspectorPreview,
                            (fx, fy) => LiveMotion(ms => { ms.FocusX = fx; ms.FocusY = fy; ms.FollowCursor = false; })),
                        DS.BarSlider(Text("平面旋转", "Roll"), s.Roll, -180, 180, 1, v => $"{v:0}°",
                            v => EditMotion(ms => ms.Roll = v, false), onPreview: v => LiveMotion(ms => ms.Roll = v)),
                        DS.BarSlider(Text("透视", "Perspective"), s.Perspective, 0, 2, .01, v => $"{v:0.00}",
                            v => EditMotion(ms => ms.Perspective = v, false), onPreview: v => LiveMotion(ms => ms.Perspective = v)),
                        DS.ToggleRow(Text("跟随光标动态倾斜", "Dynamic cursor tilt"), s.DynamicTilt && s.FollowCursor,
                            v => EditMotion(ms => { ms.DynamicTilt = v; if (v) ms.FollowCursor = true; })),
                        DS.BarSlider(Text("进入", "Enter"), s.EnterDuration, 0, 5, .05, v => $"{v:0.##} s",
                            v => EditMotion(ms => ms.EnterDuration = v, false), onPreview: v => LiveMotion(ms => ms.EnterDuration = v)),
                        DS.BarSlider(Text("返回", "Return"), s.ExitDuration, 0, 5, .05, v => $"{v:0.##} s",
                            v => EditMotion(ms => ms.ExitDuration = v, false), onPreview: v => LiveMotion(ms => ms.ExitDuration = v))
                    ]));
                }
                else inspector.Children.Add(DS.PillButton(Text("转换为独立 3D 运镜", "Convert to independent 3D motion"),
                    () => EditMotion(ms => ms.MovesCard = true), "cube", id: "motion.independent"));
            }
        }
        else if (tabKey == "光标")
        {
            var styleItems = new List<UIElement> { CursorChoices(s) };
            if (s.Cursor != "Hidden")
            {
                styleItems.Add(DS.BarSlider(Text("大小", "Size"), s.CursorScale, .25, 4, .05, v => v.ToString("0.##") + "×", v => Edit(() => s.CursorScale = v)));
                styleItems.Add(DS.ToggleRow(Text("点击时按下", "Press on click"), s.PressOnClick, v => Edit(() => s.PressOnClick = v)));
                styleItems.Add(DS.ToggleRow(Text("静止后隐藏", "Hide when idle"), s.HideIdle, v => Edit(() => s.HideIdle = v)));
                if (s.HideIdle) styleItems.Add(DS.BarSlider(Text("隐藏延时", "Idle delay"), s.IdleDelay, .1, 8, .1, v => $"{v:0.0}s", v => Edit(() => s.IdleDelay = v)));
            }
            inspector.Children.Add(DS.Section(Text("光标样式", "Cursor style"), styleItems.ToArray()));
            if (s.Cursor != "Hidden")
            {
                inspector.Children.Add(PointerRhythm(s));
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
                    clickItems.Add(DS.Segmented([("ripple", Text("涟漪", "Ripple"), (string?)null), ("glow", Text("光晕", "Glow"), (string?)null),
                        ("pulse", Text("双环", "Pulse"), (string?)null), ("burst", Text("微闪", "Burst"), (string?)null)], s.ClickStyle, v => Edit(() => s.ClickStyle = v)));
                    clickItems.Add(colors);
                    clickItems.Add(DS.BarSlider(Text("不透明度", "Opacity"), s.ClickOpacity, .05, 1, .01, v => $"{v:P0}", v => Edit(() => s.ClickOpacity = v)));
                    clickItems.Add(DS.BarSlider(Text("反馈大小", "Effect scale"), s.ClickScale, .3, 3, .05, v => $"{v:0.##}×", v => Edit(() => s.ClickScale = v)));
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
            bool primary = c.PrimaryCamera && ActiveEffect == null;
            inspector.Children.Add(LayoutSection(c));
            if (primary)
                inspector.Children.Add(DS.InfoNote("camera", Text("在视频上方时，全屏摄像头自动缩为画中画。可在叠加视频中切换上下顺序。", "When above a video, the full-screen camera moves into an inset. Choose the order on the video layer.")));
            inspector.Children.Add(DS.Section(null, [DS.ToggleRow(Text("显示摄像头", "Show camera"), !s.CameraHidden, v => Edit(() => s.CameraHidden = !v))]));
            if (!s.CameraHidden)
            {
                inspector.Children.Add(DS.Section(Text("位置与形状", "Position & shape"), [
                    DS.Segmented(
                        [("TL", Text("左上", "TL"), (string?)null), ("TR", Text("右上", "TR"), (string?)null), ("BL", Text("左下", "BL"), (string?)null), ("BR", Text("右下", "BR"), (string?)null)],
                        s.CameraCorner, v => Edit(() => { s.CameraCorner = v; s.CameraX = s.CameraY = -1; }), insideTile: true),
                    DS.Segmented(
                        [("rounded", Text("原始比例", "Original"), "shapeRounded"), ("circle", Text("圆形", "Circle"), "shapeCircle")],
                        s.CameraShape, v => Edit(() => s.CameraShape = v), insideTile: true),
                    DS.Segmented([("square", Text("方形", "Square"), (string?)null), ("portrait", Text("竖屏", "Portrait"), (string?)null),
                        ("wide", Text("宽屏", "Wide"), (string?)null)], s.CameraShape, v => Edit(() => s.CameraShape = v)),
                    DS.ToggleRow(Text("全屏摄像头", "Full-screen camera"), primary ? !s.PrimaryInset : s.CameraFullscreen, v => Edit(() =>
                    {
                        s.CameraFullscreen = v;
                        if (primary) s.PrimaryInset = !v;
                    }))
                ]));
                inspector.Children.Add(DS.Section(Text("外观", "Appearance"), [
                    DS.Segmented([(true, Text("贴边定位", "Edge docking"), (string?)null), (false, Text("中心定位", "Center"), null)],
                        s.CameraDocked, v => Edit(() => s.CameraDocked = v), insideTile: true),
                    DS.KnobRow(
                        DS.DialKnob(Text("大小", "Size"), s.CameraSize * 100, 5, 80, 1, v => $"{v:0}%", v => Edit(() => s.CameraSize = v / 100)),
                        DS.DialKnob(Text("圆角", "Roundness"), s.CameraRoundness * 100, 0, 100, 5, v => $"{v:0}%", v => Edit(() => s.CameraRoundness = v / 100))
                    ),
                    DS.BarSlider(Text("描边", "Border"), s.CameraBorder, 0, 18, .5, v => $"{v:0.#} px", v => Edit(() => s.CameraBorder = v), onPreview: v => Live(() => s.CameraBorder = v)),
                    DS.BarSlider(Text("阴影", "Shadow"), s.CameraShadow, 0, 1, .01, v => $"{v:P0}", v => Edit(() => s.CameraShadow = v), onPreview: v => Live(() => s.CameraShadow = v)),
                    DS.BarSlider(Text("不透明度", "Opacity"), s.CameraOpacity, 0, 1, .01, v => $"{v:P0}", v => Edit(() => s.CameraOpacity = v), onPreview: v => Live(() => s.CameraOpacity = v)),
                    DS.ToggleRow(Text("镜像摄像头", "Mirror camera"), s.CameraMirror, v => Edit(() => s.CameraMirror = v)),
                    DS.ToggleRow(Text("摄像头出场动画", "Camera entrance"), s.CameraIntro, v => Edit(() => s.CameraIntro = v))
                ]));
                inspector.Children.Add(DS.Section(Text("缩放联动", "Zoom link"), [
                    DS.BarSlider(Text("录屏放大时", "When zoomed in"), s.CameraScaleDuringZoom, .35, 1.25, .01,
                        v => $"{v:0.00}×", v => Edit(() => s.CameraScaleDuringZoom = v), onPreview: v => Live(() => s.CameraScaleDuringZoom = v)),
                    DS.Text(Text("设为 1× 可保持摄像头大小不变。", "Set to 1× for a constant camera size."), 11, DS.SecondaryText)
                ]));
                if (ActiveEffect?.Kind == EffectKind.Camera)
                    inspector.Children.Add(DS.Section(Text("摄像头运镜", "Camera motion"), [
                        DS.BarSlider(Text("进入", "In"), s.CameraEnterDuration, 0, 3, .05, v => $"{v:0.00} s", v => Edit(() => s.CameraEnterDuration = v)),
                        DS.BarSlider(Text("返回", "Return"), s.CameraExitDuration, 0, 3, .05, v => $"{v:0.00} s", v => Edit(() => s.CameraExitDuration = v))
                    ]));
                if (!c.PrimaryCamera && ActiveEffect == null && File.Exists(doc.Track(c, "camera.mp4")))
                {
                    var project = doc;
                    var items = new List<UIElement>();
                    if (project.CameraAperture(c) is { } crop)
                    {
                        items.Add(DS.ToggleRow(Text("裁去摄像头黑边", "Trim camera bars"), crop.Enabled,
                            value => Edit(() => project.SetCameraAperture(c, crop with { Enabled = value }))));
                        items.Add(DS.Text(Text($"保留宽 {crop.Width:P0} · 高 {crop.Height:P0}", $"Keep {crop.Width:P0} width · {crop.Height:P0} height"), 11, DS.SecondaryText));
                    }
                    items.Add(DS.PillButton(Text("检测黑边", "Detect bars"), () => _ = DetectCameraBars(project, c),
                        "crop", id: "camera.detectBars"));
                    inspector.Children.Add(DS.Section(Text("当前录制的相机画面", "Camera source for this take"), [..items]));
                }
                inspector.Children.Add(DS.Section(Text("蒙版取景", "Camera framing"), [
                    DS.BarSlider(Text("取景倍率", "Zoom"), s.CameraZoom, 1, 4, .05, v => $"{v:0.##}×", v => Edit(() => s.CameraZoom = v), onPreview: v => Live(() => s.CameraZoom = v)),
                    DS.BarSlider(Text("水平位置", "Pan X"), s.CameraPanX, 0, 1, .01, v => $"{v:P0}", v => Edit(() => s.CameraPanX = v), onPreview: v => Live(() => s.CameraPanX = v)),
                    DS.BarSlider(Text("垂直位置", "Pan Y"), s.CameraPanY, 0, 1, .01, v => $"{v:P0}", v => Edit(() => s.CameraPanY = v), onPreview: v => Live(() => s.CameraPanY = v)),
                    DS.PillButton(Text("重置取景", "Reset framing"), () => Edit(() => { s.CameraZoom = 1; s.CameraPanX = s.CameraPanY = .5; }), "refresh")
                ]));
                inspector.Children.Add(DS.Section(Text("美颜与同步", "Appearance & sync"), [
                    DS.BarSlider(Text("柔肤", "Smooth"), s.CameraBeauty, 0, 1, .01, v => $"{v:P0}", v => Edit(() => s.CameraBeauty = v)),
                    DS.BarSlider(Text("提亮", "Brighten"), s.CameraLight, 0, 1, .01, v => $"{v:P0}", v => Edit(() => s.CameraLight = v)),
                    c.PrimaryCamera ? DS.PillButton(Text("恢复原画面", "Reset appearance"), () => Edit(() =>
                    {
                        s.CameraMirror = s.PrimaryInset = s.CameraHidden = false;
                        s.CameraLight = s.CameraBeauty = 0;
                        s.CameraOpacity = 1; s.CameraFullscreen = true;
                    }), "refresh") : DS.BarSlider(Text("摄像头提前", "Camera advance"), s.CameraLead, -2, 2, .01, v => $"{v * 1000:+0;-0;0} ms", v => Edit(() => s.CameraLead = v))
                ]));
                if (!c.PrimaryCamera) TrackSyncSettings(c);
            }
        }
        else
        {
            bool hasSys = !c.AudioInLayers && File.Exists(doc.Track(c, "system.wav"));
            bool hasMic = !c.AudioInLayers && File.Exists(doc.Track(c, "mic.wav"));
            if (SourceSoundButton(Index) is { } separate)
            {
                separate.Margin = new Thickness(0, 0, 0, 10);
                inspector.Children.Add(separate);
            }
            if (c.AudioInLayers)
                inspector.Children.Add(DS.InfoNote("waveform", Text("请在音频轨上选择片段，调整音量、淡入和淡出。",
                    "Select an audio clip on the timeline to adjust volume and fades.")));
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
            if (!c.AudioInLayers) inspector.Children.Add(mixer);

            var inputSource = doc.Source(c);
            double lead = inputSource?.AudioLead ?? doc.AudioLead;
            inspector.Children.Add(DS.Section(Text("混音", "Mix"), [
                DS.ToggleRow(Text("人声响度自适应", "Level microphone speech"), doc.NormalizeVoice, v => Edit(() => doc.NormalizeVoice = v)),
                DS.ToggleRow(Text("说话时压低背景声", "Duck background under speech"), doc.DuckMusic, v => Edit(() => doc.DuckMusic = v))
            ]));
            VoiceControls(doc);
            inspector.Children.Add(DS.Disclosure(Text("音画同步", "Audio sync"), $"{lead * 1000:+0;-0;0} ms", () =>
                DS.BarSlider(Text("声音提前（秒）", "Audio advance (s)"), lead, -1, 1, .005, v => $"{v * 1000:+0;-0;0} ms", v => Edit(() =>
                {
                    if (inputSource == null) doc.AudioLead = v;
                    else doc.Sources[doc.Sources.IndexOf(inputSource)] = inputSource with { AudioLead = v };
                }))));

            if (hasMic) TrackSyncSettings(c, microphone: true);
            var markers = MarkerTimes().ToArray();
            if (markers.Length > 0)
            {
                var list = new StackPanel();
                foreach (double marker in markers)
                {
                    var btn = DS.PillButton(Timecode(marker), () => seek.Value = marker, icon: "bookmark");
                    btn.Margin = new Thickness(0, 0, 0, 4); list.Children.Add(btn);
                }
                inspector.Children.Add(DS.Section(Text("录制标记", "Recording markers"), [list]));
            }
        }
        EffectControls();
        if (preserveScroll) Dispatcher.BeginInvoke(() => inspectorScroll.ScrollToVerticalOffset(savedScroll));
    }

    void CustomRatio()
    {
        if (doc == null) return;
        var panel = new StackPanel { Margin = new Thickness(18) };
        var win = Dialog(this, Text("自定义宽高比", "Custom aspect ratio"), panel, 365);
        var size = doc.Size(0);
        var ratio = Input(doc.Ratio == "Source" ? $"{size.W}:{size.H}" : doc.Ratio, Text("宽度与高度", "Width and height"));
        var feedback = DS.Text(Text("例如 3:2、2.39:1 或 1080:1920", "Examples  3:2, 2.39:1 or 1080:1920"), 12, DS.SecondaryText);
        var apply = DS.PillButton(Text("应用", "Apply"), () =>
        {
            var parts = ratio.Text.Replace('：', ':').Split(':');
            if (parts.Length != 2 || !double.TryParse(parts[0], out double x) || !double.TryParse(parts[1], out double y) ||
                !(x > 0 && x <= 100000 && y > 0 && y <= 100000 && x / y >= .1 && x / y <= 10))
            { feedback.Text = Text("请填写 1:10 至 10:1 之间的比例。", "Enter a ratio between 1:10 and 10:1."); return; }
            CommitScene(() => doc.Ratio = Tools.N(x) + ":" + Tools.N(y), true);
            win.DialogResult = true;
        }, "check", "primary");
        apply.IsDefault = true;
        panel.Children.Add(DS.Section(null, [ratio, feedback, apply], false));
        win.Loaded += (_, _) => { ratio.Focus(); ratio.SelectAll(); };
        win.ShowDialog();
    }

    (double Start, double End) SelectedMainRange()
    {
        var d = doc!;
        int first = d.Clips.FindIndex(c => Selected(Part.Clip, c.Lineage));
        int last = d.Clips.FindLastIndex(c => Selected(Part.Clip, c.Lineage));
        if (first < 0) first = last = Index;
        return (d.Begin(first), d.Begin(last + 1));
    }

    void ExportDialog(string initialKind = "video", bool selectedClips = false)
    {
        if (doc == null || operation != null) return;
        var selected = selectedClips ? SelectedMainRange() : Range;
        PausePlayer(); if (!FlushSave()) return;
        var d = doc.Snapshot();
        var preset = d.VideoExport?.Valid() ?? SettingsStore.DefaultVideo;
        var profile = new ExportProfile(preset.Hevc, preset.Quality, SettingsStore.HardwareExport, preset.Variable);
        string outputKind = initialKind;
        bool splitChapters = false, includeCaptions = false;
        int videoHeight = preset.Height, pngHeight = 0;
        int fpsValue = preset.Fps, gifFps = 15, gifHeight = 480;
        double playhead = Math.Clamp(seek.Value, 0, d.Length);
        var clipIndex = d.Map(playhead).Index;
        double clipStart = d.Begin(clipIndex);
        var ranges = new List<(string, string, string?)>
        {
            ("all", Text("全片", "All"), null), ("clip", Text("当前片段", "Current clip"), null)
        };
        if (selected.HasValue) ranges.Add(("selection", Text("选区", "Selection"), null));
        string scope = selected.HasValue ? "selection" : "all";
        ExportInterval CurrentRange() => outputKind == "source" ? new(0, d.Length) : scope switch
        {
            "clip" => new(clipStart, clipStart + d.Clips[clipIndex].Length),
            "selection" when selected is { } part => new(part.Start, part.End),
            _ => new(0, d.Length)
        };
        List<Chapter> ChapterList() => outputKind is "video" or "audio"
            ? ChapterDelivery.Plan(d, CurrentRange(), outputKind == "audio", fpsValue) : [];
        int HeightPx() => outputKind switch { "gif" => gifHeight, "frame" => pngHeight, _ => videoHeight };
        void SaveVideoSettings()
        {
            var output = new VideoOutput(videoHeight, fpsValue, profile.Hevc, profile.Quality, profile.Variable);
            if (doc == null || doc.VideoExport == output) return;
            doc.VideoExport = d.VideoExport = output;
            ScheduleSave();
        }
        string Extension() => outputKind switch { "audio" => ".m4a", "frame" => ".png", "gif" => ".gif", "video" => ".mp4", _ => "" };
        string folder = SettingsStore.ExportFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string baseName = SanitizeFileName(d.DisplayTitle);
        string? completedPath = null;
        CancellationTokenSource? localCts = null;
        bool closeAfterCancel = false;

        var root = new StackPanel { Background = DS.PanelSurface };
        var win = Dialog(this, Text("导出作品", "Export"), root, Math.Min(792, SystemParameters.WorkArea.Width - 12));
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
        cols.Height = Math.Clamp(SystemParameters.WorkArea.Height - 218, 225, 538);
        var optionsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = leftHost, Padding = new Thickness(0, 0, 6, 0)
        };
        var summaryScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = rightHost
        };
        Grid.SetColumn(summaryScroll, 2);
        cols.Children.Add(optionsScroll); cols.Children.Add(summaryScroll);
        root.Children.Add(cols);

        var footerHost = new Border { MinHeight = 80, Margin = new Thickness(24, 0, 24, 16) };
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
            var chapters = ChapterList();
            bool split = splitChapters && chapters.Count > 1;
            string ext = split ? "-chapters" : Extension();
            var interval = CurrentRange();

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
                    [("video", Text("视频", "Video"), (string?)null), ("audio", Text("音频", "Audio"), null), ("gif", "GIF", null),
                        ("frame", "PNG", null), ("source", Text("原始素材", "Raw"), null)],
                    outputKind, v =>
                    {
                        outputKind = v; completedPath = null; Rebuild();
                        if (rightHost.Child is FrameworkElement result) SurfaceMotion.Reveal(result);
                    }, insideTile: true)
            ], boxed: false));
            if (outputKind is "video" or "audio" or "gif")
                leftHost.Children.Add(DS.Section(Text("范围", "Range"), [
                    DS.Segmented(ranges.ToArray(), scope, v => { scope = v; completedPath = null; Rebuild(); }, insideTile: true)
                ], boxed: false));

            if (chapters.Count > 1)
            {
                var chapterOptions = new List<UIElement>
                {
                    DS.Segmented([(false, Text("单个文件", "Single file"), (string?)null),
                        (true, Text("按章节", "By chapter"), "bookmark")], split,
                        v => { splitChapters = v; completedPath = null; Rebuild(); }, true)
                };
                if (split && d.Captions.Count > 0)
                    chapterOptions.Add(DS.ToggleRow(Text("另存全部语言的 SRT", "Include all languages as SRT"), includeCaptions,
                        v => { includeCaptions = v; completedPath = null; Rebuild(); }));
                leftHost.Children.Add(DS.Section(Text($"标记分章 · {chapters.Count} 段", $"Chapters · {chapters.Count} parts"), [..chapterOptions]));
            }
            if (outputKind is "video" or "frame")
                leftHost.Children.Add(DS.Section(Text("分辨率", "Resolution"), [
                    DS.Segmented([(0, Text("原始", "Source"), (string?)null), (720, "720p", null), (1080, "1080p", null), (1440, "1440p", null), (2160, "4K", null)],
                        HeightPx(), v =>
                        {
                            if (outputKind == "frame") pngHeight = v;
                            else { videoHeight = v; SaveVideoSettings(); }
                            completedPath = null; Rebuild();
                        }, insideTile: true)
                ], boxed: false));
            if (outputKind == "video")
            {
                var fpsLbl = DS.Text(Text("帧率", "Frame rate"), 12, DS.SecondaryText);
                leftHost.Children.Add(DS.Section("", [
                    fpsLbl,
                    DS.Segmented([(30, "30 FPS", (string?)null), (60, "60 FPS", (string?)null)],
                        fpsValue, v => { fpsValue = v; SaveVideoSettings(); completedPath = null; Rebuild(); }, insideTile: true),
                    DS.Segmented([(false, Text("固定帧率", "Constant FPS"), (string?)null),
                        (true, Text("合并相同帧", "Merge identical frames"), null)], profile.Variable,
                        v => { profile = profile with { Variable = v }; SaveVideoSettings(); completedPath = null; Rebuild(); }, insideTile: true),
                    DS.Text(Text("编码", "Video codec"), 12, DS.SecondaryText),
                    DS.Segmented([(false, "H.264", (string?)null), (true, "HEVC", (string?)null)],
                        profile.Hevc, v => { profile = profile with { Hevc = v }; SaveVideoSettings(); completedPath = null; Rebuild(); }, insideTile: true),
                    DS.Text(Text("画质", "Quality"), 12, DS.SecondaryText),
                    DS.Segmented([(0, Text("体积优先", "Compact"), (string?)null), (1, Text("高质量", "High"), (string?)null), (2, Text("极致", "Maximum"), (string?)null)],
                        profile.Quality, v => { profile = profile with { Quality = v }; SaveVideoSettings(); completedPath = null; Rebuild(); }, insideTile: true),
                    DS.ToggleRow(Text("优先硬件编码", "Prefer hardware encoding"), profile.Hardware, v =>
                    { profile = profile with { Hardware = v }; SettingsStore.HardwareExport = v; completedPath = null; }),
                    DS.Text(Text("硬件不可用时自动使用软件编码。", "Falls back to software if unavailable."), 11, DS.TertiaryText)
                ]));
                if (profile.Variable) leftHost.Children.Add(DS.InfoNote("info",
                    Text("可变帧率（VFR）只合并成片中连续相同的画面，声音和时长不变。若要导入要求固定帧率的软件，请选固定帧率。",
                        "VFR holds identical pictures for their full duration with the same audio. Use constant FPS for editors that require it.")));
            }
            else if (outputKind == "gif")
            {
                leftHost.Children.Add(DS.Section(Text("循环动图", "Looping GIF"), [
                    DS.Segmented([(360, "360p", (string?)null), (480, "480p", null), (720, "720p", null)], gifHeight,
                        v => { gifHeight = v; completedPath = null; Rebuild(); }, insideTile: true),
                    DS.Segmented([(10, "10 FPS", (string?)null), (15, "15 FPS", null), (20, "20 FPS", null)], gifFps,
                        v => { gifFps = v; completedPath = null; Rebuild(); }, insideTile: true)
                ]));
                leftHost.Children.Add(DS.InfoNote("info", Text("GIF 不含声音。建议用 I 和 O 选取关键几秒，减小体积。", "GIFs are silent. Mark a few seconds with I and O to keep the file small.")));
            }
            else if (outputKind == "frame")
            {
                leftHost.Children.Add(DS.InfoNote("camera", Text("保存播放头处的完整画面，包含字幕与画中画。", "Save the frame at the playhead with captions and overlays.")));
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

            int heightPx = HeightPx();
            var (outW, outH) = outputKind == "video" ? profile.Dimensions(d, heightPx) : d.Size(heightPx);
            void Row(string k, string v)
            {
                var r = new DockPanel { Height = 26 };
                var val = DS.Text(v, 12, DS.PrimaryText, FontWeights.Medium); DockPanel.SetDock(val, Dock.Right);
                r.Children.Add(val); r.Children.Add(DS.Text(k, 12, DS.SecondaryText));
                summary.Children.Add(r);
            }
            Row(Text("格式", "Format"), outputKind switch
            {
                "video" => profile.Hevc ? "MP4 (HEVC / AAC)" : "MP4 (H.264 / AAC)", "audio" => "M4A (AAC)",
                "gif" => "GIF", "frame" => "PNG", _ => Text("原始文件", "Source files")
            });
            if (outputKind is "video" or "gif" or "frame")
            {
                Row(Text("分辨率", "Resolution"), $"{outW} × {outH}");
                if (outputKind == "video" && (outW, outH) != d.Size(heightPx))
                    summary.Children.Add(DS.InfoNote("info", Text("H.264 长边上限为 4096 像素。选择 HEVC 可保留请求尺寸。", "H.264 limits the long edge to 4096 px. Choose HEVC for the requested size.")));
                if (outputKind != "frame") Row(Text("帧率", "Frame rate"), outputKind == "video" && profile.Variable
                    ? $"VFR · ≤ {fpsValue} fps" : $"{(outputKind == "video" ? fpsValue : gifFps)} fps");
                if (outputKind == "video") Row(Text("目标码率", "Target bitrate"), $"{profile.VideoRate(outW, outH, fpsValue) / 1e6:0.##} Mbps");
                if (d.Captions.Count > 0) Row(Text("字幕", "Captions"), d.CaptionStyle.Visible ? Text("烧录到画面", "Burned in") : Text("已隐藏", "Hidden"));
            }
            if (outputKind == "frame") Row(Text("播放头", "Playhead"), Timecode(playhead));
            else
            {
                if (scope != "all" && outputKind != "source") Row(Text("范围", "Range"), $"{Timecode(interval.Start)} – {Timecode(interval.End)}");
                Row(Text("时长", "Duration"), Timecode(interval.Duration));
            }
            if (split)
            {
                Row(Text("输出文件", "Files"), $"{chapters.Count} × {Extension().TrimStart('.').ToUpperInvariant()}" +
                    (includeCaptions && d.Captions.Count > 0 ? " + SRT" : ""));
                var parts = new StackPanel();
                foreach (var item in chapters.Take(100))
                {
                    var label = DS.Text(Timecode(item.Range.Start) + "    " + item.Title, 11.5, DS.SecondaryText);
                    label.TextTrimming = TextTrimming.CharacterEllipsis; label.ToolTip = item.Title;
                    label.Margin = new Thickness(0, 2, 0, 2);
                    parts.Children.Add(label);
                }
                if (chapters.Count > 100) parts.Children.Add(DS.Text($"+ {chapters.Count - 100}", 11.5, DS.SecondaryText));
                summary.Children.Add(new ScrollViewer { Content = parts, MaxHeight = 108, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            }
            summary.Children.Add(DS.PillButton(Text("打开导出目录", "Open export folder"), () => FileLocations.OpenFolder(folder), "folder"));
            rightHost.Child = summary;

            // Footer
            var fStack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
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
                double estMb = outputKind == "audio" ? interval.Duration * ExportProfile.AudioRate / 8e6 : interval.Duration * (profile.VideoRate(outW, outH, fpsValue) + ExportProfile.AudioRate) / 8e6;
                var est = DS.Text(outputKind is not ("video" or "audio") ? "" : Text($"预计大小 · 约 {Math.Max(0.1, estMb):0.0} MB", $"Estimated · ~{Math.Max(0.1, estMb):0.0} MB"), 11.5, DS.TertiaryText);
                var btns = new StackPanel { Orientation = Orientation.Horizontal };
                if (localCts == null)
                {
                    var cancelBtn = DS.PillButton(Text("取消", "Cancel"), () => win.Close());
                    cancelBtn.Margin = new Thickness(0, 0, 8, 0);
                    btns.Children.Add(cancelBtn);
                    btns.Children.Add(DS.PillButton(Text("开始导出", "Export"), StartExport, icon: "share", variant: "export"));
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
            bool audio = outputKind == "audio", raw = outputKind == "source";
            var interval = CurrentRange();
            bool split = splitChapters && ChapterList().Count > 1;
            string target = Path.Combine(folder, SanitizeFileName(baseName) + (raw ? "-original" : split ? "-chapters" : Extension()));
            if (split && (File.Exists(target) || Directory.Exists(target)))
            { Error(new IOException(Text("章节目录已存在，请更换名称。", "Choose a new folder name for the chapters."))); return; }
            if (Media.ProtectedFile(d, target))
            { Error(new IOException(Text("请选择其他文件名以保留项目素材。", "Choose another filename to preserve the source media."))); return; }
            if (!raw && File.Exists(target) && MessageBox.Show(win, Text($"替换已有文件 {Path.GetFileName(target)}？", $"Replace {Path.GetFileName(target)}?"),
                "FoxRec", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            int heightPx = HeightPx();
            CancellationTokenSource? cts = null;
            try
            {
                cts = new CancellationTokenSource();
                localCts = cts; operation = cts; closeAfterCancel = false;
                progressLabel.Text = Text("正在导出…", "Exporting…"); progressPct.Text = "0%"; progressFill.Width = 0;
                Rebuild();

                var sw = Stopwatch.StartNew();
                string encoder = "";
                var activeEncoder = new Progress<string>(value => encoder = value);
                var prog = new Progress<double>(p =>
                {
                    double clamped = Math.Clamp(p, 0, 1);
                    progressPct.Text = $"{Math.Round(clamped * 100):0}%";
                    progressFill.Width = Math.Max(6, progressBar.ActualWidth * clamped);
                    string eta = clamped is > .08 and < .97 && sw.Elapsed.TotalSeconds > 2
                        ? Text("预计剩余 ", "Remaining ") + Timecode(sw.Elapsed.TotalSeconds * (1 - clamped) / clamped) : "";
                    progressLabel.Text = Text("已用 ", "Elapsed ") + Timecode(sw.Elapsed.TotalSeconds) + "   " + eta + "  " + encoder;
                });
                Directory.CreateDirectory(folder);
                await Task.Run(() =>
                {
                    void Progress(double n) => ((IProgress<double>)prog).Report(n);
                    if (split) ChapterDelivery.Export(d, target, interval, heightPx, fpsValue, audio, includeCaptions, profile,
                        cts.Token, Progress, name => ((IProgress<string>)activeEncoder).Report(name));
                    else if (raw) Media.ExportRaw(d, target, cts.Token, Progress);
                    else if (outputKind == "gif") Media.ExportGif(d, target, interval, heightPx, gifFps, cts.Token, Progress);
                    else if (outputKind == "frame") Media.SaveFrame(d, target, playhead, heightPx, cts.Token);
                    else Media.ExportWithProfile(d, target, heightPx, fpsValue, audio, profile, cts.Token, Progress, interval,
                        name => ((IProgress<string>)activeEncoder).Report(name));
                });
                completedPath = target;
                SettingsStore.PlayCompletionSound();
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
        cleaned = cleaned.TrimEnd('.', ' ');
        if (cleaned.Length > 140) cleaned = cleaned[..140].TrimEnd('.', ' ');
        if (System.Text.RegularExpressions.Regex.IsMatch(cleaned, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) cleaned = "_" + cleaned;
        return string.IsNullOrEmpty(cleaned) ? "FoxRec" : cleaned;
    }

    async void LoadThumbsIfNeeded()
    {
        thumbs?.Cancel(); if (doc == null) return;
        var d = doc;
        var sources = d.Clips.DistinctBy(c => c.SourceId).Select(c => (c.SourceId, Input: d.ForSource(c))).ToArray();
        int budget = Analysis.LimitTo(sources.Select(s => s.Input));
        if (sources.All(s => Analysis.CacheFor(s.Input).Ready)) return;
        var src = new CancellationTokenSource();
        var ct = src.Token;
        thumbs = src;
        try
        {
            Guid focus = d.Clips[Math.Clamp(Index, 0, d.Clips.Count - 1)].SourceId;
            foreach (var (sourceId, source) in sources.OrderByDescending(s => s.SourceId == focus))
            {
                ct.ThrowIfCancellationRequested();
                var cache = Analysis.CacheFor(source);
                if (cache.Ready) continue;
                bool preferAudio = wave;
                void Preview()
                {
                    if (ct.IsCancellationRequested) return;
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (ct.IsCancellationRequested || doc != d) return;
                        RefreshRecordingPicture(source, sourceId);
                        RefreshVisibleStrips();
                    }, System.Windows.Threading.DispatcherPriority.Background);
                }
                await Task.Run(() =>
                {
                    void Sound() => cache.EnsureAudio(source, ct, Math.Clamp(budget / 8, 2048, 1_200_000));
                    if (preferAudio) { Sound(); Preview(); }
                    cache.EnsureFrames(source, ct, budget, Preview);
                    if (!preferAudio) { Preview(); Sound(); }
                }, ct);
                ct.ThrowIfCancellationRequested();
                if (!ReferenceEquals(doc, d)) return;
                RefreshRecordingPicture(source, sourceId);
                RefreshVisibleStrips();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!ct.IsCancellationRequested) ShowToast(e.Message); }
        finally { if (thumbs == src) thumbs = null; src.Dispose(); }
    }
}
