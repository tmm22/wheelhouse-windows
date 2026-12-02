using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class GeometryEditingTests
{
    [Fact]
    public void ShapesResizeFreelyImagesKeepProportionsAboutTheCentre()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(0, 0, 100, 50);
        var image = Make.Image(Guid.NewGuid(), 0, 0, 100, 50);
        var text = Make.Text("Hi", width: 100);
        var model = env.Model(Make.Design(shape, image, text));

        model.SetWidth(shape.Id, 200);
        Assert.Equal(new RectD(-50, 0, 200, 50), model.Design.Elements[0].Frame);
        model.SetWidth(image.Id, 200);
        Assert.Equal(new RectD(-50, -25, 200, 100), model.Design.Elements[1].Frame);
        model.SetHeight(image.Id, 50);
        Assert.Equal(new RectD(0, 0, 100, 50), model.Design.Elements[1].Frame);

        var before = model.Design.Elements[2].Frame;
        model.SetHeight(text.Id, 500); // text height follows its content
        Assert.Equal(before, model.Design.Elements[2].Frame);

        model.SetX(shape.Id, 7);
        model.SetY(shape.Id, 9);
        Assert.Equal(new PointD(7, 9), model.Design.Elements[0].Frame.Origin);
        Assert.Equal("Undo Move", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void RotationIsNormalised()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(shape));
        model.SetRotation(shape.Id, 270);
        Assert.Equal(-90, model.Design.Elements[0].Rotation);
        model.SetRotation(shape.Id, -540);
        Assert.Equal(180, model.Design.Elements[0].Rotation);
        model.SetRotation(shape.Id, 360);
        Assert.Equal(0, model.Design.Elements[0].Rotation);
    }

    [Fact]
    public void ShadowsScaleWithTheElement()
    {
        using var env = new TestEnvironment();
        var big = Make.Rect(0, 0, 800, 600);
        var model = env.Model(Make.Design(big));
        model.SetShadowEnabled(big.Id, true);
        var shadow = model.Design.Elements[0].Shadow!;
        Assert.Equal(36, shadow.Blur); // scale 3
        Assert.Equal(18, shadow.OffsetY);
        Assert.Equal("Undo Add Shadow", model.UndoManager.UndoMenuItemTitle);
        model.SetShadowBlur(big.Id, 4);
        model.SetShadowOffsetX(big.Id, 2);
        model.SetShadowColor(big.Id, RGBAColor.BrandBlue);
        Assert.Equal(4, model.Design.Elements[0].Shadow!.Blur);
        Assert.Equal(2, model.Design.Elements[0].Shadow!.OffsetX);
        model.SetShadowEnabled(big.Id, false);
        Assert.Null(model.Design.Elements[0].Shadow);
    }
}

public class ShapeAndImageEditingTests
{
    [Fact]
    public void TurningAShapeIntoALineGivesItAStroke()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(shape));
        model.SetShapeKind(shape.Id, ShapeKind.Arrow);
        var content = (ShapeContent)model.Design.Elements[0].Content;
        Assert.Equal(ShapeKind.Arrow, content.ShapeKind);
        Assert.Equal(new Stroke(RGBAColor.BrandBlue, 6, cap: StrokeCap.Round), content.Stroke);
        Assert.Equal("Undo Change Shape", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void FillAndBorderToggles()
    {
        using var env = new TestEnvironment();
        var shape = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(shape));
        model.SetShapeFillEnabled(shape.Id, false);
        Assert.Null(((ShapeContent)model.Design.Elements[0].Content).Fill);
        Assert.Equal("Undo Remove Fill", model.UndoManager.UndoMenuItemTitle);
        model.SetShapeFillEnabled(shape.Id, true);
        Assert.Equal(RGBAColor.BrandBlue, ((ShapeContent)model.Design.Elements[0].Content).Fill);
        model.SetShapeBorderEnabled(shape.Id, true);
        Assert.Equal(new Stroke(RGBAColor.Black, 4), ((ShapeContent)model.Design.Elements[0].Content).Stroke);
        model.SetShapeStrokeWidth(shape.Id, 9);
        model.SetShapeStrokeDash(shape.Id, StrokeDash.Dotted);
        model.SetShapeStrokeJoin(shape.Id, StrokeJoin.Bevel);
        var stroke = ((ShapeContent)model.Design.Elements[0].Content).Stroke!;
        Assert.Equal((9.0, StrokeDash.Dotted, StrokeJoin.Bevel), (stroke.Width, stroke.Dash, stroke.Join));
        model.SetShapeSides(shape.Id, 99);
        Assert.Equal(24, ((ShapeContent)model.Design.Elements[0].Content).Sides);
    }

    [Fact]
    public void CroppingKeepsTheImageInPlace()
    {
        using var env = new TestEnvironment();
        var image = Make.Image(Guid.NewGuid(), 100, 100, 400, 200);
        var model = env.Model(Make.Design(image));

        model.SetCropEdge(image.Id, CropEdge.Left, 0.25);
        var element = model.Design.Elements[0];
        Assert.Equal(new RectD(200, 100, 300, 200), element.Frame);
        Assert.Equal(new RectD(0.25, 0, 0.75, 1), ((ImageContent)element.Content).Crop);

        model.SetCropEdge(image.Id, CropEdge.Bottom, 0.5);
        Assert.Equal(new RectD(200, 100, 300, 100), model.Design.Elements[0].Frame);
        Assert.Equal(0.5, EditorModel.CropAmount(((ImageContent)model.Design.Elements[0].Content).Crop, CropEdge.Bottom), 9);

        model.ResetCrop(image.Id);
        Assert.Equal(new RectD(100, 100, 400, 200), model.Design.Elements[0].Frame);
        Assert.Equal(RectD.Unit, ((ImageContent)model.Design.Elements[0].Content).Crop);
        Assert.Equal("Reset Crop", model.UndoManager.UndoActionName);
        model.Undo();
        Assert.Equal(new RectD(200, 100, 300, 100), model.Design.Elements[0].Frame); // resetting is its own step
        model.Undo();
        Assert.Equal(new RectD(100, 100, 400, 200), model.Design.Elements[0].Frame); // the slider changes were one step
    }

    [Fact]
    public void CropEdgesAlwaysLeaveSomethingVisible()
    {
        var crop = EditorModel.CropWithEdge(new RectD(0.5, 0, 0.5, 1), CropEdge.Right, 0.9);
        Assert.Equal(0.05, crop.Width, 9);
        crop = EditorModel.CropWithEdge(new RectD(0, 0, 1, 0.5), CropEdge.Top, 0.6);
        Assert.Equal(new RectD(0, 0.6, 1, 0.05), crop);
    }
}

public class VectorEditingTests
{
    static Element Logo()
    {
        var white = new VectorPath(PathData.Parse("M0 0 H1 V1 Z"), RGBAColor.White);
        var blue = new VectorPath(PathData.Parse("M0 0 H1 V1 Z"), RGBAColor.BrandBlue);
        var outline = new VectorPath(PathData.Parse("M0 0 H1 V1 Z"), null, new Stroke(RGBAColor.BrandOrange));
        return new Element(new RectD(0, 0, 100, 100), new VectorContent([white, blue, outline], new RectD(0, 0, 500, 250)));
    }

    [Fact]
    public void RecolouringReplacesAColourEverywhere()
    {
        using var env = new TestEnvironment();
        var logo = Logo();
        var model = env.Model(Make.Design(logo));
        model.RecolorVector(logo.Id, RGBAColor.BrandBlue, RGBAColor.Black);
        model.RecolorVector(logo.Id, RGBAColor.BrandBlue, RGBAColor.Black); // nothing left to change
        var vector = (VectorContent)model.Design.Elements[0].Content;
        Assert.Equal(RGBAColor.Black, vector.Paths[1].Fill);
        Assert.Equal("Undo Recolour", model.UndoManager.UndoMenuItemTitle);
        Assert.Equal("Brand orange", EditorModel.VectorColorLabel(vector, RGBAColor.BrandOrange));
        Assert.Equal("Fill", EditorModel.VectorColorLabel(vector, RGBAColor.Black));
    }

    [Fact]
    public void OneColourKeepsWhiteCounters()
    {
        using var env = new TestEnvironment();
        var logo = Logo();
        var model = env.Model(Make.Design(logo));
        model.MakeVectorSingleColor(logo.Id, RGBAColor.Black);
        var paths = ((VectorContent)model.Design.Elements[0].Content).Paths;
        Assert.Equal(RGBAColor.White, paths[0].Fill);
        Assert.Equal(RGBAColor.Black, paths[1].Fill);
        Assert.Equal(RGBAColor.Black, paths[2].Stroke!.Color);
        Assert.Equal("Undo One Colour", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void OutlinesAreSizedToTheArtwork()
    {
        using var env = new TestEnvironment();
        var logo = Logo();
        var model = env.Model(Make.Design(logo));
        model.SetVectorOutlineEnabled(logo.Id, true);
        var paths = ((VectorContent)model.Design.Elements[0].Content).Paths;
        Assert.All(paths, p => Assert.Equal(2, p.Stroke!.Width)); // 500 / 250
        model.SetVectorOutlineWidth(logo.Id, 5);
        Assert.All(((VectorContent)model.Design.Elements[0].Content).Paths, p => Assert.Equal(5, p.Stroke!.Width));
        model.SetVectorOutlineEnabled(logo.Id, false);
        Assert.False(((VectorContent)model.Design.Elements[0].Content).HasStrokes);
    }

    [Fact]
    public void SwatchesApplyToWhateverIsSelected()
    {
        using var env = new TestEnvironment();
        var logo = Logo();
        var text = Make.Text("Hi");
        var line = new Element(new RectD(0, 0, 100, 10), new ShapeContent(ShapeKind.Line) { Fill = null, Stroke = new Stroke(RGBAColor.Black) });
        var model = env.Model(Make.Design(logo, text, line));

        model.ApplySwatch(RGBAColor.BrandOrange);
        Assert.Equal(RGBAColor.BrandOrange, model.Design.Background); // nothing selected

        model.Selection = new HashSet<Guid> { logo.Id, text.Id, line.Id };
        model.ApplySwatch(RGBAColor.Black);
        var paths = ((VectorContent)model.Design.Elements[0].Content).Paths;
        Assert.Equal(RGBAColor.Black, paths[0].Fill); // the first non-black colour (white) is the main one
        Assert.Equal(RGBAColor.Black, ((TextContent)model.Design.Elements[1].Content).Color);
        Assert.Equal(RGBAColor.Black, ((ShapeContent)model.Design.Elements[2].Content).Stroke!.Color);
        Assert.Equal("Undo Apply Colour", model.UndoManager.UndoMenuItemTitle);
    }
}

public class TextStyleTests
{
    [Fact]
    public void ChangingFamilyKeepsWeightAndSlant()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hi");
        ((TextContent)text.Content).PostScriptName = "SegoeUI-BoldItalic";
        var model = env.Model(Make.Design(text));
        model.SetFontFamily(text.Id, "Georgia");
        var content = (TextContent)model.Design.Elements[0].Content;
        Assert.Equal("Georgia", content.FontFamily);
        Assert.Equal("Georgia-BoldItalic", content.PostScriptName);
        Assert.Equal("Georgia", env.Preferences.RecentFonts[0]);
        Assert.Equal("Undo Font", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void BoldAndItalicToggleOrExplainWhyNot()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hi");
        var mono = Make.Text("Code");
        ((TextContent)mono.Content).FontFamily = "Consolas";
        ((TextContent)mono.Content).PostScriptName = "Consolas";
        var model = env.Model(Make.Design(text, mono));

        model.ToggleBold(text.Id);
        Assert.Equal("SegoeUI-Bold", ((TextContent)model.Design.Elements[0].Content).PostScriptName);
        Assert.Equal("Undo Bold", model.UndoManager.UndoMenuItemTitle);
        model.ToggleItalic(text.Id);
        Assert.Equal("SegoeUI-BoldItalic", ((TextContent)model.Design.Elements[0].Content).PostScriptName);
        model.ToggleBold(text.Id);
        Assert.Equal("SegoeUI-Italic", ((TextContent)model.Design.Elements[0].Content).PostScriptName);

        model.ToggleBold(mono.Id);
        Assert.Equal("Consolas has no bold style", model.Toast);
        Assert.Equal("Consolas", ((TextContent)model.Design.Elements[1].Content).PostScriptName);
    }

    [Fact]
    public void TextStylesAndOutline()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hi", fontSize: 72);
        var model = env.Model(Make.Design(text));
        model.ToggleUnderline(text.Id);
        model.ToggleStrikethrough(text.Id);
        model.ToggleUppercase(text.Id);
        model.SetTextAlignment(text.Id, TextAlignment.Right);
        model.SetTextOutlineEnabled(text.Id, true);
        var content = (TextContent)model.Design.Elements[0].Content;
        Assert.True(content.Underline && content.Strikethrough && content.Uppercase);
        Assert.Equal(TextAlignment.Right, content.Alignment);
        Assert.Equal(new Stroke(RGBAColor.White, 3, join: StrokeJoin.Round), content.Outline);
        Assert.Equal("Undo Add Outline", model.UndoManager.UndoMenuItemTitle);

        model.SetFontSize(text.Id, 5000);
        Assert.Equal(2000, ((TextContent)model.Design.Elements[0].Content).FontSize);
    }

    [Fact]
    public void MultiSelectionTextChanges()
    {
        using var env = new TestEnvironment();
        var a = Make.Text("A");
        var b = Make.Text("B");
        ((TextContent)b.Content).PostScriptName = "SegoeUI-Bold";
        var shape = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(a, b, shape));
        model.Selection = new HashSet<Guid> { a.Id, b.Id, shape.Id };
        model.SetSelectedFontFamily("Arial");
        model.SetSelectedTextColor(RGBAColor.BrandOrange);
        Assert.Equal("Arial", ((TextContent)model.Design.Elements[0].Content).PostScriptName);
        Assert.Equal("Arial-Bold", ((TextContent)model.Design.Elements[1].Content).PostScriptName);
        Assert.Equal(RGBAColor.BrandOrange, ((TextContent)model.Design.Elements[1].Content).Color);
        Assert.Equal(RGBAColor.BrandBlue, ((ShapeContent)model.Design.Elements[2].Content).Fill);
    }
}
