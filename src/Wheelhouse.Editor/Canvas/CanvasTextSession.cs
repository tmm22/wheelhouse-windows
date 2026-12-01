using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// In-place editing of one text element (the Mac canvas's CanvasTextView plumbing, without the view).
///
/// The model starts editing (<see cref="EditorModel.BeginTextEditing"/>, which also opens an undo
/// interaction); the canvas controller then creates a session and the host shows a text box over
/// the element. Every change the user types is pushed straight into the design, so the artboard,
/// the inspector and the text box's height follow along; ending editing records the whole edit as
/// one "Edit Text" undo step. Escape, Ctrl+Enter and moving focus elsewhere all finish the edit
/// and keep the text, as on the Mac.
public sealed class CanvasTextSession
{
    readonly EditorModel _model;

    internal CanvasTextSession(EditorModel model, Guid elementId)
    {
        _model = model;
        ElementId = elementId;
        Text = Content?.Text ?? "";
    }

    /// The text element being edited.
    public Guid ElementId { get; }

    /// What the editor currently holds (the element's text, unless the host is mid-update).
    public string Text { get; private set; }

    /// False once editing has ended; further calls do nothing.
    public bool IsActive { get; internal set; } = true;

    /// The element as it is now (its frame and style change while editing).
    public Element? Element => _model.Design.FindElement(ElementId);

    /// Its text style: font, size, colour, alignment, spacing.
    public TextContent? Content => Element?.Content as TextContent;

    /// Raised when the model is about to end editing: the host should hand over any text it is
    /// still holding (for example an unfinished IME composition) by calling <see cref="SetText"/>.
    public event EventHandler? CommitRequested;

    /// The user changed the text: it goes into the design right away (Mac textDidChange), and the
    /// layer is renamed after the text's first line.
    public void SetText(string text)
    {
        if (!IsActive) return;
        Text = text;
        _model.UpdateInteraction(design =>
        {
            if (design.FindElement(ElementId) is not { Content: TextContent content } element || content.Text == text) return;
            content.Text = text;
            element.Name = content.DefaultName;
        });
    }

    /// Finishes editing and keeps the text (Escape, Ctrl+Enter, focus moving elsewhere).
    public void Finish()
    {
        if (IsActive) _model.EndTextEditing(commit: true);
    }

    internal void RequestCommit() => CommitRequested?.Invoke(this, EventArgs.Empty);
}
