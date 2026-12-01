using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class DocumentTests
{
    static DesignDocument NewDocument(TestEnvironment env, Design? design = null) =>
        new(env.Model(design ?? Make.Design(Make.Rect(0, 0, 10, 10)))) { Versions = new VersionStore(env.PathFor("Versions"), time: env.Clock), Autosaves = new AutosaveStore(env.PathFor("Autosave")) };

    [Fact]
    public void ChangesUndoAndSavingDriveTheEditedState()
    {
        using var env = new TestEnvironment();
        var document = NewDocument(env);
        var id = document.Model.Design.Elements[0].Id;
        var dirtyChanges = new List<bool>();
        document.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DesignDocument.IsDirty)) dirtyChanges.Add(document.IsDirty); };

        Assert.False(document.IsDirty);
        Assert.True(document.IsUntitled);
        Assert.Equal("Untitled", document.DisplayName);

        document.Model.SetOpacity(id, 0.5);
        Assert.True(document.IsDirty);
        document.Model.Undo();
        Assert.False(document.IsDirty);
        document.Model.Redo();
        Assert.True(document.IsDirty);

        var path = env.PathFor("Poster.wheelhouse");
        document.SaveAs(path);
        Assert.False(document.IsDirty);
        Assert.Equal("Poster", document.DisplayName);
        Assert.Equal(path, document.FilePath);

        // Saving breaks coalescing, so a slider moved straight after saving still counts as a change.
        document.Model.SetOpacity(id, 0.4);
        Assert.True(document.IsDirty);
        document.Model.Undo();
        Assert.False(document.IsDirty);
        Assert.Equal(0.5, document.Model.Design.Elements[0].Opacity);
        Assert.Equal([true, false, true, false, true, false], dirtyChanges);
    }

    [Fact]
    public void SavedFilesReopenAsTheSameDesign()
    {
        using var env = new TestEnvironment();
        var document = NewDocument(env);
        document.Model.SetBackground(RGBAColor.BrandBlue);
        var path = env.PathFor("Round trip.wheelhouse");
        document.SaveAs(path);

        var reopened = DesignDocument.Open(path, env.Services);
        Assert.Equal(document.Model.Design, reopened.Model.Design);
        Assert.False(reopened.IsDirty);
        Assert.False(reopened.Model.UndoManager.CanUndo);
        Assert.Equal("Round trip", reopened.DisplayName);
    }

    [Fact]
    public void MacDocumentsOpen()
    {
        using var env = new TestEnvironment();
        var document = DesignDocument.Open(Fixtures.PathOf("everything.wheelhouse"), env.Services);
        Assert.Equal(16, document.Model.Design.Elements.Count);
        Assert.Equal(MeasurementUnit.Mm, document.Model.Unit);
    }

    [Fact]
    public void DamagedFilesThrowAFormatError()
    {
        using var env = new TestEnvironment();
        var path = env.PathFor("broken.wheelhouse");
        File.WriteAllText(path, "{ not a design");
        Assert.Throws<DesignFormatException>(() => DesignDocument.Open(path, env.Services));
    }

    [Fact]
    public void SavingWhileEditingTextCommitsTheText()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Before");
        var document = NewDocument(env, Make.Design(text));
        document.Model.BeginTextEditing(text.Id);
        document.Model.UpdateInteraction(d => ((TextContent)d.Elements[0].Content).Text = "After");
        document.SaveAs(env.PathFor("Text.wheelhouse"));
        Assert.Null(document.Model.EditingTextId);
        var saved = Design.Decode(File.ReadAllBytes(env.PathFor("Text.wheelhouse")));
        Assert.Equal("After", ((TextContent)saved.Elements[0].Content).Text);
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void RevertDiscardsChangesAndHistory()
    {
        using var env = new TestEnvironment();
        var document = NewDocument(env);
        var path = env.PathFor("Revert.wheelhouse");
        document.SaveAs(path);
        document.Model.SetBackground(RGBAColor.Black);
        Assert.True(document.IsDirty);

        document.Revert();
        Assert.Equal(RGBAColor.White, document.Model.Design.Background);
        Assert.False(document.IsDirty);
        Assert.False(document.Model.UndoManager.CanUndo);
    }

    [Fact]
    public void ADesignMadeFromAFileIsUntitledChangedAndKeepsMillimetres()
    {
        using var env = new TestEnvironment();
        var svg = env.PathFor("plate-logo.svg");
        File.WriteAllText(svg, "<svg width=\"100mm\" height=\"50mm\"/>");
        env.Importer.Files[svg] = () => FakeImporter.Vector(378, 189);

        var document = DesignDocument.NewFromFile(svg, env.Services);
        Assert.Equal("plate-logo", document.DisplayName);
        Assert.True(document.IsUntitled);
        Assert.True(document.IsDirty);
        Assert.Equal(new SizeD(378, 189), document.Model.Design.Size);
        Assert.Null(document.Model.Design.Background);
        Assert.Equal(MeasurementUnit.Mm, document.Model.Unit);
        Assert.Single(document.Model.Design.Elements);
    }

    [Fact]
    public void OnlyUntitledUntouchedEmptyDocumentsAreReplaceable()
    {
        using var env = new TestEnvironment();
        var empty = new DesignDocument(env.Model(Make.Design()));
        Assert.True(empty.IsReplaceable);
        empty.Model.AddShape(ShapeKind.Ellipse);
        Assert.False(empty.IsReplaceable);
        empty.Model.Undo();
        Assert.False(empty.IsReplaceable); // it has been edited, even if undone
    }
}

public class VersionTests
{
    [Fact]
    public void EverySaveThatChangesSomethingKeepsAVersion()
    {
        using var env = new TestEnvironment();
        var store = new VersionStore(env.PathFor("Versions"), time: env.Clock);
        var document = new DesignDocument(env.Model(Make.Design(Make.Rect(0, 0, 10, 10)))) { Versions = store };
        var path = env.PathFor("Sticker.wheelhouse");

        document.SaveAs(path);
        env.Clock.Advance(60);
        document.Save(); // nothing changed
        document.Model.SetBackground(RGBAColor.Black);
        env.Clock.Advance(60);
        document.Save();

        var versions = store.Versions(path);
        Assert.Equal(2, versions.Count);
        Assert.True(versions[0].SavedAt > versions[1].SavedAt);
        Assert.Equal(RGBAColor.Black, versions[0].Load().Background);
        Assert.Equal(RGBAColor.White, versions[1].Load().Background);
        Assert.Equal(env.Clock.Now, versions[0].SavedAt);
        Assert.Equal(path, File.ReadAllText(Path.Combine(store.DirectoryFor(path), "source.txt")));
    }

    [Fact]
    public void VersionsArePrunedByCountAndAgeButTheNewestStays()
    {
        using var env = new TestEnvironment();
        var store = new VersionStore(env.PathFor("Versions"), maxCount: 3, maxAge: TimeSpan.FromDays(10), time: env.Clock);
        var path = env.PathFor("Label.wheelhouse");
        for (int i = 0; i < 5; i++)
        {
            store.AddSnapshot(path, [(byte)i]);
            env.Clock.Advance(60);
        }
        Assert.Equal([4, 3, 2], store.Versions(path).Select(v => (int)v.ReadData()[0]));

        env.Clock.Advance(TimeSpan.FromDays(30).TotalSeconds);
        store.Prune(path);
        Assert.Single(store.Versions(path));
    }

    [Fact]
    public void DifferentFilesHaveSeparateHistories()
    {
        using var env = new TestEnvironment();
        var store = new VersionStore(env.PathFor("Versions"), time: env.Clock);
        store.AddSnapshot(env.PathFor("a.wheelhouse"), [1]);
        Assert.NotEqual(store.DirectoryFor(env.PathFor("a.wheelhouse")), store.DirectoryFor(env.PathFor("b.wheelhouse")));
        Assert.Empty(store.Versions(env.PathFor("b.wheelhouse")));
    }
}

public class AutosaveTests
{
    [Fact]
    public async Task UnsavedChangesAreWrittenOnceAndRemovedOnSave()
    {
        using var env = new TestEnvironment();
        var store = new AutosaveStore(env.PathFor("Autosave"));
        var document = new DesignDocument(env.Model(Make.Design(Make.Rect(0, 0, 10, 10)))) { Autosaves = store };

        Assert.False(await document.AutosaveIfNeededAsync()); // nothing changed
        document.Model.SetBackground(RGBAColor.Black);
        Assert.True(await document.AutosaveIfNeededAsync());
        Assert.False(await document.AutosaveIfNeededAsync()); // already written

        var entry = Assert.Single(store.Entries());
        Assert.Equal(document.AutosaveId, entry.Id);
        Assert.Equal("Untitled", entry.DisplayName);
        Assert.Null(entry.OriginalPath);
        Assert.Equal(RGBAColor.Black, entry.Load().Background);

        document.SaveAs(env.PathFor("Saved.wheelhouse"));
        Assert.Empty(store.Entries());
    }

    [Fact]
    public async Task NothingIsWrittenMidDrag()
    {
        using var env = new TestEnvironment();
        var document = new DesignDocument(env.Model(Make.Design(Make.Rect(0, 0, 10, 10)))) { Autosaves = new AutosaveStore(env.PathFor("Autosave")) };
        document.Model.SetBackground(RGBAColor.Black);
        document.Model.BeginInteraction();
        Assert.False(await document.AutosaveIfNeededAsync());
    }

    [Fact]
    public async Task RecoveredDocumentsKeepTheirFileAndNeedSaving()
    {
        using var env = new TestEnvironment();
        var store = new AutosaveStore(env.PathFor("Autosave"));
        var path = env.PathFor("Flyer.wheelhouse");
        var original = new DesignDocument(env.Model(Make.Design())) { Autosaves = store };
        original.SaveAs(path);
        original.Model.AddShape(ShapeKind.Star);
        await original.AutosaveIfNeededAsync();

        var recovered = DesignDocument.Recover(store.Entries()[0], env.Services);
        Assert.Equal(path, recovered.FilePath);
        Assert.True(recovered.IsDirty);
        Assert.Equal(original.AutosaveId, recovered.AutosaveId);
        Assert.Single(recovered.Model.Design.Elements);

        recovered.Autosaves = store;
        recovered.DiscardAutosave();
        Assert.Empty(store.Entries());
    }

    [Fact]
    public void UntitledRecoveriesKeepTheirName()
    {
        using var env = new TestEnvironment();
        var store = new AutosaveStore(env.PathFor("Autosave"));
        store.Write(Guid.NewGuid(), Make.Design().Encode(), env.PathFor("deleted.wheelhouse"), "Untitled 3");
        var recovered = DesignDocument.Recover(store.Entries()[0], env.Services);
        Assert.True(recovered.IsUntitled);
        Assert.Equal("Untitled 3", recovered.DisplayName);
    }
}
