using System.ComponentModel;
using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class PanelInspectorLayoutTests
{
    static Element Vector() => FakeImporter.Vector().Elements[0];

    [Fact]
    public void SectionsFollowTheSelectionLikeTheMac()
    {
        var text = Make.Text("Hi");
        var shape = Make.Rect(0, 0, 10, 10);
        var image = Make.Image(Guid.NewGuid());
        var vector = Vector();
        Assert.Equal(InspectorSections.Canvas, InspectorLayout.For([]));
        var single = InspectorSections.Header | InspectorSections.Arrange | InspectorSections.Effects;
        Assert.Equal(single | InspectorSections.Text, InspectorLayout.For([text]));
        Assert.Equal(single | InspectorSections.Shape, InspectorLayout.For([shape]));
        Assert.Equal(single | InspectorSections.Image, InspectorLayout.For([image]));
        Assert.Equal(single | InspectorSections.Vector, InspectorLayout.For([vector]));
        var multi = InspectorSections.MultiHeader | InspectorSections.Arrange | InspectorSections.MultiOpacity;
        Assert.Equal(multi, InspectorLayout.For([shape, image]));
        Assert.Equal(multi | InspectorSections.MultiText, InspectorLayout.For([shape, text]));
    }

    [Fact]
    public void TheInspectorSwitchesSectionsAsTheSelectionChanges()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hi");
        var shape = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(text, shape));
        using var inspector = new InspectorViewModel(model, fonts: new FakeFontCatalog());
        var changed = new List<string?>();
        inspector.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(inspector.ShowCanvas);
        Assert.False(inspector.ShowArrange);
        inspector.Palette.PinCommand.Execute(RGBAColor.BrandOrange);
        Assert.True(inspector.Palette.HasDesignPalette);

        model.Select(text.Id);
        Assert.True(inspector.ShowText && inspector.ShowHeader && inspector.ShowArrange && inspector.ShowEffects);
        Assert.False(inspector.ShowCanvas || inspector.ShowShape || inspector.ShowMultiHeader);
        Assert.Contains(nameof(InspectorViewModel.ShowText), changed);
        Assert.Equal("Hi", inspector.Header.Name);
        Assert.Equal(text.Id, inspector.Text.Element?.Id);
        Assert.Null(inspector.Shape.Element);

        model.Select(shape.Id, extending: true);
        Assert.True(inspector.ShowMultiHeader && inspector.ShowMultiText && inspector.ShowMultiOpacity && inspector.ShowArrange);
        Assert.Equal("2 items selected", inspector.SelectionTitle);
        Assert.Equal("Text (1)", inspector.MultiText.Title);
        Assert.Null(inspector.Text.Element);

        inspector.Detach();
        model.DeselectAll();
        Assert.False(inspector.ShowCanvas);
        inspector.Attach();
        Assert.True(inspector.ShowCanvas);
    }

    [Fact]
    public void SectionsRefreshAfterEveryDesignChange()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(shape));
        using var inspector = new InspectorViewModel(model, fonts: new FakeFontCatalog());
        model.Select(shape.Id);
        var refreshed = 0;
        inspector.Arrange.PropertyChanged += (_, e) => { if (e.PropertyName == "") refreshed++; };
        model.SetX(shape.Id, 50);
        Assert.Equal(1, refreshed);
        Assert.Equal(50, inspector.Arrange.X);
        model.Undo();
        Assert.Equal(0, inspector.Arrange.X);
    }
}

public class PanelCanvasAndArrangeTests
{
    [Fact]
    public void CanvasFieldsWorkInTheDesignsUnit()
    {
        using var env = new TestEnvironment();
        var model = env.Model(new Design(new SizeD(1080, 540)));
        var canvas = new CanvasInspectorViewModel(model);
        Assert.Equal(1080, canvas.Width);
        canvas.SelectedUnit = MeasurementUnit.Mm;
        Assert.Equal(MeasurementUnit.Mm, model.Design.Unit);
        Assert.Equal("mm", canvas.UnitSymbol);
        Assert.Equal(1, canvas.SizeDisplay.Decimals);
        Assert.Equal("mm", canvas.SizeDisplay.Suffix);
        Assert.Equal(1080 * 25.4 / 96, canvas.Width, 6);

        canvas.KeepProportions = true;
        canvas.Width = 100;
        Assert.Equal(MeasurementUnit.Mm.ToPixels(100), model.Design.Size.Width, 6);
        Assert.Equal(MeasurementUnit.Mm.ToPixels(50), model.Design.Size.Height, 6);
        canvas.KeepProportions = false;
        canvas.Height = 100;
        Assert.Equal(MeasurementUnit.Mm.ToPixels(100), model.Design.Size.Width, 6);
        Assert.Equal(MeasurementUnit.Mm.ToPixels(100), model.Design.Size.Height, 6);

        canvas.IsTransparent = true;
        Assert.Null(model.Design.Background);
        Assert.False(canvas.HasBackground);
        canvas.IsTransparent = false;
        Assert.Equal(RGBAColor.White, model.Design.Background);
        canvas.BackgroundColor = RGBAColor.BrandOrange.WithAlpha(0.3);
        Assert.Equal(RGBAColor.BrandOrange, model.Design.Background);

        var a4 = CanvasInspectorViewModel.PresetGroups.Single(g => g.Name == "Print").Presets[0];
        Assert.Equal("A4 portrait — 210 × 297 mm", a4.Title);
        canvas.ApplyPresetCommand.Execute(a4.Preset);
        Assert.Equal(MeasurementUnit.Mm.ToPixels(297), model.Design.Size.Height, 6);
        canvas.SwapOrientationCommand.Execute(null);
        Assert.Equal(MeasurementUnit.Mm.ToPixels(297), model.Design.Size.Width, 6);
        Assert.Equal(["Pixels", "Millimetres", "Centimetres", "Inches", "Points"], CanvasInspectorViewModel.UnitOptions.Select(u => u.Label));
        Assert.Equal(["Print", "Product", "Shop", "Social"], CanvasInspectorViewModel.PresetGroups.Select(g => g.Name));
    }

    [Fact]
    public void PositionFieldsAreUnitAwareAndCoalesceLikeTheMac()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(96, 0, 96, 48);
        var model = env.Model(Make.Design(shape));
        model.SetUnit(MeasurementUnit.Inch);
        model.Select(shape.Id);
        var arrange = new ArrangeViewModel(model);
        arrange.Show(model.SelectedElements);
        Assert.True(arrange.IsSingle);
        Assert.Equal(1, arrange.X);
        Assert.Equal(0.5, arrange.Height);
        Assert.Equal(2, arrange.LengthDisplay.Decimals);
        Assert.Equal("Values in inches.", arrange.SizeCaption);

        arrange.X = 2;
        arrange.Show(model.SelectedElements);
        arrange.X = 2.5; // same field within the coalescing window: one step
        Assert.Equal(240, model.Design.Elements[0].Frame.X);
        model.Undo();
        Assert.Equal(96, model.Design.Elements[0].Frame.X);

        arrange.Show(model.SelectedElements);
        arrange.Width = 2;
        Assert.Equal(192, model.Design.Elements[0].Frame.Width);
        arrange.Rotation = 370;
        Assert.Equal(10, model.Design.Elements[0].Rotation);
    }

    [Fact]
    public void ImagesKeepProportionsAndTextHeightIsReadOnly()
    {
        using var env = new TestEnvironment();
        var image = Make.Image(Guid.NewGuid());
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(image, text));
        var arrange = new ArrangeViewModel(model);
        arrange.Show([image]);
        Assert.Equal("Proportions are kept (px). Shift-drag a corner to stretch.", arrange.SizeCaption);
        Assert.True(arrange.IsHeightEditable);
        arrange.Show([text]);
        Assert.False(arrange.IsHeightEditable);
        Assert.Equal("Aligns to the canvas.", arrange.AlignCaption);
        Assert.False(arrange.CanDistribute);
        arrange.Show([image, text, Make.Rect(0, 0, 1, 1)]);
        Assert.False(arrange.IsSingle);
        Assert.True(arrange.CanDistribute);
        Assert.Equal("Aligns to the selection.", arrange.AlignCaption);
    }

    [Fact]
    public void LockedSelectionsCantMoveButCanUnlock()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(0, 0, 10, 10);
        shape.IsLocked = true;
        var model = env.Model(Make.Design(shape));
        model.Select(shape.Id);
        var arrange = new ArrangeViewModel(model);
        arrange.Show(model.SelectedElements);
        Assert.True(arrange.IsLocked);
        Assert.False(arrange.CanEditPosition);
        Assert.Equal("Unlock", arrange.LockTitle);
        arrange.NudgeRightCommand.Execute(null);
        Assert.Equal(0, model.Design.Elements[0].Frame.X);
        arrange.ToggleLockCommand.Execute(null);
        arrange.Show(model.SelectedElements);
        Assert.False(arrange.IsLocked);
        Assert.Equal("Lock", arrange.LockTitle);
    }

    [Fact]
    public void NudgePadMovesByTheChosenStepInTheDesignsUnit()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(shape));
        model.SetUnit(MeasurementUnit.Mm);
        model.Select(shape.Id);
        var arrange = new ArrangeViewModel(model);
        arrange.Show(model.SelectedElements);
        Assert.Equal([1, 5, 10, 50], ArrangeViewModel.NudgeSteps);
        Assert.Equal("Distance per click, in millimetres", arrange.NudgeHelp);
        arrange.NudgeStep = 10;
        arrange.NudgeRightCommand.Execute(null);
        arrange.NudgeDownCommand.Execute(null);
        arrange.NudgeDownCommand.Execute(null);
        Assert.Equal(MeasurementUnit.Mm.ToPixels(10), model.Design.Elements[0].Frame.X, 6);
        Assert.Equal(MeasurementUnit.Mm.ToPixels(20), model.Design.Elements[0].Frame.Y, 6);
        model.Undo(); // repeated nudges are one step
        Assert.Equal(0, model.Design.Elements[0].Frame.X);
    }

    [Fact]
    public void ButtonsRunTheMacActions()
    {
        using var env = new TestEnvironment();
        var a = Make.Rect(0, 0, 10, 10, "A");
        var b = Make.Rect(100, 0, 10, 10, "B");
        var model = env.Model(Make.Design(a, b));
        model.Select(a.Id);
        var arrange = new ArrangeViewModel(model);
        arrange.Show(model.SelectedElements);
        arrange.AlignCommand.Execute(AlignEdge.Right);
        Assert.Equal(1070, model.Design.Elements[0].Frame.X);
        arrange.RotateRightCommand.Execute(null);
        Assert.Equal(90, model.Design.Elements[0].Rotation);
        arrange.FlipHorizontalCommand.Execute(null);
        Assert.True(model.Design.Elements[0].FlipX);
        arrange.ArrangeCommand.Execute(ArrangeOrder.Front);
        Assert.Equal("A", model.Design.Elements[^1].Name);
        arrange.DuplicateCommand.Execute(null);
        Assert.Equal(3, model.Design.Elements.Count);
        arrange.DeleteCommand.Execute(null);
        Assert.Equal(2, model.Design.Elements.Count);
    }

    [Fact]
    public void EffectsAndMultipleOpacity()
    {
        using var env = new TestEnvironment();
        var a = Make.Rect(0, 0, 400, 400);
        var b = Make.Rect(0, 0, 10, 10);
        b.Opacity = 0.4;
        var model = env.Model(Make.Design(a, b));
        var effects = new EffectsViewModel(model);
        effects.Show(a);
        effects.Opacity = 0.5;
        effects.HasShadow = true;
        effects.Show(model.Design.Elements[0]);
        Assert.True(effects.HasShadow);
        Assert.Equal(24, effects.ShadowBlur); // scaled to the element (400 / 200)
        effects.ShadowOffsetX = 3;
        effects.ShadowColor = RGBAColor.BrandBlue;
        Assert.Equal(3, model.Design.Elements[0].Shadow!.OffsetX);
        Assert.Equal(RGBAColor.BrandBlue, model.Design.Elements[0].Shadow!.Color);
        effects.HasShadow = false;
        Assert.Null(model.Design.Elements[0].Shadow);

        model.SelectAll();
        var multi = new MultiOpacityViewModel(model);
        multi.Show(model.SelectedElements);
        Assert.Equal(0.5, multi.Opacity); // the most opaque
        multi.Opacity = 0.9;
        Assert.All(model.Design.Elements, e => Assert.Equal(0.9, e.Opacity));
    }

    [Fact]
    public void TheHeaderRenamesOnCommit()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(0, 0, 10, 10, "Box");
        shape.IsLocked = true;
        var model = env.Model(Make.Design(shape));
        var header = new ElementHeaderViewModel(model);
        header.Show(shape);
        Assert.Equal("Box", header.Name);
        Assert.True(header.IsLocked);
        Assert.Equal(ElementKind.Shape, header.Kind);
        header.Rename(" Crate ");
        Assert.Equal("Crate", model.Design.Elements[0].Name);
    }
}

public class PanelContentInspectorTests
{
    [Fact]
    public void TextInspectorChangesTextAndStyle()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        var inspector = new TextInspectorViewModel(model, new FakeFontCatalog());
        inspector.Show(text);
        Assert.Equal("Font: Segoe UI", inspector.FontLabel);
        Assert.True(inspector.HasFaceChoice);
        Assert.Equal("Regular", inspector.SelectedFace?.Name);
        Assert.True(inspector.IsNotEditingOnCanvas);

        inspector.Content = "Hello there";
        inspector.Show(model.Design.Elements[0]);
        Assert.Equal("Hello there", model.Design.Elements[0].Name);

        inspector.SelectedFace = inspector.Faces.Single(f => f.Name == "Bold");
        inspector.Show(model.Design.Elements[0]);
        Assert.Equal("SegoeUI-Bold", inspector.SelectedFace?.PostScriptName);
        Assert.True(inspector.IsBold);
        Assert.Equal("Undo Font Style", model.UndoManager.UndoMenuItemTitle);

        inspector.ToggleItalicCommand.Execute(null);
        inspector.ToggleUnderlineCommand.Execute(null);
        inspector.ToggleUppercaseCommand.Execute(null);
        inspector.AlignCommand.Execute(TextAlignment.Justified);
        inspector.CommonSizeCommand.Execute(72.0);
        inspector.Show(model.Design.Elements[0]);
        Assert.True(inspector.IsItalic && inspector.IsUnderline && inspector.IsUppercase && inspector.IsJustified);
        Assert.False(inspector.IsStrikethrough || inspector.IsAlignedLeft);
        Assert.Equal(72, inspector.FontSize);
        Assert.Equal(20, inspector.MaxOutlineWidth);

        // The older outline is no longer offered (the Outline effect replaces it), but text that
        // has one can still change or remove it.
        Assert.False(inspector.HasOlderOutline);
        model.SetTextOutlineEnabled(text.Id, true);
        inspector.Show(model.Design.Elements[0]);
        Assert.True(inspector.HasOlderOutline);
        Assert.Equal(3, inspector.OutlineWidth); // font size / 24
        inspector.OutlineColor = RGBAColor.BrandOrange;
        inspector.TextColor = RGBAColor.BrandBlue;
        inspector.LetterSpacing = 4;
        inspector.LineHeight = 1.5;
        var content = (TextContent)model.Design.Elements[0].Content;
        Assert.Equal(RGBAColor.BrandOrange, content.Outline!.Color);
        Assert.Equal(RGBAColor.BrandBlue, content.Color);
        Assert.Equal(4, content.LetterSpacing);
        Assert.Equal(1.5, content.LineHeight);
        inspector.Show(model.Design.Elements[0]);
        Assert.Equal((-14.4, 57.6), (inspector.MinLetterSpacing, inspector.MaxLetterSpacing)); // −0.2…0.8 × 72 pt

        inspector.RemoveOutlineCommand.Execute(null);
        inspector.Show(model.Design.Elements[0]);
        Assert.False(inspector.HasOlderOutline);
        Assert.Equal("Undo Remove Outline", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void PickingAFontKeepsTheStyleAndRemembersIt()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        ((TextContent)text.Content).PostScriptName = "SegoeUI-Bold";
        var model = env.Model(Make.Design(text));
        var inspector = new TextInspectorViewModel(model, new FakeFontCatalog());
        inspector.Show(text);
        Assert.Equal("Segoe UI", inspector.FontPicker.CurrentFamily);
        inspector.FontPicker.Pick("Georgia");
        var content = (TextContent)model.Design.Elements[0].Content;
        Assert.Equal("Georgia", content.FontFamily);
        Assert.Equal("Georgia-Bold", content.PostScriptName);
        Assert.Equal("Georgia", env.Preferences.RecentFonts[0]);
    }

    [Fact]
    public void EditingOnTheCanvasHidesTheTextField()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        var focused = false;
        model.CanvasCommands.FocusCanvas = () => focused = true;
        using var inspector = new InspectorViewModel(model, fonts: new FakeFontCatalog());
        model.Select(text.Id);
        inspector.Text.EditOnCanvasCommand.Execute(null);
        Assert.True(focused);
        Assert.Equal(text.Id, model.EditingTextId);
        Assert.True(inspector.Text.IsEditingOnCanvas);
        model.EndTextEditing(commit: true);
        Assert.False(inspector.Text.IsEditingOnCanvas);
    }

    [Fact]
    public void MultiTextChangesEveryTextElement()
    {
        using var env = new TestEnvironment();
        var a = Make.Text("One");
        var b = Make.Text("Two");
        var shape = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(a, b, shape));
        model.SelectAll();
        var multi = new MultiTextViewModel(model, new FakeFontCatalog());
        multi.Show(model.SelectedElements);
        Assert.Equal("Text (2)", multi.Title);
        Assert.Equal("Segoe UI", multi.FontFamily);
        multi.TextColor = RGBAColor.BrandOrange;
        multi.FontPicker.Pick("Arial");
        Assert.All(model.Design.Elements.Select(e => e.Content).OfType<TextContent>(), t =>
        {
            Assert.Equal(RGBAColor.BrandOrange, t.Color);
            Assert.Equal("Arial", t.FontFamily);
        });
    }

    [Fact]
    public void ShapeInspectorShowsTheRightControlsForEachKind()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(0, 0, 100, 60);
        var model = env.Model(Make.Design(shape));
        var inspector = new ShapeInspectorViewModel(model);
        inspector.Show(shape);
        Assert.True(inspector.HasCornerRadius && inspector.IsClosed && inspector.HasFill);
        Assert.False(inspector.HasSides || inspector.HasInnerRadius || inspector.HasStroke);
        Assert.Equal("Border", inspector.StrokeTitle);
        Assert.Equal(30, inspector.MaxCornerRadius);

        inspector.Kind = ShapeKind.Star;
        inspector.Show(model.Design.Elements[0]);
        Assert.True(inspector.HasSides && inspector.HasInnerRadius);
        Assert.Equal("Points", inspector.SidesLabel);
        inspector.IncreaseSidesCommand.Execute(null);
        inspector.Show(model.Design.Elements[0]);
        Assert.Equal(7, inspector.Sides);
        inspector.SidesValue = 4.6;
        inspector.Show(model.Design.Elements[0]);
        Assert.Equal(5, inspector.Sides);
        inspector.Sides = 99;
        inspector.Show(model.Design.Elements[0]);
        Assert.Equal(24, inspector.Sides);

        inspector.HasBorder = true;
        inspector.Show(model.Design.Elements[0]);
        Assert.True(inspector.HasStroke && inspector.ShowJoins && !inspector.ShowCaps);
        Assert.Equal(4, inspector.StrokeWidth);
        inspector.DashCommand.Execute(StrokeDash.Dotted);
        inspector.JoinCommand.Execute(StrokeJoin.Round);
        inspector.Show(model.Design.Elements[0]);
        Assert.True(inspector.IsDotted && inspector.IsRoundJoin);
        inspector.HasFill = false;
        inspector.Show(model.Design.Elements[0]);
        Assert.False(inspector.HasFill);

        inspector.Kind = ShapeKind.Arrow;
        inspector.Show(model.Design.Elements[0]);
        Assert.True(inspector.IsOpen && inspector.ShowCaps && !inspector.ShowJoins);
        Assert.Equal("Line", inspector.StrokeTitle);
        inspector.CapCommand.Execute(StrokeCap.Square);
        inspector.StrokeColor = RGBAColor.BrandOrange;
        inspector.Show(model.Design.Elements[0]);
        Assert.True(inspector.IsSquareCap);
        Assert.Equal(RGBAColor.BrandOrange, inspector.StrokeColor);
        Assert.Equal(["Flat", "Round", "Square"], ShapeInspectorViewModel.Caps.Select(c => c.Title));
        Assert.Equal(9, ShapeInspectorViewModel.Kinds.Count);
    }

    [Fact]
    public void ImageInspectorCropsOnTheCanvas()
    {
        using var env = new TestEnvironment();
        var image = Make.Image(Guid.NewGuid(), 100, 100, 400, 200);
        var model = env.Model(Make.Design(image));
        int focused = 0;
        model.CanvasCommands.FocusCanvas = () => focused++;
        using var inspector = new InspectorViewModel(model, fonts: new FakeFontCatalog());
        model.Select(image.Id);
        var vm = inspector.Image;
        Assert.True(vm.CanCropOnCanvas);
        Assert.True(vm.IsNotCropping);
        Assert.False(vm.ShowResetCrop);

        vm.CropOnCanvasCommand.Execute(null);
        Assert.Equal(image.Id, model.CroppingImageId);
        Assert.True(vm.IsCropping);
        Assert.Equal(1, focused);
        Assert.Equal(11, ImageInspectorViewModel.CropAspects.Count);
        Assert.Equal("Freeform", ImageInspectorViewModel.CropAspects[0].Title);
        vm.CropAspect = CropAspect.Square;
        Assert.Equal(CropAspect.Square, vm.CropAspect);
        Assert.Equal(new RectD(200, 100, 200, 200), model.Design.Elements[0].Frame);
        Assert.True(vm.IsCropped);
        Assert.False(vm.ShowResetCrop); // "Reset" sits next to "Done" while cropping
        vm.ResetCropCommand.Execute(null);
        Assert.False(vm.IsCropped);
        Assert.Equal(CropAspect.Free, vm.CropAspect);
        vm.CropLeft = 0.25;
        vm.DoneCroppingCommand.Execute(null);
        Assert.Null(model.CroppingImageId);
        Assert.True(vm.ShowResetCrop);
        // Choosing a ratio does nothing once cropping is over.
        vm.CropAspect = CropAspect.Story9x16;
        Assert.Equal(CropAspect.Free, model.CropAspect);

        model.ToggleLocked(image.Id);
        Assert.False(vm.CanCropOnCanvas);
    }

    [Fact]
    public async Task ImageInspectorRemovesBackgroundsAndCrops()
    {
        using var env = new TestEnvironment();
        var assetId = Guid.NewGuid();
        var image = Make.Image(assetId, 0, 0, 200, 100);
        var design = Make.Design(image);
        design.Assets[assetId] = [1, 2, 3];
        var model = env.Model(design);
        using var inspector = new InspectorViewModel(model, fonts: new FakeFontCatalog());
        model.Select(image.Id);
        var vm = inspector.Image;
        Assert.Equal("Remove Background", vm.RemoveBackgroundTitle);
        Assert.Equal("200 × 100", vm.PixelSizeText);
        Assert.Equal(50, vm.MaxCornerRadius);

        env.Remover.Gate = new TaskCompletionSource();
        vm.RemoveBackgroundCommand.Execute(null);
        Assert.True(vm.IsBusy);
        Assert.Equal("Removing background…", vm.RemoveBackgroundTitle);
        env.Remover.Gate.SetResult();
        for (int i = 0; i < 100 && vm.IsBusy; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.False(vm.IsBusy);
        Assert.True(vm.HasCutout);
        Assert.Equal("Remove Background Again", vm.RemoveBackgroundTitle);
        vm.RestoreOriginalCommand.Execute(null);
        Assert.False(vm.HasCutout);

        vm.CropLeft = 0.25;
        Assert.Equal(0.25, vm.CropLeft, 6);
        Assert.True(vm.IsCropped);
        Assert.Equal(new RectD(50, 0, 150, 100), model.Design.Elements[0].Frame);
        vm.CropRight = 2; // clamped to 90%, keeping 5% visible
        Assert.Equal(0.7, vm.CropRight, 6);
        vm.ResetCropCommand.Execute(null);
        Assert.False(vm.IsCropped);
        vm.CornerRadius = 12;
        Assert.Equal(12, ((ImageContent)model.Design.Elements[0].Content).CornerRadius);

        vm.OpenCutoutStudioCommand.Execute(null);
        Assert.Equal(image.Id, model.CutoutElementId);
    }

    [Fact]
    public void VectorInspectorRecoloursThroughStableRows()
    {
        using var env = new TestEnvironment();
        var vector = FakeImporter.Vector(fill: RGBAColor.BrandOrange).Elements[0];
        var content = (VectorContent)vector.Content;
        content.Paths.Add(new VectorPath(PathData.Parse("M0 0 H10 V10 Z"), RGBAColor.White, new Stroke(RGBAColor.Black, 2)));
        var model = env.Model(Make.Design(vector));
        using var inspector = new InspectorViewModel(model, fonts: new FakeFontCatalog());
        model.Select(vector.Id);
        var vm = inspector.Vector;
        Assert.Equal(["Brand orange", "Fill", "Outline"], vm.Colors.Select(c => c.Label));
        Assert.False(vm.IsLinked);
        Assert.True(vm.HasOutline);
        Assert.Equal(2, vm.OutlineWidth);
        Assert.Equal(5, vm.MaxOutlineWidth);

        var row = vm.Colors[0];
        row.Color = RGBAColor.BrandBlue;
        Assert.Same(row, vm.Colors[0]);
        Assert.Equal("Brand blue", row.Label);
        row.Color = new RGBAColor(0.1, 0.2, 0.3);
        Assert.Equal(new RGBAColor(0.1, 0.2, 0.3), ((VectorContent)model.Design.Elements[0].Content).Paths[0].Fill);

        vm.SingleColor = RGBAColor.BrandOrange;
        vm.ApplySingleColorCommand.Execute(null);
        var paths = ((VectorContent)model.Design.Elements[0].Content).Paths;
        Assert.Equal(RGBAColor.BrandOrange, paths[0].Fill);
        Assert.Equal(RGBAColor.White, paths[1].Fill); // white counters stay white
        Assert.Equal(RGBAColor.BrandOrange, paths[1].Stroke!.Color);

        vm.HasOutline = false;
        Assert.False(vm.HasOutline);
        vm.HasOutline = true;
        Assert.Equal(0.4, vm.OutlineWidth, 6); // 100 / 250
        vm.OutlineWidth = 1;
        Assert.All(((VectorContent)model.Design.Elements[0].Content).Paths, p => Assert.Equal(1, p.Stroke!.Width));
    }

    [Fact]
    public void LinkedLogosOfferUpdateWhenTheirFileChanges()
    {
        using var env = new TestEnvironment();
        Directory.CreateDirectory(env.LogoFolder);
        var path = Path.Combine(env.LogoFolder, "mark.svg");
        File.WriteAllText(path, "<svg/>");
        var vector = FakeImporter.Vector(sourcePath: path).Elements[0];
        ((VectorContent)vector.Content).Source!.Modified = DateTimeOffset.UtcNow.AddMinutes(-5);
        var model = env.Model(Make.Design(vector));
        using var inspector = new InspectorViewModel(model, fonts: new FakeFontCatalog());
        model.Select(vector.Id);
        var vm = inspector.Vector;
        Assert.True(vm.IsLinked);
        Assert.Equal("mark.svg", vm.SourceFileName);
        Assert.Equal(path, vm.SourcePath);
        Assert.True(vm.CanShowSource);
        Assert.True(vm.IsOutdated);
        Assert.False(vm.IsUpToDate);

        env.Importer.Files[path] = () => FakeImporter.Vector(200, 100, path, RGBAColor.BrandOrange);
        vm.UpdateFromSourceCommand.Execute(null);
        Assert.Equal(["Brand orange"], vm.Colors.Select(c => c.Label));
        Assert.False(vm.IsOutdated);
        Assert.True(vm.IsUpToDate);
    }
}

public class PanelViewModelNotificationTests
{
    [Fact]
    public void RowsNotifyOnlyRealChanges()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Make.Design(Make.Rect(0, 0, 10, 10, "A")));
        var layers = new LayersPanelModel(model, renderInBackground: false);
        var item = layers.Items[0];
        var names = new List<string?>();
        ((INotifyPropertyChanged)item).PropertyChanged += (_, e) => names.Add(e.PropertyName);
        layers.Refresh();
        Assert.Empty(names);
        model.Rename(item.Id, "B");
        Assert.Contains(nameof(LayerItem.Name), names);
        Assert.Contains(nameof(LayerItem.AccessibleName), names);
    }
}
