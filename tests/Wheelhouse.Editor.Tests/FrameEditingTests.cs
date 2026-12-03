using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// Frames in the editor, as on the Mac: adding, restyling and framing photos, putting photos in and
/// taking them out, the inspector's setters with their undo names and coalescing, adjusting the
/// photo on the canvas, turning other elements into frames, and cut lines.
public class FrameEditingTests
{
    static FramePreset P(string id) => FramePreset.Preset(id)!;

    static Element Frame(double x = 100, double y = 100, double w = 400, double h = 400, FrameShapeKind kind = FrameShapeKind.Circle,
                         FramePhoto? photo = null) =>
        new(new RectD(x, y, w, h), new FrameContent(new FrameShape(kind), photo), "Circle Frame");

    static FrameContent F(EditorModel model, Guid id) => (FrameContent)model.Design.FindElement(id)!.Content;

    /// A model with one frame (selected) holding a 200 × 100 photo.
    static (TestEnvironment Env, EditorModel Model, Element Frame) Filled()
    {
        var env = new TestEnvironment();
        var asset = Guid.NewGuid();
        var design = Make.Design(Frame(photo: new FramePhoto(asset, new SizeD(200, 100))));
        design.Assets[asset] = [1, 2, 3];
        var model = env.Model(design);
        var frame = model.Design.Elements[0];
        model.Select(frame.Id);
        return (env, model, frame);
    }

    /// Undoes everything, counting the steps.
    static int UndoAll(EditorModel model)
    {
        int steps = 0;
        while (model.UndoManager.CanUndo)
        {
            model.Undo();
            steps++;
        }
        return steps;
    }

    // MARK: - Adding

    [Fact]
    public void ClickingAPresetAddsAFrameFramesTheSelectedPhotoOrRestylesTheSelectedFrame()
    {
        using var env = new TestEnvironment();
        var model = env.Model();

        // Nothing selected: a new empty frame, 45% of the canvas, in the middle.
        model.AddFrame(P("circle"));
        var added = model.SingleSelection!;
        Assert.Equal(ElementKind.Frame, added.Kind);
        Assert.Equal(new SizeD(486, 486), added.Frame.Size);
        Assert.Equal(new PointD(540, 540), added.Center);
        Assert.Equal("Circle Frame", added.Name);
        Assert.Null(F(model, added.Id).Photo);
        Assert.Equal("Add Frame", model.UndoManager.UndoActionName);
        Assert.Contains("Drop a photo on the frame", model.Toast);

        // A selected photo goes into the frame in its place (one step).
        var asset = Guid.NewGuid();
        var photo = Make.Image(asset, 600, 600, 300, 150);
        photo.Rotation = 10;
        model.Perform("Add", d => d.Elements.Add(photo.Copy()));
        model.Select(photo.Id);
        model.AddFrame(P("square"));
        var framed = model.SingleSelection!;
        Assert.Equal(ElementKind.Frame, framed.Kind);
        Assert.Null(model.Design.FindElement(photo.Id));
        Assert.Equal(asset, F(model, framed.Id).Photo!.AssetId);
        Assert.Equal(photo.Center, framed.Center);
        Assert.Equal(new SizeD(300, 300), framed.Frame.Size);
        Assert.Equal(10, framed.Rotation);
        Assert.Equal("Put Photo in Frame", model.UndoManager.UndoActionName);
        Assert.Contains("Photo framed", model.Toast);
        Assert.Equal(1, model.Design.Elements.Count(e => e.Kind == ElementKind.Frame && F(model, e.Id).Photo is not null));

        // A selected frame is restyled: the photo, centre and longer side stay; a default name follows the shape.
        model.AddFrame(P("instant-caption"));
        var restyled = model.SingleSelection!;
        Assert.Equal(framed.Id, restyled.Id);
        Assert.Equal(asset, F(model, restyled.Id).Photo!.AssetId);
        Assert.NotNull(F(model, restyled.Id).Mat?.Caption);
        Assert.Equal(300, Math.Max(restyled.Frame.Width, restyled.Frame.Height), 6);
        Assert.Equal(framed.Center.X, restyled.Center.X, 6);
        Assert.Equal(framed.Center.Y, restyled.Center.Y, 6);
        Assert.Equal("Change Frame", model.UndoManager.UndoActionName);
        Assert.Equal(F(model, restyled.Id).DefaultName, restyled.Name);

        // Dragging one in always adds, even with a frame selected.
        model.AddFrame(P("heart"), new PointD(200, 200));
        Assert.Equal(new PointD(200, 200), model.SingleSelection!.Center);
        Assert.Equal(3, model.Design.Elements.Count);

        Assert.Equal(4 + 1, UndoAll(model)); // Add Frame, Add, Put Photo in Frame, Change Frame, Add Frame
        Assert.Empty(model.Design.Elements);
    }

    [Fact]
    public void NewFramesUseFacesThisPcHas()
    {
        using var env = new TestEnvironment();
        env.Text.InstalledFamilies.UnionWith(["Impact", "Ink Free"]);
        var model = env.Model();
        model.AddFrame(P("letters"));
        var letters = F(model, model.SingleSelection!.Id).Shape;
        Assert.Equal(FrameShapeKind.Text, letters.Kind);
        Assert.Equal(EditorModel.WindowsLettersFamily, letters.FontFamily);

        model.DeselectAll();
        model.AddFrame(P("instant-caption"));
        var caption = F(model, model.SingleSelection!.Id).Mat!.Caption!;
        Assert.Equal(EditorModel.WindowsCaptionFamily, caption.FontFamily);
        Assert.Equal("InkFree", caption.PostScriptName);

        // Where the Mac's faces are installed, they stay.
        env.Text.InstalledFamilies.UnionWith([FrameShape.DefaultTextFamily, FrameCaption.DefaultFontFamily]);
        var mac = EditorModel.ForThisPc(P("instant-caption").Content(new SizeD(300, 360)), env.Text);
        Assert.Equal(FrameCaption.DefaultFontFamily, mac.Mat!.Caption!.FontFamily);
    }

    // MARK: - Photos in and out

    [Fact]
    public void PhotosGoInAreReplacedDetachedAndRemoved()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Make.Design(Frame(), Make.Image(Guid.NewGuid(), 600, 600)));
        var frame = model.Design.Elements[0];
        var image = model.Design.Elements[1];

        // Put Photo in Frame wants a photo and a frame together.
        model.Select(frame.Id);
        model.PutSelectedImageInFrame();
        Assert.Contains("Select a photo and a frame together", model.Toast);
        Assert.False(model.UndoManager.CanUndo);

        model.Selection = new HashSet<Guid> { frame.Id, image.Id };
        Assert.Equal((image.Id, frame.Id), (model.ImageAndFrameSelected!.Value.Image.Id, model.ImageAndFrameSelected!.Value.Frame.Id));
        model.PutSelectedImageInFrame();
        Assert.Null(model.Design.FindElement(image.Id));
        Assert.Equal(((ImageContent)image.Content).AssetId, F(model, frame.Id).Photo!.AssetId);
        Assert.Equal([frame.Id], model.Selection);
        Assert.Equal("Put Photo in Frame", model.UndoManager.UndoActionName);

        // A file replaces it; files that aren't photos don't.
        var path = env.PathFor("beach.jpg");
        File.WriteAllBytes(path, [9, 9, 9]);
        Assert.True(model.PutPhoto(path, frame.Id));
        Assert.Equal("Replace Photo", model.UndoManager.UndoActionName);
        var replaced = F(model, frame.Id).Photo!;
        Assert.Equal(new SizeD(200, 100), replaced.PixelSize);
        Assert.Equal([9, 9, 9], model.Design.Assets[replaced.AssetId]);
        var svg = env.PathFor("logo.svg");
        File.WriteAllText(svg, "<svg/>");
        Assert.False(model.PutPhoto(svg, frame.Id));
        Assert.False(model.PutPhoto(env.PathFor("missing.png"), frame.Id));
        Assert.True(EditorModel.IsPhotoFile("a.HEIC") && EditorModel.IsPhotoFile("b.webp") && !EditorModel.IsPhotoFile("c.pdf"));

        // Detach puts it back on the page as an image just above the empty frame, selected.
        model.DetachPhoto(frame.Id);
        Assert.Equal("Detach Photo", model.UndoManager.UndoActionName);
        Assert.Null(F(model, frame.Id).Photo);
        var detached = model.SingleSelection!;
        Assert.Equal(ElementKind.Image, detached.Kind);
        Assert.Equal(replaced.AssetId, ((ImageContent)detached.Content).AssetId);
        Assert.Equal(model.Design.IndexOf(frame.Id) + 1, model.Design.IndexOf(detached.Id));
        model.Undo();
        Assert.NotNull(F(model, frame.Id).Photo);

        model.RemovePhoto(frame.Id);
        Assert.Equal("Remove Photo", model.UndoManager.UndoActionName);
        Assert.Null(F(model, frame.Id).Photo);

        // Choosing a photo goes through the window's dialog, and not for locked frames.
        var asked = new List<Guid>();
        model.CanvasCommands.ChoosePhotoForFrame = asked.Add;
        model.ChoosePhoto(frame.Id);
        model.Update(frame.Id, "Lock", e => e.IsLocked = true);
        model.ChoosePhoto(frame.Id);
        Assert.Equal([frame.Id], asked);
        Assert.False(model.PutPhoto([1], frame.Id));
    }

    [Fact]
    public void PastedBitmapsGoIntoFramesAndEmptyDataIsRefused()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Make.Design(Frame()));
        var frame = model.Design.Elements[0];
        Assert.False(model.PutPhoto([], frame.Id));
        Assert.True(model.PutPhoto([4, 5], frame.Id));
        Assert.Equal("Put Photo in Frame", model.UndoManager.UndoActionName);
        Assert.Equal(new SizeD(200, 100), F(model, frame.Id).Photo!.PixelSize);
    }

    // MARK: - Shape

    [Fact]
    public void ChangingTheShapeAddsAndRemovesDeviceBodiesAndRenames()
    {
        var (env, model, frame) = Filled();
        using var _ = env;
        model.SetFrameKind(FrameShapeKind.Phone);
        var phone = F(model, frame.Id);
        Assert.Equal(FrameShapeKind.Phone, phone.Shape.Kind);
        Assert.Equal(RGBAColor.FromHex("#1c1c1e"), phone.Mat!.Color);
        Assert.Equal(4, phone.Mat.Margin);
        Assert.Equal("Phone Frame", model.SingleSelection!.Name);
        Assert.NotNull(phone.Photo);
        Assert.Equal("Frame Shape", model.UndoManager.UndoActionName);

        // From one device to another the body stays; film starts with a wider one.
        model.SetFrameKind(FrameShapeKind.Film);
        Assert.Equal(4, F(model, frame.Id).Mat!.Margin);
        model.SetFrameMat(false);
        Assert.Equal("Remove Mat", model.UndoManager.UndoActionName);
        model.SetFrameKind(FrameShapeKind.Rectangle);
        model.SetFrameKind(FrameShapeKind.Film);
        Assert.Equal(7, F(model, frame.Id).Mat!.Margin);

        // Back to a plain shape, the body goes.
        model.SetFrameKind(FrameShapeKind.Heart);
        Assert.Null(F(model, frame.Id).Mat);
        Assert.Equal("Heart Frame", model.SingleSelection!.Name);

        // A name the user chose stays.
        model.Update(frame.Id, "Rename", e => e.Name = "Holiday");
        model.SetFrameKind(FrameShapeKind.Star);
        Assert.Equal("Holiday", model.SingleSelection!.Name);

        // A mat on a device is its body.
        model.SetFrameKind(FrameShapeKind.Tablet);
        model.SetFrameMat(false);
        model.SetFrameMat(true);
        Assert.Equal(RGBAColor.FromHex("#1c1c1e"), F(model, frame.Id).Mat!.Color);
        Assert.Equal("Add Mat", model.UndoManager.UndoActionName);
    }

    [Fact]
    public void ShapeControlsCoalesceAndLettersKeepTheirText()
    {
        var (env, model, frame) = Filled();
        using var _ = env;
        model.SetFrameKind(FrameShapeKind.Star);
        int points = F(model, frame.Id).Shape.Count;
        model.SetFrameShapeValue(7, FrameControl.Count);
        model.SetFrameShapeValue(8, FrameControl.Count);
        Assert.Equal(8, F(model, frame.Id).Shape.Count);
        Assert.Equal("Frame Shape", model.UndoManager.UndoActionName);
        // Dragging the slider is one step.
        model.Undo();
        Assert.Equal(points, F(model, frame.Id).Shape.Count);
        Assert.Equal(FrameShapeKind.Star, F(model, frame.Id).Shape.Kind);

        model.SetFrameKind(FrameShapeKind.Rectangle);
        model.SetFrameShapeValue((int)FrameCorners.Notch, FrameControl.Corners);
        Assert.Equal(FrameCorners.Notch, F(model, frame.Id).Shape.Corners);

        model.SetFrameKind(FrameShapeKind.Blob);
        long seed = F(model, frame.Id).Shape.Seed;
        model.ShuffleFrameShape();
        Assert.Equal("Shuffle Shape", model.UndoManager.UndoActionName);
        Assert.InRange(F(model, frame.Id).Shape.Seed, 1, 99_999);
        model.Undo();
        Assert.Equal(seed, F(model, frame.Id).Shape.Seed);

        model.SetFrameKind(FrameShapeKind.Text);
        model.SetFrameLetters("JOY\n");
        Assert.Equal("JOY", F(model, frame.Id).Shape.Text);
        Assert.Equal("Frame Letters", model.UndoManager.UndoActionName);
        model.SetFrameLetters("   ");
        Assert.Equal("JOY", F(model, frame.Id).Shape.Text);
        model.SetFrameFont("Arial");
        Assert.Equal(("Arial", "Arial-Bold"), (F(model, frame.Id).Shape.FontFamily, F(model, frame.Id).Shape.PostScriptName));
        Assert.Equal("Frame Font", model.UndoManager.UndoActionName);
        model.SetFrameFace("Arial");
        Assert.Equal("Arial", F(model, frame.Id).Shape.PostScriptName);
    }

    // MARK: - Border, mat and caption

    [Fact]
    public void BorderSettersUseTheMacsUndoNamesAndCoalesceSliders()
    {
        var (env, model, frame) = Filled();
        using var _ = env;
        model.SetFrameBorder(true);
        var border = F(model, frame.Id).Border!;
        Assert.Equal(RGBAColor.White, border.Color);
        Assert.Equal(12, border.Width); // 3% of 400
        Assert.Equal("Add Border", model.UndoManager.UndoActionName);
        Assert.Equal(80, EditorModel.MaxBorderWidth(model.SingleSelection!));

        // Slider drags fold into one step (until they pause for 1.5 s).
        model.SetFrameBorderWidth(14);
        long token = model.UndoManager.StateToken;
        model.SetFrameBorderWidth(16);
        Assert.Equal(token, model.UndoManager.StateToken);
        Assert.Equal("Border Thickness", model.UndoManager.UndoActionName);
        env.Clock.Advance(2);
        model.SetFrameBorderWidth(18);
        Assert.NotEqual(token, model.UndoManager.StateToken);
        model.Undo();
        Assert.Equal(16, F(model, frame.Id).Border!.Width);
        model.Undo();
        Assert.Equal(12, F(model, frame.Id).Border!.Width);
        model.Redo();
        model.Redo();
        Assert.Equal(18, F(model, frame.Id).Border!.Width);

        var orange = RGBAColor.BrandOrange;
        model.SetFrameBorderColor(orange);
        token = model.UndoManager.StateToken;
        model.SetFrameBorderColor(orange.WithAlpha(0.5));
        Assert.Equal(token, model.UndoManager.StateToken);
        Assert.Equal("Border Colour", model.UndoManager.UndoActionName);
        model.SetFrameBorderStyle(FrameBorderStyle.Double);
        Assert.Equal("Border Style", model.UndoManager.UndoActionName);
        model.SetFrameBorderPosition(FrameBorderPosition.Outside);
        Assert.Equal("Border Position", model.UndoManager.UndoActionName);
        Assert.Equal(new FrameBorder(orange.WithAlpha(0.5), 18, FrameBorderPosition.Outside, FrameBorderStyle.Double), F(model, frame.Id).Border);

        model.SetFrameBorder(false);
        Assert.Null(F(model, frame.Id).Border);
        Assert.Equal("Remove Border", model.UndoManager.UndoActionName);
    }

    [Fact]
    public void MatAndCaptionSettersClampAndMakeRoomForTheCaption()
    {
        var (env, model, frame) = Filled();
        using var _ = env;
        model.SetFrameMat(true);
        Assert.Equal(new FrameMat(), F(model, frame.Id).Mat);
        model.SetFrameMatMargin(99);
        Assert.Equal(FrameMat.MaxMargin, F(model, frame.Id).Mat!.Margin);
        Assert.Equal("Mat Width", model.UndoManager.UndoActionName);
        model.SetFrameMatBottom(75);
        Assert.Equal(FrameMat.MaxBottom, F(model, frame.Id).Mat!.Bottom);
        Assert.Equal("Mat Bottom", model.UndoManager.UndoActionName);
        model.SetFrameMatColor(RGBAColor.Black);
        Assert.Equal("Mat Colour", model.UndoManager.UndoActionName);
        model.SetFrameMatWindow(FrameShapeKind.Arch);
        Assert.Equal(FrameShapeKind.Arch, F(model, frame.Id).Mat!.Window!.Kind);
        Assert.Equal("Window Shape", model.UndoManager.UndoActionName);
        model.SetFrameMatWindow(null);
        Assert.Null(F(model, frame.Id).Mat!.Window);
        model.SetFrameMatLiner(true);
        Assert.Equal(RGBAColor.FromHex("#2c3e50"), F(model, frame.Id).Mat!.Liner);
        Assert.Equal("Add Liner", model.UndoManager.UndoActionName);
        model.SetFrameMatLinerColor(RGBAColor.White);
        Assert.Equal("Liner Colour", model.UndoManager.UndoActionName);

        // Typing a caption is one step, and makes room at the bottom.
        model.SetFrameMatBottom(0);
        model.SetFrameCaption("S");
        long token = model.UndoManager.StateToken;
        model.SetFrameCaption("Su");
        model.SetFrameCaption("Summer");
        Assert.Equal(token, model.UndoManager.StateToken);
        Assert.Equal("Caption", model.UndoManager.UndoActionName);
        var mat = F(model, frame.Id).Mat!;
        Assert.Equal("Summer", mat.Caption!.Text);
        Assert.Equal(18, mat.Bottom);
        model.Undo();
        Assert.Equal((null, 0.0), (F(model, frame.Id).Mat!.Caption, F(model, frame.Id).Mat!.Bottom));
        model.Redo();

        model.SetFrameCaptionFont("SegoePrint");
        Assert.Equal(("Segoe Print", "SegoePrint"), (F(model, frame.Id).Mat!.Caption!.FontFamily, F(model, frame.Id).Mat!.Caption!.PostScriptName));
        Assert.Equal("Caption Font", model.UndoManager.UndoActionName);
        model.SetFrameCaptionFont("NotAFont");
        Assert.Equal("SegoePrint", F(model, frame.Id).Mat!.Caption!.PostScriptName);
        model.SetFrameCaptionSize(500);
        Assert.Equal(FrameCaption.MaxSize, F(model, frame.Id).Mat!.Caption!.Size);
        Assert.Equal("Caption Size", model.UndoManager.UndoActionName);
        model.SetFrameCaptionColor(RGBAColor.BrandBlue);
        Assert.Equal("Caption Colour", model.UndoManager.UndoActionName);

        model.SetFrameCaption("");
        Assert.Null(F(model, frame.Id).Mat!.Caption);
        model.SetFrameMat(false);
        Assert.Null(F(model, frame.Id).Mat);
    }

    [Fact]
    public void FinishingTouchesAndSwatches()
    {
        var (env, model, frame) = Filled();
        using var _ = env;
        model.SetFrameFill(EditorModel.DefaultFrameFill);
        Assert.Equal("Frame Colour", model.UndoManager.UndoActionName);
        model.SetFrameVignette(150);
        Assert.Equal(100, F(model, frame.Id).Vignette);
        Assert.Equal("Vignette", model.UndoManager.UndoActionName);
        model.SetFrameAccent(FrameAccentStyle.Tape);
        Assert.Equal("Accent", model.UndoManager.UndoActionName);
        model.SetFrameAccentColor(RGBAColor.BrandOrange);
        Assert.Equal("Accent Colour", model.UndoManager.UndoActionName);
        model.SetFrameAccent(FrameAccentStyle.Tape); // the same style keeps its colour
        Assert.Equal(RGBAColor.BrandOrange, F(model, frame.Id).Accent!.Color);
        model.SetFrameAccent(null);
        Assert.Equal("Remove Accent", model.UndoManager.UndoActionName);

        // A swatch colours the mat, else the border, else the fill; and they're colours in use.
        model.ApplySwatch(RGBAColor.Black);
        Assert.Equal(RGBAColor.Black, F(model, frame.Id).Fill);
        model.SetFrameBorder(true);
        model.ApplySwatch(RGBAColor.BrandBlue);
        Assert.Equal(RGBAColor.BrandBlue, F(model, frame.Id).Border!.Color);
        model.SetFrameMat(true);
        model.ApplySwatch(RGBAColor.BrandOrange);
        Assert.Equal(RGBAColor.BrandOrange, F(model, frame.Id).Mat!.Color);
        Assert.Contains(RGBAColor.BrandBlue, model.ColorsInUse);
        Assert.Contains(RGBAColor.Black, model.ColorsInUse);
    }

    // MARK: - Photo placement

    [Fact]
    public void PhotoFitZoomAnchorTurnFlipAndReset()
    {
        var (env, model, frame) = Filled();
        using var _ = env;
        FramePhoto Photo() => F(model, frame.Id).Photo!;

        model.SetFramePhotoZoom(2.5);
        Assert.Equal(2.5, Photo().Zoom);
        Assert.Equal("Zoom Photo", model.UndoManager.UndoActionName);
        model.SetFramePhotoZoom(50);
        Assert.Equal(FramePhoto.MaxZoom, Photo().Zoom);
        model.ZoomFramePhoto(0.01);
        Assert.Equal(FramePhoto.MinZoom, Photo().Zoom);

        model.SetFramePhotoFit(FramePhotoFit.Fit);
        Assert.Equal((FramePhotoFit.Fit, 1.0), (Photo().Fit, Photo().Zoom));
        Assert.Equal("Fit in Frame", model.UndoManager.UndoActionName);
        model.SetFramePhotoFit(FramePhotoFit.Fill);
        Assert.Equal("Fill Frame", model.UndoManager.UndoActionName);

        model.AnchorFramePhoto(0, 1);
        Assert.Equal((0.0, 1.0), (Photo().FocusX, Photo().FocusY));
        Assert.Equal("Position Photo", model.UndoManager.UndoActionName);
        model.RotateFramePhoto();
        model.RotateFramePhoto();
        Assert.Equal(2, Photo().QuarterTurns);
        Assert.Equal("Rotate Photo", model.UndoManager.UndoActionName);
        model.FlipFramePhoto(horizontal: true);
        Assert.True(Photo().FlipX);
        Assert.Equal("Flip Photo Horizontally", model.UndoManager.UndoActionName);
        model.FlipFramePhoto(horizontal: false);
        Assert.True(Photo().FlipY);
        Assert.Equal("Flip Photo Vertically", model.UndoManager.UndoActionName);

        model.SetFramePhotoZoom(3);
        model.ResetFramePhoto();
        Assert.Equal("Reset Photo", model.UndoManager.UndoActionName);
        var reset = Photo();
        Assert.Equal((1.0, 0.5, 0.5, false, false, 0), (reset.Zoom, reset.FocusX, reset.FocusY, reset.FlipX, reset.FlipY, reset.QuarterTurns));
        Assert.Equal(FramePhotoFit.Fill, reset.Fit);

        // A 200 px photo across a 400 px frame is enlarged, which the inspector warns about.
        var quality = model.PhotoQuality(model.SingleSelection!)!.Value;
        Assert.True(quality.IsLow);
        Assert.StartsWith("Enlarged to", quality.Text);
    }

    [Fact]
    public void AdjustModeFollowsTheSelectionAndNudgesTheWayThePageGoes()
    {
        var (env, model, frame) = Filled();
        using var _ = env;
        model.BeginAdjustingFrame(frame.Id);
        Assert.Equal(frame.Id, model.AdjustingFrameId);
        Assert.Contains("Press Enter when done", model.Toast);

        // The 200 × 100 photo fills the 400 × 400 circle as 800 × 400, so it can slide sideways.
        var box = FrameGeometry.LayoutFor(F(model, frame.Id), frame.Frame.Size).WindowBox;
        var before = FrameGeometry.PhotoRect(F(model, frame.Id).Photo!, box);
        model.NudgeFramePhoto(10, 0);
        model.NudgeFramePhoto(10, 0);
        var after = FrameGeometry.PhotoRect(F(model, frame.Id).Photo!, box);
        Assert.Equal(before.X + 20, after.X, 6);
        Assert.Equal("Move Photo", model.UndoManager.UndoActionName);
        model.Undo();
        Assert.Equal(before.X, FrameGeometry.PhotoRect(F(model, frame.Id).Photo!, box).X, 6);

        // On a frame flipped left to right, a nudge to the right still moves the photo right on the page.
        model.Update(frame.Id, "Flip", e => e.FlipX = true);
        model.BeginAdjustingFrame(frame.Id);
        model.NudgeFramePhoto(10, 0);
        Assert.Equal(before.X - 10, FrameGeometry.PhotoRect(F(model, frame.Id).Photo!, box).X, 6);

        // Selecting something else, emptying or locking the frame ends adjusting.
        model.DeselectAll();
        Assert.Null(model.AdjustingFrameId);
        model.BeginAdjustingFrame(frame.Id);
        model.RemovePhoto(frame.Id);
        Assert.Null(model.AdjustingFrameId);
        Assert.Null(model.AdjustingFrame);
        model.BeginAdjustingFrame(frame.Id);
        Assert.Null(model.AdjustingFrameId); // nothing to adjust in an empty frame
    }

    // MARK: - Turning into frames and cut lines

    [Fact]
    public void ShapesLogosTextAndPhotosTurnIntoFrames()
    {
        using var env = new TestEnvironment();
        var star = new Element(new RectD(100, 100, 300, 300), new ShapeContent(ShapeKind.Star) { Fill = RGBAColor.BrandOrange }, "Star");
        var text = Make.Text("Hi", 100, 500);
        var photo = Make.Image(Guid.NewGuid(), 600, 100);
        var line = new Element(new RectD(600, 600, 200, 0), new ShapeContent(ShapeKind.Line), "Line");
        var model = env.Model(Make.Design(star, text, photo, line));

        model.Select(line.Id);
        Assert.False(model.CanTurnIntoFrame);
        model.TurnSelectionIntoFrame();
        Assert.Contains("Select a shape, logo, text or photo", model.Toast);

        model.Select(star.Id);
        Assert.True(model.CanTurnIntoFrame);
        model.TurnSelectionIntoFrame();
        var starFrame = F(model, star.Id);
        Assert.Equal(FrameShapeKind.Custom, starFrame.Shape.Kind);
        Assert.Equal(RGBAColor.BrandOrange, starFrame.Fill);
        Assert.Equal("Star Frame", model.SingleSelection!.Name);
        Assert.Equal("Turn into Frame", model.UndoManager.UndoActionName);
        Assert.Equal(0, model.Design.IndexOf(star.Id));

        model.Select(text.Id);
        model.TurnSelectionIntoFrame();
        Assert.Equal((FrameShapeKind.Text, "Hi"), (F(model, text.Id).Shape.Kind, F(model, text.Id).Shape.Text));

        model.Select(photo.Id);
        model.TurnSelectionIntoFrame();
        Assert.Equal(((ImageContent)photo.Content).AssetId, F(model, photo.Id).Photo!.AssetId);
        Assert.Equal("Photo Frame", model.SingleSelection!.Name);
        Assert.Contains("try a shape in the Frames panel", model.Toast);

        // Frames aren't turned into frames again.
        Assert.False(model.CanTurnIntoFrame);
        model.Undo();
        Assert.Equal(ElementKind.Image, model.Design.FindElement(photo.Id)!.Kind);
    }

    [Fact]
    public void CutLinesAreHairlinesOnTop()
    {
        var (env, model, frame) = Filled();
        using var _ = env;
        model.AddCutLine();
        var line = model.Design.Elements[^1];
        Assert.Equal("Cut Line", line.Name);
        Assert.Equal("Add Cut Line", model.UndoManager.UndoActionName);
        var stroke = ((VectorContent)line.Content).Paths[0].Stroke!;
        Assert.Equal(1, stroke.Width); // 1 px on a px design
        Assert.Equal(FrameConversion.CutLineColor, stroke.Color);
        Assert.Contains("Cut line added", model.Toast);

        // On a print design it is 0.1 mm, and a mat's window gets its own.
        model.Select(frame.Id);
        model.SetFrameMat(true);
        model.Perform("Unit", d => d.Unit = MeasurementUnit.Mm);
        model.AddCutLine(window: true);
        var window = model.Design.Elements[^1];
        Assert.Equal("Window Cut Line", window.Name);
        Assert.Equal("Add Window Cut Line", model.UndoManager.UndoActionName);
        Assert.Equal(MeasurementUnit.Mm.ToPixels(0.1), ((VectorContent)window.Content).Paths[0].Stroke!.Width, 6);
    }

    // MARK: - Panels

    [Fact]
    public void FramesPanelGroupsSearchesAndExplainsWhatAClickDoes()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Make.Design(Make.Image(Guid.NewGuid(), 100, 100)));
        var panel = new FramesPanelViewModel(model);
        Assert.Equal(FramePreset.All.Count, panel.ResultCount);
        Assert.Equal(77, panel.ResultCount);
        Assert.All(panel.Groups.SelectMany(g => g.Tiles), t => Assert.Equal($"{t.Name} frame", t.AccessibleName));
        Assert.Equal(DragPayload.Frame("circle"), panel.Groups[0].Tiles.Single(t => t.Preset.Id == "circle").Payload);
        Assert.StartsWith("Click a frame to add it", panel.Hint);

        panel.SearchText = "phone";
        Assert.True(panel.HasResults);
        Assert.Contains(panel.Groups.SelectMany(g => g.Tiles), t => t.Preset.Id == "phone");
        panel.SearchText = "zzzz";
        Assert.False(panel.HasResults);
        Assert.Equal("No frames match “zzzz”.", panel.NoResultsText);
        panel.SearchText = "";

        model.Select(model.Design.Elements[0].Id);
        Assert.Equal("Click a frame to put the selected photo in it.", panel.Hint);
        Assert.True(panel.CanTurnIntoFrame);
        Assert.True(panel.TurnIntoFrameCommand.CanExecute(null));
        panel.AddCommand.Execute(panel.Groups[0].Tiles[0]);
        Assert.Equal(ElementKind.Frame, model.SingleSelection!.Kind);
        Assert.StartsWith("Click a frame to restyle the selected one", panel.Hint);
        Assert.False(panel.TurnIntoFrameCommand.CanExecute(null));
    }

    [Fact]
    public void FramePreviewsDrawEveryPresetWithTheSampleLandscape()
    {
        Assert.NotEmpty(FramePreviews.SamplePhoto);
        foreach (var preset in FramePreset.All)
        {
            var image = FramePreviews.Image(preset, 1, new FakeTextMetrics());
            Assert.NotNull(image);
            Assert.Equal((120, 84), (image!.Width, image.Height));
        }
        Assert.Same(FramePreviews.Image(P("circle"), 1), FramePreviews.Image(P("circle"), 1));
    }

    [Fact]
    public void FrameInspectorShowsTheSelectedFrame()
    {
        var (env, model, frame) = Filled();
        using var _ = env;
        var inspector = new InspectorViewModel(model, fonts: new FakeFontCatalog());
        Assert.True(inspector.ShowFrame);
        Assert.False(inspector.ShowVector);
        Assert.Equal(InspectorSections.Header | InspectorSections.Frame | InspectorSections.Arrange | InspectorSections.Effects,
                     InspectorLayout.For([model.SingleSelection!]));
        var vm = inspector.Frame;
        Assert.True(vm.HasPhoto);
        Assert.False(vm.IsEmpty);
        Assert.Equal("Adjust", vm.AdjustTitle);
        Assert.Equal(100, vm.Zoom);
        Assert.Equal(9, vm.Anchors.Count);
        Assert.Equal("Photo position Middle", vm.Anchors.Single(a => a.IsOn).AccessibleName);
        Assert.Equal("Frame shape: Circle", vm.ShapeLabel);
        Assert.True(vm.IsQualityLow);

        vm.AdjustCommand.Execute(null);
        Assert.Equal(frame.Id, model.AdjustingFrameId);
        Assert.Equal("Done", vm.AdjustTitle);
        vm.AdjustCommand.Execute(null);
        Assert.Null(model.AdjustingFrameId);

        vm.Zoom = 250;
        Assert.Equal(2.5, F(model, frame.Id).Photo!.Zoom);
        vm.AnchorCommand.Execute(vm.Anchors[0]);
        Assert.Equal("Photo position Top left", vm.Anchors.Single(a => a.IsOn).AccessibleName);
        vm.ShapeKind = FrameShapeKind.Rectangle;
        Assert.True(vm.HasCorners && vm.HasRoundness && !vm.HasCount);
        vm.CornersCommand.Execute(FrameCorners.Cut);
        Assert.True(vm.IsCutCorners);
        Assert.Equal("Corner size", vm.RoundnessLabel);
        vm.HasBorder = true;
        Assert.True(vm.IsInsideBorder && vm.IsSolidBorder);
        vm.BorderPositionCommand.Execute(FrameBorderPosition.Outside);
        Assert.True(vm.IsOutsideBorder);
        vm.HasMat = true;
        Assert.Equal("Mat & caption", vm.MatTitle);
        Assert.True(vm.HasCardMat);
        vm.Caption = "Hello";
        Assert.True(vm.HasCaption);
        Assert.Contains(vm.CaptionFonts, f => f.Face == vm.CaptionFont?.Face);
        vm.MatWindow = FrameInspectorViewModel.WindowKinds.Single(w => w.Kind == FrameShapeKind.Circle);
        Assert.Equal(FrameShapeKind.Circle, F(model, frame.Id).Mat!.Window!.Kind);
        vm.AccentCommand.Execute("corners");
        Assert.True(vm.HasCornerAccent);
        Assert.Equal("Corner colour", vm.AccentColorLabel);

        vm.ShapeKind = FrameShapeKind.Phone;
        Assert.Equal("Body", vm.MatTitle);
        Assert.False(vm.HasCardMat);

        vm.RemovePhotoCommand.Execute(null);
        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.Anchors);
        Assert.Contains(FrameInspectorViewModel.Kinds, k => k.Kind == FrameShapeKind.Phone && k.Group.Length > 0);
        Assert.Equal(FrameShapeKindExtensions.AllCases.Count(k => k != FrameShapeKind.Custom), FrameInspectorViewModel.Kinds.Count);
        inspector.Dispose();
    }
}
