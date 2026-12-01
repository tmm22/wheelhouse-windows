using CommunityToolkit.Mvvm.ComponentModel;

namespace Wheelhouse.Editor;

/// Records undoable changes as named steps, with the semantics of AppKit's UndoManager that the
/// Mac version relies on: a step registered while undoing goes on the redo stack (and one registered
/// while redoing goes back on the undo stack), so every step can be undone and redone indefinitely.
/// Menu titles follow the same convention ("Undo Move", "Redo Move").
///
/// Each document state reached through registered steps has a <see cref="StateToken"/>, which comes
/// back when undo or redo returns to that state. Documents compare it with the token recorded at
/// the last save to know whether they have unsaved changes.
public sealed class UndoManager : ObservableObject
{
    sealed record Step(string ActionName, Action Undo, long State);

    readonly List<Step> _undo = [];
    readonly List<Step> _redo = [];
    long _nextState = 1;
    /// State token handed to the step registered by the undo or redo currently running.
    long? _replayState;

    /// Maximum number of undo steps kept (0 = unlimited, AppKit's default).
    public int LevelsOfUndo { get; set; }

    public bool IsUndoing { get; private set; }
    public bool IsRedoing { get; private set; }

    public bool CanUndo => _undo.Count > 0 && !IsUndoing && !IsRedoing;
    public bool CanRedo => _redo.Count > 0 && !IsUndoing && !IsRedoing;

    /// Name of the step <see cref="Undo"/> would revert ("" when there is none).
    public string UndoActionName => _undo.Count > 0 ? _undo[^1].ActionName : "";
    public string RedoActionName => _redo.Count > 0 ? _redo[^1].ActionName : "";

    /// "Undo Move", or just "Undo" when nothing (or an unnamed step) can be undone.
    public string UndoMenuItemTitle => MenuTitle("Undo", UndoActionName);
    public string RedoMenuItemTitle => MenuTitle("Redo", RedoActionName);

    /// Identifies the current state: 0 before any step, a new value after every new step, and the
    /// earlier value again after undo/redo returns to a state.
    public long StateToken => _undo.Count > 0 ? _undo[^1].State : 0;

    /// Raised after every registration, undo, redo or reset.
    public event EventHandler? Changed;

    /// Records how to revert the change just made. During <see cref="Undo"/> the step goes on the
    /// redo stack; during <see cref="Redo"/> back on the undo stack; otherwise it starts a new
    /// step and clears the redo stack.
    public void RegisterUndo(string actionName, Action undo)
    {
        ArgumentNullException.ThrowIfNull(undo);
        if (IsUndoing)
        {
            _redo.Add(new Step(actionName, undo, _replayState ?? _nextState++));
        }
        else if (IsRedoing)
        {
            _undo.Add(new Step(actionName, undo, _replayState ?? _nextState++));
        }
        else
        {
            _undo.Add(new Step(actionName, undo, _nextState++));
            _redo.Clear();
            if (LevelsOfUndo > 0 && _undo.Count > LevelsOfUndo) _undo.RemoveRange(0, _undo.Count - LevelsOfUndo);
        }
        NotifyChanged();
    }

    /// Reverts the most recent step.
    public void Undo()
    {
        if (!CanUndo) return;
        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Replay(step, undoing: true);
    }

    /// Re-applies the most recently undone step.
    public void Redo()
    {
        if (!CanRedo) return;
        var step = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        Replay(step, undoing: false);
    }

    /// Forgets every step (used when a document is reloaded from disk).
    public void RemoveAllActions()
    {
        _undo.Clear();
        _redo.Clear();
        NotifyChanged();
    }

    void Replay(Step step, bool undoing)
    {
        _replayState = step.State;
        if (undoing) IsUndoing = true; else IsRedoing = true;
        try
        {
            step.Undo();
        }
        finally
        {
            IsUndoing = false;
            IsRedoing = false;
            _replayState = null;
            NotifyChanged();
        }
    }

    static string MenuTitle(string verb, string actionName) => actionName.Length == 0 ? verb : $"{verb} {actionName}";

    void NotifyChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoActionName));
        OnPropertyChanged(nameof(RedoActionName));
        OnPropertyChanged(nameof(UndoMenuItemTitle));
        OnPropertyChanged(nameof(RedoMenuItemTitle));
        OnPropertyChanged(nameof(StateToken));
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
