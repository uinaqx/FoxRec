using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DogSC;

// Dictionary values are immutable. A series of keystrokes or a slider drag
// has one undo boundary, and accepting the entire dialog has one more in
// the project history.
internal sealed class MotionDraft(Dictionary<string, MotionEdit>? initial)
{
    readonly List<Dictionary<string, MotionEdit>> history = [new(initial ?? [])];
    int index;
    object? gesture;
    internal Dictionary<string, MotionEdit> Edits => history[index];
    internal bool CanUndo => index > 0;
    internal bool CanRedo => index < history.Count - 1;
    internal MotionEdit Get(string name) => Edits.GetValueOrDefault(name) ?? new();

    internal bool Change(string? key, MotionEdit edit, object? group = null)
    {
        if (key == null ? Edits.Count == 0 : !edit.Valid || Get(key) == edit) return false;
        if (CanRedo) history.RemoveRange(index + 1, history.Count - index - 1);
        if (group == null || !ReferenceEquals(group, gesture))
        {
            history.Add(new(Edits));
            if (history.Count > 101) history.RemoveAt(0); else index++;
        }
        gesture = group;
        if (key == null) Edits.Clear();
        else if (edit == new MotionEdit()) Edits.Remove(key);
        else Edits[key] = edit;
        return true;
    }
    internal void Move(int direction)
    {
        index = Math.Clamp(index + direction, 0, history.Count - 1);
        gesture = null;
    }

    internal MotionElement? Hit(IEnumerable<MotionElement> elements, double x, double y) =>
        elements.Where(e => e.Key != "background" && !Get(e.Key).Hidden && e.Width > .1 && e.Height > .1 &&
            x >= e.Left - 2 && x <= e.Left + e.Width + 2 && y >= e.Top - 2 && y <= e.Top + e.Height + 2)
            .Reverse().MinBy(e => e.Width * e.Height);

    internal static ProjectAsset Place(Project p, ProjectAsset input, Layer layer, string movie,
        Dictionary<string, MotionEdit> edits, bool applyAll)
    {
        if (input.Kind != "html" || layer.AssetId != input.Id || !Project.IsLocalFile(movie) ||
            !File.Exists(p.Asset(movie))) throw new InvalidDataException("Missing motion render");
        var updated = input with { Rendered = movie, ElementEdits = new(edits) };
        var old = p.AssetById(input.Id);
        if (old == null)
        {
            p.Assets.Add(updated);
            if (layer.End > p.Length) p.Freeze(p.Length, layer.End - p.Length);
            p.Layers.Add(layer);
        }
        else if (!applyAll && p.Layers.Count(l => l.AssetId == input.Id) > 1)
        {
            updated = updated with { Id = Guid.NewGuid(), Name = Path.GetFileNameWithoutExtension(input.Name) + " (2)" + Path.GetExtension(input.Name) };
            p.Assets.Add(updated);
            int row = p.Layers.FindIndex(l => l.Id == layer.Id);
            p.Layers[row] = p.Layers[row] with { AssetId = updated.Id };
        }
        else p.Assets[p.Assets.IndexOf(old)] = updated;
        return updated;
    }
}
