using Wheelhouse.Core;

namespace Wheelhouse.Editor;

public sealed partial class EditorModel
{
    static readonly RGBAColor Ink = RGBAColor.FromHex("#1d1d1f")!.Value;

    /// Swift's rounded(): to nearest, halves away from zero.
    static double Rounded(double value) => Math.Round(value, MidpointRounding.AwayFromZero);

    // MARK: - Adding

    /// Where new elements go: the centre of what's visible, kept inside the artboard.
    public PointD InsertionCenter
    {
        get
        {
            var bounds = _design.Bounds;
            var center = VisibleCenterProvider?.Invoke() ?? bounds.Center;
            return new PointD(Math.Clamp(center.X, bounds.MinX, Math.Max(bounds.MinX, bounds.MaxX)),
                              Math.Clamp(center.Y, bounds.MinY, Math.Max(bounds.MinY, bounds.MaxY)));
        }
    }

    /// Adds elements (and the image data they use) as one undo step and selects them.
    public void Add(IReadOnlyList<Element> elements, IReadOnlyDictionary<Guid, byte[]>? assets, string actionName)
    {
        if (elements.Count == 0) return;
        EndTextEditing(commit: true);
        Perform(actionName, design =>
        {
            if (assets is not null)
            {
                foreach (var (id, data) in assets) design.Assets.TryAdd(id, data);
            }
            design.Elements.AddRange(elements.Select(e => e.Copy()));
        });
        Selection = elements.Select(e => e.Id).ToHashSet();
    }

    /// Adds a text box in a preset style, sized to the artboard, and starts editing it in place.
    public void AddText(TextPreset preset, PointD? at = null, bool edit = true)
    {
        var content = (TextContent)preset.Content.Copy();
        var metrics = Services.TextMetrics;
        if (!metrics.IsInstalled(content.FontFamily))
        {
            content.FontFamily = TextPreset.FallbackFamily;
            content.PostScriptName = TextPreset.FallbackPostScriptName;
        }
        // Scale presets to the artboard so text is a sensible size on both stickers and posters.
        double reference = Math.Min(_design.Size.Width, _design.Size.Height);
        double factor = Math.Clamp(reference / 1080, 0.2, 3);
        content.FontSize = Rounded(content.FontSize * factor);
        content.LetterSpacing *= factor;
        var natural = metrics.NaturalSize(content);
        double width = Math.Min(Math.Max(natural.Width + content.FontSize * 0.5, content.FontSize * 2), _design.Size.Width * 0.9);
        double height = metrics.LayoutSize(content, width).Height;
        var center = at ?? InsertionCenter;
        var element = new Element(new RectD(center.X - width / 2, center.Y - height / 2, width, height), content);
        Add([element], null, "Add Text");
        Preferences.NoteFontUsed(content.FontFamily);
        if (edit) BeginTextEditing(element.Id);
    }

    /// Adds a shape sized to 30% of the artboard's shorter side.
    public void AddShape(ShapeKind kind, PointD? at = null)
    {
        double side = Rounded(Math.Min(_design.Size.Width, _design.Size.Height) * 0.3);
        var shape = new ShapeContent(kind);
        var size = new SizeD(side, side);
        switch (kind)
        {
            case ShapeKind.Line or ShapeKind.Arrow:
                double stroke = Math.Max(2, Rounded(side / 40));
                shape.Fill = null;
                shape.Stroke = new Stroke(Ink, stroke, cap: StrokeCap.Round);
                size = new SizeD(side * 1.4, Math.Max(stroke * 6, 24));
                break;
            case ShapeKind.Star:
                shape.Sides = 5;
                break;
            case ShapeKind.SpeechBubble:
                shape.CornerRadius = side * 0.12;
                size = new SizeD(side * 1.3, side);
                break;
            case ShapeKind.Rectangle:
                shape.CornerRadius = 0;
                break;
        }
        var center = at ?? InsertionCenter;
        var element = new Element(new RectD(center.X - size.Width / 2, center.Y - size.Height / 2, size.Width, size.Height), shape);
        Add([element], null, $"Add {kind.DisplayName()}");
    }

    /// Imports SVG and image files, scaled to fit and centred on <paramref name="at"/> (or the visible centre).
    /// Files that can't be read are listed in one alert; the rest are still added.
    public void ImportFiles(IReadOnlyList<string> paths, PointD? at = null, bool linked = false)
    {
        var newElements = new List<Element>();
        var newAssets = new Dictionary<Guid, byte[]>();
        var failures = new List<string>();
        bool heif = false;
        var center = at ?? InsertionCenter;
        foreach (var path in paths)
        {
            try
            {
                var result = Services.Importer.ElementsFromFile(path, linked);
                newElements.AddRange(Place(result, center));
                foreach (var (id, data) in result.Assets) newAssets.TryAdd(id, data);
                center = new PointD(center.X + 24, center.Y + 24);
            }
            catch (Exception error)
            {
                failures.Add($"{Path.GetFileName(path)}: {error.Message}");
                heif |= HeifSupport.IsMissingDecoder(error, path);
            }
        }
        Add(newElements, newAssets, paths.Count == 1 ? $"Import {Path.GetFileName(paths[0])}" : "Import Files");
        if (failures.Count == 0) return;
        var details = string.Join("\n", failures);
        PresentAlert(heif ? new EditorAlert("Some files couldn't be imported", $"{details}\n\n{HeifSupport.Explanation}", HeifSupport.StoreLink, HeifSupport.HevcStoreLink)
                          : new EditorAlert("Some files couldn't be imported", details));
    }

    /// Imports pasted or dropped data (an image, or SVG markup).
    public void ImportData(byte[] data, string? name, PointD? at = null)
    {
        try
        {
            var result = Services.Importer.ElementsFromImageData(data, name);
            Add(Place(result, at ?? InsertionCenter), result.Assets, "Paste");
        }
        catch (Exception error) when (HeifSupport.IsMissingDecoder(error, name, data))
        {
            PresentAlert(new EditorAlert(error.Message, HeifSupport.Explanation, HeifSupport.StoreLink, HeifSupport.HevcStoreLink));
        }
        catch (Exception error)
        {
            PresentError(error);
        }
    }

    /// Positions imported elements: scaled down to fit 60% of the artboard and centred on <paramref name="center"/>.
    public IReadOnlyList<Element> Place(SvgImportResult result, PointD center)
    {
        var bounds = result.ContentBounds;
        if (bounds.IsNull || !(bounds.Width > 0 || bounds.Height > 0)) return result.Elements;
        double maxW = _design.Size.Width * 0.6, maxH = _design.Size.Height * 0.6;
        double factor = Math.Min(1, Math.Min(maxW / Math.Max(bounds.Width, 1), maxH / Math.Max(bounds.Height, 1)));
        return result.Elements
            .Select(element => ElementTransforms.Offset(
                ElementTransforms.Scale(element, factor, bounds.Origin),
                center.X - bounds.MinX - bounds.Width * factor / 2,
                center.Y - bounds.MinY - bounds.Height * factor / 2))
            .ToList();
    }

    /// Places a logo from the library. SVG logos stay linked to their file.
    public void PlaceLogo(LogoFile logo, PointD? at = null) => ImportFiles([logo.Path], at, linked: logo.Kind == LogoFileKind.Svg);

    // MARK: - Removing and duplicating

    public void DeleteSelection()
    {
        if (_selection.Count == 0) return;
        var ids = _selection;
        EndTextEditing(commit: true);
        Perform(ids.Count == 1 ? "Delete" : $"Delete {ids.Count} Items", design => design.Elements.RemoveAll(e => ids.Contains(e.Id)));
        Selection = NoIds;
    }

    /// Copies the selection (unlocked), offset by <paramref name="offset"/>, just above the top-most original.
    public void DuplicateSelection(double offset = 20)
    {
        var originals = SelectedElements;
        if (originals.Count == 0) return;
        var originalIds = originals.Select(e => e.Id).ToHashSet();
        var copies = originals.Select(element =>
        {
            var copy = element.Copy();
            copy.Id = Guid.NewGuid();
            copy.IsLocked = false;
            copy.Frame = element.Frame.OffsetBy(offset, offset);
            return copy;
        }).ToList();
        Perform("Duplicate", design =>
        {
            // Insert each copy right above the top-most original.
            int topIndex = design.Elements.FindLastIndex(e => originalIds.Contains(e.Id));
            if (topIndex < 0) topIndex = design.Elements.Count - 1;
            design.Elements.InsertRange(topIndex + 1, copies.Select(c => c.Copy()));
        });
        Selection = copies.Select(c => c.Id).ToHashSet();
    }

    // MARK: - Arranging

    public static string ArrangeActionName(ArrangeOrder order) => order switch
    {
        ArrangeOrder.Front => "Bring to Front",
        ArrangeOrder.Forward => "Bring Forward",
        ArrangeOrder.Backward => "Send Backward",
        _ => "Send to Back",
    };

    /// Changes the stacking order of the selection.
    public void Arrange(ArrangeOrder order)
    {
        var ids = _selection;
        if (ids.Count == 0) return;
        Perform(ArrangeActionName(order), design =>
        {
            var elements = design.Elements;
            switch (order)
            {
                case ArrangeOrder.Front:
                {
                    var moving = elements.Where(e => ids.Contains(e.Id)).ToList();
                    elements.RemoveAll(e => ids.Contains(e.Id));
                    elements.AddRange(moving);
                    break;
                }
                case ArrangeOrder.Back:
                {
                    var moving = elements.Where(e => ids.Contains(e.Id)).ToList();
                    elements.RemoveAll(e => ids.Contains(e.Id));
                    elements.InsertRange(0, moving);
                    break;
                }
                case ArrangeOrder.Forward:
                    for (int i = elements.Count - 2; i >= 0; i--)
                    {
                        if (ids.Contains(elements[i].Id) && !ids.Contains(elements[i + 1].Id)) (elements[i], elements[i + 1]) = (elements[i + 1], elements[i]);
                    }
                    break;
                case ArrangeOrder.Backward:
                    for (int i = 1; i < Math.Max(1, elements.Count); i++)
                    {
                        if (ids.Contains(elements[i].Id) && !ids.Contains(elements[i - 1].Id)) (elements[i], elements[i - 1]) = (elements[i - 1], elements[i]);
                    }
                    break;
            }
        });
    }

    /// Moves layers like a list reorder: the elements at <paramref name="sourceIndices"/> (bottom-first
    /// indices into <see cref="Design.Elements"/>) end up just before index <paramref name="destination"/>.
    public void MoveLayer(IEnumerable<int> sourceIndices, int destination) =>
        Perform("Reorder Layers", design => MoveItems(design.Elements, sourceIndices, destination));

    /// <see cref="MoveLayer"/> for a layers list that shows the top-most element first.
    public void MoveLayerInTopFirstList(IEnumerable<int> sourceRows, int destinationRow)
    {
        int count = _design.Elements.Count;
        MoveLayer(sourceRows.Select(r => count - 1 - r), count - destinationRow);
    }

    /// SwiftUI's move(fromOffsets:toOffset:) for lists.
    internal static void MoveItems<T>(List<T> list, IEnumerable<int> sourceIndices, int destination)
    {
        var sources = sourceIndices.Where(i => i >= 0 && i < list.Count).Distinct().Order().ToList();
        if (sources.Count == 0) return;
        var moving = sources.Select(i => list[i]).ToList();
        int target = Math.Clamp(destination, 0, list.Count) - sources.Count(i => i < destination);
        for (int k = sources.Count - 1; k >= 0; k--) list.RemoveAt(sources[k]);
        list.InsertRange(Math.Clamp(target, 0, list.Count), moving);
    }

    /// Aligns to the artboard (one element) or to the selection's bounds (several). Locked elements stay put.
    public void Align(AlignEdge edge)
    {
        var elements = SelectedElements.Where(e => !e.IsLocked).ToList();
        if (elements.Count == 0) return;
        var target = elements.Count == 1 ? _design.Bounds : SelectionBounds ?? _design.Bounds;
        Perform("Align", design =>
        {
            foreach (var element in elements)
            {
                if (design.FindElement(element.Id) is not { } moved) continue;
                var box = element.BoundingBox;
                double dx = 0, dy = 0;
                switch (edge)
                {
                    case AlignEdge.Left: dx = target.MinX - box.MinX; break;
                    case AlignEdge.CenterX: dx = target.MidX - box.MidX; break;
                    case AlignEdge.Right: dx = target.MaxX - box.MaxX; break;
                    case AlignEdge.Top: dy = target.MinY - box.MinY; break;
                    case AlignEdge.CenterY: dy = target.MidY - box.MidY; break;
                    case AlignEdge.Bottom: dy = target.MaxY - box.MaxY; break;
                }
                moved.Frame = moved.Frame.OffsetBy(dx, dy);
            }
        });
    }

    /// Spreads three or more unlocked elements with equal gaps.
    public void Distribute(bool horizontally)
    {
        var elements = SelectedElements.Where(e => !e.IsLocked).ToList();
        if (elements.Count < 3) return;
        var sorted = elements.OrderBy(e => horizontally ? e.BoundingBox.MinX : e.BoundingBox.MinY).ToList();
        var boxes = sorted.Select(e => e.BoundingBox).ToList();
        double start = horizontally ? boxes[0].MinX : boxes[0].MinY;
        double end = horizontally ? boxes[^1].MaxX : boxes[^1].MaxY;
        double total = boxes.Sum(b => horizontally ? b.Width : b.Height);
        double gap = (end - start - total) / (boxes.Count - 1);
        Perform(horizontally ? "Distribute Horizontally" : "Distribute Vertically", design =>
        {
            double cursor = start;
            for (int k = 0; k < sorted.Count; k++)
            {
                var box = boxes[k];
                if (design.FindElement(sorted[k].Id) is not { } element) continue;
                var frame = element.Frame;
                if (horizontally)
                {
                    frame.X += cursor - box.MinX;
                    cursor += box.Width + gap;
                }
                else
                {
                    frame.Y += cursor - box.MinY;
                    cursor += box.Height + gap;
                }
                element.Frame = frame;
            }
        });
    }

    /// Moves the unlocked selected elements; repeated nudges merge into one "Move" step.
    public void Nudge(double dx, double dy)
    {
        var ids = _selection.Where(id => _design.FindElement(id) is { IsLocked: false }).ToHashSet();
        if (ids.Count == 0) return;
        Perform("Move", design =>
        {
            foreach (var element in design.Elements)
            {
                if (ids.Contains(element.Id)) element.Frame = element.Frame.OffsetBy(dx, dy);
            }
        }, coalesce: "nudge");
    }

    public void Flip(bool horizontal) =>
        UpdateSelected(horizontal ? "Flip Horizontally" : "Flip Vertically", element =>
        {
            if (horizontal) element.FlipX = !element.FlipX; else element.FlipY = !element.FlipY;
        });

    /// Rotates every selected element by <paramref name="degrees"/> (Rotate 90° Left/Right).
    public void RotateSelection(double degrees) =>
        UpdateSelected("Rotate", element => element.Rotation = SelectionMath.NormalizedDegrees(element.Rotation + degrees));

    /// Locks the selection, or unlocks it when all of it is locked.
    public void ToggleLock()
    {
        bool lockIt = !SelectedElements.All(e => e.IsLocked);
        UpdateSelected(lockIt ? "Lock" : "Unlock", element => element.IsLocked = lockIt);
    }

    public void ToggleHidden(Guid id) => Update(id, "Show/Hide", element => element.IsHidden = !element.IsHidden);

    public void ToggleLocked(Guid id) => Update(id, "Lock/Unlock", element => element.IsLocked = !element.IsLocked);

    public void Rename(Guid id, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return;
        Update(id, "Rename", element => element.Name = trimmed);
    }

    // MARK: - Canvas

    /// Resizes the artboard; with <paramref name="scaleContent"/> the elements are scaled and centred to match.
    public void SetCanvasSize(SizeD size, MeasurementUnit? unit = null, bool scaleContent = false)
    {
        var old = _design.Size;
        if (!(size.Width >= 1 && size.Height >= 1)) return;
        Perform("Resize Canvas", design =>
        {
            if (scaleContent && old.Width > 0 && old.Height > 0)
            {
                double factor = Math.Min(size.Width / old.Width, size.Height / old.Height);
                double offsetX = (size.Width - old.Width * factor) / 2, offsetY = (size.Height - old.Height * factor) / 2;
                design.Elements = new ValueList<Element>(design.Elements.Select(e =>
                    ElementTransforms.Offset(ElementTransforms.Scale(e, factor), offsetX, offsetY)));
            }
            design.Size = size;
            if (unit is { } u) design.Unit = u;
        });
        // Let the canvas resize first (it updates on the next pass of the UI loop).
        PostToUi(() => CanvasCommands.ZoomToFit?.Invoke());
    }

    /// Applies a preset size; existing content is scaled to fit.
    public void ApplyPreset(CanvasPreset preset) => SetCanvasSize(preset.PixelSize, preset.Unit, scaleContent: _design.Elements.Count > 0);

    /// Changes the unit measurements are shown and exported in.
    public void SetUnit(MeasurementUnit unit) => Perform("Change Units", design => design.Unit = unit);

    /// Swaps the artboard's width and height.
    public void SwapOrientation() => SetCanvasSize(new SizeD(_design.Size.Height, _design.Size.Width));

    /// Sets the canvas width in pixels, optionally keeping the proportions.
    public void SetCanvasWidth(double pixels, bool keepProportions)
    {
        var size = _design.Size;
        if (keepProportions) size.Height *= pixels / size.Width;
        size.Width = pixels;
        SetCanvasSize(size);
    }

    /// Sets the canvas height in pixels, optionally keeping the proportions.
    public void SetCanvasHeight(double pixels, bool keepProportions)
    {
        var size = _design.Size;
        if (keepProportions) size.Width *= pixels / size.Height;
        size.Height = pixels;
        SetCanvasSize(size);
    }

    /// Sets the background colour (null = transparent).
    public void SetBackground(RGBAColor? color) => Perform("Background Colour", design => design.Background = color, coalesce: "background");

    public void AddToPalette(RGBAColor color)
    {
        if (_design.Palette.Any(c => c.SwatchKey == color.SwatchKey)) return;
        Perform("Add Colour", design => design.Palette.Add(color.WithAlpha(1)));
    }

    public void RemoveFromPalette(RGBAColor color) =>
        Perform("Remove Colour", design => design.Palette.RemoveAll(c => c.SwatchKey == color.SwatchKey));

    /// Every colour in use in the design (for quick re-use in pickers), opaque, in first-use order.
    public IReadOnlyList<RGBAColor> ColorsInUse
    {
        get
        {
            var seen = new HashSet<uint>();
            var result = new List<RGBAColor>();
            void Add(RGBAColor? color)
            {
                if (color is not { } c || !(c.Alpha > 0) || !seen.Add(c.WithAlpha(1).SwatchKey)) return;
                result.Add(c.WithAlpha(1));
            }
            Add(_design.Background);
            foreach (var element in _design.Elements)
            {
                switch (element.Content)
                {
                    case TextContent t: Add(t.Color); Add(t.Outline?.Color); break;
                    case ShapeContent s: Add(s.Fill); Add(s.Stroke?.Color); break;
                    case VectorContent v: foreach (var c in v.Colors) Add(c); break;
                    case FrameContent f: Add(f.Fill); Add(f.Border?.Color); Add(f.Mat?.Color); Add(f.Mat?.Liner); break;
                }
            }
            return result;
        }
    }

    // MARK: - Linked logos

    /// The file a linked vector came from, if it can be found.
    public string? LinkedSourcePath(VectorContent vector) =>
        vector.Source is { } source ? Services.LogoFolders.ResolveLinkedSource(source, Preferences.LogoFolder) : null;

    /// Whether a linked logo's file has changed since it was placed.
    public bool IsSourceOutdated(VectorContent vector)
    {
        if (vector.Source is not { Modified: { } stored } || LinkedSourcePath(vector) is not { } path) return false;
        DateTimeOffset modified;
        try
        {
            modified = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return modified > stored.AddSeconds(1);
    }

    /// Reloads a linked SVG from disk, keeping its position and fitting it into the current box.
    public void RefreshFromSource(Guid id)
    {
        if (_design.FindElement(id) is not { Content: VectorContent vector } || vector.Source is null) return;
        if (LinkedSourcePath(vector) is not { } path)
        {
            PresentAlert(new EditorAlert($"“{vector.Source.FileName}” couldn't be found",
                                         "Check that the file is still in your logo folder."));
            return;
        }
        try
        {
            var result = Services.Importer.ElementsFromFile(path, linked: true);
            if (result.Elements.FirstOrDefault()?.Content is not VectorContent fresh) return;
            Update(id, "Update from File", element =>
            {
                double aspect = fresh.ViewBox.Width / Math.Max(fresh.ViewBox.Height, 0.001);
                var center = element.Center;
                var size = element.Frame.Size;
                if (size.Width / Math.Max(size.Height, 0.001) > aspect) size.Width = size.Height * aspect;
                else size.Height = size.Width / aspect;
                element.Frame = new RectD(center.X - size.Width / 2, center.Y - size.Height / 2, size.Width, size.Height);
                element.Content = fresh.Copy();
            });
            ShowToast($"Updated from {Path.GetFileName(path)}");
        }
        catch (Exception error)
        {
            PresentError(error);
        }
    }

    // MARK: - Background removal

    /// One-click background removal: subjects found on-device, falling back to the edge colour.
    /// The element shows as busy until it finishes.
    public async Task RemoveBackgroundQuicklyAsync(Guid id)
    {
        if (_design.FindElement(id) is not { Content: ImageContent image } ||
            !_design.Assets.TryGetValue(image.AssetId, out var data))
        {
            return;
        }
        var remover = Services.BackgroundRemover;
        SkiaSharp.SKImage? decoded;
        try
        {
            decoded = remover.Decode(data);
        }
        catch (Exception error)
        {
            PresentError(error);
            return;
        }
        if (decoded is null) return;
        using var picture = decoded;
        BusyElementIds = new HashSet<Guid>(_busyElementIds) { id };
        try
        {
            ICutoutMask mask;
            try
            {
                mask = await remover.SubjectMaskAsync(picture);
            }
            catch (Exception)
            {
                var key = remover.DominantEdgeColor(picture);
                mask = await remover.ColorKeyMaskAsync(picture, key, tolerance: 0.12, contiguous: true);
                if (mask.Coverage > 0.98)
                {
                    ShowToast("Couldn't find a background to remove — try Refine");
                    return;
                }
            }
            ApplyMask(mask, id, "Remove Background");
            ShowToast("Background removed on this PC");
        }
        catch (Exception error)
        {
            PresentError(error);
        }
        finally
        {
            BusyElementIds = _busyElementIds.Where(b => b != id).ToHashSet();
        }
    }

    /// Sets an image's cut-out mask (null or fully opaque = show the whole image) as one undo step.
    /// The original pixels are kept, so the cut-out can always be undone or restored.
    public void ApplyMask(ICutoutMask? mask, Guid id, string actionName)
    {
        var newAssets = new Dictionary<Guid, byte[]>();
        Guid? maskId = null;
        if (mask is { IsFullyOpaque: false } && mask.PngData() is { } png)
        {
            var newId = Guid.NewGuid();
            newAssets[newId] = png;
            maskId = newId;
        }
        Perform(actionName, design =>
        {
            foreach (var (assetId, bytes) in newAssets) design.Assets.TryAdd(assetId, bytes);
            if (design.FindElement(id)?.Content is ImageContent content) content.MaskAssetId = maskId;
        });
    }

    public void RestoreOriginalImage(Guid id) => ApplyMask(null, id, "Restore Original");

    /// Replaces an image's pixels, keeping its box (aspect-fit to the new image).
    public void ReplaceImage(Guid id, string path)
    {
        try
        {
            var prepared = Services.Importer.PrepareImage(File.ReadAllBytes(path));
            var assetId = Guid.NewGuid();
            Perform("Replace Image", design =>
            {
                design.Assets[assetId] = prepared.Data;
                if (design.FindElement(id) is not { } element) return;
                double aspect = prepared.PixelSize.Width / Math.Max(prepared.PixelSize.Height, 1);
                var center = element.Center;
                var size = element.Frame.Size;
                size.Height = size.Width / aspect;
                element.Frame = new RectD(center.X - size.Width / 2, center.Y - size.Height / 2, size.Width, size.Height);
                element.Content = new ImageContent(assetId, prepared.PixelSize);
            });
        }
        catch (Exception error)
        {
            PresentAlert(HeifSupport.ImportFailure(error.Message, path, error));
        }
    }

    // MARK: - Logo library

    /// File name offered when saving the selection to the logo library ("new-logo.svg").
    public string SuggestedLogoFileName =>
        (SingleSelection?.Name ?? "new-logo").ToLowerInvariant().Replace(' ', '-') + ".svg";

    /// The selection as SVG for the logo library: text as outlines, no background, cropped to the selection.
    public byte[]? SelectionAsLogoSvg()
    {
        if (SelectionBounds is not { } bounds) return null;
        return SvgExporter.ExportData(_design, new SvgExportOptions
        {
            TextAsOutlines = true,
            IncludeBackground = false,
            Region = bounds,
            OnlyElements = new HashSet<Guid>(_selection),
        });
    }

    /// Saves the selection as an SVG file (normally into the logo folder). Returns false (after
    /// telling the user why) if it couldn't be written.
    public bool SaveSelectionToLogoLibrary(string path)
    {
        try
        {
            if (SelectionAsLogoSvg() is not { } data) return false;
            AtomicFile.Write(path, data);
            ShowToast($"Saved {Path.GetFileName(path)} to your logo library");
            return true;
        }
        catch (Exception error)
        {
            PresentError(error);
            return false;
        }
    }
}
