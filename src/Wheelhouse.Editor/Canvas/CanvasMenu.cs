using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// Actions offered by the canvas's right-click menu. The host maps each to its command (the same
/// commands as the menu bar, so shortcuts and enabled states match).
public enum CanvasMenuCommand
{
    EditText,
    /// Starts cropping the image on the canvas, or finishes ("Done Cropping").
    Crop,
    RemoveBackground,
    OpenCutoutStudio,
    Cut,
    Copy,
    Paste,
    Duplicate,
    Delete,
    BringToFront,
    BringForward,
    SendBackward,
    SendToBack,
    ToggleLock,
    CopyAsPng,
    SaveToLogoLibrary,
}

/// One entry of the canvas context menu: a command, a separator, or a submenu.
public sealed record CanvasMenuItem(string Title, CanvasMenuCommand? Command, IReadOnlyList<CanvasMenuItem>? Submenu = null)
{
    public static readonly CanvasMenuItem Separator = new("-", null);

    public bool IsSeparator => Command is null && Submenu is null;
}

/// The canvas context menu (the Mac's CanvasView.menu(for:)), built for the current selection.
public static class CanvasMenu
{
    public static IReadOnlyList<CanvasMenuItem> Items(EditorModel model)
    {
        var items = new List<CanvasMenuItem>();
        void Item(string title, CanvasMenuCommand command) => items.Add(new CanvasMenuItem(title, command));

        if (model.SingleSelection is { } element)
        {
            if (element.Kind == ElementKind.Text)
            {
                Item("Edit Text", CanvasMenuCommand.EditText);
                items.Add(CanvasMenuItem.Separator);
            }
            if (element.Kind == ElementKind.Image)
            {
                Item(model.CroppingImageId == element.Id ? "Done Cropping" : "Crop", CanvasMenuCommand.Crop);
                Item("Remove Background", CanvasMenuCommand.RemoveBackground);
                Item("Open Cut-out Studio…", CanvasMenuCommand.OpenCutoutStudio);
                items.Add(CanvasMenuItem.Separator);
            }
        }
        bool any = model.HasSelection;
        if (any)
        {
            Item("Cut", CanvasMenuCommand.Cut);
            Item("Copy", CanvasMenuCommand.Copy);
        }
        Item("Paste", CanvasMenuCommand.Paste);
        if (any)
        {
            Item("Duplicate", CanvasMenuCommand.Duplicate);
            Item("Delete", CanvasMenuCommand.Delete);
            items.Add(CanvasMenuItem.Separator);
            items.Add(new CanvasMenuItem("Arrange", null,
            [
                new("Bring to Front", CanvasMenuCommand.BringToFront),
                new("Bring Forward", CanvasMenuCommand.BringForward),
                new("Send Backward", CanvasMenuCommand.SendBackward),
                new("Send to Back", CanvasMenuCommand.SendToBack),
            ]));
            Item(model.IsSelectionLocked ? "Unlock" : "Lock", CanvasMenuCommand.ToggleLock);
            items.Add(CanvasMenuItem.Separator);
            Item("Copy as PNG", CanvasMenuCommand.CopyAsPng);
            Item("Save to Logo Library…", CanvasMenuCommand.SaveToLogoLibrary);
        }
        return items;
    }
}

/// Spoken descriptions of canvas elements for screen readers (Narrator), in the design's unit.
public static class CanvasDescriptions
{
    /// "text", "shape", "image" or "vector graphic".
    public static string KindName(ElementKind kind) => kind switch
    {
        ElementKind.Text => "text",
        ElementKind.Shape => "shape",
        ElementKind.Image => "image",
        _ => "vector graphic",
    };

    static string Number(double pixels, MeasurementUnit unit) =>
        NumberFormat.Format(unit.FromPixels(pixels), unit.Decimals());

    /// Where an element is: "x 100 px, y 40 px, 300 by 200 px, rotated 15°".
    public static string Geometry(Element element, MeasurementUnit unit)
    {
        var frame = element.Frame;
        var symbol = unit.Symbol();
        var text = $"x {Number(frame.X, unit)} {symbol}, y {Number(frame.Y, unit)} {symbol}, " +
                   $"{Number(frame.Width, unit)} by {Number(frame.Height, unit)} {symbol}";
        if (Math.Abs(element.Rotation) >= 0.5) text += $", rotated {NumberFormat.Format(element.Rotation, 0)}°";
        return text;
    }

    /// The layer's name, its kind, its state and where it is.
    public static string Describe(Element element, MeasurementUnit unit)
    {
        var parts = new List<string> { element.Name.Length > 0 ? element.Name : KindName(element.Kind) };
        if (element.Name.Length > 0) parts.Add(KindName(element.Kind));
        if (element.IsLocked) parts.Add("locked");
        if (element.IsHidden) parts.Add("hidden");
        parts.Add(Geometry(element, unit));
        return string.Join(", ", parts);
    }

    /// What is selected, for announcing selection changes.
    public static string Selection(EditorModel model)
    {
        var selected = model.SelectedElements;
        return selected.Count switch
        {
            0 => "Nothing selected",
            1 => $"{Describe(selected[0], model.Unit)}, selected",
            _ => $"{selected.Count} items selected",
        };
    }
}
