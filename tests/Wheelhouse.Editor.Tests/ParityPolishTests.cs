using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// Unsaved work when Windows signs out, restarts or shuts down: recovery copies are written at once
/// and only removed when the user saved or chose to discard.
public class SessionEndTests
{
    static DesignDocument NewDocument(TestEnvironment env) =>
        new(env.Model(Make.Design(Make.Rect(0, 0, 10, 10)))) { Autosaves = new AutosaveStore(env.PathFor("Autosave")), Versions = new VersionStore(env.PathFor("Versions")) };

    [Fact]
    public void SessionEndWritesEveryUnsavedDesignAndKeepsIt()
    {
        using var env = new TestEnvironment();
        var dirty = NewDocument(env);
        var clean = NewDocument(env);
        dirty.Model.SetOpacity(dirty.Model.Design.Elements[0].Id, 0.5);

        var unsaved = SessionEnd.SecureUnsavedWork([dirty, clean]);
        Assert.Equal([dirty], unsaved);
        Assert.True(dirty.Autosaves!.Contains(dirty.AutosaveId));
        Assert.False(clean.Autosaves!.Contains(clean.AutosaveId));
        var entry = Assert.Single(dirty.Autosaves.Entries());
        Assert.Equal(0.5, entry.Load().Elements[0].Opacity);

        // Windows closes the window without anyone answering: the copy stays for the next launch.
        dirty.WindowClosed(userDecided: false);
        clean.WindowClosed(userDecided: false);
        Assert.True(dirty.Autosaves.Contains(dirty.AutosaveId));

        // Writing again with no new changes doesn't rewrite the file.
        var written = File.GetLastWriteTimeUtc(entry.DataPath);
        Assert.True(dirty.WriteRecoveryCopy());
        Assert.Equal(written, File.GetLastWriteTimeUtc(entry.DataPath));
    }

    [Fact]
    public void RecoveryCopiesGoOnlyWhenTheUserDecided()
    {
        using var env = new TestEnvironment();
        var document = NewDocument(env);
        document.Model.SetOpacity(document.Model.Design.Elements[0].Id, 0.5);
        Assert.True(document.WriteRecoveryCopy());

        // Don't Save: the user chose to discard.
        document.WindowClosed(userDecided: true);
        Assert.False(document.Autosaves!.Contains(document.AutosaveId));

        // Saving removes it as well; a clean document never keeps one.
        Assert.True(document.WriteRecoveryCopy());
        document.SaveAs(env.PathFor("Saved.wheelhouse"));
        Assert.False(document.Autosaves.Contains(document.AutosaveId));
        Assert.False(document.WriteRecoveryCopy());
    }

    [Fact]
    public void UnwritableRecoveryFolderIsReportedAndStillCountsAsUnsaved()
    {
        using var env = new TestEnvironment();
        var blocker = env.PathFor("NotAFolder");
        File.WriteAllText(blocker, "a file where the folder should be");
        var document = new DesignDocument(env.Model(Make.Design(Make.Rect(0, 0, 10, 10)))) { Autosaves = new AutosaveStore(Path.Combine(blocker, "Autosave")) };
        document.MarkDirty();
        var failures = new List<DesignDocument>();
        var unsaved = SessionEnd.SecureUnsavedWork([document], (d, _) => failures.Add(d));
        Assert.Equal([document], unsaved);
        Assert.Equal([document], failures);
    }
}

/// Reopening the designs that were open when Wheelhouse last closed.
public class SessionRestoreTests
{
    [Fact]
    public void ReopensSavedDesignsThatStillExistOnlyForAPlainLaunch()
    {
        using var env = new TestEnvironment();
        var a = env.PathFor("A.wheelhouse");
        var b = env.PathFor("B.wheelhouse");
        var gone = env.PathFor("Gone.wheelhouse");
        File.WriteAllText(a, "{}");
        File.WriteAllText(b, "{}");
        env.Preferences.OpenDocuments = [a, gone, b, a, "relative.wheelhouse", env.PathFor("photo.png")];
        Assert.True(env.Preferences.ReopenDocumentsAtLaunch);

        Assert.Equal([a, b], SessionRestore.DocumentsToReopen(env.Preferences, LaunchOptions.Empty, []));
        // A design recovered after a crash is already open.
        Assert.Equal([a], SessionRestore.DocumentsToReopen(env.Preferences, LaunchOptions.Empty, [null, b]));
        // Files on the command line, the Jump List's New Design and the walkthrough open only what they ask for.
        Assert.Empty(SessionRestore.DocumentsToReopen(env.Preferences, new LaunchOptions { Files = [b] }, []));
        Assert.Empty(SessionRestore.DocumentsToReopen(env.Preferences, new LaunchOptions { NewDesign = true }, []));
        Assert.Empty(SessionRestore.DocumentsToReopen(env.Preferences, new LaunchOptions { SnapshotDirectory = env.Root }, []));

        env.Preferences.ReopenDocumentsAtLaunch = false;
        Assert.Empty(SessionRestore.DocumentsToReopen(env.Preferences, LaunchOptions.Empty, []));
        // The setting is saved.
        Assert.False(new Preferences(env.Preferences.FilePath, env.LogoFolder).ReopenDocumentsAtLaunch);
    }

    [Fact]
    public void RenamingAFileKeepsItsPlaceInTheLists()
    {
        using var env = new TestEnvironment();
        var a = env.PathFor("A.wheelhouse");
        var b = env.PathFor("B.wheelhouse");
        env.Preferences.NoteDocumentOpened(b);
        env.Preferences.NoteDocumentOpened(a);
        env.Preferences.OpenDocuments = [b, a];
        var renamed = env.PathFor("Renamed.wheelhouse");
        env.Preferences.RenameDocument(b, renamed);
        Assert.Equal([a, renamed], env.Preferences.RecentDocuments);
        Assert.Equal([renamed, a], env.Preferences.OpenDocuments);
    }
}

/// File ▸ Rename….
public class RenameTests
{
    [Theory]
    [InlineData("Poster", "Poster.wheelhouse")]
    [InlineData("  Poster 2  ", "Poster 2.wheelhouse")]
    [InlineData("Poster.wheelhouse", "Poster.wheelhouse")]
    [InlineData("Café sign – v2", "Café sign – v2.wheelhouse")]
    [InlineData("Version 1.2", "Version 1.2.wheelhouse")]
    public void AcceptsOrdinaryNames(string typed, string fileName) =>
        Assert.Equal(fileName, DesignFileName.Validate(typed, out _));

    [Theory]
    [InlineData("", "Type a name")]
    [InlineData("   ", "Type a name")]
    [InlineData("a/b", "can't contain")]
    [InlineData("What?", "can't contain")]
    [InlineData("tab\there", "can't contain")]
    [InlineData("Ends with dot.", "full stop")]
    [InlineData("CON", "Windows keeps")]
    [InlineData("lpt1.backup", "Windows keeps")]
    [InlineData("..", "full stop")]
    public void RejectsNamesWindowsDoesntAllow(string typed, string message)
    {
        Assert.Null(DesignFileName.Validate(typed, out var error));
        Assert.Contains(message, error, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsNamesThatAreTooLong()
    {
        Assert.NotNull(DesignFileName.Validate(new string('a', 244), out _));
        Assert.Null(DesignFileName.Validate(new string('a', 245), out var error));
        Assert.Contains("too long", error, StringComparison.Ordinal);
    }

    [Fact]
    public void RenameMovesTheFileItsVersionsAndItsRecoveryCopy()
    {
        using var env = new TestEnvironment();
        var versions = new VersionStore(env.PathFor("Versions"), time: env.Clock);
        var autosaves = new AutosaveStore(env.PathFor("Autosave"));
        var document = new DesignDocument(env.Model(Make.Design(Make.Rect(0, 0, 10, 10)))) { Versions = versions, Autosaves = autosaves };
        var old = env.PathFor("Poster.wheelhouse");
        document.SaveAs(old);
        env.Clock.Advance(60);
        document.Model.SetOpacity(document.Model.Design.Elements[0].Id, 0.5);
        document.Save();
        document.Model.SetOpacity(document.Model.Design.Elements[0].Id, 0.25);
        Assert.True(document.WriteRecoveryCopy());
        var names = new List<string?>();
        document.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        document.Rename("Spring poster");

        var renamed = env.PathFor("Spring poster.wheelhouse");
        Assert.Equal(renamed, document.FilePath);
        Assert.Equal("Spring poster", document.DisplayName);
        Assert.Contains(nameof(DesignDocument.DisplayName), names);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(renamed));
        Assert.True(document.IsDirty);
        Assert.Equal(2, versions.Versions(renamed).Count);
        Assert.Empty(versions.Versions(old));
        Assert.Equal(renamed, File.ReadAllText(Path.Combine(versions.DirectoryFor(renamed), "source.txt")));
        var entry = Assert.Single(autosaves.Entries());
        Assert.Equal(renamed, entry.OriginalPath);
        Assert.Equal("Spring poster", entry.DisplayName);
        Assert.Equal(renamed, DesignDocument.Recover(entry, env.Services).FilePath);
    }

    [Fact]
    public void RenameRefusesTakenNamesBadNamesAndUnsavedDesigns()
    {
        using var env = new TestEnvironment();
        var document = new DesignDocument(env.Model());
        Assert.Throws<InvalidOperationException>(() => document.Rename("Anything"));
        document.SaveAs(env.PathFor("Mine.wheelhouse"));
        File.WriteAllText(env.PathFor("Taken.wheelhouse"), "{}");
        var taken = Assert.Throws<IOException>(() => document.Rename("Taken"));
        Assert.Contains("already a file called “Taken.wheelhouse”", taken.Message, StringComparison.Ordinal);
        var bad = Assert.Throws<ArgumentException>(() => document.Rename("a:b"));
        Assert.StartsWith("A name can't contain", bad.Message, StringComparison.Ordinal);
        Assert.Equal(env.PathFor("Mine.wheelhouse"), document.FilePath);
        // The same name is no change at all.
        document.Rename("Mine");
        Assert.True(File.Exists(env.PathFor("Mine.wheelhouse")));
    }

    [Fact]
    public void VersionsJoinThoseAlreadyKeptForTheNewName()
    {
        using var env = new TestEnvironment();
        var store = new VersionStore(env.PathFor("Versions"), time: env.Clock);
        var a = env.PathFor("A.wheelhouse");
        var b = env.PathFor("B.wheelhouse");
        store.AddSnapshot(a, [1]);
        env.Clock.Advance(1);
        store.AddSnapshot(b, [2]);
        env.Clock.Advance(1);
        store.AddSnapshot(a, [3]);
        store.Move(a, b);
        Assert.Equal(3, store.Versions(b).Count);
        Assert.False(Directory.Exists(store.DirectoryFor(a)));
    }
}

/// Sidebar and inspector widths and visibility, remembered across windows and launches.
public class PaneLayoutTests
{
    [Fact]
    public void LayoutsRoundTripAndStayWithinLimits()
    {
        using var env = new TestEnvironment();
        var path = env.PathFor("panes.json");
        Assert.Equal(PaneLayout.Default, PaneLayout.Load(path));
        var layout = new PaneLayout { SidebarWidth = 350, InspectorWidth = 300, SidebarVisible = false };
        layout.Save(path);
        Assert.Equal(layout, PaneLayout.Load(path));

        Assert.Equal(PaneLayout.SidebarMaxWidth, (layout with { SidebarWidth = 9999 }).Clamped().SidebarWidth);
        Assert.Equal(PaneLayout.InspectorMinWidth, (layout with { InspectorWidth = 10 }).Clamped().InspectorWidth);
        Assert.Equal(PaneLayout.DefaultSidebarWidth, (layout with { SidebarWidth = double.NaN }).Clamped().SidebarWidth);

        File.WriteAllText(path, "{ \"SidebarWidth\": 5000, \"InspectorVisible\": false }");
        Assert.Equal(new PaneLayout { SidebarWidth = PaneLayout.SidebarMaxWidth, InspectorVisible = false }, PaneLayout.Load(path));
        File.WriteAllText(path, "not json");
        Assert.Equal(PaneLayout.Default, PaneLayout.Load(path));
    }
}

/// The Brand panel follows the library again when its tab comes back.
public class BrandPanelRefreshTests
{
    [Fact]
    public async Task LogosAddedWhileAnotherTabShowedAppearWhenTheBrandTabReturns()
    {
        using var env = new TestEnvironment();
        Directory.CreateDirectory(env.LogoFolder);
        File.WriteAllText(Path.Combine(env.LogoFolder, "first.svg"), Svg("#e35f41"));
        var library = new LogoLibraryModel(env.Preferences, env.LogoFolders, loadNow: false);
        await library.Reload();
        var model = env.Model();
        var panel = new LogoPanelViewModel(model, library);
        var colors = new BrandColorsViewModel(new ColorSources(model, library));
        Assert.Equal(["First"], panel.Tiles.Select(t => t.Name));

        // Another tab is shown: the panel stops listening…
        panel.Detach();
        colors.Colors.Detach();
        File.WriteAllText(Path.Combine(env.LogoFolder, "second.svg"), Svg("#123456"));
        var otherFolder = Path.Combine(env.Root, "Other logos");
        Directory.CreateDirectory(otherFolder);
        File.WriteAllText(Path.Combine(otherFolder, "second.svg"), Svg("#123456"));
        File.WriteAllText(Path.Combine(otherFolder, "third.svg"), Svg("#654321"));
        env.Preferences.LogoFolder = otherFolder;
        await library.Reload();
        var refreshed = new List<string?>();
        panel.PropertyChanged += (_, e) => refreshed.Add(e.PropertyName);
        var colorRefreshes = new List<string?>();
        colors.PropertyChanged += (_, e) => colorRefreshes.Add(e.PropertyName);

        // …and catches up as soon as the Brand tab returns.
        panel.Attach();
        colors.Colors.Attach();
        Assert.Contains(string.Empty, refreshed);
        Assert.Contains(string.Empty, colorRefreshes);
        Assert.Equal(["Second", "Third"], panel.Tiles.Select(t => t.Name));
        Assert.Equal("Folder: Other logos", panel.FolderTitle);
        Assert.Contains(RGBAColor.FromHex("#654321")!.Value, colors.Brand);
        library.Dispose();
    }

    static string Svg(string fill) =>
        $"<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10' fill='{fill}'/></svg>";
}

/// HEIC photos Windows can't read without Microsoft's free extension.
public class HeifSupportTests
{
    [Fact]
    public void RecognisesHeifFilesByNameAndContent()
    {
        Assert.True(HeifSupport.IsHeifFile(@"C:\Photos\IMG_0001.HEIC"));
        Assert.True(HeifSupport.IsHeifFile("photo.heif"));
        Assert.False(HeifSupport.IsHeifFile("photo.jpg"));
        byte[] heic = [0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 0, 0, 0, 0];
        byte[] mp4 = [0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m', 0, 0, 0, 0];
        Assert.True(HeifSupport.IsHeifData(heic));
        Assert.False(HeifSupport.IsHeifData(mp4));
        Assert.False(HeifSupport.IsHeifData([1, 2, 3]));
        Assert.True(HeifSupport.IsMissingDecoder(new ImageImportException(), data: heic));
        Assert.False(HeifSupport.IsMissingDecoder(new IOException("locked"), "a.heic"));
        Assert.Equal("ms-windows-store://pdp/?ProductId=9PMMSR1CGPWG", HeifSupport.StoreLink.Uri);
    }

    [Fact]
    public void ImportErrorsForHeicPhotosOfferTheStorePage()
    {
        using var env = new TestEnvironment();
        var model = env.Model();
        var alerts = new List<EditorAlert>();
        model.AlertRequested += (_, e) => alerts.Add(e.Alert);
        env.Importer.Files["IMG_0001.HEIC"] = () => throw new ImageImportException();

        model.ImportFiles(["IMG_0001.HEIC"]);
        var alert = Assert.Single(alerts);
        Assert.Equal("Some files couldn't be imported", alert.Message);
        Assert.Contains("HEIF Image Extensions", alert.Details, StringComparison.Ordinal);
        Assert.Equal([HeifSupport.StoreLink, HeifSupport.HevcStoreLink], alert.Links);

        // Other failures don't mention it.
        model.ImportFiles(["missing.png"]);
        Assert.Empty(alerts[1].Links);
        Assert.DoesNotContain("HEIF", alerts[1].Details, StringComparison.Ordinal);

        var failure = HeifSupport.ImportFailure("“IMG_0001.HEIC” couldn't be opened.", "IMG_0001.HEIC", new ImageImportException());
        Assert.Equal(HeifSupport.StoreLink, failure.Link);
        Assert.Contains("The image could not be read.", failure.Details, StringComparison.Ordinal);
    }

    [Fact]
    public void LogoTilesExplainAMissingHeicPreview()
    {
        var item = new LogoLibraryItem(new LogoFile("/logos/van.heic", LogoFileKind.Raster, null));
        var tile = new LogoTile(item);
        Assert.Equal("Add Van (van.heic)", tile.Help);
        var changes = new List<string?>();
        tile.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        item.ThumbnailFailed = true;
        Assert.Equal([nameof(LogoTile.Help)], changes);
        Assert.StartsWith("Add Van (van.heic). To open HEIC photos, Windows needs the free HEIF Image Extensions", tile.Help, StringComparison.Ordinal);

        var broken = new LogoLibraryItem(new LogoFile("/logos/broken.png", LogoFileKind.Raster, null)) { ThumbnailFailed = true };
        Assert.Equal("Add Broken (broken.png). Wheelhouse can't show a preview of this file.", LogoPanelViewModel.TileHelp(broken));
    }
}

/// Ctrl-click adds to the selection, so a shaky Ctrl-click must not become a duplicate.
public class ControlDragThresholdTests
{
    [Fact]
    public void CtrlDragNeedsALargerMovementBeforeDuplicating()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var a = h.Add(Make.Rect(100, 100, 100, 100, "A"));
        var b = h.Add(Make.Rect(300, 100, 100, 100, "B"));
        h.Click(a.Center);

        // A 6-pixel wobble while Ctrl-clicking B only adds it to the selection.
        h.Down(b.Center, CanvasModifiers.Control);
        h.Move(new PointD(b.Center.X + 4, b.Center.Y + 4), CanvasModifiers.Control);
        h.Up(new PointD(b.Center.X + 4, b.Center.Y + 4), CanvasModifiers.Control);
        Assert.Equal(2, h.Model.Design.Elements.Count);
        Assert.Equal(new HashSet<Guid> { a.Id, b.Id }, h.Model.Selection);
        Assert.Equal(b.Frame, h.E(b.Id).Frame);

        // Further than 8 pixels it duplicates.
        h.Drag(b.Center, new PointD(b.Center.X + 9, b.Center.Y), CanvasModifiers.Control, steps: 1);
        Assert.Equal(4, h.Model.Design.Elements.Count);
    }

    [Fact]
    public void AltDragKeepsTheNormalThresholdAndTheSystemDistanceCanRaiseCtrls()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var a = h.Add(Make.Rect(100, 100, 100, 100, "A"));
        h.Click(a.Center);
        Assert.Equal(HandleMetrics.Mouse.DragThreshold, h.Canvas.DragThreshold(CanvasModifiers.Alt));
        Assert.Equal(HandleMetrics.Mouse.DragThreshold, h.Canvas.DragThreshold(CanvasModifiers.Control | CanvasModifiers.Alt));
        Assert.Equal(CanvasController.ControlDuplicateDistance, h.Canvas.DragThreshold(CanvasModifiers.Control));

        h.Drag(a.Center, new PointD(a.Center.X + 5, a.Center.Y), CanvasModifiers.Alt, steps: 1);
        Assert.Equal(2, h.Model.Design.Elements.Count);
        h.Model.Undo();

        h.Canvas.SystemDragDistance = 12;
        Assert.Equal(12, h.Canvas.DragThreshold(CanvasModifiers.Control));
        h.Drag(a.Center, new PointD(a.Center.X + 10, a.Center.Y), CanvasModifiers.Control, steps: 1);
        Assert.Single(h.Model.Design.Elements);
        h.Drag(a.Center, new PointD(a.Center.X + 13, a.Center.Y), CanvasModifiers.Control, steps: 1);
        Assert.Equal(2, h.Model.Design.Elements.Count);
    }
}

/// Where the design goes on paper.
public class PrintLayoutTests
{
    static readonly SizeD A4 = new(793.7, 1122.5);

    [Fact]
    public void ShrinksLargeDesignsAndKeepsSmallOnesAtActualSize()
    {
        var printable = new RectD(19, 19, A4.Width - 38, A4.Height - 38);
        var small = PrintLayout.Place(new SizeD(200, 100), A4, printable, 0, PrintScaling.ShrinkToFit);
        Assert.Equal(1, small.Scale);
        Assert.Equal(new RectD(A4.Width / 2 - 100, A4.Height / 2 - 50, 200, 100), small.Design);

        var large = PrintLayout.Place(new SizeD(2000, 1000), A4, printable, 0, PrintScaling.ShrinkToFit);
        Assert.Equal(printable.Width / 2000, large.Scale, 9);
        Assert.Equal(printable.Width, large.Design.Width, 9);
        Assert.Equal(printable, large.Area);
    }

    [Fact]
    public void ActualSizeAndFitToPageIgnoreTheOtherLimit()
    {
        var actual = PrintLayout.Place(new SizeD(2000, 1000), A4, null, 0, PrintScaling.ActualSize);
        Assert.Equal(1, actual.Scale);
        Assert.Equal(new RectD(A4.Width / 2 - 1000, A4.Height / 2 - 500, 2000, 1000), actual.Design);

        var filled = PrintLayout.Place(new SizeD(100, 100), A4, null, 0, PrintScaling.FitToPage);
        Assert.Equal(A4.Width / 100, filled.Scale, 9);
        Assert.Equal(A4.Width, filled.Design.Width, 9);
    }

    [Fact]
    public void MarginsAddToThePrintersEdgeUnlessTheyLeaveNoRoom()
    {
        var printable = new RectD(19, 30, A4.Width - 38, A4.Height - 60);
        var placed = PrintLayout.Place(new SizeD(100, 100), A4, printable, 96, PrintScaling.FitToPage);
        Assert.Equal(new RectD(96, 96, A4.Width - 192, A4.Height - 192), placed.Area);
        var thin = PrintLayout.Place(new SizeD(100, 100), A4, printable, 10, PrintScaling.FitToPage);
        Assert.Equal(printable, thin.Area);
        var huge = PrintLayout.Place(new SizeD(100, 100), A4, printable, 900, PrintScaling.FitToPage);
        Assert.Equal(printable, huge.Area);
    }

    [Theory]
    [InlineData("ISOA4", "A4")]
    [InlineData("NorthAmericaLetter", "Letter")]
    [InlineData("ISODLEnvelope", "DL Envelope")]
    [InlineData("ISOB5Envelope", "B5 Envelope")]
    [InlineData("JapanHagakiPostcard", "Japan Hagaki Postcard")]
    [InlineData("JISB4", "JIS B4")]
    [InlineData("NorthAmerica4x6", "4x6")]
    [InlineData("BusinessCard", "Business Card")]
    public void PaperSizesHaveTheirEverydayNames(string mediaSizeName, string name) =>
        Assert.Equal(name, PrintLayout.PaperName(mediaSizeName));

    [Fact]
    public void PaperAndMarginsShowInTheRegionsUnits()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            Assert.Equal("A4 — 210 × 297 mm", PrintLayout.PaperDescription("A4", new SizeD(793.7, 1122.5), metric: true));
            Assert.Equal("Letter — 8.5 × 11 in", PrintLayout.PaperDescription("Letter", new SizeD(816, 1056), metric: false));
            Assert.Equal(96, PrintLayout.ParseMargin("25.4", metric: true)!.Value, 9);
            Assert.Equal(48, PrintLayout.ParseMargin(" 0.5 ", metric: false)!.Value, 9);
            Assert.Null(PrintLayout.ParseMargin("-1", metric: true));
            Assert.Null(PrintLayout.ParseMargin("wide", metric: true));
            Assert.Equal("10", PrintLayout.FormatMargin(10 / PrintLayout.MillimetresPerPixel, metric: true));
            Assert.Equal("0.25", PrintLayout.FormatMargin(24, metric: false));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void AutomaticOrientationFollowsTheDesignsShape()
    {
        Assert.True(PrintLayout.IsLandscape(new SizeD(300, 200), PrintOrientation.Automatic));
        Assert.False(PrintLayout.IsLandscape(new SizeD(200, 300), PrintOrientation.Automatic));
        Assert.False(PrintLayout.IsLandscape(new SizeD(300, 300), PrintOrientation.Automatic));
        Assert.True(PrintLayout.IsLandscape(new SizeD(200, 300), PrintOrientation.Landscape));
        Assert.False(PrintLayout.IsLandscape(new SizeD(300, 200), PrintOrientation.Portrait));
    }
}
