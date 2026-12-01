using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class UndoManagerTests
{
    [Fact]
    public void NamesStepsLikeTheMac()
    {
        var undo = new UndoManager();
        Assert.Equal("Undo", undo.UndoMenuItemTitle);
        Assert.Equal("Redo", undo.RedoMenuItemTitle);
        Assert.False(undo.CanUndo);

        undo.RegisterUndo("Move", () => undo.RegisterUndo("Move", () => { }));
        Assert.Equal("Undo Move", undo.UndoMenuItemTitle);
        Assert.True(undo.CanUndo);

        undo.Undo();
        Assert.Equal("Undo", undo.UndoMenuItemTitle);
        Assert.Equal("Redo Move", undo.RedoMenuItemTitle);
        Assert.True(undo.CanRedo);
    }

    [Fact]
    public void StepsRegisteredWhileUndoingBecomeRedoAndViceVersa()
    {
        var undo = new UndoManager();
        int value = 0;
        void Set(int v, string name)
        {
            int old = value;
            value = v;
            undo.RegisterUndo(name, () => Set(old, name));
        }

        Set(1, "One");
        Set(2, "Two");
        undo.Undo();
        Assert.Equal(1, value);
        Assert.Equal("Redo Two", undo.RedoMenuItemTitle);
        undo.Undo();
        Assert.Equal(0, value);
        undo.Redo();
        undo.Redo();
        Assert.Equal(2, value);
        undo.Undo();
        Assert.Equal(1, value);

        // A new change clears what could be redone.
        Set(5, "Five");
        Assert.False(undo.CanRedo);
        Assert.Equal("Undo Five", undo.UndoMenuItemTitle);
    }

    [Fact]
    public void StateTokensComeBackWithUndoAndRedo()
    {
        var undo = new UndoManager();
        void Step() => undo.RegisterUndo("Step", Step);

        Assert.Equal(0, undo.StateToken);
        Step();
        long first = undo.StateToken;
        Step();
        long second = undo.StateToken;
        Assert.NotEqual(first, second);

        undo.Undo();
        Assert.Equal(first, undo.StateToken);
        undo.Undo();
        Assert.Equal(0, undo.StateToken);
        undo.Redo();
        Assert.Equal(first, undo.StateToken);
        undo.Redo();
        Assert.Equal(second, undo.StateToken);

        undo.Undo();
        Step();
        Assert.NotEqual(second, undo.StateToken);
    }

    [Fact]
    public void LevelsOfUndoDropsTheOldestSteps()
    {
        var undo = new UndoManager { LevelsOfUndo = 2 };
        int undone = 0;
        for (int i = 0; i < 5; i++) undo.RegisterUndo($"Step {i}", () => undone++);
        undo.Undo();
        undo.Undo();
        undo.Undo();
        Assert.Equal(2, undone);
        Assert.False(undo.CanUndo);
    }

    [Fact]
    public void RemoveAllActionsResets()
    {
        var undo = new UndoManager();
        undo.RegisterUndo("A", () => { });
        undo.RemoveAllActions();
        Assert.False(undo.CanUndo);
        Assert.Equal(0, undo.StateToken);
    }
}

public class EditorModelUndoTests
{
    [Fact]
    public void PerformRegistersANamedStepAndUndoRestoresDesignAndSelection()
    {
        using var env = new TestEnvironment();
        var rect = Make.Rect(10, 10, 100, 100);
        var model = env.Model(Make.Design(rect));
        model.Select(rect.Id);

        model.Nudge(5, 0);
        Assert.Equal(15, model.Design.Elements[0].Frame.X);
        Assert.Equal("Undo Move", model.UndoManager.UndoMenuItemTitle);

        model.Select(null);
        model.Undo();
        Assert.Equal(10, model.Design.Elements[0].Frame.X);
        Assert.Equal([rect.Id], model.Selection);
        Assert.Equal("Redo Move", model.UndoManager.RedoMenuItemTitle);

        model.Redo();
        Assert.Equal(15, model.Design.Elements[0].Frame.X);
    }

    [Fact]
    public void ChangesThatChangeNothingRegisterNothing()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Make.Design(Make.Rect(0, 0, 10, 10)));
        int changes = 0;
        model.DesignChanged += (_, _) => changes++;
        model.Perform("Nothing", _ => { });
        model.SetBackground(RGBAColor.White);
        Assert.False(model.UndoManager.CanUndo);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void EditsNeverChangeEarlierDesigns()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Make.Design(Make.Rect(0, 0, 10, 10)));
        var before = model.Design;
        model.Update(before.Elements[0].Id, "Move", e => e.Frame = new RectD(50, 50, 10, 10));
        Assert.Equal(0, before.Elements[0].Frame.X);
        Assert.NotSame(before, model.Design);
    }

    [Fact]
    public void SameKeyWithinTheWindowCoalescesIntoOneStep()
    {
        using var env = new TestEnvironment();
        var rect = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(rect));

        model.SetOpacity(rect.Id, 0.9);
        env.Clock.Advance(1);
        model.SetOpacity(rect.Id, 0.8);
        env.Clock.Advance(1); // the window is measured from the latest change
        model.SetOpacity(rect.Id, 0.7);
        model.Undo();
        Assert.Equal(1, model.Design.Elements[0].Opacity);
        Assert.False(model.UndoManager.CanUndo);
    }

    [Fact]
    public void SameKeyAfterTheWindowStartsANewStep()
    {
        using var env = new TestEnvironment();
        var rect = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(rect));

        model.SetOpacity(rect.Id, 0.9);
        env.Clock.Advance(1.6);
        model.SetOpacity(rect.Id, 0.8);
        model.Undo();
        Assert.Equal(0.9, model.Design.Elements[0].Opacity);
    }

    [Fact]
    public void DifferentKeysElementsAndBreaksStartNewSteps()
    {
        using var env = new TestEnvironment();
        var a = Make.Rect(0, 0, 10, 10);
        var b = Make.Rect(20, 0, 10, 10);
        var model = env.Model(Make.Design(a, b));

        model.SetOpacity(a.Id, 0.5);
        model.SetOpacity(b.Id, 0.5); // same key, other element
        model.SetRotation(b.Id, 10); // other key
        model.BreakCoalescing();
        model.SetRotation(b.Id, 20);

        model.Undo();
        Assert.Equal(10, model.Design.Elements[1].Rotation);
        model.Undo();
        Assert.Equal(0, model.Design.Elements[1].Rotation);
        model.Undo();
        Assert.Equal(1, model.Design.Elements[1].Opacity);
        Assert.Equal(0.5, model.Design.Elements[0].Opacity);
        model.Undo();
        Assert.Equal(1, model.Design.Elements[0].Opacity);
    }

    [Fact]
    public void UpdateSelectedCoalescesPerSelection()
    {
        using var env = new TestEnvironment();
        var a = Make.Rect(0, 0, 10, 10);
        var b = Make.Rect(20, 0, 10, 10);
        var model = env.Model(Make.Design(a, b));
        model.Selection = new HashSet<Guid> { a.Id, b.Id };
        model.SetSelectedOpacity(0.5);
        model.SetSelectedOpacity(0.4);
        model.Selection = new HashSet<Guid> { a.Id };
        model.SetSelectedOpacity(0.3);

        model.Undo();
        Assert.Equal(0.4, model.Design.Elements[0].Opacity);
        model.Undo();
        Assert.Equal(1, model.Design.Elements[0].Opacity);
        Assert.Equal(1, model.Design.Elements[1].Opacity);
    }

    [Fact]
    public void AnInteractionIsOneUndoStep()
    {
        using var env = new TestEnvironment();
        var rect = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(rect));

        model.BeginInteraction();
        Assert.True(model.IsInteracting);
        for (int i = 1; i <= 3; i++)
        {
            int dx = i * 10;
            model.UpdateInteraction(d => d.Elements[0].Frame = new RectD(dx, 0, 10, 10));
        }
        model.SetOpacity(rect.Id, 0.5); // folds into the drag
        Assert.False(model.UndoManager.CanUndo);
        model.EndInteraction("Move");

        Assert.Equal("Undo Move", model.UndoManager.UndoMenuItemTitle);
        model.Undo();
        Assert.Equal(0, model.Design.Elements[0].Frame.X);
        Assert.Equal(1, model.Design.Elements[0].Opacity);
        Assert.False(model.UndoManager.CanUndo);
    }

    [Fact]
    public void InteractionsWithoutChangesAndCancelledOnesLeaveNoStep()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Make.Design(Make.Rect(0, 0, 10, 10)));
        model.BeginInteraction();
        model.EndInteraction("Move");
        Assert.False(model.UndoManager.CanUndo);

        model.BeginInteraction();
        model.UpdateInteraction(d => d.Elements[0].Frame = new RectD(99, 0, 10, 10));
        model.CancelInteraction();
        Assert.Equal(0, model.Design.Elements[0].Frame.X);
        Assert.False(model.UndoManager.CanUndo);
        Assert.False(model.IsInteracting);
    }

    [Fact]
    public void OneDesignChangedNotificationPerChange()
    {
        using var env = new TestEnvironment();
        var rect = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(rect));
        int events = 0, designNotifications = 0;
        model.DesignChanged += (_, _) => events++;
        model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EditorModel.Design)) designNotifications++; };
        long revision = model.Revision;

        model.SetOpacity(rect.Id, 0.5);
        Assert.Equal(1, events);
        Assert.Equal(1, designNotifications);
        Assert.Equal(revision + 1, model.Revision);

        model.Undo();
        Assert.Equal(2, events);
        Assert.Equal(2, designNotifications);
    }

    [Fact]
    public void LoadDesignForgetsHistoryAndReplaceDesignIsUndoable()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Make.Design(Make.Rect(0, 0, 10, 10)));
        model.SetBackground(RGBAColor.Black);
        model.LoadDesign(Make.Design());
        Assert.False(model.UndoManager.CanUndo);
        Assert.Empty(model.Design.Elements);

        var restored = Make.Design(Make.Rect(1, 2, 3, 4));
        model.ReplaceDesign(restored, "Restore Version");
        Assert.Single(model.Design.Elements);
        Assert.Equal("Undo Restore Version", model.UndoManager.UndoMenuItemTitle);
        model.Undo();
        Assert.Empty(model.Design.Elements);
    }
}

public class TextEditingTests
{
    [Fact]
    public void EditingInPlaceIsOneEditTextStep()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        int commits = 0;
        model.CanvasCommands.CommitTextEditing = () => commits++;

        model.BeginTextEditing(text.Id);
        Assert.Equal(text.Id, model.EditingTextId);
        Assert.Equal([text.Id], model.Selection);
        model.UpdateInteraction(d => ((TextContent)d.Elements[0].Content).Text = "Hello there");
        model.EndTextEditing(commit: true);

        Assert.Equal(1, commits);
        Assert.Null(model.EditingTextId);
        Assert.Equal("Undo Edit Text", model.UndoManager.UndoMenuItemTitle);
        model.Undo();
        Assert.Equal("Hello", ((TextContent)model.Design.Elements[0].Content).Text);
    }

    [Fact]
    public void EmptyTextBoxesAreRemovedWhenEditingEnds()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.BeginTextEditing(text.Id);
        model.UpdateInteraction(d => ((TextContent)d.Elements[0].Content).Text = "  \n ");
        model.EndTextEditing(commit: true);
        Assert.Empty(model.Design.Elements);
        Assert.Empty(model.Selection);
        model.Undo();
        Assert.Single(model.Design.Elements);
    }

    [Fact]
    public void CancellingRestoresTheTextAndLockedTextIsNotEditable()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var locked = Make.Text("Locked");
        locked.IsLocked = true;
        var model = env.Model(Make.Design(text, locked));

        model.BeginTextEditing(locked.Id);
        Assert.Null(model.EditingTextId);

        model.BeginTextEditing(text.Id);
        model.UpdateInteraction(d => ((TextContent)d.Elements[0].Content).Text = "Changed");
        model.EndTextEditing(commit: false);
        Assert.Equal("Hello", ((TextContent)model.Design.Elements[0].Content).Text);
        Assert.False(model.UndoManager.CanUndo);
    }

    [Fact]
    public void SelectingSomethingElseFinishesEditing()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var rect = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(text, rect));
        model.BeginTextEditing(text.Id);
        model.UpdateInteraction(d => ((TextContent)d.Elements[0].Content).Text = "Typed");
        model.Select(rect.Id);
        Assert.Null(model.EditingTextId);
        Assert.Equal("Undo Edit Text", model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void TextBoxesGrowWithTheirTextKeepingTheTopEdge()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello", x: 100, y: 100, width: 200, fontSize: 40); // 20 px per character → 10 per line
        var model = env.Model(Make.Design(text));

        model.SetText(text.Id, "Hello there, this wraps");  // 23 characters → 3 lines
        var element = model.Design.Elements[0];
        Assert.Equal(3 * 40 * 1.15, element.Frame.Height, 6);
        Assert.Equal(100, element.Frame.Y, 6);
        Assert.Equal("Hello there, this wraps", element.Name);
    }

    [Fact]
    public void RotatedTextGrowsDownwardsAlongItsOwnAxis()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello", x: 100, y: 100, width: 200, fontSize: 40);
        text.Rotation = 90;
        var model = env.Model(Make.Design(text));
        var topBefore = new PointD(100, 0).Applying(model.Design.Elements[0].Transform);

        model.SetText(text.Id, "Hello there, this wraps");
        var element = model.Design.Elements[0];
        var topAfter = new PointD(element.Frame.Width / 2, 0).Applying(element.Transform);
        Assert.Equal(topBefore.X, topAfter.X, 6);
        Assert.Equal(topBefore.Y, topAfter.Y, 6);
    }

    [Fact]
    public void UndoWhileEditingCancelsTheEdit()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.SetBackground(RGBAColor.Black);
        model.BeginTextEditing(text.Id);
        model.UpdateInteraction(d => ((TextContent)d.Elements[0].Content).Text = "Typed");
        model.Undo();
        Assert.Null(model.EditingTextId);
        Assert.Equal(RGBAColor.White, model.Design.Background);
        Assert.Equal("Hello", ((TextContent)model.Design.Elements[0].Content).Text);
    }
}
