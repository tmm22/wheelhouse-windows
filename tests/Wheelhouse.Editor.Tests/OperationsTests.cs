using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class AddingTests
{
    [Fact]
    public void ShapesAreSizedToTheArtboardAndSelected()
    {
        using var env = new TestEnvironment();
        var model = env.Model(new Design(new SizeD(1000, 600)));

        model.AddShape(ShapeKind.Rectangle);
        var rect = model.Design.Elements[^1];
        Assert.Equal(new RectD(410, 210, 180, 180), rect.Frame); // 30% of the short side, centred
        Assert.Equal(0, ((ShapeContent)rect.Content).CornerRadius);
        Assert.Equal([rect.Id], model.Selection);
        Assert.Equal("Undo Add Rectangle", model.UndoManager.UndoMenuItemTitle);

        model.AddShape(ShapeKind.Line, new PointD(100, 100));
        var line = model.Design.Elements[^1];
        var lineShape = (ShapeContent)line.Content;
        Assert.Null(lineShape.Fill);
        Assert.Equal(5, lineShape.Stroke!.Width); // 180 / 40 rounded
        Assert.Equal(StrokeCap.Round, lineShape.Stroke.Cap);
        Assert.Equal(180 * 1.4, line.Frame.Width, 6);
        Assert.Equal(30, line.Frame.Height); // max(5 × 6, 24)
        Assert.Equal(new PointD(100, 100), line.Center);

        model.AddShape(ShapeKind.Star);
        Assert.Equal(5, ((ShapeContent)model.Design.Elements[^1].Content).Sides);

        model.AddShape(ShapeKind.SpeechBubble);
        var bubble = model.Design.Elements[^1];
        Assert.Equal(180 * 1.3, bubble.Frame.Width, 6);
        Assert.Equal(180 * 0.12, ((ShapeContent)bubble.Content).CornerRadius, 6);
        Assert.Equal("Undo Add Speech Bubble", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void NewElementsGoToTheVisibleCentreKeptInsideTheArtboard()
    {
        using var env = new TestEnvironment();
        var model = env.Model(new Design(new SizeD(500, 500)));
        Assert.Equal(new PointD(250, 250), model.InsertionCenter);
        model.VisibleCenterProvider = () => new PointD(900, -40);
        Assert.Equal(new PointD(500, 0), model.InsertionCenter);
    }

    [Fact]
    public void TextPresetsScaleToTheArtboardAndStartEditing()
    {
        using var env = new TestEnvironment();
        var model = env.Model(new Design(new SizeD(540, 800))); // factor 0.5

        model.AddText(TextPreset.All[0]);
        var element = model.Design.Elements[^1];
        var text = (TextContent)element.Content;
        Assert.Equal(36, text.FontSize);
        // "Heading": 7 × 18 = 126 natural width, + 18 padding = 144.
        Assert.Equal(144, element.Frame.Width, 6);
        Assert.Equal(36 * 1.05, element.Frame.Height, 6);
        Assert.Equal(new PointD(270, 400), element.Center);
        Assert.Equal(element.Id, model.EditingTextId);
        Assert.Equal("Segoe UI", env.Preferences.RecentFonts[0]);

        model.EndTextEditing(commit: true);
        Assert.Equal("Undo Add Text", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void MissingPresetFontsFallBackToSegoeUI()
    {
        using var env = new TestEnvironment();
        env.Text.InstalledFamilies.Remove("Bahnschrift");
        var model = env.Model();
        model.AddText(TextPreset.BrandCombos[0], edit: false);
        var text = (TextContent)model.Design.Elements[^1].Content;
        Assert.Equal(TextPreset.FallbackFamily, text.FontFamily);
        Assert.Equal(TextPreset.FallbackPostScriptName, text.PostScriptName);
        Assert.Null(model.EditingTextId);
    }

    [Fact]
    public void ImportedFilesAreScaledIntoSixtyPercentAndCentred()
    {
        using var env = new TestEnvironment();
        env.Importer.Files["/logos/wide.svg"] = () => FakeImporter.Vector(2000, 500);
        env.Importer.Files["/logos/small.svg"] = () => FakeImporter.Vector(100, 50);
        var model = env.Model(new Design(new SizeD(1000, 1000)));

        model.ImportFiles(["/logos/wide.svg"], new PointD(500, 500));
        var wide = model.Design.Elements[^1];
        Assert.Equal(new RectD(200, 425, 600, 150), wide.Frame);
        Assert.Equal("Undo Import wide.svg", model.UndoManager.UndoMenuItemTitle);

        model.ImportFiles(["/logos/small.svg", "/logos/small.svg"], new PointD(100, 100));
        Assert.Equal(new PointD(100, 100), model.Design.Elements[^2].Center); // not enlarged
        Assert.Equal(new PointD(124, 124), model.Design.Elements[^1].Center);
        Assert.Equal(2, model.Selection.Count);
        Assert.Equal("Undo Import Files", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void FilesThatFailAreReportedTogetherAndTheRestAdded()
    {
        using var env = new TestEnvironment();
        env.Importer.Files["/logos/good.svg"] = () => FakeImporter.Vector();
        var model = env.Model();
        EditorAlert? alert = null;
        model.AlertRequested += (_, e) => alert = e.Alert;

        model.ImportFiles(["/logos/good.svg", "/logos/missing.png"]);
        Assert.Single(model.Design.Elements);
        Assert.Equal("Some files couldn't be imported", alert!.Message);
        Assert.Contains("missing.png", alert.Details);
    }

    [Fact]
    public void LogosFromTheLibraryAreLinkedWhenTheyAreSvg()
    {
        using var env = new TestEnvironment();
        env.Importer.Files["/logos/mark.svg"] = () => FakeImporter.Vector();
        env.Importer.Files["/logos/photo.png"] = () => FakeImporter.Vector();
        var model = env.Model();
        model.PlaceLogo(new LogoFile("/logos/mark.svg", LogoFileKind.Svg, null));
        model.PlaceLogo(new LogoFile("/logos/photo.png", LogoFileKind.Raster, null));
        Assert.Equal([("/logos/mark.svg", true), ("/logos/photo.png", false)], env.Importer.FileRequests);
    }

    [Fact]
    public void PastedDataBecomesAnImageAndErrorsAreShown()
    {
        using var env = new TestEnvironment();
        var model = env.Model();
        EditorAlert? alert = null;
        model.AlertRequested += (_, e) => alert = e.Alert;

        model.ImportData([1, 2, 3], "Pasted Image", new PointD(300, 300));
        var image = model.Design.Elements[^1];
        Assert.IsType<ImageContent>(image.Content);
        Assert.Equal(new PointD(300, 300), image.Center);
        Assert.Equal("Pasted Image", image.Name);
        Assert.Single(model.Design.Assets);

        model.ImportData([], "Broken");
        Assert.NotNull(alert);
        Assert.Single(model.Design.Elements);
    }
}

public class ArrangingTests
{
    static (TestEnvironment Env, EditorModel Model, Element[] Items) Stack(int count = 4)
    {
        var env = new TestEnvironment();
        var items = Enumerable.Range(0, count).Select(i => Make.Rect(i * 10, 0, 10, 10, $"E{i}")).ToArray();
        return (env, env.Model(Make.Design(items)), items);
    }

    static string Order(EditorModel model) => string.Join(",", model.Design.Elements.Select(e => e.Name));

    [Fact]
    public void DeleteNamesTheStepAfterTheCount()
    {
        var (env, model, items) = Stack();
        using var _ = env;
        model.Select(items[0].Id);
        model.DeleteSelection();
        Assert.Equal("Undo Delete", model.UndoManager.UndoMenuItemTitle);
        model.Selection = new HashSet<Guid> { items[1].Id, items[2].Id };
        model.DeleteSelection();
        Assert.Equal("Undo Delete 2 Items", model.UndoManager.UndoMenuItemTitle);
        Assert.Equal("E3", Order(model));
        Assert.Empty(model.Selection);
    }

    [Fact]
    public void DuplicatesAreUnlockedOffsetAndPlacedAboveTheTopMostOriginal()
    {
        var (env, model, items) = Stack();
        using var _ = env;
        model.Update(items[0].Id, "Lock", e => e.IsLocked = true);
        model.Selection = new HashSet<Guid> { items[0].Id, items[2].Id };

        model.DuplicateSelection();
        Assert.Equal("E0,E1,E2,E0,E2,E3", Order(model));
        var copy = model.Design.Elements[3];
        Assert.NotEqual(items[0].Id, copy.Id);
        Assert.False(copy.IsLocked);
        Assert.Equal(new RectD(20, 20, 10, 10), copy.Frame);
        Assert.Equal(new HashSet<Guid> { model.Design.Elements[3].Id, model.Design.Elements[4].Id }, model.Selection);
        Assert.Equal("Undo Duplicate", model.UndoManager.UndoMenuItemTitle);
    }

    [Theory]
    [InlineData(ArrangeOrder.Front, "E0,E3,E1,E2", "Bring to Front")]
    [InlineData(ArrangeOrder.Back, "E1,E2,E0,E3", "Send to Back")]
    [InlineData(ArrangeOrder.Forward, "E0,E3,E1,E2", "Bring Forward")]
    [InlineData(ArrangeOrder.Backward, "E1,E2,E0,E3", "Send Backward")]
    public void ArrangeMovesTheSelectionInTheStack(ArrangeOrder order, string expected, string name)
    {
        var (env, model, items) = Stack();
        using var _ = env;
        model.Selection = new HashSet<Guid> { items[1].Id, items[2].Id };
        model.Arrange(order);
        Assert.Equal(expected, Order(model));
        Assert.Equal($"Undo {name}", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void ArrangingAtTheEdgeChangesNothing()
    {
        var (env, model, items) = Stack();
        using var _ = env;
        model.Select(items[3].Id);
        model.Arrange(ArrangeOrder.Forward);
        model.Arrange(ArrangeOrder.Front);
        Assert.False(model.UndoManager.CanUndo);
    }

    [Fact]
    public void LayersMoveLikeAListReorder()
    {
        var (env, model, _) = Stack();
        using var __ = env;
        model.MoveLayer([0], 3);
        Assert.Equal("E1,E2,E0,E3", Order(model));
        Assert.Equal("Undo Reorder Layers", model.UndoManager.UndoMenuItemTitle);

        // Top-first list (as the Layers panel shows it): E3,E0,E2,E1. Drag row 0 (E3) to the bottom.
        model.MoveLayerInTopFirstList([0], 4);
        Assert.Equal("E3,E1,E2,E0", Order(model));
    }

    [Fact]
    public void OneElementAlignsToTheArtboardSeveralToTheirBounds()
    {
        using var env = new TestEnvironment();
        var a = Make.Rect(100, 100, 50, 50);
        var b = Make.Rect(300, 200, 100, 20);
        var locked = Make.Rect(500, 500, 10, 10);
        locked.IsLocked = true;
        var model = env.Model(Make.Design(a, b, locked));

        model.Select(a.Id);
        model.Align(AlignEdge.Right);
        Assert.Equal(1030, model.Design.Elements[0].Frame.X);
        model.Undo();

        model.Selection = new HashSet<Guid> { a.Id, b.Id, locked.Id };
        model.Align(AlignEdge.Bottom); // the locked element stays put (but its box counts, as on the Mac)
        Assert.Equal(510, model.Design.Elements[0].Frame.MaxY);
        Assert.Equal(510, model.Design.Elements[1].Frame.MaxY);
        Assert.Equal(new RectD(500, 500, 10, 10), model.Design.Elements[2].Frame);

        model.Selection = new HashSet<Guid> { a.Id, b.Id };
        model.Align(AlignEdge.CenterX);
        Assert.Equal(model.Design.Elements[0].Frame.MidX, model.Design.Elements[1].Frame.MidX, 6);
        Assert.Equal("Undo Align", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void DistributeLeavesEqualGaps()
    {
        using var env = new TestEnvironment();
        var a = Make.Rect(0, 0, 10, 10);
        var b = Make.Rect(15, 0, 30, 10);
        var c = Make.Rect(90, 0, 10, 10);
        var model = env.Model(Make.Design(c, a, b));
        model.Selection = new HashSet<Guid> { a.Id, b.Id };
        model.Distribute(horizontally: true);
        Assert.False(model.UndoManager.CanUndo); // needs three

        model.Selection = new HashSet<Guid> { a.Id, b.Id, c.Id };
        model.Distribute(horizontally: true);
        // Total span 100, widths 50 → gaps of 25.
        Assert.Equal(35, model.Design.FindElement(b.Id)!.Frame.X, 6);
        Assert.Equal("Undo Distribute Horizontally", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void NudgingMovesUnlockedElementsAndMergesIntoOneStep()
    {
        using var env = new TestEnvironment();
        var a = Make.Rect(0, 0, 10, 10);
        var locked = Make.Rect(50, 0, 10, 10);
        locked.IsLocked = true;
        var model = env.Model(Make.Design(a, locked));
        model.Selection = new HashSet<Guid> { a.Id, locked.Id };

        model.Nudge(1, 0);
        model.Nudge(1, 0);
        model.Nudge(0, -10);
        Assert.Equal(new PointD(2, -10), model.Design.Elements[0].Frame.Origin);
        Assert.Equal(50, model.Design.Elements[1].Frame.X);
        model.Undo();
        Assert.Equal(PointD.Zero, model.Design.Elements[0].Frame.Origin);
        Assert.False(model.UndoManager.CanUndo);
    }

    [Fact]
    public void FlipRotateLockHideAndRename()
    {
        using var env = new TestEnvironment();
        var a = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(a));
        model.Select(a.Id);

        model.Flip(horizontal: true);
        Assert.True(model.Design.Elements[0].FlipX);
        Assert.Equal("Undo Flip Horizontally", model.UndoManager.UndoMenuItemTitle);
        model.Flip(horizontal: false);
        Assert.True(model.Design.Elements[0].FlipY);

        model.RotateSelection(-90);
        model.RotateSelection(-90);
        model.RotateSelection(-90);
        Assert.Equal(90, model.Design.Elements[0].Rotation, 9);

        model.ToggleLock();
        Assert.True(model.Design.Elements[0].IsLocked);
        Assert.True(model.IsSelectionLocked);
        Assert.Equal("Undo Lock", model.UndoManager.UndoMenuItemTitle);
        model.ToggleLock();
        Assert.Equal("Undo Unlock", model.UndoManager.UndoMenuItemTitle);

        model.ToggleHidden(a.Id);
        Assert.True(model.Design.Elements[0].IsHidden);
        Assert.Equal("Undo Show/Hide", model.UndoManager.UndoMenuItemTitle);
        model.ToggleLocked(a.Id);
        Assert.Equal("Undo Lock/Unlock", model.UndoManager.UndoMenuItemTitle);

        model.Rename(a.Id, "  Badge  ");
        Assert.Equal("Badge", model.Design.Elements[0].Name);
        model.Rename(a.Id, "   ");
        Assert.Equal("Badge", model.Design.Elements[0].Name);
    }

    [Fact]
    public void SelectAllSkipsHiddenAndTabWalksTheVisibleElements()
    {
        using var env = new TestEnvironment();
        var a = Make.Rect(0, 0, 10, 10);
        var hidden = Make.Rect(0, 0, 10, 10);
        hidden.IsHidden = true;
        var c = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(a, hidden, c));

        model.SelectAll();
        Assert.Equal(new HashSet<Guid> { a.Id, c.Id }, model.Selection);
        model.DeselectAll();

        Assert.Equal(a.Id, model.SelectNext(backwards: false)!.Id);
        Assert.Equal(c.Id, model.SelectNext(backwards: false)!.Id);
        Assert.Equal(a.Id, model.SelectNext(backwards: false)!.Id);
        Assert.Equal(c.Id, model.SelectNext(backwards: true)!.Id);

        model.Select(a.Id, extending: true);
        Assert.Equal(2, model.Selection.Count);
        model.Select(a.Id, extending: true);
        Assert.Equal([c.Id], model.Selection);
        Assert.Equal(new RectD(0, 0, 10, 10), model.SelectionBounds);
    }
}

public class CanvasTests
{
    [Fact]
    public void ResizingTheCanvasCanScaleTheContentToFit()
    {
        using var env = new TestEnvironment();
        var a = Make.Rect(0, 0, 1080, 540);
        var model = env.Model(Make.Design(a));
        int fits = 0;
        model.CanvasCommands.ZoomToFit = () => fits++;

        model.SetCanvasSize(new SizeD(540, 1080), MeasurementUnit.Mm, scaleContent: true);
        Assert.Equal(new SizeD(540, 1080), model.Design.Size);
        Assert.Equal(MeasurementUnit.Mm, model.Design.Unit);
        Assert.Equal(new RectD(0, 270, 540, 270), model.Design.Elements[0].Frame);
        Assert.Equal(1, fits);
        Assert.Equal("Undo Resize Canvas", model.UndoManager.UndoMenuItemTitle);

        model.SetCanvasSize(new SizeD(0.5, 100));
        Assert.Equal(new SizeD(540, 1080), model.Design.Size);
    }

    [Fact]
    public void PresetsSetPhysicalSizesAndUnits()
    {
        using var env = new TestEnvironment();
        var model = env.Model(new Design(new SizeD(1080, 1080)));
        model.ApplyPreset(CanvasPreset.All.First(p => p.Id == "a4"));
        Assert.Equal(210 * 96 / 25.4, model.Design.Size.Width, 6);
        Assert.Equal(MeasurementUnit.Mm, model.Design.Unit);
        Assert.Equal("210 × 297 mm", CanvasPreset.All.First(p => p.Id == "a4").SizeLabel);
        Assert.Equal("8.5 × 11 in", CanvasPreset.All.First(p => p.Id == "letter").SizeLabel);

        model.SwapOrientation();
        Assert.Equal(297 * 96 / 25.4, model.Design.Size.Width, 6);

        model.SetCanvasWidth(500, keepProportions: true);
        Assert.Equal(500 * 210.0 / 297, model.Design.Size.Height, 6);

        model.SetUnit(MeasurementUnit.Inch);
        Assert.Equal(MeasurementUnit.Inch, model.Unit);
        Assert.Equal("Undo Change Units", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void BackgroundChangesCoalesceAndPaletteIgnoresDuplicates()
    {
        using var env = new TestEnvironment();
        var model = env.Model();
        model.SetBackground(RGBAColor.Black);
        model.SetBackground(RGBAColor.BrandBlue);
        model.SetBackground(null);
        Assert.Null(model.Design.Background);
        Assert.Equal("Undo Background Colour", model.UndoManager.UndoMenuItemTitle);
        model.Undo();
        Assert.Equal(RGBAColor.White, model.Design.Background);

        model.AddToPalette(RGBAColor.BrandOrange);
        model.AddToPalette(RGBAColor.BrandOrange);
        Assert.Equal([RGBAColor.BrandOrange], model.Design.Palette);
        model.RemoveFromPalette(RGBAColor.BrandOrange);
        Assert.Empty(model.Design.Palette);
    }

    [Fact]
    public void ColorsInUseListsEachOpaqueColourOnce()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(0, 0, 10, 10);
        ((ShapeContent)shape.Content).Stroke = new Stroke(RGBAColor.BrandOrange.WithAlpha(0.5));
        var text = Make.Text("Hi");
        ((TextContent)text.Content).Color = RGBAColor.BrandBlue;
        var clear = Make.Rect(0, 0, 10, 10);
        ((ShapeContent)clear.Content).Fill = RGBAColor.Clear;
        var model = env.Model(Make.Design(shape, text, clear));
        Assert.Equal([RGBAColor.White, RGBAColor.BrandBlue, RGBAColor.BrandOrange], model.ColorsInUse);
    }
}

public class LinkedLogoTests
{
    [Fact]
    public void UpdatingFromTheFileKeepsTheCentreAndFitsTheNewShape()
    {
        using var env = new TestEnvironment();
        Directory.CreateDirectory(env.LogoFolder);
        var path = Path.Combine(env.LogoFolder, "mark.svg");
        File.WriteAllText(path, "<svg/>");
        env.Importer.Files[path] = () => FakeImporter.Vector(200, 100, path, RGBAColor.BrandOrange);
        var old = FakeImporter.Vector(100, 100, path).Elements[0];
        old.Frame = new RectD(100, 100, 300, 300);
        var model = env.Model(Make.Design(old));

        model.RefreshFromSource(old.Id);
        var element = model.Design.Elements[0];
        Assert.Equal(new RectD(100, 175, 300, 150), element.Frame);
        Assert.Equal(RGBAColor.BrandOrange, ((VectorContent)element.Content).Paths[0].Fill);
        Assert.Equal("Updated from mark.svg", model.Toast);
        Assert.Equal("Undo Update from File", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void MacPathsAreFoundByNameInTheLogoFolder()
    {
        using var env = new TestEnvironment();
        Directory.CreateDirectory(env.LogoFolder);
        var path = Path.Combine(env.LogoFolder, "mark.svg");
        File.WriteAllText(path, "<svg/>");
        var vector = (VectorContent)FakeImporter.Vector(sourcePath: "/Users/paul/Desktop/Production Designs/Logo/mark.svg").Elements[0].Content;
        vector.Source!.Modified = DateTimeOffset.UtcNow.AddDays(-2);
        var model = env.Model();

        Assert.Equal(path, model.LinkedSourcePath(vector));
        Assert.True(model.IsSourceOutdated(vector));
        vector.Source.Modified = DateTimeOffset.UtcNow.AddDays(1);
        Assert.False(model.IsSourceOutdated(vector));
    }

    [Fact]
    public void AMissingSourceFileIsReported()
    {
        using var env = new TestEnvironment();
        var element = FakeImporter.Vector(sourcePath: Path.Combine(env.Root, "gone.svg")).Elements[0];
        var model = env.Model(Make.Design(element));
        EditorAlert? alert = null;
        model.AlertRequested += (_, e) => alert = e.Alert;
        model.RefreshFromSource(element.Id);
        Assert.Contains("gone.svg", alert!.Message);
        Assert.False(model.UndoManager.CanUndo);
    }
}

public class BackgroundRemovalTests
{
    static (TestEnvironment, EditorModel, Element) ImageDesign()
    {
        var env = new TestEnvironment();
        var assetId = Guid.NewGuid();
        var image = Make.Image(assetId);
        var design = Make.Design(image);
        design.Assets[assetId] = [9, 9, 9];
        return (env, env.Model(design), image);
    }

    [Fact]
    public async Task SubjectsAreCutOutNonDestructively()
    {
        var (env, model, image) = ImageDesign();
        using var _ = env;
        env.Remover.Gate = new TaskCompletionSource();

        var task = model.RemoveBackgroundQuicklyAsync(image.Id);
        Assert.Contains(image.Id, model.BusyElementIds);
        env.Remover.Gate.SetResult();
        await task;

        Assert.Empty(model.BusyElementIds);
        var content = (ImageContent)model.Design.Elements[0].Content;
        Assert.NotNull(content.MaskAssetId);
        Assert.Equal([1, 2, 3], model.Design.Assets[content.MaskAssetId!.Value]);
        Assert.Equal(image.Id, model.Design.Elements[0].Id);
        Assert.Equal("Background removed on this PC", model.Toast);
        Assert.Equal("Undo Remove Background", model.UndoManager.UndoMenuItemTitle);

        model.RestoreOriginalImage(image.Id);
        Assert.Null(((ImageContent)model.Design.Elements[0].Content).MaskAssetId);
        Assert.Equal("Undo Restore Original", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public async Task WithoutASubjectTheEdgeColourIsKeyedOut()
    {
        var (env, model, image) = ImageDesign();
        using var _ = env;
        env.Remover.SubjectMask = null;
        await model.RemoveBackgroundQuicklyAsync(image.Id);
        Assert.NotNull(((ImageContent)model.Design.Elements[0].Content).MaskAssetId);
    }

    [Fact]
    public async Task NothingToRemoveSuggestsRefining()
    {
        var (env, model, image) = ImageDesign();
        using var _ = env;
        env.Remover.SubjectMask = null;
        env.Remover.ColorKeyMask = new FakeMask(0.99);
        await model.RemoveBackgroundQuicklyAsync(image.Id);
        Assert.Null(((ImageContent)model.Design.Elements[0].Content).MaskAssetId);
        Assert.Equal("Couldn't find a background to remove — try Refine", model.Toast);
        Assert.False(model.UndoManager.CanUndo);
    }

    [Fact]
    public void FullyOpaqueMasksAreNotStored()
    {
        var (env, model, image) = ImageDesign();
        using var _ = env;
        model.ApplyMask(new FakeMask(1, fullyOpaque: true), image.Id, "Cut Out Background");
        Assert.Null(((ImageContent)model.Design.Elements[0].Content).MaskAssetId);
        Assert.False(model.UndoManager.CanUndo);
    }

    [Fact]
    public void ReplacingAnImageKeepsItsWidthAndCentre()
    {
        var (env, model, image) = ImageDesign();
        using var _ = env;
        var file = env.PathFor("new.png");
        File.WriteAllBytes(file, [4, 5, 6]);
        env.Importer.ImageSize = new SizeD(100, 100);
        model.ReplaceImage(image.Id, file);
        var element = model.Design.Elements[0];
        Assert.Equal(new RectD(0, -50, 200, 200), element.Frame);
        Assert.Equal(new SizeD(100, 100), ((ImageContent)element.Content).PixelSize);
        Assert.Equal("Undo Replace Image", model.UndoManager.UndoMenuItemTitle);
    }
}
