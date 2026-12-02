using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// Cropping an image on the canvas, the way Canva does it: double-click a photo (or press Enter,
/// Ctrl+Shift+X or the Crop button) to see the whole picture with the crop on top. Drag the crop's
/// corners and edges to crop, drag the picture to move it behind the crop, and drag the picture's
/// round corner handles to make it bigger or smaller. Enter, Escape, Done or clicking elsewhere
/// finishes. The same behaviour as the Mac's EditorModel+Crop.
public sealed partial class EditorModel
{
    Guid? _croppingImageId;
    CropAspect _cropAspect = CropAspect.Free;

    /// Image being cropped on the canvas. Cleared when the selection changes away from it, or when
    /// it is removed, locked or hidden.
    public Guid? CroppingImageId
    {
        get => _croppingImageId;
        private set => SetProperty(ref _croppingImageId, value);
    }

    /// Aspect ratio the crop keeps while cropping (change it with <see cref="SetCropAspect"/>).
    public CropAspect CropAspect
    {
        get => _cropAspect;
        private set => SetProperty(ref _cropAspect, value);
    }

    /// The image being cropped, while it can still be cropped.
    public Element? CroppingImage =>
        _croppingImageId is { } id && _design.FindElement(id) is { } element && CanCrop(element) ? element : null;

    /// Unlocked, visible images can be cropped on the canvas.
    public static bool CanCrop(Element? element) =>
        element is { Kind: ElementKind.Image, IsLocked: false, IsHidden: false };

    public void BeginCropping(Guid id)
    {
        if (!CanCrop(_design.FindElement(id))) return;
        EndTextEditing(commit: true);
        Selection = new HashSet<Guid> { id };
        CropAspect = CropAspect.Free;
        CroppingImageId = id;
        ShowToast("Drag the corners or edges to crop, or drag the photo to move it. Press Enter when done.");
    }

    public void EndCropping() => CroppingImageId = null;

    /// Keeps the crop to an aspect ratio, starting from the largest crop of that shape.
    public void SetCropAspect(CropAspect aspect)
    {
        CropAspect = aspect;
        if ((CroppingImage ?? SingleSelection) is not { } element || CropGeometry.Layout(element) is not { } layout ||
            aspect.Ratio(layout.Image.Size) is not { } ratio)
        {
            return;
        }
        var updated = CropGeometry.Apply(CropGeometry.Fitting(layout, ratio), element);
        ReplaceElement(element.Id, "Crop", updated);
    }

    /// Moves the picture behind the crop (the arrow keys while cropping).
    public void NudgeCrop(double dx, double dy)
    {
        if (CroppingImage is not { } element || CropGeometry.Layout(element) is not { } layout) return;
        var updated = CropGeometry.Apply(CropGeometry.MoveImage(layout, new PointD(dx, dy)), element);
        ReplaceElement(element.Id, "Crop", updated, coalesce: "crop-nudge");
    }

    /// Shows the whole picture again, at its current size, without moving it on the page.
    public void ResetCrop(Guid id)
    {
        if (_design.FindElement(id) is not { } element || CropGeometry.Layout(element) is not { } layout) return;
        var updated = CropGeometry.Apply(CropGeometry.Reset(layout), element);
        ReplaceElement(id, "Reset Crop", updated);
        if (_croppingImageId == id) CropAspect = CropAspect.Free;
    }

    /// Puts <paramref name="updated"/> in place of the element with the same id, as one undo step.
    void ReplaceElement(Guid id, string actionName, Element updated, string? coalesce = null) =>
        Perform(actionName, design =>
        {
            if (design.IndexOf(id) is { } i) design.Elements[i] = updated.Copy();
        }, coalesce is null ? null : $"{coalesce}-{id}");

    /// Leaves crop mode once the image can't be cropped any more (deleted, locked or hidden).
    void EndCroppingIfGone()
    {
        if (_croppingImageId is { } id && !CanCrop(_design.FindElement(id))) CroppingImageId = null;
    }
}
