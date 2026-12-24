using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    readonly Canvas canvasGuides = new() { IsHitTestVisible = false, ClipToBounds = true };
    bool framing;
    void ConnectCanvas()
    {
        ConnectLayerOutline();
        ConnectDirectZoom();
        stageHost.Children.Add(canvasGuides);
        Point? anchor = null;
        string? mode = null;
        double baseX = 0, baseY = 0;
        double resizeStart = 1, offsetX = 0, offsetY = 0;
        float cameraWidth = 0, cameraHeight = 0;
        Point resizeCenter = new();
        SkiaSharp.SKMatrix? toSource = null;
        Scene? target = null;
        Layer? layer = null;
        bool moved = false;
        Point Unit(MouseEventArgs e)
        {
            var cursor = e.GetPosition(still);
            return new(Math.Clamp(cursor.X / Math.Max(1, still.ActualWidth), 0, 1), Math.Clamp(cursor.Y / Math.Max(1, still.ActualHeight), 0, 1));
        }
        double Snap(double value, bool vertical)
        {
            var corner = still.TranslatePoint(new Point(), canvasGuides);
            var w = still.ActualWidth; var h = still.ActualHeight;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return value;
            if (mode == "layer" && layer != null && SnapSpacing(layer, value, vertical, corner) is double even) return even;
            double size = vertical ? w : h;
            var targets = new List<double> { .5, .1, .9, 1d / 3, 2d / 3 };
            if (mode != "layer" && doc != null) targets.AddRange(doc.Layers.Where(l => l.Id != selectedLayer && l.Kind != "audio" &&
                l.Start <= seek.Value && l.End > seek.Value).Select(l => vertical ? l.Pose(seek.Value).X : l.Pose(seek.Value).Y));
            double closest = targets.MinBy(x => Math.Abs(x - value));
            if (Math.Abs(closest - value) * size > 5) return value;
            double x = corner.X + (vertical ? closest * w : 0), y = corner.Y + (vertical ? 0 : closest * h);
            ContrastGuide(x, y, x + (vertical ? 0 : w), y + (vertical ? h : 0), true);
            var distance = DS.Text($"{closest * 100:0.#}%  ·  {(1 - closest) * 100:0.#}%", 10.5, Brushes.White, FontWeights.Medium);
            var tag = new Border { Background = DS.Highlight, Padding = new Thickness(6, 2, 6, 2), CornerRadius = new CornerRadius(4), Child = distance };
            Canvas.SetLeft(tag, Math.Max(0, Math.Min(x + 4, corner.X + w - 88)));
            Canvas.SetTop(tag, Math.Max(0, Math.Min(y + 5, corner.Y + h - 22)));
            canvasGuides.Children.Add(tag);
            return closest;
        }

        bool CameraHit(Clip clip, double t, Scene camera, Point position, out double cameraX, out double cameraY, out Layer? slotLayer)
        {
            cameraX = cameraY = .5;
            slotLayer = null;
            if (doc == null) return false;
            double inset = (clip.PrimaryCamera || camera.CameraFullscreen) ? new VideoInsetTrack(doc).At(seek.Value) : -1;
            bool primaryAsCamera = VideoInsetTrack.UsePrimary(doc, clip, t, seek.Value, inset);
            if (!camera.CameraHidden && (primaryAsCamera || File.Exists(doc.Track(clip, "camera.mp4"))))
            {
                var meta = Tools.Probe(doc.Track(clip, primaryAsCamera ? "screen.mp4" : "camera.mp4"));
                double zoom = 1;
                var screen = doc.SceneAt(clip, t);
                if (!primaryAsCamera && !screen.ScreenHidden && (camera.CameraScaleDuringZoom != 1 || clip.Scene.CameraScaleDuringZoom != 1))
                {
                    using var view = new Composer(doc);
                    zoom = (1 - Math.Clamp(screen.Crop, 0, .4) * 2) / view.InspectCamera(seek.Value).Span;
                }
                var pose = CameraLayout.Display(doc, clip, t, camera, (float)still.ActualWidth, (float)still.ActualHeight, meta.W / (double)meta.H, inset, zoom);
                cameraWidth = pose.Box.Width; cameraHeight = pose.Box.Height;
                if (Composer.SlotAt(doc, seek.Value) is { } slot && pose.Opacity > .001)
                {
                    var frame = Composer.CameraFrame(doc, seek.Value, (float)still.ActualWidth, (float)still.ActualHeight, pose, camera);
                    using var aperture = ContinuousCorners.Create(frame.Box, frame.Radius, frame.Decoration < .99999f);
                    if (frame.Angle != 0)
                        aperture.Transform(SkiaSharp.SKMatrix.CreateRotationDegrees(frame.Angle, frame.Box.MidX, frame.Box.MidY));
                    if (aperture.Contains((float)position.X, (float)position.Y))
                    {
                        slotLayer = slot.Layer;
                        return true;
                    }
                    pose = pose with { Opacity = 0 };
                }
                if (doc.Opening is { Enabled: true } opening && seek.Value < opening.Duration)
                {
                    var entry = opening.At(primaryAsCamera ? "screen" : "camera", opening.Participants(doc), seek.Value);
                    pose = pose with { Box = entry.Move(pose.Box, (float)still.ActualWidth, (float)still.ActualHeight),
                        Radius = pose.Radius * (float)entry.Scale,
                        Opacity = pose.Opacity * (float)entry.Opacity };
                }
                cameraX = pose.Box.MidX / Math.Max(1, still.ActualWidth);
                cameraY = pose.Box.MidY / Math.Max(1, still.ActualHeight);
                using var cameraPath = ContinuousCorners.Create(pose.Box, pose.Radius);
                return pose.Opacity > .001 && cameraPath.Contains((float)position.X, (float)position.Y);
            }
            return false;
        }

        still.MouseLeftButtonDown += (_, e) =>
        {
            if (doc == null || operation != null || Index < 0) return;
            PausePlayer();
            var pt = Unit(e);
            var (index, t) = doc.Map(seek.Value); var clip = doc.Clips[index];
            mode = null; target = null; layer = null; toSource = null; moved = false; offsetX = offsetY = 0;
            var position = e.GetPosition(still);
            if (CaptionRect(position) is { } subtitle)
            {
                if (subtitle.Cue.Id != selectedCue) SelectCue(subtitle.Cue, false);
                e.Handled = true;
                if (e.ClickCount == 2) { EditCaption(subtitle.Cue, false); return; }
                baseY = doc.CaptionStyle.Y;
                mode = "caption"; anchor = pt; still.CaptureMouse(); still.Cursor = Cursors.SizeNS;
                return;
            }
            if (layerOutline.IsVisible && ActiveLayer is { } active && CornerAt(LayerRect(active), position) >= 0)
            {
                var rect = LayerRect(active);
                resizeCenter = new((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
                resizeStart = Math.Max(1, (position - resizeCenter).Length);
                var snapshot = active.Pose(seek.Value);
                baseX = snapshot.Size; baseY = snapshot.Height; mode = "resize"; layer = active;
                anchor = pt; still.CaptureMouse(); e.Handled = true; return;
            }
            var camera = doc.EffectAt(EffectKind.Camera, t, clip.Group)?.Scene ?? clip.Scene;
            bool hitCamera = CameraHit(clip, t, camera, position, out double cameraX, out double cameraY, out Layer? slotLayer);
            if (slotLayer != null)
            {
                SelectLayer(slotLayer);
                e.Handled = true;
                return;
            }
            foreach (var item in doc.Layers.AsEnumerable().Reverse())
            {
                if (item.Kind == "audio" || seek.Value < item.Start || seek.Value >= item.End || hitCamera && (item.BehindCamera || item.SourceAttached)) continue;
                var box = LayerRect(item);
                if (!box.Contains(position)) continue;
                if (item.Kind == "video" && VideoTarget(item) is { } shape && !shape.FillContains(position)) continue;
                layer = item;
                if (item.Id != selectedLayer) SelectLayer(item);
                if (e.ClickCount == 2 && item.Kind == "title") { EditLayerText(item); return; }
                if (e.ClickCount == 2 && item.Kind == "html")
                {
                    e.Handled = true;
                    OpenMotionDesigner(item, new Point(1280 * (position.X - box.Left) / Math.Max(box.Width, 1),
                        720 * (position.Y - box.Top) / Math.Max(box.Height, 1)));
                    return;
                }
                mode = "layer";
                baseX = (box.Left + box.Right) / (2 * Math.Max(1, still.ActualWidth));
                baseY = (box.Top + box.Bottom) / (2 * Math.Max(1, still.ActualHeight));
                if (item.Kind == "video" && doc.Effects.Any(effect => effect.IsVideoZoom))
                {
                    var original = Composer.MeasureLayer(item, doc.AssetById(item.AssetId), seek.Value,
                        (float)still.ActualWidth, (float)still.ActualHeight).Box;
                    offsetX = baseX - original.MidX / still.ActualWidth;
                    offsetY = baseY - original.MidY / still.ActualHeight;
                }
                if (item.SourceAttached)
                {
                    using var composer = new Composer(doc);
                    var matrix = composer.ScreenMatrix(seek.Value, (float)still.ActualWidth, (float)still.ActualHeight);
                    if (!matrix.TryInvert(out var inverse)) return;
                    toSource = inverse;
                    var pose = item.Pose(seek.Value);
                    baseX = pose.X; baseY = pose.Y;
                }
                break;
            }
            if (mode == null && hitCamera)
            {
                if (e.ClickCount == 2) { framing = !framing; ShowToast(framing ? Text("拖动取景，滚轮缩放，双击完成", "Drag to frame, scroll to zoom, double-click to finish") : Text("已完成取景", "Framing complete")); }
                ClearSecondarySelection(); overview = false; tabKey = "摄像头"; selectedEffect = doc.EffectAt(EffectKind.Camera, t, clip.Group)?.Id;
                target = camera; mode = framing ? "pan" : "camera";
                baseX = framing ? target.CameraPanX : cameraX; baseY = framing ? target.CameraPanY : cameraY;
                Inspect(); DrawLanes();
            }
            else framing = false;
            if (mode == null && (overview || tabKey == "运镜"))
            {
                var activeZoom = doc.EffectAt(EffectKind.Motion, t, clip.Group);
                // Revisiting a zoom after scrubbing, undo or reopen should
                // not require finding and selecting a small timeline handle.
                if (activeZoom is { DirectZoom: true, Scene.MotionMode: "zoom" } &&
                    (activeZoom.Id == selectedEffect || selectedCue == null && selectedLayer == null &&
                     group.Count == 0 && Range == null && ActiveEffect?.IsIndependentMotion != true))
                {
                    // Treat the enlarged scene like a photograph. Drag the pixels
                    // under the hand, leaving the focus in cropped source units.
                    using var view = new Composer(doc);
                    var projection = view.ScreenMatrix(seek.Value, (float)still.ActualWidth, (float)still.ActualHeight);
                    if (!projection.TryInvert(out var inverse)) return;
                    if (selectedEffect != activeZoom.Id || overview || Index != index)
                        SelectZoomAt(activeZoom, index, seek.Value);
                    var crop = Composer.SourceCrop(doc.SceneAt(clip, t));
                    toSource = SkiaSharp.SKMatrix.Concat(SkiaSharp.SKMatrix.CreateScale(-1 / crop.Width, -1 / crop.Height), inverse);
                    var current = view.InspectCamera(seek.Value);
                    baseX = current.Left + current.Span / 2; baseY = current.Top + current.Span / 2;
                    target = activeZoom.Scene; mode = "lens";
                }
                else if (!overview)
                {
                    mode = "motion";
                    baseX = pt.X; baseY = pt.Y;
                }
            }
            if (mode == null)
            {
                if (selectedLayer != null || selectedCue != null) GoBack();
                return;
            }
            anchor = pt; still.CaptureMouse(); still.Cursor = Cursors.SizeAll; e.Handled = true;
        };
        still.MouseMove += (_, e) =>
        {
            if (anchor is not Point start || !still.IsMouseCaptured || mode == null)
            {
                int hit = layerOutline.IsVisible && ActiveLayer is { } active ? CornerAt(LayerRect(active), e.GetPosition(still)) : -1;
                still.Cursor = hit switch { 0 or 3 => Cursors.SizeNWSE, 1 or 2 => Cursors.SizeNESW, _ => Cursors.Arrow };
                return;
            }
            var pt = Unit(e);
            double dx = pt.X - start.X, dy = pt.Y - start.Y;
            if (!moved && Math.Abs(dx) + Math.Abs(dy) < .004) return;
            moved = true; canvasGuides.Children.Clear();
            if (mode == "caption" && doc != null)
            {
                double offset = Math.Clamp(Snap(baseY + dy, false), .05, doc.CaptionStyle.BottomAligned ? .99 : .95);
                PreviewScene(() => doc.CaptionStyle.Y = offset);
                return;
            }
            if (mode == "resize" && layer != null)
            {
                double scale = (e.GetPosition(still) - resizeCenter).Length / resizeStart;
                PreviewScene(() => ScaleLayer(layer, baseX, baseY, scale, seek.Value));
                return;
            }
            if (toSource is { } inverse)
            {
                var p1 = inverse.MapPoint((float)(start.X * still.ActualWidth), (float)(start.Y * still.ActualHeight));
                var p2 = inverse.MapPoint((float)(pt.X * still.ActualWidth), (float)(pt.Y * still.ActualHeight));
                dx = p2.X - p1.X; dy = p2.Y - p1.Y;
            }
            double x = Math.Clamp(baseX + dx, 0, 1), y = Math.Clamp(baseY + dy, 0, 1);
            if (mode != "pan" && toSource == null) { x = Snap(x, true); y = Snap(y, false); }
            PreviewScene(() =>
            {
                if (mode == "layer" && layer != null) layer.SetPose(layer.Pose(seek.Value) with
                    { X = Math.Clamp(x - offsetX, 0, 1), Y = Math.Clamp(y - offsetY, 0, 1) });
                if (mode == "camera" && target != null)
                {
                    float width = (float)still.ActualWidth, height = (float)still.ActualHeight, unit = Math.Min(width, height);
                    target.CameraX = CameraLayout.Position(target, x, width, cameraWidth, unit);
                    target.CameraY = CameraLayout.Position(target, y, height, cameraHeight, unit);
                }
                if (mode == "pan" && target != null)
                {
                    if (target.CameraZoom < 1.02) target.CameraZoom = 1.25;
                    target.CameraPanX = Math.Clamp(baseX - dx * 3, 0, 1);
                    target.CameraPanY = Math.Clamp(baseY - dy * 3, 0, 1);
                }
                if (mode == "lens" && target != null)
                {
                    target.FollowCursor = target.AutoZoom = target.ClickFocus = false;
                    target.FocusX = x; target.FocusY = y;
                }
                if (mode == "motion")
                {
                    var s = EnsureMotionEffectForEdit().Scene;
                    s.FollowCursor = s.AutoZoom = false; s.FocusX = x; s.FocusY = y;
                    if (!s.MovesCard && s.Zoom <= 1) s.Zoom = 1.4;
                }
            });
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || anchor == null || !still.IsMouseCaptured) return;
            bool edited = moved;
            moved = false;
            still.ReleaseMouseCapture();
            if (edited) CancelValueGesture();
            e.Handled = true;
        };
        still.LostMouseCapture += (_, _) =>
        {
            if (anchor == null) return;
            anchor = null; canvasGuides.Children.Clear(); still.Cursor = Cursors.Arrow;
            if (moved && pendingUndo != null)
            {
                CommitScene(() => { }, true);
                if (layer?.Keys != null) DrawLanes();
                if (mode == "caption" && sideMode == "captions" && captionStyleOpen) RenderSidePanel();
            }
            moved = false; mode = null;
        };
        still.MouseLeftButtonUp += (_, _) => { if (still.IsMouseCaptured) still.ReleaseMouseCapture(); };
        still.PreviewMouseWheel += (sender, e) =>
        {
            if (doc == null || Index < 0 || operation != null || anchor != null || e.Delta == 0 ||
                sourcePreview != null || cropSurface != null || pendingUndo != null || isTimelineDragging) return;
            double factor = Math.Pow(1.06, Math.Clamp(e.Delta / 120d, -10, 10));
            var pointer = e.GetPosition(still);
            var (index, source) = doc.Map(seek.Value);
            var clip = doc.Clips[index];
            var camera = doc.EffectAt(EffectKind.Camera, source, clip.Group)?.Scene ?? clip.Scene;
            if (selectedCue != null && CaptionRect(e.GetPosition(still), selectedCue) != null)
            {
                CommitScene(() => doc.CaptionStyle.Scale = Math.Clamp(doc.CaptionStyle.Scale * factor, .3, 2.5), true);
                if (sideMode == "captions" && captionStyleOpen) RenderSidePanel();
            }
            else if (ActiveLayer is { } current && current.Kind != "audio" && current.Start <= seek.Value &&
                current.End > seek.Value && LayerRect(current).Contains(pointer) &&
                (current.Kind != "video" || VideoTarget(current) is not { } shape || shape.FillContains(pointer)))
            {
                var pose = current.Pose(seek.Value);
                CommitScene(() => ScaleLayer(current, pose.Size, pose.Height, factor, seek.Value), true);
                if (current.Keys != null) DrawLanes();
            }
            else if (tabKey == "摄像头" && !overview && (framing ||
                CameraHit(clip, source, camera, pointer, out _, out _, out _)))
            {
                var s = camera;
                CommitScene(() =>
                {
                    if (framing) s.CameraZoom = Math.Clamp(s.CameraZoom * factor, 1, 4);
                    else s.CameraSize = Math.Clamp(s.CameraSize * factor, .05, .8);
                }, true);
            }
            else if (tabKey == "运镜" && !overview && ActiveEffect is { } chosen &&
                (chosen.IsIndependentMotion || chosen.Scene.MotionMode == "screen3D") &&
                chosen.Group == clip.Group && source >= chosen.Start && source < chosen.End)
                CommitScene(() => { var s = chosen.Scene;
                    s.Zoom = s.MovesCard ? Math.Clamp(s.Zoom * factor, .2, 4) : Math.Clamp(s.Zoom * factor, 1, 6); }, true);
            else if (!ZoomScreen(pointer, e.Delta)) return;
            e.Handled = true;
        };
    }
}
