using System.Text;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class ClipboardTests
{
    static (Design Design, Element Image, Element Text, Guid Asset, Guid Mask) Sample()
    {
        var asset = Guid.NewGuid();
        var mask = Guid.NewGuid();
        var unused = Guid.NewGuid();
        var image = Make.Image(asset, 10, 10, 200, 100);
        ((ImageContent)image.Content).MaskAssetId = mask;
        var text = Make.Text("Hello\nworld");
        var design = Make.Design(image, text, Make.Rect(500, 500, 10, 10));
        design.Assets[asset] = [1, 2, 3];
        design.Assets[mask] = [4, 5];
        design.Assets[unused] = [6];
        return (design, image, text, asset, mask);
    }

    [Fact]
    public void CopyCarriesTheElementsTheirImagesAndTheirText()
    {
        using var env = new TestEnvironment();
        var (design, image, text, asset, mask) = Sample();

        Assert.Null(ElementClipboard.Copy([], design, env.Preferences));
        var contents = ElementClipboard.Copy([image, text], design, env.Preferences)!;
        Assert.Equal("Hello\nworld", contents.Text);

        var payload = ElementClipboard.DecodePayload(contents.Elements)!.Value;
        Assert.Equal([image, text], payload.Elements);
        Assert.Equal(new HashSet<Guid> { asset, mask }, payload.Assets.Keys.ToHashSet());
        Assert.Equal([1, 2, 3], payload.Assets[asset]);
        Assert.Null(ElementClipboard.DecodePayload("not json"u8.ToArray()));
    }

    [Fact]
    public void PastedElementsGetNewIdsAndAreOffsetOverTheOriginals()
    {
        using var env = new TestEnvironment();
        var (design, image, text, asset, _) = Sample();
        var model = env.Model(design);
        var board = new MemoryPasteboard { Elements = ElementClipboard.EncodePayload([image, text], design) };

        Assert.True(ElementClipboard.Paste(model, board));
        Assert.Equal(5, model.Design.Elements.Count);
        var pasted = model.Design.Elements.Skip(3).ToList();
        Assert.DoesNotContain(pasted, e => e.Id == image.Id || e.Id == text.Id);
        Assert.Equal(new RectD(30, 30, 200, 100), pasted[0].Frame);
        Assert.Equal(pasted.Select(e => e.Id).ToHashSet(), model.Selection);
        Assert.Equal("Undo Paste", model.UndoManager.UndoMenuItemTitle);
        Assert.Equal([1, 2, 3], model.Design.Assets[asset]);
    }

    [Fact]
    public void PastingIntoAnotherDesignKeepsPositionsAndBringsTheImages()
    {
        using var env = new TestEnvironment();
        var (design, image, _, asset, mask) = Sample();
        var other = env.Model(Make.Design());
        var board = new MemoryPasteboard { Elements = ElementClipboard.EncodePayload([image], design) };
        ElementClipboard.Paste(other, board);
        Assert.Equal(new RectD(10, 10, 200, 100), other.Design.Elements[0].Frame);
        Assert.True(other.Design.Assets.ContainsKey(asset) && other.Design.Assets.ContainsKey(mask));
    }

    [Fact]
    public void DroppedElementsAreCentredOnThePoint()
    {
        using var env = new TestEnvironment();
        var (design, image, _, _, _) = Sample();
        var model = env.Model(design);
        var board = new MemoryPasteboard { Elements = ElementClipboard.EncodePayload([image], design) };
        ElementClipboard.Paste(model, board, new PointD(600, 700));
        Assert.Equal(new PointD(600, 700), model.Design.Elements[^1].Center);
    }

    [Fact]
    public void OtherAppsContentIsUsedInTheMacOrder()
    {
        using var env = new TestEnvironment();
        env.Importer.Files["/files/a.svg"] = () => FakeImporter.Vector();
        var model = env.Model();

        Assert.True(ElementClipboard.Paste(model, new MemoryPasteboard { Files = ["/files/a.svg"], PlainText = "ignored" }));
        Assert.IsType<VectorContent>(model.Design.Elements[^1].Content);

        Assert.True(ElementClipboard.Paste(model, new MemoryPasteboard { Svg = [7], Image = [8] }));
        Assert.Equal("Pasted SVG", model.Design.Elements[^1].Name);

        Assert.True(ElementClipboard.Paste(model, new MemoryPasteboard { PlainText = "<svg xmlns='…'/>", Image = [8] }));
        Assert.Equal("Pasted SVG", model.Design.Elements[^1].Name);

        Assert.True(ElementClipboard.Paste(model, new MemoryPasteboard { Image = [8], PlainText = "caption" }));
        Assert.Equal("Pasted Image", model.Design.Elements[^1].Name);

        Assert.True(ElementClipboard.Paste(model, new MemoryPasteboard { PlainText = "Just words" }));
        var text = (TextContent)model.Design.Elements[^1].Content;
        Assert.Equal("Just words", text.Text);
        Assert.Equal(TextPreset.All[2].Content.PostScriptName, text.PostScriptName);
        Assert.Null(model.EditingTextId);

        Assert.False(ElementClipboard.Paste(model, new MemoryPasteboard()));
        Assert.False(ElementClipboard.CanPaste(new MemoryPasteboard()));
        Assert.True(ElementClipboard.CanPaste(new MemoryPasteboard { PlainText = "" }));
    }

    [Fact]
    public void DamagedElementPayloadsFallThroughToOtherContent()
    {
        using var env = new TestEnvironment();
        var model = env.Model();
        ElementClipboard.Paste(model, new MemoryPasteboard { Elements = Encoding.UTF8.GetBytes("{\"elements\": [{}]}"), PlainText = "Text" });
        Assert.IsType<TextContent>(model.Design.Elements[^1].Content);
    }

    [Fact]
    public void SidebarDragsBecomeShapesAndText()
    {
        using var env = new TestEnvironment();
        var model = env.Model();
        Assert.Equal("wheelhouse-item:shape:speechBubble", DragPayload.Shape(ShapeKind.SpeechBubble));
        Assert.True(DragPayload.Handle(DragPayload.Shape(ShapeKind.Heart), model, new PointD(200, 200)));
        Assert.Equal(ShapeKind.Heart, ((ShapeContent)model.Design.Elements[^1].Content).ShapeKind);
        Assert.Equal(new PointD(200, 200), model.Design.Elements[^1].Center);

        Assert.True(DragPayload.Handle(DragPayload.Text("brand-serif"), model, new PointD(300, 300)));
        Assert.Equal("Elegant serif", ((TextContent)model.Design.Elements[^1].Content).Text);
        Assert.Null(model.EditingTextId);

        Assert.False(DragPayload.Handle("wheelhouse-item:shape:blob", model, PointD.Zero));
        Assert.False(DragPayload.Handle("wheelhouse-item:nothing", model, PointD.Zero));
        Assert.False(DragPayload.Handle("plain text", model, PointD.Zero));
    }
}
