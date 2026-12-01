using SkiaSharp;
using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class PanelLayersTests
{
    static (TestEnvironment Env, EditorModel Model, LayersPanelModel Layers, Element[] Elements) Setup()
    {
        var env = new TestEnvironment();
        var elements = new[] { Make.Rect(0, 0, 10, 10, "Bottom"), Make.Rect(0, 0, 20, 10, "Middle"), Make.Text("Top") };
        var model = env.Model(Make.Design(elements));
        return (env, model, new LayersPanelModel(model, renderInBackground: false), elements);
    }

    [Fact]
    public void RowsListTheTopMostLayerFirstAndStayTheSameObjects()
    {
        var (env, model, layers, elements) = Setup();
        using var _ = env;
        Assert.Equal(["Top", "Middle", "Bottom"], layers.Items.Select(i => i.Name));
        Assert.Equal(ElementKind.Text, layers.Items[0].Kind);
        var middle = layers.Items[1];

        model.Rename(elements[1].Id, "Renamed");
        Assert.Same(middle, layers.Items[1]);
        Assert.Equal("Renamed", middle.Name);
        Assert.Equal("Hide Renamed", middle.HideLabel);

        model.Select(elements[0].Id);
        model.Arrange(ArrangeOrder.Front);
        Assert.Equal(["Bottom", "Top", "Renamed"], layers.Items.Select(i => i.Name));
        Assert.Same(middle, layers.Items[2]);

        model.DeleteSelection();
        Assert.Equal(["Top", "Renamed"], layers.Items.Select(i => i.Name));
        Assert.False(layers.IsEmpty);
        model.SelectAll();
        model.DeleteSelection();
        Assert.True(layers.IsEmpty);
    }

    [Fact]
    public void SelectionFollowsTheEditorBothWays()
    {
        var (env, model, layers, elements) = Setup();
        using var _ = env;
        layers.Select([elements[0].Id, elements[2].Id]);
        Assert.True(model.Selection.SetEquals([elements[0].Id, elements[2].Id]));
        Assert.Equal([true, false, true], layers.Items.Select(i => i.IsSelected));
        Assert.Equal([0, 2], layers.RowsOf(model.Selection));

        model.Select(elements[1].Id);
        Assert.Equal([false, true, false], layers.Items.Select(i => i.IsSelected));
    }

    [Fact]
    public void RowStateAndLabelsMirrorTheMac()
    {
        var (env, model, layers, elements) = Setup();
        using var _ = env;
        var top = layers.Items[0];
        Assert.Equal("Lock Top", top.LockLabel);
        Assert.Equal("Hide Top", top.HideLabel);
        Assert.Equal("Top, text", top.AccessibleName);
        layers.ToggleLocked(top.Id);
        layers.ToggleHidden(top.Id);
        Assert.True(top.IsLocked);
        Assert.True(top.IsHidden);
        Assert.Equal("Unlock", top.LockTitle);
        Assert.Equal("Unlock Top", top.LockLabel);
        Assert.Equal("Show Top", top.HideLabel);
        Assert.Equal("Top, text, hidden, locked", top.AccessibleName);
        Assert.Equal("Undo Show/Hide", model.UndoManager.UndoMenuItemTitle);

        layers.BeginRename(top.Id);
        Assert.True(top.IsRenaming);
        Assert.Equal("Top", top.RenameText);
        layers.BeginRename(layers.Items[1].Id);
        Assert.False(top.IsRenaming);
        layers.CancelRename(layers.Items[1].Id);
        layers.BeginRename(top.Id);
        top.RenameText = "Headline";
        layers.CommitRename(top.Id);
        Assert.False(top.IsRenaming);
        Assert.Equal("Headline", top.Name);
        Assert.Equal("Undo Rename", model.UndoManager.UndoMenuItemTitle);
        layers.CommitRename(top.Id); // already closed: nothing happens

        layers.Rename(top.Id, "  Title ");
        Assert.Equal("Title", top.Name);
        layers.Rename(top.Id, "   ");
        Assert.Equal("Title", top.Name);
    }

    [Fact]
    public void ContextMenuActionsUseTheSelectionWhenTheRowIsPartOfIt()
    {
        var (env, model, layers, elements) = Setup();
        using var _ = env;
        model.Selection = new HashSet<Guid> { elements[0].Id, elements[1].Id };
        layers.Duplicate(elements[0].Id);
        Assert.Equal(5, model.Design.Elements.Count);

        layers.Delete(elements[2].Id); // not selected: just that row
        Assert.Equal(4, model.Design.Elements.Count);
        Assert.Null(model.Design.FindElement(elements[2].Id));
    }

    [Fact]
    public void DraggingRowsReordersLikeTheMacList()
    {
        var (env, model, layers, elements) = Setup();
        using var _ = env;
        // Drag "Bottom" (row 2) above "Top" (row 0).
        layers.Move([2], 0);
        Assert.Equal(["Bottom", "Top", "Middle"], layers.Items.Select(i => i.Name));
        Assert.Equal("Undo Reorder Layers", model.UndoManager.UndoMenuItemTitle);
        model.Undo();
        Assert.Equal(["Top", "Middle", "Bottom"], layers.Items.Select(i => i.Name));

        // Dropping a row onto its own place records nothing (so Redo is still available).
        layers.Move([1], 1);
        layers.Move([1], 2);
        Assert.True(model.UndoManager.CanRedo);
        Assert.Equal(["Top", "Middle", "Bottom"], layers.Items.Select(i => i.Name));

        // Two rows dragged to the bottom.
        layers.Move([0, 1], 3);
        Assert.Equal(["Bottom", "Top", "Middle"], layers.Items.Select(i => i.Name));
    }

    [Fact]
    public void DropRowsAreAboveOrBelowTheTarget()
    {
        Assert.Equal(2, LayersPanelModel.DropRow(2, lowerHalf: false, rowCount: 5));
        Assert.Equal(3, LayersPanelModel.DropRow(2, lowerHalf: true, rowCount: 5));
        Assert.Equal(5, LayersPanelModel.DropRow(-1, lowerHalf: false, rowCount: 5));
        Assert.Equal(5, LayersPanelModel.DropRow(4, lowerHalf: true, rowCount: 5));
    }

    [Fact]
    public void KeyboardReorderMovesTheSelectionThroughTheStack()
    {
        var (env, model, layers, elements) = Setup();
        using var _ = env;
        model.Select(elements[0].Id);
        layers.MoveSelection(ArrangeOrder.Forward);
        Assert.Equal(["Top", "Bottom", "Middle"], layers.Items.Select(i => i.Name));
        layers.MoveSelection(ArrangeOrder.Front);
        Assert.Equal(["Bottom", "Top", "Middle"], layers.Items.Select(i => i.Name));
        layers.MoveSelection(ArrangeOrder.Back);
        Assert.Equal(["Top", "Middle", "Bottom"], layers.Items.Select(i => i.Name));
        Assert.Equal("Undo Send to Back", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void ThumbnailsAreRedrawnOnlyWhenThePictureChanges()
    {
        var (env, model, layers, elements) = Setup();
        using var _ = env;
        var middle = layers.Items[1];
        var first = Assert.IsAssignableFrom<SKImage>(middle.Thumbnail);
        Assert.Equal(64, first.Width);
        Assert.Equal(32, first.Height);

        model.SetX(elements[1].Id, 300);
        model.SetRotation(elements[1].Id, 45);
        model.SetOpacity(elements[1].Id, 0.5);
        Assert.Same(first, middle.Thumbnail);

        model.UpdateShape(elements[1].Id, "Fill Colour", s => s.Fill = RGBAColor.BrandOrange);
        Assert.NotSame(first, middle.Thumbnail);
    }

    /// A UI thread stand-in: posted work waits in a queue until the test runs it.
    sealed class QueueContext : SynchronizationContext
    {
        public System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)> Queue { get; } = [];
        public override void Post(SendOrPostCallback d, object? state) => Queue.Add((d, state));
    }

    [Fact]
    public void ThumbnailsAreDrawnInTheBackgroundAndDeliveredOnTheUiThread()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Make.Design(Make.Rect(0, 0, 10, 10), Make.Rect(0, 0, 20, 10), Make.Text("Top")));
        var previous = SynchronizationContext.Current;
        var ui = new QueueContext();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            var workerThreads = new System.Collections.Concurrent.ConcurrentBag<int>();
            var layers = new LayersPanelModel(model, image =>
            {
                workerThreads.Add(Environment.CurrentManagedThreadId);
                return $"{image.Width}×{image.Height}";
            });
            Assert.All(layers.Items, i => Assert.Null(i.Thumbnail)); // nothing arrives until the UI thread runs it
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (layers.Items.Any(i => i.Thumbnail is null) && DateTime.UtcNow < deadline)
            {
                if (ui.Queue.TryTake(out var work, 50, TestContext.Current.CancellationToken)) work.Callback(work.State);
            }
            Assert.Equal(["64×7", "64×32", "64×64"], layers.Items.Select(i => i.Thumbnail)); // text 400 × 46, then 20 × 10 and 10 × 10
            Assert.DoesNotContain(Environment.CurrentManagedThreadId, workerThreads);
            layers.Dispose();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void DetachedPanelsStopFollowing()
    {
        var (env, model, layers, elements) = Setup();
        using var _ = env;
        layers.Detach();
        model.Rename(elements[2].Id, "Changed");
        Assert.Equal("Top", layers.Items[0].Name);
        layers.Attach();
        Assert.Equal("Changed", layers.Items[0].Name);
        layers.Dispose();
    }
}

public class PanelSidebarModelTests
{
    [Fact]
    public void BrandColoursApplyToTheSelectionOrBackground()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        var brand = new BrandColorsViewModel(new ColorSources(model));
        Assert.Equal([RGBAColor.BrandBlue, RGBAColor.BrandOrange], brand.Brand);
        Assert.False(brand.HasDesignPalette);

        brand.ApplyCommand.Execute(RGBAColor.BrandOrange);
        Assert.Equal(RGBAColor.BrandOrange, model.Design.Background);

        model.Select(text.Id);
        brand.ApplyCommand.Execute(RGBAColor.BrandBlue);
        Assert.Equal(RGBAColor.BrandBlue, ((TextContent)model.Design.Elements[0].Content).Color);
        Assert.Equal("Undo Apply Colour", model.UndoManager.UndoMenuItemTitle);

        brand.NewColor = RGBAColor.FromWhite(0.5, 0.2);
        brand.AddNewColorCommand.Execute(null);
        Assert.True(brand.HasDesignPalette);
        Assert.Equal([RGBAColor.FromWhite(0.5)], brand.DesignPalette);
        brand.PinCommand.Execute(RGBAColor.BrandOrange);
        brand.RemoveCommand.Execute(RGBAColor.FromWhite(0.5));
        Assert.Equal([RGBAColor.BrandOrange], brand.DesignPalette);
        Assert.Contains(RGBAColor.BrandBlue, brand.InUse);
    }

    [Fact]
    public void LogoPanelTextFollowsTheLibrary()
    {
        using var env = new TestEnvironment();
        var library = new LogoLibraryModel(env.Preferences, env.LogoFolders, loadNow: false);
        var panel = new LogoPanelViewModel(env.Model(), library);
        Assert.Equal("Folder: Logo", panel.FolderTitle);
        Assert.Equal("Logo", LogoPanelViewModel.FolderName(@"C:\Users\me\Desktop\Production Designs\Logo\"));
        Assert.Equal("Logo", LogoPanelViewModel.FolderName("/Users/me/Desktop/Production Designs/Logo"));
        Assert.False(panel.HasItems);

        var item = new LogoLibraryItem(new LogoFile(Path.Combine(env.LogoFolder, "stacked-logo-coloured.svg"), LogoFileKind.Svg, null));
        Assert.Equal("Add Stacked Logo Coloured (stacked-logo-coloured.svg)", LogoPanelViewModel.TileHelp(item));
        Assert.Equal("Add logo Stacked Logo Coloured", LogoPanelViewModel.TileLabel(item));

        var tile = new LogoTile(item);
        Assert.Equal("SVG", tile.Extension);
        Assert.Equal("Add logo Stacked Logo Coloured", tile.Label);
        Assert.Equal("Add Stacked Logo Coloured (stacked-logo-coloured.svg)", tile.Help);
        env.Importer.Files[item.File.Path] = () => FakeImporter.Vector();
        panel.PlaceCommand.Execute(tile);
        Assert.Single(panel.Model.Design.Elements);
        Assert.Equal((item.File.Path, true), env.Importer.FileRequests[^1]);
        panel.Detach();
    }

    [Fact]
    public async Task LogoPanelReportsAMissingFolderAndEmptyFolder()
    {
        using var env = new TestEnvironment();
        var library = new LogoLibraryModel(env.Preferences, env.LogoFolders, loadNow: false);
        var panel = new LogoPanelViewModel(env.Model(), library);
        var changes = 0;
        panel.PropertyChanged += (_, _) => changes++;
        await library.Reload();
        Assert.True(panel.FolderMissing);
        Assert.False(panel.IsEmpty);
        Directory.CreateDirectory(env.LogoFolder);
        await library.Reload();
        Assert.False(panel.FolderMissing);
        Assert.True(panel.IsEmpty);
        File.WriteAllText(Path.Combine(env.LogoFolder, "mark.svg"), "<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10' fill='#e35f41'/></svg>");
        await library.Reload();
        Assert.True(panel.HasItems);
        var tiles = panel.Tiles;
        Assert.Equal("Mark", Assert.Single(tiles).Name);
        Assert.Same(tiles, panel.Tiles);
        Assert.True(changes > 0);
        library.Dispose();
    }

    [Fact]
    public void TilesCarryTheMacLabelsAndDragPayloads()
    {
        Assert.Equal(9, ShapeTile.All.Count);
        var bubble = ShapeTile.All.Single(t => t.Kind == ShapeKind.SpeechBubble);
        Assert.Equal("Add Speech Bubble", bubble.AccessibleName);
        Assert.Equal("Add speech bubble", bubble.Help);
        Assert.Equal("wheelhouse-item:shape:speechBubble", bubble.Payload);
        Assert.True(ShapeTile.All.Single(t => t.Kind == ShapeKind.Arrow).IsOpen);

        Assert.Equal([30, 20, 14], TextStyleTile.Basic.Select(t => t.PreviewSize));
        Assert.Equal("Add text: Add a heading", TextStyleTile.Basic[0].AccessibleName);
        Assert.All(TextStyleTile.Combinations, t => Assert.Equal(20, t.PreviewSize));
        var label = TextStyleTile.Combinations.Single(t => t.Preset.Id == "brand-label");
        Assert.Equal("PRODUCT LABEL", label.Title);
        Assert.True(label.IsCentered);
        Assert.Equal("wheelhouse-item:text:brand-label", label.Payload);
    }
}

public class PanelPreviewTests
{
    static string OutputFolder()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "panel-previews");
        Directory.CreateDirectory(folder);
        return folder;
    }

    static void Save(SKImage image, string name) => File.WriteAllBytes(Path.Combine(OutputFolder(), name), PanelPreviews.Png(image)!);

    /// Fraction of pixels with any opacity.
    static double Coverage(SKImage image)
    {
        using var bitmap = SKBitmap.FromImage(image);
        int covered = 0;
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                if (bitmap.GetPixel(x, y).Alpha > 0) covered++;
        return covered / (double)(bitmap.Width * bitmap.Height);
    }

    [Fact]
    public void ShapeTilesDrawEveryShape()
    {
        foreach (var kind in Enum.GetValues<ShapeKind>())
        {
            using var image = PanelPreviews.ShapeTile(kind, 72, 2, RGBAColor.Black);
            Assert.NotNull(image);
            var size = PanelPreviews.ShapeTileSize(kind, 72);
            Assert.Equal((int)Math.Round((size.Width + 6) * 2), image!.Width);
            Assert.Equal((int)Math.Round((size.Height + 6) * 2), image.Height);
            Assert.InRange(Coverage(image), 0.03, 0.95);
            Save(image, $"shape-{kind}.png");
        }
        var star = PanelPreviews.ShapeTileContent(ShapeKind.Star, 50, RGBAColor.Black);
        Assert.Equal(5, star.Sides);
        Assert.Equal(7.5, PanelPreviews.ShapeTileContent(ShapeKind.SpeechBubble, 50, RGBAColor.Black).CornerRadius);
        Assert.Equal(new Stroke(RGBAColor.White, 3, cap: StrokeCap.Round), PanelPreviews.ShapeTileContent(ShapeKind.Line, 50, RGBAColor.White).Stroke);
        Assert.Equal(RGBAColor.BrandBlue, PanelPreviews.ShapeTileContent(ShapeKind.Heart, 50, RGBAColor.Black).Fill);
    }

    [Fact]
    public void TextTilesShowEachPresetInItsStyle()
    {
        foreach (var tile in TextStyleTile.Basic.Concat(TextStyleTile.Combinations))
        {
            var content = PanelPreviews.TextTileContent(tile.Preset, tile.PreviewSize);
            Assert.Equal(tile.Preset.Title, content.Text);
            Assert.Equal(tile.Preset.Content.LetterSpacing / 4, content.LetterSpacing);
            using var image = PanelPreviews.TextPresetTile(tile.Preset, tile.PreviewSize, 2);
            Assert.NotNull(image);
            Assert.InRange(image!.Height, (int)(tile.PreviewSize * 2), (int)(tile.PreviewSize * 2 * 2));
            Assert.InRange(Coverage(image), 0.02, 0.9);
            Save(image, $"text-{tile.Preset.Id}.png");
        }
    }

    [Fact]
    public void LayerThumbnailsAreUprightOpaqueAndFitTheSquare()
    {
        var star = new Element(new RectD(300, 200, 200, 100), new ShapeContent(ShapeKind.Star) { Sides = 5 })
        {
            Rotation = 30,
            Opacity = 0.2,
            Shadow = new Shadow { Blur = 20 },
        };
        using var image = PanelPreviews.LayerThumbnail(star, new AssetMap());
        Assert.NotNull(image);
        Assert.Equal(64, image!.Width);
        Assert.Equal(32, image.Height);
        Save(image, "layer-star.png");
        using var bitmap = SKBitmap.FromImage(image);
        // Fully opaque brand blue in the middle (opacity and shadow are left out).
        Assert.Equal(new SKColor(0x4e, 0x88, 0xca, 0xff), bitmap.GetPixel(32, 18));

        var text = new Element(new RectD(0, 0, 300, 60), new TextContent("Hello") { FontSize = 48, Color = RGBAColor.BrandOrange });
        using var textImage = PanelPreviews.LayerThumbnail(text, new AssetMap());
        Assert.NotNull(textImage);
        Save(textImage!, "layer-text.png");
        Assert.Null(PanelPreviews.LayerThumbnail(new Element(new RectD(0, 0, 0, 10), new ShapeContent()), new AssetMap()));
    }

    [Fact]
    public void LayerThumbnailsOfImagesUseTheirAssets()
    {
        using var bitmap = new SKBitmap(40, 20);
        bitmap.Erase(new SKColor(0xe3, 0x5f, 0x41));
        using var source = SKImage.FromBitmap(bitmap);
        var png = PanelPreviews.Png(source)!;
        var assetId = Guid.NewGuid();
        var element = Make.Image(assetId, 10, 10, 80, 40);
        using var image = PanelPreviews.LayerThumbnail(element, new AssetMap { [assetId] = png, [Guid.NewGuid()] = [1, 2, 3] });
        Assert.NotNull(image);
        Save(image!, "layer-image.png");
        using var pixels = SKBitmap.FromImage(image!);
        Assert.Equal(new SKColor(0xe3, 0x5f, 0x41), pixels.GetPixel(32, 16));
    }
}
