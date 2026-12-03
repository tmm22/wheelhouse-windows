using System.Globalization;
using System.Text.Json.Nodes;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;
using static Wheelhouse.Core.Tests.RenderTests;

namespace Wheelhouse.Core.Tests;

/// Frames: shapes, photo placement, borders and mats, drawing and export, presets and conversions
/// (ported from the Swift FrameTests), plus the Mac's own frames file.
public class FrameTests
{
    static readonly SizeD PhotoSize = new(400, 200);

    static FramePhoto Photo(FramePhotoFit fit = FramePhotoFit.Fill, double zoom = 1, double focusX = 0.5, double focusY = 0.5,
                            int quarterTurns = 0, bool flipX = false) =>
        new(Guid.NewGuid(), PhotoSize, fit: fit, zoom: zoom, focusX: focusX, focusY: focusY, flipX: flipX, quarterTurns: quarterTurns);

    static bool Close(RectD a, RectD b, double tolerance = 1e-6) =>
        Math.Abs(a.MinX - b.MinX) < tolerance && Math.Abs(a.MinY - b.MinY) < tolerance &&
        Math.Abs(a.Width - b.Width) < tolerance && Math.Abs(a.Height - b.Height) < tolerance;

    static RectD Tight(SKPath path) => path.TightBounds.ToRectD();

    // MARK: Shapes

    [Fact]
    public void EveryShapeHasAnOutlineInsideItsBox()
    {
        var box = new RectD(0, 0, 300, 200);
        foreach (var kind in FrameShapeKindExtensions.AllCases)
        {
            var shape = new FrameShape(kind);
            if (kind == FrameShapeKind.Custom)
            {
                using var b = new SKPathBuilder();
                ShapeGeometry.AddEllipse(b, new RectD(0, 0, 1, 1));
                using var ellipse = b.Detach();
                shape.Path = PathData.FromSKPath(ellipse);
            }
            var frame = new FrameContent(shape, mat: kind.IsDevice() ? new FrameMat(RGBAColor.Black, margin: 4) : null);
            var layout = FrameGeometry.LayoutFor(frame, new SizeD(box.Width, box.Height));
            var bounds = Tight(layout.Outline);
            Assert.False(layout.Outline.IsEmpty, $"{kind} has no outline");
            Assert.True(bounds.Width > 20 && bounds.Height > 20, $"{kind} outline is tiny: {bounds}");
            Assert.True(box.InsetBy(-1, -1).Contains(bounds), $"{kind} spills out of its box: {bounds}");
            Assert.True(bounds.InsetBy(-1, -1).Contains(Tight(layout.Window)), $"{kind} window is outside the outline");
        }
    }

    [Fact]
    public void EveryShapeSettingStaysInRange()
    {
        foreach (var kind in FrameShapeKindExtensions.AllCases)
        {
            foreach (var control in kind.Controls().Where(c => c is not (FrameControl.Shuffle or FrameControl.Corners)))
            {
                var shape = new FrameShape(kind);
                shape.SetValue(1_000, control);
                Assert.True(shape.Value(control) <= control.Range().Max);
                if (control == FrameControl.Count) Assert.Equal(kind.CountRange().Max, shape.Count);
                shape.SetValue(-1_000, control);
                if (control == FrameControl.Count) Assert.Equal(kind.CountRange().Min, shape.Count);
                // Extreme settings still draw.
                using var outline = FrameGeometry.Outline(shape, new RectD(0, 0, 100, 100));
                Assert.False(outline.IsEmpty, $"{kind} {control}");
            }
        }
    }

    [Fact]
    public void RandomShapesRepeatExactly()
    {
        // The same numbers as the Mac, so blobs and torn edges match in shared files.
        var r = new FrameRandom(1);
        Assert.Equal(0.0005036015063524246, r.Next(), 15);
        Assert.Equal(0.12503338046371937, r.Next(), 15);
        Assert.Equal(0.6499539709184319, r.Next(), 15);
        var r42 = new FrameRandom(42);
        Assert.Equal(0.8981748928781599, r42.Next(), 15);
        var box = new RectD(0, 0, 100, 100);
        using var a = FrameGeometry.Outline(new FrameShape(FrameShapeKind.Blob, seed: 7), box);
        using var b = FrameGeometry.Outline(new FrameShape(FrameShapeKind.Blob, seed: 7), box);
        using var c = FrameGeometry.Outline(new FrameShape(FrameShapeKind.Blob, seed: 8), box);
        Assert.Equal(PathData.FromSKPath(a), PathData.FromSKPath(b));
        Assert.NotEqual(PathData.FromSKPath(a), PathData.FromSKPath(c));
    }

    [Fact]
    public void ChangingShapeKeepsTextAndUsesNewDefaults()
    {
        var shape = new FrameShape(FrameShapeKind.Text, text: "HI", fontFamily: "Futura");
        shape = shape.ChangingKind(FrameShapeKind.Star);
        Assert.Equal(5, shape.Count);
        Assert.Equal("HI", shape.Text);
        Assert.Equal("HI", shape.ChangingKind(FrameShapeKind.Text).Text);
        Assert.Equal(FrameShape.DefaultText, new FrameShape(FrameShapeKind.Circle).ChangingKind(FrameShapeKind.Text).Text);
    }

    // MARK: Photo placement

    [Fact]
    public void FillCoversTheWindowAndFitShowsTheWholePhoto()
    {
        var box = new RectD(10, 20, 100, 100);
        Assert.True(Close(FrameGeometry.PhotoRect(Photo(FramePhotoFit.Fill), box), new RectD(-40, 20, 200, 100)));
        Assert.True(Close(FrameGeometry.PhotoRect(Photo(FramePhotoFit.Fit), box), new RectD(10, 45, 100, 50)));
        // Zoomed in, the photo still never leaves a gap, even with the focus at an edge.
        var corner = FrameGeometry.PhotoRect(Photo(FramePhotoFit.Fill, zoom: 2, focusX: 0, focusY: 0), box);
        Assert.True(corner.MinX <= box.MinX + 1e-9 && corner.MinY <= box.MinY + 1e-9);
        Assert.True(corner.MaxX >= box.MaxX - 1e-9 && corner.MaxY >= box.MaxY - 1e-9);
        Assert.Equal(400, corner.Width, 9);
    }

    [Fact]
    public void QuarterTurnsSwapTheShownSize()
    {
        var turned = FrameGeometry.PhotoRect(Photo(FramePhotoFit.Fit, quarterTurns: 1), new RectD(0, 0, 100, 100));
        Assert.True(Close(turned, new RectD(25, 0, 50, 100)));
    }

    [Fact]
    public void PlacingIsTheInverseOfPhotoRect()
    {
        var box = new RectD(0, 0, 120, 90);
        var p = Photo(FramePhotoFit.Fill, zoom: 1.7, focusX: 0.3, focusY: 0.6);
        var rect = FrameGeometry.PhotoRect(p, box);
        var back = FrameGeometry.Placing(p, rect, box);
        Assert.True(Close(FrameGeometry.PhotoRect(back, box), rect));
        // Moving the rect moves the photo by the same amount (within the no-gap limits).
        var moved = FrameGeometry.Placing(p, rect.OffsetBy(10, -5), box);
        Assert.True(Close(FrameGeometry.PhotoRect(moved, box), rect.OffsetBy(10, -5)));
    }

    [Fact]
    public void DecodingClampsAndToleratesUnknownShapes()
    {
        var json = $$"""
        {"type":"frame","frame":{"shape":{"kind":"hexagram-from-the-future","count":7},"photo":{"assetID":"{{Guid.NewGuid()}}",
         "pixelSize":[10,20],"zoom":50,"focusX":-3,"quarterTurns":-1},"vignette":400,
         "border":{"color":{"red":1,"green":0,"blue":0,"alpha":1},"width":-4,"position":"sideways"} } }
        """;
        var frame = Assert.IsType<FrameContent>(DesignJson.ReadContent(JsonNode.Parse(json)!.AsObject()));
        Assert.Equal(FrameShapeKind.Rectangle, frame.Shape.Kind);
        Assert.Equal(FramePhoto.MaxZoom, frame.Photo?.Zoom);
        Assert.Equal(0, frame.Photo?.FocusX);
        Assert.Equal(3, frame.Photo?.QuarterTurns);
        Assert.Equal(100, frame.Vignette);
        Assert.Equal(0, frame.Border?.Width);
        Assert.Equal(FrameBorderPosition.Inside, frame.Border?.Position);
    }

    [Fact]
    public void FramesRoundTripThroughTheFileFormat()
    {
        var design = new Design(new SizeD(500, 500));
        var assetId = Guid.NewGuid();
        design.Assets[assetId] = [1, 2, 3];
        var content = new FrameContent(
            new FrameShape(FrameShapeKind.Star, count: 7, depth: 30, angle: 15),
            photo: new FramePhoto(assetId, PhotoSize, fit: FramePhotoFit.Fit, zoom: 2, focusX: 0.2, flipY: true, quarterTurns: 2),
            fill: RGBAColor.White,
            border: new FrameBorder(RGBAColor.Black, 6, FrameBorderPosition.Outside, FrameBorderStyle.Double),
            mat: new FrameMat(RGBAColor.White, margin: 8, bottom: 20, window: new FrameShape(FrameShapeKind.Circle),
                              liner: RGBAColor.Black, caption: new FrameCaption("Hello")),
            vignette: 40, accent: new FrameAccent(FrameAccentStyle.Tape));
        design.Elements.Add(new Element(new RectD(10, 10, 200, 200), content));
        var decoded = Design.Decode(design.Encode());
        Assert.Equal(content, decoded.Elements[0].Content);
        Assert.Contains(assetId, decoded.ReferencedAssetIds);
        Assert.Equal("Star Frame", decoded.Elements[0].Name);
    }

    // MARK: Borders and mats

    [Fact]
    public void InsideBordersStayInsideAndOutsideBordersGrow()
    {
        var size = new SizeD(200, 100);
        var inside = FrameGeometry.LayoutFor(new FrameContent(new FrameShape(FrameShapeKind.Rectangle),
                                                              border: new FrameBorder(width: 10, position: FrameBorderPosition.Inside)), size);
        Assert.True(new RectD(0, 0, 200, 100).InsetBy(-0.5, -0.5).Contains(Tight(inside.Border!)));
        var outside = FrameGeometry.LayoutFor(new FrameContent(new FrameShape(FrameShapeKind.Rectangle),
                                                               border: new FrameBorder(width: 10, position: FrameBorderPosition.Outside)), size);
        var b = Tight(outside.Border!);
        Assert.True(Math.Abs(b.MinX + 10) < 0.5 && Math.Abs(b.MaxX - 210) < 0.5, b.ToString());
        foreach (var style in Enum.GetValues<FrameBorderStyle>())
        {
            var layout = FrameGeometry.LayoutFor(new FrameContent(new FrameShape(FrameShapeKind.Heart),
                                                                  border: new FrameBorder(width: 8, style: style)), size);
            Assert.True(layout.Border is { IsEmpty: false }, style.ToString());
        }
    }

    [Fact]
    public void MatsInsetTheWindowAndMakeRoomForACaption()
    {
        var size = new SizeD(200, 250);
        var frame = new FrameContent(new FrameShape(FrameShapeKind.Rectangle),
                                     mat: new FrameMat(RGBAColor.White, margin: 10, bottom: 20, caption: new FrameCaption("Hi")));
        var layout = FrameGeometry.LayoutFor(frame, size);
        Assert.True(Close(layout.WindowBox, new RectD(20, 20, 160, 170)));
        Assert.NotNull(layout.Mat);
        var caption = Assert.NotNull(layout.CaptionBox);
        Assert.True(caption.MinY >= layout.WindowBox.MaxY - 1e-9);
        Assert.True(caption.MaxY <= size.Height);
        Assert.NotNull(FrameDrawing.CaptionLayout(new FrameCaption("Hi"), caption));
        Assert.Null(FrameDrawing.CaptionLayout(new FrameCaption("  "), caption));
    }

    [Fact]
    public void DevicesHaveAScreenInsideTheBody()
    {
        foreach (var kind in FrameShapeKindExtensions.AllCases.Where(k => k.IsDevice()))
        {
            var layout = FrameGeometry.LayoutFor(new FrameContent(new FrameShape(kind), mat: new FrameMat(RGBAColor.Black, margin: 4)),
                                                 new SizeD(300, 220));
            Assert.True(layout.Mat is not null, kind.ToString());
            Assert.True(layout.WindowBox.Width < 300 && layout.WindowBox.Height < 220, kind.ToString());
        }
    }

    [Fact]
    public void LayoutsAreCachedByValue()
    {
        var a = new FrameContent(new FrameShape(FrameShapeKind.Star), border: new FrameBorder(width: 4));
        var b = new FrameContent(new FrameShape(FrameShapeKind.Star), border: new FrameBorder(width: 4));
        var size = new SizeD(120, 80);
        Assert.Same(FrameGeometry.LayoutFor(a, size), FrameGeometry.LayoutFor(b, size));
        // Changing the frame afterwards doesn't change what is cached for the old settings.
        var before = FrameGeometry.LayoutFor(a, size);
        a.Shape.Count = 9;
        Assert.NotSame(before, FrameGeometry.LayoutFor(a, size));
        Assert.Same(before, FrameGeometry.LayoutFor(b, size));
    }

    [Fact]
    public void OutsideBordersAndTapeReachPastTheBox()
    {
        var size = new SizeD(100, 100);
        var outside = FrameGeometry.LayoutFor(new FrameContent(new FrameShape(FrameShapeKind.Rectangle),
                                                               border: new FrameBorder(width: 12, position: FrameBorderPosition.Outside)), size);
        Assert.True(outside.VisualBounds.MinX < -11 && outside.VisualBounds.MaxX > 111, outside.VisualBounds.ToString());
        var taped = FrameGeometry.LayoutFor(new FrameContent(new FrameShape(FrameShapeKind.Rectangle), accent: new FrameAccent(FrameAccentStyle.Tape)), size);
        Assert.True(taped.VisualBounds.MinX < 0 && taped.VisualBounds.MinY < 0, taped.VisualBounds.ToString());
    }

    // MARK: Drawing and export

    static Design FrameDesign(FrameContent content, RGBAColor? color = null)
    {
        var design = new Design(new SizeD(100, 100), transparent: true);
        if (content.Photo is { } photo)
        {
            using var image = SolidImage(40, 20, color ?? RGBAColor.FromHex("#ff0000")!.Value);
            design.Assets[photo.AssetId] = ImageImport.EncodePng(image)!;
            photo.PixelSize = new SizeD(40, 20);
        }
        design.Elements.Add(new Element(new RectD(0, 0, 100, 100), content));
        return design;
    }

    [Fact]
    public void AFramedPhotoIsDrawnOnlyInsideTheShape()
    {
        var design = FrameDesign(new FrameContent(new FrameShape(FrameShapeKind.Circle), photo: Photo()));
        using var image = Renderer.MakeImage(design, transparent: true)!;
        Assert.True(Pixel(image, 50, 50).R > 200 && Pixel(image, 50, 50).A > 200);
        Assert.Equal(0, Pixel(image, 2, 2).A);
    }

    [Fact]
    public void EmptyFramesShowAPlaceholderOnlyOnTheCanvas()
    {
        var design = FrameDesign(new FrameContent(new FrameShape(FrameShapeKind.Rectangle)));
        using var exported = Renderer.MakeImage(design, transparent: true)!;
        Assert.Equal(0, Pixel(exported, 10, 10).A);
        using var canvas = Renderer.MakeImage(design, transparent: true, showsFramePlaceholders: true)!;
        Assert.Equal(255, Pixel(canvas, 10, 10).A);
        using var thumbnail = Renderer.Thumbnail(design, 100)!;
        Assert.Equal(255, Pixel(thumbnail, 10, 10).A);
    }

    [Fact]
    public void VignetteDarkensTheEdges()
    {
        using var plain = Renderer.MakeImage(FrameDesign(new FrameContent(new FrameShape(FrameShapeKind.Rectangle), photo: Photo()),
                                                         RGBAColor.White))!;
        using var dark = Renderer.MakeImage(FrameDesign(new FrameContent(new FrameShape(FrameShapeKind.Rectangle), photo: Photo(), vignette: 100),
                                                        RGBAColor.White))!;
        Assert.True(Pixel(dark, 1, 1).R < Pixel(plain, 1, 1).R - 60);
        Assert.True(Math.Abs(Pixel(dark, 50, 50).R - Pixel(plain, 50, 50).R) < 4);
    }

    [Fact]
    public void SvgExportClipsThePhotoToTheWindow()
    {
        var content = new FrameContent(new FrameShape(FrameShapeKind.Heart), photo: Photo(flipX: true),
                                       border: new FrameBorder(RGBAColor.Black, 4), vignette: 30);
        var svg = SvgExporter.Export(FrameDesign(content));
        Assert.Contains("<clipPath id=\"window-", svg);
        Assert.Contains("<image transform=\"translate(50 50) scale(-1 1)\"", svg);
        Assert.Contains("<radialGradient id=\"vignette-", svg);
        // An empty frame exports nothing inside the window.
        var empty = SvgExporter.Export(FrameDesign(new FrameContent(new FrameShape(FrameShapeKind.Heart))));
        Assert.DoesNotContain("clipPath", empty);
    }

    [Fact]
    public void FramesHaveAnOverhangForTheirLayer()
    {
        // A translucent frame with an outside border draws its whole border inside its layer.
        var content = new FrameContent(new FrameShape(FrameShapeKind.Rectangle),
                                       border: new FrameBorder(RGBAColor.FromHex("#00ff00")!.Value, 10, FrameBorderPosition.Outside));
        var design = new Design(new SizeD(140, 140), transparent: true);
        design.Elements.Add(new Element(new RectD(20, 20, 100, 100), content) { Opacity = 0.5 });
        using var image = Renderer.MakeImage(design, transparent: true)!;
        Assert.True(Pixel(image, 13, 70).G > 60, "the outside border is clipped by the opacity layer");
    }

    // MARK: Presets

    [Fact]
    public void PresetsAreUniqueAndAllDraw()
    {
        var ids = FramePreset.All.Select(p => p.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(77, FramePreset.All.Count);
        foreach (var category in FramePresetCategoryExtensions.AllCases)
        {
            Assert.True(FramePreset.All.Any(p => p.Category == category), $"{category} is empty");
        }
        foreach (var preset in FramePreset.All)
        {
            var size = preset.Size(200);
            Assert.Equal(200, Math.Max(size.Width, size.Height));
            var content = preset.Content(size);
            content.Photo = Photo();
            var design = FrameDesign(content);
            design.Elements[0].Frame = new RectD(0, 0, size.Width, size.Height);
            using var image = Renderer.MakeImage(design);
            Assert.True(image is not null, preset.Id);
        }
        Assert.Contains("phone", FramePreset.All.Where(p => p.Matches("phone")).Select(p => p.Id));
        Assert.True(FramePreset.All.Count(p => p.Matches("instant")) >= 2);
    }

    [Fact]
    public void PresetBordersFollowTheFrameSize()
    {
        var preset = FramePreset.Preset("gallery-mat")!;
        double small = preset.Content(new SizeD(100, 125)).Border!.Width;
        double big = preset.Content(new SizeD(1000, 1250)).Border!.Width;
        Assert.True(big > small * 8);
    }

    // MARK: Converting

    [Fact]
    public void ACroppedImageKeepsShowingItsCroppedPart()
    {
        var image = new ImageContent(Guid.NewGuid(), PhotoSize) { Crop = new RectD(0.5, 0.25, 0.5, 0.5) };
        var p = FrameConversion.PhotoFrom(image);
        Assert.Equal(2, p.Zoom);
        Assert.True(p.FocusX == 0.75 && p.FocusY == 0.5);
    }

    [Fact]
    public void DetachingGivesBackTheVisiblePart()
    {
        var element = new Element(new RectD(100, 100, 100, 100), new FrameContent(new FrameShape(FrameShapeKind.Rectangle), photo: Photo()));
        var image = FrameConversion.DetachedImage(element)!;
        var crop = Assert.IsType<ImageContent>(image.Content).Crop;
        Assert.True(Close(crop, new RectD(0.25, 0, 0.5, 1)), crop.ToString());
        Assert.True(Close(image.Frame, element.Frame));
    }

    [Fact]
    public void DetachingATurnedPhotoTurnsTheImage()
    {
        var element = new Element(new RectD(0, 0, 100, 100),
                                  new FrameContent(new FrameShape(FrameShapeKind.Rectangle), photo: Photo(FramePhotoFit.Fit, quarterTurns: 1)));
        var image = FrameConversion.DetachedImage(element)!;
        // Shown 50 × 100 after a quarter turn; the image element is 100 × 50, turned 90°.
        Assert.True(Math.Abs(image.Frame.Width - 100) < 1e-6 && Math.Abs(image.Frame.Height - 50) < 1e-6);
        Assert.Equal(90, image.Rotation);
        Assert.True(Math.Abs(image.Center.X - 50) < 1e-6 && Math.Abs(image.Center.Y - 50) < 1e-6);
        // Mirrored as well, the turn goes the other way.
        var mirrored = new Element(element.Frame, new FrameContent(new FrameShape(FrameShapeKind.Rectangle),
                                                                   photo: Photo(FramePhotoFit.Fit, quarterTurns: 1, flipX: true)));
        var flipped = FrameConversion.DetachedImage(mirrored)!;
        Assert.True(flipped.Rotation == -90 && flipped.FlipX);
    }

    [Fact]
    public void UnturnedMapsCropsBackToThePhoto()
    {
        // The shown top-left quarter of a photo turned clockwise is the original's bottom-left quarter.
        var r = FrameConversion.Unturned(new RectD(0, 0, 0.5, 0.5), Photo(quarterTurns: 1));
        Assert.True(Close(r, new RectD(0, 0.5, 0.5, 0.5)));
    }

    [Fact]
    public void ShapesLogosAndTextTurnIntoFrames()
    {
        var star = new Element(new RectD(0, 0, 200, 100), new ShapeContent(ShapeKind.Star));
        var frame = FrameConversion.FrameFrom(star)!;
        Assert.Equal(star.Id, frame.Id);
        var content = Assert.IsType<FrameContent>(frame.Content);
        Assert.Equal(FrameShapeKind.Custom, content.Shape.Kind);
        using var outline = FrameGeometry.Outline(content.Shape, new RectD(0, 0, 200, 100));
        var paths = ShapeGeometry.Paths(new ShapeContent(ShapeKind.Star), new SizeD(200, 100));
        using var body = paths.Body;
        Assert.True(Close(Tight(outline), Tight(body), 0.5));

        var text = new Element(new RectD(0, 0, 300, 60), new TextContent("Hey") { FontFamily = "Futura", PostScriptName = "Futura-Bold", FontSize = 50 });
        var letters = Assert.IsType<FrameContent>(FrameConversion.FrameFrom(text)!.Content);
        Assert.True(letters.Shape.Kind == FrameShapeKind.Text && letters.Shape.Text == "Hey");

        var line = new Element(new RectD(0, 0, 100, 10), new ShapeContent(ShapeKind.Line));
        Assert.False(FrameConversion.CanMakeFrame(line.Content));
        Assert.Null(FrameConversion.FrameFrom(line));
    }

    [Fact]
    public void CutLinesFollowTheOutline()
    {
        var content = new FrameContent(new FrameShape(FrameShapeKind.Circle), border: new FrameBorder(width: 10, position: FrameBorderPosition.Outside));
        var element = new Element(new RectD(10, 10, 100, 100), content) { Rotation = 30 };
        var line = FrameConversion.CutLine(element)!;
        var vector = Assert.IsType<VectorContent>(line.Content);
        Assert.True(line.Frame == element.Frame && line.Rotation == 30);
        Assert.True(vector.Paths.Count == 1 && vector.Paths[0].Fill is null && vector.Paths[0].Stroke is not null);
        // An outside border is part of what gets cut.
        Assert.True(PathGeometry.TightBounds(vector.Paths[0].Data).Width > 115);
        Assert.Equal("Cut Line", line.Name);
        Assert.Equal("Window Cut Line", FrameConversion.CutLine(element, window: true)!.Name);
    }

    // MARK: The Mac's frames file

    /// Fixtures/mac/frames.wheelhouse was written by the Mac: every ready-made frame with a photo in
    /// it (a synthetic sky, hill and sun), labelled. frames-outlines.txt has the window and border
    /// paths the Mac's SVG export wrote for each.
    static Design MacFrames() => Design.Decode(Fixtures.Bytes("mac/frames.wheelhouse"));

    [Fact]
    public void ReadsAndWritesTheMacsFramesFile()
    {
        var macBytes = Fixtures.Bytes("mac/frames.wheelhouse");
        var design = Design.Decode(macBytes);
        var frames = design.Elements.Where(e => e.Kind == ElementKind.Frame).ToList();
        Assert.Equal(FramePreset.All.Count, frames.Count);
        Assert.All(frames, f => Assert.NotNull(((FrameContent)f.Content).Photo));
        Assert.Contains(frames, f => ((FrameContent)f.Content).Mat?.Caption is not null);
        Assert.Contains(frames, f => ((FrameContent)f.Content).Accent?.Style == FrameAccentStyle.Tape);
        Assert.Contains(frames, f => ((FrameContent)f.Content).Border?.Style == FrameBorderStyle.Double);
        // Every shape the presets use came through (none fell back to a rectangle).
        var kinds = frames.Select(f => ((FrameContent)f.Content).Shape.Kind).ToHashSet();
        Assert.Equal(FramePreset.All.Select(p => p.Kind).ToHashSet(), kinds);

        // Written back, every field matches what the Mac wrote.
        var ours = JsonNode.Parse(design.Encode());
        var theirs = JsonNode.Parse(macBytes);
        Assert.True(JsonNode.DeepEquals(ours, theirs), "Re-encoded document differs from the Mac's");

        // And it draws, as an image and as SVG.
        using var image = Renderer.MakeImage(design, scale: 0.25);
        Assert.NotNull(image);
        Assert.Equal(frames.Count, SvgExporter.Export(design).Split("<clipPath id=\"window-").Length - 1);
    }

    [Fact]
    public void WindowsAndBordersMatchTheMac()
    {
        var design = MacFrames();
        int checkedWindows = 0, checkedBorders = 0;
        foreach (var line in File.ReadLines(Fixtures.PathOf("mac/frames-outlines.txt")))
        {
            if (line.StartsWith('#') || line.Length == 0) continue;
            var parts = line.Split('\t');
            var element = design.Elements[int.Parse(parts[0], CultureInfo.InvariantCulture)];
            var frame = (FrameContent)element.Content;
            var layout = FrameGeometry.LayoutFor(frame, element.Frame.Size);
            var mac = PathGeometry.TightBounds(PathData.Parse(parts[2]));
            var ours = Tight(parts[1] == "window" ? layout.Window : layout.Border!);
            // Borders are stroked by different engines (Core Graphics and Skia), so allow a little more.
            double tolerance = parts[1] == "window" ? 0.05 : 0.5;
            Assert.True(Close(ours, mac, tolerance), $"{element.Name} ({frame.Shape.Kind}) {parts[1]}: ours {ours}, Mac {mac}");
            if (parts[1] == "window") checkedWindows++;
            else checkedBorders++;
        }
        Assert.Equal(77, checkedWindows);
        Assert.Equal(7, checkedBorders);
    }

    /// Writes our render of the Mac's frames file (PNG and SVG) for eyeballing against the Mac's
    /// frames.png, when WH_RENDER_DIR is set (the Mac's VisualDumpTests.dumpFrames).
    [Fact]
    public void DumpFrames()
    {
        var dir = Environment.GetEnvironmentVariable("WH_RENDER_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var design = MacFrames();
        using var image = Renderer.MakeImage(design)!;
        File.WriteAllBytes(Path.Combine(dir, "frames.png"), ImageImport.EncodePng(image)!);
        File.WriteAllText(Path.Combine(dir, "frames.svg"), SvgExporter.Export(design));
    }
}
