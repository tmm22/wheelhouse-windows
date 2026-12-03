namespace Wheelhouse.Editor;

/// Canvas operations that panels and menus can trigger. The canvas fills these in when it is
/// created; until then (or without a canvas, as in tests) they are null and calls do nothing.
public sealed class CanvasCommands
{
    public Action? ZoomToFit { get; set; }
    public Action<double>? ZoomTo { get; set; }
    public Action? ZoomIn { get; set; }
    public Action? ZoomOut { get; set; }
    /// Moves keyboard focus to the canvas.
    public Action? FocusCanvas { get; set; }
    /// Asks the in-place text editor to push its text into the model before editing ends.
    public Action? CommitTextEditing { get; set; }
    /// Asks for a photo to put in the frame with this id (the window's Open dialog, then
    /// <see cref="EditorModel.PutPhoto(string, Guid)"/>).
    public Action<Guid>? ChoosePhotoForFrame { get; set; }
    /// Called whenever <see cref="EditorModel.Zoom"/> changes.
    public Action<double>? ZoomDidChange { get; set; }
}

/// A message for the user that needs acknowledging (the Mac version's NSAlert sheets), optionally
/// with buttons that open a page that helps (such as the Microsoft Store page of a missing codec).
public sealed record EditorAlert(string Message, string? Details = null, AlertLink? Link = null, AlertLink? SecondLink = null)
{
    public static EditorAlert From(Exception error) => new(error.Message);

    /// The alert's link buttons, first one first.
    public IReadOnlyList<AlertLink> Links => new[] { Link, SecondLink }.OfType<AlertLink>().ToList();
}

/// A button in an alert that opens a web or Microsoft Store page: its title and address.
public sealed record AlertLink(string Title, string Uri);

public sealed class EditorAlertEventArgs(EditorAlert alert) : EventArgs
{
    public EditorAlert Alert { get; } = alert;
}
