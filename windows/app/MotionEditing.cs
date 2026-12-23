using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    sealed partial class MotionStudio
    {
        TextBox? inline;
        Point? origin;
        MotionEdit? beforeDrag;
        static readonly string[] Fonts = ["Segoe UI", "Microsoft YaHei UI", "SimSun", "SimHei", "Noto Sans CJK SC",
            "Arial", "Georgia", "Times New Roman", "Consolas", "Verdana", "Impact", "Trebuchet MS"];
        MotionEdit Current => key == null ? new() : draft.Get(key);

        void Edit(Func<MotionEdit, MotionEdit> change, bool rebuild = false, object? group = null)
        {
            if (key == null || saving || !draft.Change(key, change(Current), group)) return;
            if (rebuild) reselect = true;
            Request();
        }

        void Move(int direction)
        {
            if (saving) return;
            draft.Move(direction);
            reselect = true;
            Request();
        }

        void Choose(MotionElement target)
        {
            if (saving) return;
            key = target.Key;
            BuildInspector(); inspector.ScrollToTop(); DrawSelection();
        }

        void DrawSelection()
        {
            if (Selected is not { } el || el.Key == "background" || inline != null)
            {
                outline.Visibility = bubble.Visibility = Visibility.Hidden;
                return;
            }
            outline.Visibility = Visibility.Visible;
            outline.BorderBrush = Current.Hidden ? DS.TertiaryText : DS.Highlight;
            outline.Width = Math.Max(10, el.Width + 10); outline.Height = Math.Max(10, el.Height + 10);
            Canvas.SetLeft(outline, el.Left - 5); Canvas.SetTop(outline, el.Top - 5);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (el.Text != null)
            {
                row.Children.Add(owner.Tool("pencil", Text("编辑文字", "Edit text"), _ => BeginText()));
                var bold = DS.PillButton("B", ToggleBold, id: "motion.bold");
                bold.ToolTip = Text("粗体", "Bold"); row.Children.Add(bold);
                row.Children.Add(DS.PillButton(Text("字体", "Font"), () => FontMenu((Button)row.Children[2])));
            }
            else row.Children.Add(owner.Tool("photoAdd", Text("替换图片", "Replace image"), _ => ReplacePicture()));
            row.Children.Add(owner.Tool(Current.Hidden ? "eye" : "eyeOff", Text("显示或隐藏", "Show or hide"),
                _ => Edit(e => e with { Hidden = !e.Hidden }, true)));
            row.Children.Add(owner.Tool("refresh", Text("还原", "Reset"), _ => Edit(_ => new(), true)));
            bubble.Child = row;
            bubble.Visibility = Visibility.Visible;
            double scale = Math.Clamp(1560 / Math.Max(500, window.ActualWidth - root.ColumnDefinitions[1].ActualWidth), 1.1, 2);
            bubble.LayoutTransform = new ScaleTransform(scale, scale);
            bubble.Measure(new Size(1280, 720));
            double top = el.Top - bubble.DesiredSize.Height - 14;
            if (top < 5) top = el.Top + el.Height + 12;
            Canvas.SetTop(bubble, Math.Clamp(top, 5, Math.Max(5, 715 - bubble.DesiredSize.Height)));
            Canvas.SetLeft(bubble, Math.Clamp(el.Left - 5, 5, Math.Max(5, 1275 - bubble.DesiredSize.Width)));
        }

        void BeginText()
        {
            if (Selected is not { Text: not null } el || inline != null || saving) return;
            var box = inline = Input(Current.Text ?? el.Text, Text("文字", "Text"), true);
            AutomationProperties.SetAutomationId(box, "motion.inline");
            box.MaxLength = 4000;
            box.FontSize = Math.Clamp(el.Height * .6, 28, 64);
            box.FontWeight = el.Bold ? FontWeights.Bold : FontWeights.Normal;
            box.Width = Math.Clamp(el.Width + 96, 420, 1230);
            box.MinHeight = Math.Clamp(el.Height + 22, 76, 160); box.MaxHeight = 270;
            box.BorderBrush = DS.Highlight; box.BorderThickness = new Thickness(3);
            Canvas.SetLeft(box, Math.Clamp(el.Left - 10, 14, 1266 - box.Width));
            Canvas.SetTop(box, Math.Clamp(el.Top - 10, 12, 710 - box.MaxHeight));
            surface.Children.Add(box);
            void End(bool accept)
            {
                if (inline != box) return;
                inline = null; surface.Children.Remove(box);
                if (accept && key == el.Key && box.Text != el.Text) Edit(e => e with { Text = box.Text }, true);
                DrawSelection();
            }
            box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape || e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    End(e.Key != Key.Escape); e.Handled = true; surface.Focus();
                }
            };
            box.LostKeyboardFocus += (_, _) => End(true);
            DrawSelection(); box.Focus(); box.SelectAll();
        }

        void InitGestures()
        {
            surface.MouseLeftButtonDown += (_, e) =>
            {
                if (saving || e.OriginalSource != surface) return;
                surface.Focus();
                var p = e.GetPosition(surface);
                var element = draft.Hit(elements, p.X, p.Y) ?? elements.FirstOrDefault(a => a.Key == "background");
                if (element == null) return;
                Choose(element); e.Handled = true;
                if (element.Key == "background") return;
                if (e.ClickCount >= 2 && element.Text != null) { BeginText(); return; }
                origin = p; beforeDrag = Current; surface.CaptureMouse();
            };
            surface.MouseMove += (_, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed && origin is Point start && Selected is { } el)
                {
                    var diff = e.GetPosition(surface) - start;
                    Canvas.SetLeft(outline, el.Left + diff.X - 5); Canvas.SetTop(outline, el.Top + diff.Y - 5);
                    bubble.Visibility = Visibility.Hidden;
                    status.Text = $"ΔX {diff.X:+0;-0;0}   ΔY {diff.Y:+0;-0;0}";
                }
                else if (e.OriginalSource == surface)
                {
                    var pt = e.GetPosition(surface);
                    surface.Cursor = draft.Hit(elements, pt.X, pt.Y) != null ? Cursors.SizeAll : Cursors.Arrow;
                }
            };
            surface.MouseLeftButtonUp += (_, e) =>
            {
                if (origin is not Point start || beforeDrag is not { } old) return;
                var diff = e.GetPosition(surface) - start;
                origin = null; beforeDrag = null; surface.ReleaseMouseCapture();
                if (diff.Length < 2) { DrawSelection(); return; }
                Edit(e => e with { Dx = Math.Round(old.Dx + diff.X), Dy = Math.Round(old.Dy + diff.Y) }, true);
            };
            surface.LostMouseCapture += (_, _) => { if (origin != null) { origin = null; DrawSelection(); } };
            window.KeyDown += (_, e) =>
            {
                if (e.Handled || e.OriginalSource is TextBox) return;
                var control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                int n = shift ? 10 : 1;
                if (e.Key == Key.Escape) window.Close();
                else if (saving) return;
                else if (control && e.Key == Key.Z) Move(shift ? 1 : -1);
                else if (control && e.Key == Key.Y) Move(1);
                else if (control && e.Key == Key.B && Selected?.Text != null) ToggleBold();
                else if (control && e.Key == Key.Enter) Save();
                else if (e.Key == Key.Enter) BeginText();
                else if (e.Key == Key.Delete) Edit(v => v with { Hidden = true }, true);
                else if (key != "background" && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
                    Edit(v => v with { Dx = v.Dx + (e.Key == Key.Left ? -n : e.Key == Key.Right ? n : 0),
                        Dy = v.Dy + (e.Key == Key.Up ? -n : e.Key == Key.Down ? n : 0) }, true);
                else return;
                e.Handled = true;
            };
        }

        void ToggleBold() => Edit(v => v with { FontWeight = (v.FontWeight ?? (Selected?.Bold == true ? 700 : 400)) >= 600 ? 400 : 700 }, true);
        void FontMenu(Button anchor)
        {
            Menu(anchor, Fonts.Prepend("").Select(f => (f == "" ? Text("模板字体", "Template font") : f,
                (Action)(() => Edit(e => e with { FontFamily = f == "" ? null : f }, true)))));
        }

        void ReplacePicture()
        {
            var pick = new OpenFileDialog { Filter = "Image|*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
            if (pick.ShowDialog(window) != true) return;
            try
            {
                if (new FileInfo(pick.FileName).Length > 24 * 1024 * 1024) throw new InvalidDataException(Text("图片不能超过 24 MB。", "Images must be smaller than 24 MB."));
                int count = project.Assets.Count;
                var media = imports.ImportAsset(pick.FileName);
                if (project.Assets.Count > count) addedImages.Add(media.Id);
                Edit(e => e with { ImageId = media.Id, Hidden = false }, true);
            }
            catch (Exception ex) { ShowError(ex); }
        }
    }
}
