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
using System.Windows.Markup;
using Microsoft.Win32;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    void PresetMenu(Button anchor)
    {
        if (doc == null || Index < 0 || operation != null) return;
        try
        {
            var names = ScenePreset.List().ToList();
            var options = new List<(string Name, Action Action)>
            {
                (Text("保存当前场景…", "Save current scene…"), () => NamePreset()),
                (Text("管理预设与新录制默认值…", "Manage presets and recording default…"), ManagePresets)
            };
            foreach (string path in names.Take(10))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                options.Add(((SettingsStore.RecordingPreset == name ? "★  " : "") + name, () => PresetScope(path)));
            }
            options.Add((Text("从文件应用预设…", "Apply preset file…"), () =>
            {
                var dialog = new OpenFileDialog { Filter = "FoxRec scene|*.foxrecscene;*.dogscscene" };
                if (dialog.ShowDialog(this) == true) PresetScope(dialog.FileName);
            }));
            options.Add((Text("导出场景预设…", "Export scene preset…"), () =>
            {
                var dialog = new SaveFileDialog { Filter = "FoxRec scene|*.foxrecscene", FileName = "Scene.foxrecscene" };
                if (dialog.ShowDialog(this) == true) WritePreset(dialog.FileName, true);
            }));
            Menu(anchor, options);
        }
        catch (Exception ex) { Error(ex); }
    }

    void NamePreset()
    {
        if (doc == null || operation != null) return;
        var root = new StackPanel { Margin = new Thickness(20) };
        var window = Dialog(this, Text("保存场景预设", "Save scene preset"), root, 400);
        var name = Input("", Text("预设名称", "Preset name"));
        name.MaxLength = 80;
        var message = DS.Text("", 11, DS.DestructiveInk);
        message.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(DS.Section(Text("预设名称", "Preset name"), [name, message], false));
        root.Children.Add(DS.InfoNote("layers", Text("保存布局、背景、裁切、样机、摄像头和光标样式。声音校准、分段音量和时间线效果留在原工程。",
            "Save layout, background, crop, frame, camera and cursor styling. Audio sync, clip levels and timed effects stay with the project.")));
        void Save()
        {
            try
            {
                string path = ScenePreset.Named(name.Text);
                if (File.Exists(path)) { message.Text = Text("名称已存在。请换一个名称，或在管理预设中更新。", "That name exists. Choose another or update it in Manage presets."); return; }
                window.DialogResult = true;
                WritePreset(path, false);
            }
            catch (Exception ex) { message.Text = ex.Message; }
        }
        root.Children.Add(DS.PillButton(Text("保存预设", "Save preset"), Save, "check", "primary", "preset.save"));
        window.Loaded += (_, _) => name.Focus();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) window.Close();
            if (e.Key == Key.Enter) { e.Handled = true; Save(); }
        };
        window.ShowDialog();
    }

    async void WritePreset(string file, bool replace)
    {
        if (doc == null || Index < 0 || operation != null) return;
        PausePlayer();
        var snapshot = doc.Snapshot();
        var style = (ActiveEffect?.Scene ?? doc.Clips[Index].Scene) with { };
        using var stop = operation = new CancellationTokenSource();
        ShowToast(Text("正在保存预设和背景…", "Saving preset and background…"));
        try
        {
            await Task.Run(() => ScenePreset.Save(snapshot, style, file, stop.Token, replace), stop.Token);
            ShowToast(Text("已保存预设 · ", "Preset saved · ") + Path.GetFileNameWithoutExtension(file));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
        finally { if (operation == stop) operation = null; }
    }

    void ManagePresets()
    {
        var root = new StackPanel { Margin = new Thickness(19) };
        var window = Dialog(this, Text("场景预设", "Scene presets"), root, Math.Min(558, SystemParameters.WorkArea.Width - 24));
        var search = Input("", Text("搜索预设", "Search presets"));
        root.Children.Add(DS.Section(Text("搜索预设", "Search presets"), [search], false));
        var items = new StackPanel();
        var explanation = DS.Text("", 12, DS.SecondaryText);
        explanation.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(new ScrollViewer { Content = items, MaxHeight = Math.Min(336, SystemParameters.WorkArea.Height * .45),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        root.Children.Add(new Border { Padding = new Thickness(3, 10, 3, 12), Child = explanation });
        root.Children.Add(DS.PillButton(Text("保存当前场景…", "Save current scene…"), () => { window.Close(); NamePreset(); }, "plus", "primary"));
        void Display()
        {
            items.Children.Clear();
            string? preferred = SettingsStore.RecordingPreset;
            explanation.Text = preferred == null ? Text("点星标将预设用于新录制。现有工程不受影响。", "Star a preset to use it on new recordings. Existing projects are unchanged.") :
                Text("新录制默认使用 · ", "Recording default · ") + preferred;
            foreach (var path in ScenePreset.List())
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (!name.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)) continue;
                var row = new DockPanel { Margin = new Thickness(0,2,0,2) };
                bool active = preferred == name;
                var star = SwiftViews.Hit(active ? Text("取消默认预设", "Clear default") : Text("设为新录制默认预设", "Use on new recordings"),
                    "preset.star." + name, DS.Text(active ? "★" : "☆", 21, active ? DS.Highlight : DS.TertiaryText), _ =>
                    { SettingsStore.RecordingPreset = active ? null : name; Display(); });
                star.Width = 34; row.Children.Add(star);
                var more = Tool("sliders", Text("预设操作", "Preset options"), b => Menu(b, [
                    (Text("用当前场景更新…", "Update from current scene…"), () =>
                    {
                        if (MessageBox.Show(window, Text("更新此预设？", "Replace this preset?") + "\n" + name, "FoxRec",
                            MessageBoxButton.OKCancel) == MessageBoxResult.OK) { window.Close(); WritePreset(path, true); }
                    }),
                    (Text("打开预设文件夹", "Open presets folder"), () => FileLocations.OpenFolder(ScenePreset.Library)),
                    (Text("移到回收站…", "Move to Recycle Bin…"), () =>
                    {
                        if (MessageBox.Show(window, Text("移到回收站？", "Move to Recycle Bin?") + "\n" + name, "FoxRec",
                            MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                        try
                        {
                            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                            if (active) SettingsStore.RecordingPreset = null;
                            Display();
                        }
                        catch (Exception ex) { MessageBox.Show(window, ex.Message, "FoxRec"); }
                    })
                ]));
                DockPanel.SetDock(more, Dock.Right); row.Children.Add(more);
                var apply = DS.PillButton(Text("应用", "Apply"), () => { window.Close(); PresetScope(path); });
                apply.MinWidth = 72; DockPanel.SetDock(apply, Dock.Right); row.Children.Add(apply);
                var label = DS.Text(name, 13, DS.PrimaryText, FontWeights.Medium); label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.ToolTip = name;
                var detail = DS.Text(File.GetLastWriteTime(path).ToString("yyyy-MM-dd   HH:mm"), 11, DS.TertiaryText);
                row.Children.Add(new StackPanel { Margin = new Thickness(5,0,6,0), Children = { label, detail } });
                items.Children.Add(new Border { Background = DS.CardFill, CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(4,8,6,8), Margin = new Thickness(0,0,0,5), Child = row });
            }
            if (items.Children.Count == 0) items.Children.Add(DS.InfoNote("layers", Text("没有匹配的预设。可先保存当前场景。", "No matching presets. You can save the current scene.")));
        }
        search.TextChanged += (_, _) => Display();
        Display();
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        window.ShowDialog();
    }

    sealed record PresetTarget(int Index, string Title, string Timing, string Duration)
    {
        public override string ToString() => Title + "  " + Timing;
    }

    void PresetScope(string path)
    {
        if (doc is not { } current || operation != null) return;
        var root = new StackPanel { Margin = new Thickness(20) };
        var window = Dialog(this, Text("应用场景预设", "Apply scene preset"), new Border { Background = DS.PanelSurface, Child = root }, 480);
        var name = DS.Text(Path.GetFileNameWithoutExtension(path), 18, DS.PrimaryText, FontWeights.SemiBold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.Margin = new Thickness(0, 0, 0, 14);
        root.Children.Add(name);
        bool all = current.Clips.Count == 1, ratio = false;
        int[] chosen = [];
        var selector = new Border { Margin = new Thickness(0, 0, 0, 10) };
        var list = new ListBox
        {
            MaxHeight = Math.Min(260, SystemParameters.WorkArea.Height * .37), SelectionMode = SelectionMode.Multiple,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = DS.PrimaryText,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(list, Text("选择要应用预设的片段", "Choose target clips"));
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.ForegroundProperty, DS.PrimaryText.CloneCurrentValue()));
        style.Setters.Add(new Setter(Control.BackgroundProperty, DS.CardFill.CloneCurrentValue()));
        style.Setters.Add(new Setter(Control.TemplateProperty, XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type ListBoxItem}">
              <Border Margin="1,2,3,2" CornerRadius="10" Background="{TemplateBinding Background}" Padding="11,8">
                <DockPanel LastChildFill="True">
                  <Border x:Name="tick" DockPanel.Dock="Left" Width="18" Height="18" BorderThickness="1"
                          CornerRadius="5" BorderBrush="#88797B80" Margin="0,0,11,0">
                    <Path x:Name="mark" Stroke="White" StrokeThickness="1.6" StrokeLineJoin="Round" Data="M3 8 L7 12 L14 4" Visibility="Collapsed"/>
                  </Border>
                  <TextBlock DockPanel.Dock="Right" Text="{Binding Duration}" FontSize="11.5" Opacity=".74" VerticalAlignment="Center" Margin="10,0,2,0"/>
                  <StackPanel>
                    <TextBlock Text="{Binding Title}" FontSize="13" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
                    <TextBlock Text="{Binding Timing}" FontSize="11.5" Margin="0,3,0,0" Opacity=".68"/>
                  </StackPanel>
                </DockPanel>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsSelected" Value="True">
                  <Setter TargetName="tick" Property="Background" Value="#C4633F"/>
                  <Setter TargetName="tick" Property="BorderBrush" Value="#C4633F"/>
                  <Setter TargetName="mark" Property="Visibility" Value="Visible"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """)));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, DS.ControlWell.CloneCurrentValue()));
        style.Triggers.Add(hover);
        var active = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        active.Setters.Add(new Setter(Control.BackgroundProperty, SwiftViews.ColorBrush("#1FC4633F")));
        style.Triggers.Add(active);
        list.ItemContainerStyle = style;
        double head = 0;
        var descriptions = current.Clips.Select((clip,i) =>
        {
            string label = Text($"第 {i+1} 段", $"Clip {i+1}");
            var row = new PresetTarget(i, $"{label}  ·  {current.Source(clip)?.Name ?? current.DisplayTitle}",
                $"{Timecode(head)} – {Timecode(head + clip.Length)}", Timecode(clip.Length));
            head += clip.Length;
            return row;
        }).ToArray();
        list.ItemsSource = descriptions;
        for (int i = 0; i < descriptions.Length; i++)
            if (Selected(Part.Clip, current.Clips[i].Lineage)) list.SelectedItems.Add(descriptions[i]);
        if (list.SelectedItems.Count == 0 && Index >= 0) list.SelectedItems.Add(descriptions[Index]);
        var aspect = DS.ToggleRow(Text("同时使用预设画布比例", "Include preset aspect ratio"), false, on => ratio = on);
        var footer = new Border { Margin = new Thickness(0, 12, 0, 0) };
        root.Children.Add(selector); root.Children.Add(list); root.Children.Add(aspect);
        root.Children.Add(DS.InfoNote("info", Text("点选多段可批量应用。已有的独立效果轨、音量和音画校准会保留。",
            "Select multiple clips to apply together. Separate effects, clip volume and sync corrections stay in place.")));
        root.Children.Add(footer);
        void Update()
        {
            var n = all ? descriptions.Length : list.SelectedItems.Count;
            var apply = DS.PillButton(Text($"应用到 {n} 个片段", $"Apply to {n} clips"), () =>
            {
                int[] indices = all ? Enumerable.Range(0, descriptions.Length).ToArray() :
                    list.SelectedItems.Cast<PresetTarget>().Select(item => item.Index).ToArray();
                if (indices.Length == 0) return;
                chosen = indices;
                window.DialogResult = true;
            }, "check", "primary", "preset.apply");
            apply.IsEnabled = n > 0;
            footer.Child = apply;
        }
        void Scope()
        {
            selector.Child = DS.Segmented([(false, Text("选中片段", "Selected clips"), (string?)null),
                (true, Text("全部片段", "All clips"), (string?)null)], all, value => { all = value; Scope(); });
            aspect.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility = all ? Visibility.Collapsed : Visibility.Visible;
            Update();
        }
        list.SelectionChanged += (_, _) => Update();
        Scope();
        window.Loaded += (_, _) => { if (!all && list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem); };
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        // Let the modal dispatcher finish closing the picker and restoring
        // the owner before starting an asynchronous edit on the main window.
        if (window.ShowDialog() == true && chosen.Length > 0 && doc == current)
            ApplyPreset(path, chosen, all && ratio);
    }

    async void ApplyPreset(string file, int[] selected, bool ratio)
    {
        if (doc is not { } current || operation != null) return;
        PausePlayer();
        var targets = selected.ToHashSet();
        var next = current.Snapshot();
        using var stop = operation = new CancellationTokenSource();
        using var batch = new Imports(next, stop.Token);
        try
        {
            await Task.Run(() =>
            {
                ScenePreset.Apply(next, file, targets, ratio, batch, stop.Token);
                next.Validate();
            }, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (doc != current) return;
            operation = null;
            Change(() => current.Restore(next), retime: false);
            if (ReferenceEquals(current.Assets, next.Assets)) batch.Commit();
            ShowToast(Text($"已应用到 {targets.Count} 段 · Ctrl+Z 撤销", $"Applied to {targets.Count} clips · Ctrl+Z to undo"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
        finally { if (operation == stop) operation = null; }
    }
}
