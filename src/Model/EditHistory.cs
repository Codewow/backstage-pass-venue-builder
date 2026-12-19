using System.Collections.Generic;

namespace BackstagePass.VenueBuilder.Model;

/// <summary>Snapshot-based undo/redo. Venue docs are small (hundreds of events), so whole-doc snapshots are cheap.</summary>
public sealed class EditHistory
{
    readonly List<(VenueDoc Doc, string Label)> _undo = new();
    readonly List<(VenueDoc Doc, string Label)> _redo = new();
    public int Limit = 200;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string UndoLabel => CanUndo ? _undo[^1].Label : null;
    public string RedoLabel => CanRedo ? _redo[^1].Label : null;

    /// <summary>Call BEFORE mutating <paramref name="current"/>.</summary>
    public void Record(VenueDoc current, string label)
    {
        _undo.Add((current.Clone(), label));
        if (_undo.Count > Limit) _undo.RemoveAt(0);
        _redo.Clear();
    }

    public VenueDoc Undo(VenueDoc current, out string label)
    {
        label = null;
        if (!CanUndo) return current;
        var (doc, l) = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add((current.Clone(), l));
        label = l;
        return doc;
    }

    public VenueDoc Redo(VenueDoc current, out string label)
    {
        label = null;
        if (!CanRedo) return current;
        var (doc, l) = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add((current.Clone(), l));
        label = l;
        return doc;
    }

    public void Clear() { _undo.Clear(); _redo.Clear(); }
}
