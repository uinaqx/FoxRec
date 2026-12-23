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
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    sealed partial class MotionStudio
    {
        readonly Editor owner;
        readonly Project project;
        readonly Imports imports;
        readonly ProjectAsset asset;
        readonly Layer layer;
        readonly string source;
        readonly MotionDraft draft;
        readonly CancellationTokenSource lifetime;
        readonly CancellationToken token;
        readonly Window window;
        readonly Grid root = new() { Background = DS.PanelSurface };
        readonly DockPanel header = new() { Margin = new Thickness(14, 10, 14, 10) };
        readonly TextBlock status = DS.Text("", 12, DS.SecondaryText);
        readonly TextBlock time = DS.Text("", 12, DS.SecondaryText);
        readonly TextBlock note = DS.Text("", 12, DS.DestructiveInk);
        readonly StackPanel options = new() { Margin = new Thickness(16, 10, 14, 18) };
        readonly ScrollViewer inspector = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        readonly Canvas surface = new() { Width = 1280, Height = 720, Focusable = true, ClipToBounds = true, Background = Brushes.Transparent };
        readonly Image still = new() { Width = 1280, Height = 720, Stretch = Stretch.Fill, IsHitTestVisible = false };
        readonly Image art = new() { Width = 1280, Height = 720, Stretch = Stretch.Fill, IsHitTestVisible = false };
        readonly Border outline = new() { BorderThickness = new Thickness(3), BorderBrush = DS.Highlight, CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent, IsHitTestVisible = false, Visibility = Visibility.Hidden };
        readonly Border bubble = new() { Background = DS.PanelRaised, CornerRadius = new CornerRadius(13), Padding = new Thickness(7, 2, 7, 2),
            Effect = DS.SoftShadow(), Visibility = Visibility.Hidden };
        readonly Button undo, redo, apply;
        readonly Slider clock;
        readonly List<Guid> addedImages = [];
        readonly bool multiple;
        bool applyAll, saving, closing, reselect = true;
        HtmlMotion.Session? session;
        MotionElement[] elements = [];
        string? key;
        Point? hit;
        ProjectAsset? result;
        Task? pump, encoding, backdrop;
        int revision;
        double sampledTime;
        MotionElement? Selected => elements.FirstOrDefault(e => e.Key == key);

        internal MotionStudio(Editor editor, Project next, Imports batch, Layer item, ProjectAsset input,
            string html, Point? at, CancellationToken ct)
        {
            owner = editor; project = next; imports = batch; layer = item; asset = input; source = html; hit = at;
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct); token = lifetime.Token;
            multiple = project.Layers.Count(l => l.AssetId == input.Id) > 1;
            draft = new(asset.ElementEdits);
            window = Dialog(editor, Text("画面元素", "Motion elements") + " · " + asset.Name, root, Math.Min(1320, SystemParameters.WorkArea.Width - 12));
            window.SizeToContent = SizeToContent.Manual;
            window.ResizeMode = ResizeMode.CanResize;
            window.Height = Math.Min(820, SystemParameters.WorkArea.Height - 18);
            window.MinWidth = Math.Min(780, window.Width);
            window.MinHeight = Math.Min(490, window.Height);
            root.RowDefinitions.Add(new() { Height = GridLength.Auto });
            root.RowDefinitions.Add(new());
            root.RowDefinitions.Add(new() { Height = new GridLength(58) });
            root.ColumnDefinitions.Add(new());
            root.ColumnDefinitions.Add(new() { Width = new GridLength(Math.Clamp(window.Width * .24, 270, 324)) });
            Grid.SetColumnSpan(header, 2); root.Children.Add(header);
            apply = DS.PillButton(Text("应用", "Apply"), Save, "check", "export", "motion.apply");
            apply.IsEnabled = false;
            var cancel = DS.PillButton(Text("取消", "Cancel"), window.Close, id: "motion.cancel");
            cancel.Margin = new Thickness(7, 0, 7, 0);
            DockPanel.SetDock(apply, Dock.Right); header.Children.Add(apply);
            DockPanel.SetDock(cancel, Dock.Right); header.Children.Add(cancel);
            var title = DS.Text(Text("画面元素", "Motion elements"), 17, DS.PrimaryText, FontWeights.SemiBold);
            title.Margin = new Thickness(0, 0, 15, 0);
            header.Children.Add(title);
            undo = owner.Tool("undo", Text("撤销", "Undo"), _ => Move(-1));
            redo = owner.Tool("redo", Text("重做", "Redo"), _ => Move(1));
            header.Children.Add(undo); header.Children.Add(redo);
            status.Margin = new Thickness(13, 0, 0, 0); status.TextTrimming = TextTrimming.CharacterEllipsis; header.Children.Add(status);
            AutomationProperties.SetAutomationId(surface, "motion.surface");
            surface.Children.Add(still); surface.Children.Add(art); surface.Children.Add(outline); surface.Children.Add(bubble);
            var stage = new Border { Background = SwiftViews.ColorBrush("#171817"), Padding = new Thickness(18),
                Child = new Viewbox { Child = surface, Stretch = Stretch.Uniform } };
            Grid.SetRow(stage, 1); root.Children.Add(stage);
            var bottom = new DockPanel { Margin = new Thickness(12, 0, 16, 0) };
            sampledTime = Math.Clamp(editor.seek.Value, layer.Start, Math.Max(layer.Start, layer.End - .001));
            double max = Math.Max(0, asset.Duration - 1d / 30);
            clock = new Slider { Style = (Style)editor.FindResource("TimelineScale"), Minimum = 0, Maximum = max,
                Value = Math.Clamp(hit == null ? Math.Min(asset.Duration * .4, 1.2) : item.Sample(sampledTime), 0, max),
                VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(clock, "motion.time");
            time.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(time, Dock.Right); bottom.Children.Add(time);
            foreach (int step in new[] { -1, 1 })
                bottom.Children.Add(owner.Tool(step < 0 ? "previousFrame" : "nextFrame",
                    step < 0 ? Text("上一帧", "Previous frame") : Text("下一帧", "Next frame"),
                    _ => clock.Value = Math.Clamp(clock.Value + step / 30d, 0, max)));
            bottom.Children.Add(clock);
            Grid.SetRow(bottom, 2); root.Children.Add(bottom);
            inspector.Content = options;
            var tools = new DockPanel();
            note.Margin = new Thickness(12); note.TextWrapping = TextWrapping.Wrap; note.Visibility = Visibility.Collapsed;
            DockPanel.SetDock(note, Dock.Top); tools.Children.Add(note); tools.Children.Add(inspector);
            Grid.SetRow(tools, 1); Grid.SetRowSpan(tools, 2); Grid.SetColumn(tools, 1); root.Children.Add(tools);
            clock.ValueChanged += (_, _) => Request();
            window.Closed += (_, _) => { closing = true; lifetime.Cancel(); };
            InitGestures();
        }

        internal async Task<ProjectAsset?> Run()
        {
            window.Loaded += (_, _) => { surface.Focus(); backdrop = LoadBackground(); Request(); };
            using var registration = token.Register(() => window.Dispatcher.InvokeAsync(() => { if (window.IsVisible) window.Close(); }));
            try
            {
                window.ShowDialog();
                return result;
            }
            finally
            {
                closing = true;
                lifetime.Cancel();
                if (pump != null) await pump;
                if (encoding != null) await encoding;
                if (backdrop != null) await backdrop;
                if (session != null) await Task.Run(session.Dispose);
                lifetime.Dispose();
            }
        }

        async Task LoadBackground()
        {
            var behind = project.Snapshot();
            behind.Layers.RemoveAll(l => l.Id == layer.Id);
            try
            {
                var background = await Task.Run(() =>
                {
                    using var image = Media.RenderStillBitmap(behind, Math.Min(behind.Length - .0001, sampledTime), 720, token);
                    var bounds = Composer.MeasureLayer(layer, asset, sampledTime, image.Width, image.Height).Box;
                    int x = Math.Clamp((int)bounds.Left, 0, image.Width - 1), y = Math.Clamp((int)bounds.Top, 0, image.Height - 1);
                    var crop = new CroppedBitmap(ToPreviewImage(image), new Int32Rect(x, y,
                        Math.Clamp((int)bounds.Width, 1, image.Width - x), Math.Clamp((int)bounds.Height, 1, image.Height - y)));
                    crop.Freeze(); return crop;
                }, token);
                if (!closing) still.Source = background;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or ArgumentException)
            { /* A missing track must not prevent repairing the graphic. */ }
        }

        void Request()
        {
            if (closing || saving) return;
            undo.IsEnabled = draft.CanUndo; redo.IsEnabled = draft.CanRedo;
            time.Text = $"{Timecode(clock.Value)} / {Timecode(asset.Duration)}";
            revision++;
            apply.IsEnabled = false;
            pump ??= Pump();
        }

        // One renderer handles every update. Rapid typing and scrubbing only
        // schedule the newest requested frame, never another browser process.
        async Task Pump()
        {
            await Task.Yield();
            while (!closing)
            {
                int current = revision;
                try
                {
                    if (session == null)
                    {
                        status.Text = Text("正在启动离线渲染器…", "Starting offline renderer…");
                        session = await Task.Run(() => HtmlMotion.Session.Open(token), token);
                    }
                    else await Task.Delay(65, token);
                    if (revision != current) continue;
                    var edits = new Dictionary<string, MotionEdit>(draft.Edits);
                    var snapshot = project.Snapshot();
                    double t = clock.Value;
                    var frame = await Task.Run(async () =>
                    {
                        await session.Prepare(source, asset.Fields ?? [], edits, snapshot);
                        byte[] bytes = await session.Frame(t);
                        var bitmap = new BitmapImage();
                        using var stream = new MemoryStream(bytes);
                        bitmap.BeginInit(); bitmap.StreamSource = stream; bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.EndInit(); bitmap.Freeze();
                        return (bitmap, list: await session.Elements());
                    }, token);
                    if (revision != current || closing) continue;
                    Present(frame.bitmap, frame.list);
                }
                catch (Exception ex) { if (!closing && !token.IsCancellationRequested) ShowError(ex); }
                if (current == revision) break;
            }
            pump = null;
        }

        void Present(BitmapSource image, MotionElement[] records)
        {
            art.Source = image; elements = records;
            if (hit is Point p) { key = draft.Hit(elements, p.X, p.Y)?.Key; hit = null; }
            if (Selected == null)
            {
                key = (elements.FirstOrDefault(e => e.Key == "param:title") ?? elements.FirstOrDefault(e => e.Text != null) ??
                    elements.FirstOrDefault(e => e.Key != "background") ?? elements.FirstOrDefault())?.Key;
                reselect = true;
            }
            note.Visibility = Visibility.Collapsed;
            status.Text = Text("单击选择 · 双击改字 · 拖动定位", "Click to select · Double-click text · Drag to position");
            apply.IsEnabled = true;
            if (reselect) { BuildInspector(); reselect = false; }
            DrawSelection();
        }

        void ShowError(Exception ex)
        {
            note.Text = ex.Message.Length <= 350 ? ex.Message : ex.Message[..350] + "…";
            note.Visibility = Visibility.Visible;
            status.Text = Text("动效未更新", "Motion unchanged");
        }

        void Save()
        {
            if (saving || closing || !apply.IsEnabled || session == null || pump != null) return;
            encoding = Encode();
        }

        async Task Encode()
        {
            saving = true;
            undo.IsEnabled = redo.IsEnabled = apply.IsEnabled = options.IsEnabled = clock.IsEnabled = surface.IsEnabled = false;
            var progress = new Progress<double>(value =>
            {
                if (!closing && saving) status.Text = Text("正在渲染 ", "Rendering ") + value.ToString("P0");
            });
            try
            {
                string name = imports.ReserveRender();
                await Task.Run(() => HtmlMotion.Encode(session!, project.Asset(name)!, asset.Duration, token, progress), token);
                token.ThrowIfCancellationRequested();
                var output = MotionDraft.Place(project, asset with { HasAudio = session!.Score != null, CameraSlot = session.Slot }, layer, name, draft.Edits, applyAll);
                foreach (var id in addedImages)
                    if (project.AssetById(id) is { } extra && !AssetUsed(project, extra)) imports.Discard(extra);
                project.Validate();
                result = output;
                window.DialogResult = true;
            }
            catch (Exception ex)
            {
                if (closing || token.IsCancellationRequested) return;
                saving = false; ShowError(ex);
                undo.IsEnabled = draft.CanUndo; redo.IsEnabled = draft.CanRedo;
                apply.IsEnabled = options.IsEnabled = clock.IsEnabled = surface.IsEnabled = true;
            }
        }
    }
}
