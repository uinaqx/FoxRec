using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DogSC;

internal sealed partial class Editor
{
    sealed partial class MotionStudio
    {
        internal async Task StaticCheck(string output, ImageSource? background)
        {
            try
            {
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                still.Source = background;
                Present(new BitmapImage(new Uri("pack://application:,,,/MotionPreview/step-zh.png")),
                [
                    new("background", "body", null, null, null, false, 0, 0, 1280, 720),
                    new("param:tag", "tag", "01", "#272824", null, false, 100, 544, 72, 72),
                    new("param:title", "title", "先听一遍原声", "#272824", null, true, 218, 527, 248, 49)
                ]);
                window.UpdateLayout();
                if (Selected?.Key != "param:title" || outline.Visibility != Visibility.Visible) throw new Exception("No title selected");
                CaptureUi(root, Path.Combine(output, "motion-inspector.png"));
                BeginText();
                if (inline?.Text != "先听一遍原声" || inline.Width < 360) throw new Exception("Inline text inactive");
                CaptureUi(root, Path.Combine(output, "motion-inline.png"));
            }
            finally { window.Close(); lifetime.Dispose(); }
        }

        internal async Task<ProjectAsset> Exercise(string output)
        {
            Exception? error = null;
            async Task Ready()
            {
                for (int i = 0; i < 600 && (pump != null || !apply.IsEnabled && note.Visibility != Visibility.Visible); ++i)
                    await Task.Delay(50);
                if (!apply.IsEnabled || closing) throw new Exception("Motion preview failed " + note.Text);
            }
            window.ContentRendered += async (_, _) =>
            {
                try
                {
                    await Ready();
                    if (Selected is not { Key: "param:title" } title ||
                        draft.Hit(elements, title.Left + 5, title.Top + 5)?.Key != title.Key) throw new Exception("Motion title hit test");
                    BeginText();
                    if (inline == null) throw new Exception("Motion inline");
                    inline.Text = "汉字 FoxRec";
                    surface.Focus();
                    await Ready();
                    if (Selected?.Text != "汉字 FoxRec") throw new Exception("New DOM text missing");
                    Edit(e => e with { Dx = 20, Dy = -25, Color = "#FF5522" }, true);
                    clock.Value = .3; clock.Value = .8; clock.Value = .9;
                    await Ready();
                    if (Selected?.Color != "#FF5522") throw new Exception("Updated CSS missing");
                    Move(-1); await Ready();
                    if (Selected?.Color == "#FF5522" || Selected?.Text != "汉字 FoxRec") throw new Exception("Undo failed");
                    Move(1); await Ready();
                    if (Selected?.Color != "#FF5522") throw new Exception("Redo failed");
                    CaptureUi(root, Path.Combine(output, "motion-interactive.png"));
                    ClickUi(window, "motion.apply");
                    if (encoding == null) throw new Exception("Render did not start");
                    await encoding;
                    if (result == null) throw new Exception("Render did not finish " + note.Text);
                }
                catch (Exception ex) { error = ex; if (window.IsVisible) window.Close(); }
            };
            var saved = await Run();
            if (error != null) throw error;
            return saved ?? throw new Exception("Motion editor cancelled");
        }
    }

    async Task CheckMotionControls(string output, bool render)
    {
        var history = new MotionDraft(null);
        object typing = new();
        history.Change("title", new() { Text = "a" }, typing);
        history.Change("title", new() { Text = "abc" }, typing);
        history.Move(-1);
        if (history.CanUndo || history.Edits.Count != 0 || !history.CanRedo) throw new Exception("Typing did not coalesce");
        history.Move(1);
        if (history.Get("title").Text != "abc") throw new Exception("Last keystroke missing");
        MotionTemplate? choice = null;
        var gallery = BuildMotionGallery(t => choice = t);
        gallery.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        CaptureUi((FrameworkElement)gallery.Content, Path.Combine(output, "templates.png"));
        ClickUi(gallery, "motion.template.step");
        if (choice?.Key != "step") throw new Exception("No template selected");
        var data = doc!.Snapshot();
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var batch = new Imports(data, stop.Token);
        var asset = batch.PrepareTemplate(choice);
        var item = new Layer { Kind = "html", AssetId = asset.Id, Start = 0, End = asset.Duration, Size = 1, Radius = 0 };
        var studio = new MotionStudio(this, data, batch, item, asset, choice.Source, null, stop.Token);
        if (!render)
        {
            await studio.StaticCheck(output, still.Source);
            return;
        }
        var updated = await studio.Exercise(output);
        if (updated.ElementEdits?["param:title"] is not { Text: "汉字 FoxRec", Color: "#FF5522", Dx: 20, Dy: -25 } ||
            !File.Exists(data.Asset(updated.Rendered))) throw new Exception("Incomplete motion clip");
        batch.Commit();
        Change(() => doc.Restore(data), retime: false);
        Undo();
        if (doc.AssetById(asset.Id) != null) throw new Exception("Undo did not roll back placement");
        Redo();
        if (!FlushSave(true)) throw new Exception("Could not save changes");
        var reopened = Project.Open(doc.ProjectFile);
        if (reopened.AssetById(asset.Id)?.ElementEdits?["param:title"].Text != "汉字 FoxRec") throw new Exception("Lost element edits");
        string video = Path.Combine(output, "motion-delivery.mp4");
        await Task.Run(() => Media.Export(reopened, video, 360, 30, false, stop.Token, _ => { }));
        if (Math.Abs(Tools.Probe(video).Seconds - reopened.Length) > .12) throw new Exception("Motion delivery timing failed");
        var another = item with { Id = Guid.NewGuid() };
        reopened.Layers.Add(another);
        var separate = MotionDraft.Place(reopened, updated, another, updated.Rendered!, [], false);
        if (separate.Id == updated.Id || reopened.Layers.Single(l => l.Id == item.Id).AssetId != updated.Id)
            throw new Exception("Editing one use affected another");
        OpenSide("ai"); provider = "local";
        SetTime(.5, true);
        rangeStart = .5; rangeEnd = 1.25;
        assistantRequest = "步骤 合成测试 | 校对文字 | 02 | #214323";
        int before = doc.Layers.Count;
        AskAssistant();
        if (proposal?.Operations.Single().Style != "step" || doc.Layers.Count != before)
            throw new Exception("AI graphic must wait for review");
        ClickUi(this, "assistant.apply");
        for (int n = 0; n < 1200 && operation != null; ++n) await Task.Delay(50);
        if (doc.Layers.Count != before + 1 || !CanUndoProposal ||
            doc.Layers[^1] is not { Kind: "html", Start: .5, End: 1.25 } graphic ||
            doc.AssetById(graphic.AssetId)?.Fields?["title"] != "合成测试" || !File.Exists(doc.LayerFile(graphic)))
            throw new Exception("AI graphic failed " + assistantMessage);
        UndoProposal();
        if (doc.Layers.Count != before) throw new Exception("AI graphic did not undo");
    }
}
