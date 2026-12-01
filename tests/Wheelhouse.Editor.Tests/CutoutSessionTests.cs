using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// The Cut-out Studio's session, driven the way the studio window drives it (on one UI thread).
/// The first test repeats the Mac's DebugAutomation Cut-out Studio checks with the real model.
public class CutoutSessionTests
{
    static MaskBitmap DiscMask(int width, int height, double cx, double cy, double r)
    {
        var mask = new MaskBitmap(width, height);
        mask.PaintStroke(new PointD(cx, cy), new PointD(cx, cy), r, 255);
        return mask;
    }

    [Fact]
    public Task MacWalkthroughChecks() => UiThread.Run(async () =>
    {
        CutoutFixture.RequireModel();
        using var env = new TestEnvironment();
        using var photo = CutoutImages.Photo();
        var (model, id) = CutoutFixture.ModelWith(env, photo, DiscMask(800, 600, 216, 330, 120));
        using var session = new CutoutSession(model, id);

        // studio opens existing cut-out
        Assert.Equal(CutoutMode.Current, session.Mode);
        Assert.Equal([CutoutMode.Subject, CutoutMode.ColorKey, CutoutMode.Current], session.AvailableModes);

        // studio finds subject
        session.Mode = CutoutMode.Subject;
        Assert.True(session.IsDetecting);
        Assert.True(session.IsWorking);
        Assert.Equal("Looking for the subject…", session.Message);
        await session.WhenIdleAsync();
        Assert.False(session.IsWorking);
        Assert.NotNull(session.Analysis);
        Assert.False(session.Analysis.IsEmpty);
        Assert.Equal("Found 2 subjects. Click one to include or exclude it.", session.Message);
        Assert.Equal(["Subject 1", "Subject 2"], session.Subjects.Select(s => s.Title));
        Assert.All(session.Subjects, s => Assert.True(s.IsSelected));

        // erase brush removes pixels
        double keptBefore = session.KeptFraction;
        session.Brush = CutoutBrush.Erase;
        double midY = session.WorkingHeight / 2.0;
        session.Paint(new PointD(0, midY), new PointD(session.WorkingWidth, midY), 60);
        session.FinishStroke();
        Assert.True(session.KeptFraction < keptBefore, $"{session.KeptFraction} vs {keptBefore}");

        // colour key keeps subject
        session.Mode = CutoutMode.ColorKey;
        await session.WhenIdleAsync();
        Assert.InRange(session.KeptFraction, 0.05, 0.95);

        // apply sets new mask
        var oldMask = CutoutFixture.Content(model, id).MaskAssetId;
        Assert.True(await session.ApplyAsync());
        var newMask = CutoutFixture.Content(model, id).MaskAssetId;
        Assert.NotNull(newMask);
        Assert.NotEqual(oldMask, newMask);
        Assert.Equal("Undo Cut Out Background", model.UndoManager.UndoMenuItemTitle);

        // undo cut-out
        model.Undo();
        Assert.Equal(oldMask, CutoutFixture.Content(model, id).MaskAssetId);
    });

    [Fact]
    public Task SubjectsCanBePickedInThePreviewOrTheList() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var photo = CutoutImages.Photo(400, 200);
        var (model, id) = CutoutFixture.ModelWith(env, photo);
        var engine = new ScriptedCutoutEngine { Analysis = ScriptedCutoutEngine.TwoSubjects };
        using var session = new CutoutSession(model, id, engine);
        Assert.Equal(CutoutMode.Subject, session.Mode);
        Assert.Equal([CutoutMode.Subject, CutoutMode.ColorKey], session.AvailableModes);
        await session.WhenIdleAsync();
        Assert.Equal(new HashSet<int> { 1, 2 }, session.SelectedSubjects);
        double both = session.KeptFraction;
        Assert.Equal(0.5 + 0.125 * 0.25, both, 3);

        // Clicking subject 2 in the preview leaves it out; clicking the background does nothing.
        Assert.Equal(CutoutClickResult.ToggledSubject, session.Click(new PointD(320, 70), 10));
        Assert.Equal(new HashSet<int> { 1 }, session.SelectedSubjects);
        Assert.False(session.Subjects[1].IsSelected);
        Assert.Equal(0.5, session.KeptFraction, 3);
        Assert.Equal(CutoutClickResult.None, session.Click(new PointD(390, 190), 10));

        // The check boxes do the same.
        session.Subjects[0].IsSelected = false;
        Assert.Empty(session.SelectedSubjects);
        Assert.Equal(0, session.KeptFraction);
        session.Subjects[1].IsSelected = true;
        Assert.Equal(new HashSet<int> { 2 }, session.SelectedSubjects);
        session.ToggleSubject(99); // unknown subjects are ignored
        Assert.Equal(new HashSet<int> { 2 }, session.SelectedSubjects);

        // Selections survive a trip to the colour key and back.
        session.Mode = CutoutMode.ColorKey;
        await session.WhenIdleAsync();
        session.Mode = CutoutMode.Subject;
        Assert.Equal(0.125 * 0.25, session.KeptFraction, 3);
        Assert.Equal(1, engine.AnalysisCalls);
        await session.DetectSubjectsAsync();
        Assert.Equal(2, engine.AnalysisCalls);
        Assert.Equal(new HashSet<int> { 1, 2 }, session.SelectedSubjects); // detecting again selects all
    });

    [Fact]
    public Task WithoutTheModelColourKeyAndBrushesStillWork() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var logo = CutoutImages.Logo();
        var (model, id) = CutoutFixture.ModelWith(env, logo);
        var engine = new ScriptedCutoutEngine { Available = false };
        using var session = new CutoutSession(model, id, engine);

        Assert.False(session.IsSubjectDetectionAvailable);
        Assert.Equal(CutoutMode.ColorKey, session.Mode);
        Assert.True(session.MessageIsError);
        Assert.Equal(BackgroundRemovalException.Describe(BackgroundRemovalError.ModelUnavailable), session.Message);
        await session.WhenIdleAsync();
        Assert.Equal(0, engine.AnalysisCalls);
        Assert.Equal(RGBAColor.White, session.KeyColor);
        Assert.InRange(session.KeptFraction, 0.15, 0.5);
        Assert.Equal(BackgroundRemovalException.Describe(BackgroundRemovalError.ModelUnavailable), session.Message); // still explained

        // Choosing Subject anyway explains again and falls back to the colour key.
        session.Mode = CutoutMode.Subject;
        await session.WhenIdleAsync();
        Assert.Equal(CutoutMode.ColorKey, session.Mode);
        Assert.True(session.MessageIsError);

        double before = session.KeptFraction;
        session.Brush = CutoutBrush.Keep;
        session.Paint(new PointD(0, 0), new PointD(100, 0), 20);
        session.FinishStroke();
        Assert.True(session.KeptFraction > before);
        Assert.True(await session.ApplyAsync());
        Assert.NotNull(CutoutFixture.Content(model, id).MaskAssetId);
    });

    [Fact]
    public Task NoSubjectFallsBackToTheColourKey() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var logo = CutoutImages.Logo();
        var (model, id) = CutoutFixture.ModelWith(env, logo);
        var engine = new ScriptedCutoutEngine { DetectionError = new BackgroundRemovalException(BackgroundRemovalError.NoSubjectFound) };
        using var session = new CutoutSession(model, id, engine);
        await session.WhenIdleAsync();
        Assert.Equal(CutoutMode.ColorKey, session.Mode);
        Assert.Equal(BackgroundRemovalException.Describe(BackgroundRemovalError.NoSubjectFound), session.Message);
        Assert.True(session.MessageIsError);
        Assert.Null(session.Analysis);
        Assert.Equal(1, engine.ColorKeyCalls);
        Assert.InRange(session.KeptFraction, 0.15, 0.5);
    });

    [Fact]
    public Task DetectionRunsOffTheUiThreadAndCanBeCancelled() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var photo = CutoutImages.Photo(200, 100);
        var (model, id) = CutoutFixture.ModelWith(env, photo);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new ScriptedCutoutEngine { Analysis = ScriptedCutoutEngine.TwoSubjects, DetectionGate = gate };
        var session = new CutoutSession(model, id, engine);
        Assert.True(session.IsDetecting);
        Assert.False(session.CanApply); // nothing to apply until a subject is found

        // Detecting again cancels the first run.
        var second = session.DetectSubjectsAsync();
        Assert.True(engine.DetectionTokens[0].IsCancellationRequested);
        Assert.False(engine.DetectionTokens[1].IsCancellationRequested);
        Assert.True(session.IsDetecting);

        // The UI thread stays free while detection waits: brushes work meanwhile.
        session.Brush = CutoutBrush.Erase;
        session.Paint(new PointD(10, 10), new PointD(10, 10), 5);
        session.FinishStroke();
        Assert.True(session.HasTouchUps);

        gate.SetResult();
        await second;
        Assert.False(session.IsDetecting);
        Assert.NotNull(session.Analysis);
        Assert.True(session.CanApply);

        // Closing the studio stops detection without touching the session or the design.
        var gate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.DetectionGate = gate2;
        var third = session.DetectSubjectsAsync();
        var analysis = session.Analysis;
        var design = model.Design;
        session.Dispose();
        await third;
        Assert.True(engine.DetectionTokens[2].IsCancellationRequested);
        Assert.Same(analysis, session.Analysis);
        Assert.Same(design, model.Design);
        Assert.False(await session.ApplyAsync());
        await session.WhenIdleAsync();
    });

    [Fact]
    public Task ColourKeyKeepsEnclosedAreasOnlyWhenAsked() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var logo = CutoutImages.Logo();
        var (model, id) = CutoutFixture.ModelWith(env, logo);
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        await session.WhenIdleAsync();
        Assert.True(session.Contiguous);
        var centre = new PointD(180, 200); // the white inside the ring
        Assert.Equal(255, session.PreviewMask![180, 200]);
        double enclosedKept = session.KeptFraction;

        session.Contiguous = false;
        await session.WhenIdleAsync();
        Assert.Equal(0, session.PreviewMask![(int)centre.X, (int)centre.Y]);
        Assert.True(session.KeptFraction < enclosedKept);
        Assert.Equal(255, session.PreviewMask[180, 200 - 112]); // the ring itself stays
        Assert.Equal(0, session.PreviewMask[5, 5]);
    });

    [Fact]
    public Task SliderChangesAreDebouncedAndClamped() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var logo = CutoutImages.Logo();
        var (model, id) = CutoutFixture.ModelWith(env, logo);
        var engine = new ScriptedCutoutEngine { Available = false };
        using var session = new CutoutSession(model, id, engine);
        await session.WhenIdleAsync();
        int keys = engine.ColorKeyCalls, refines = engine.RefineCalls;

        // A slider drag: many changes in a row key and refine once.
        for (int i = 1; i <= 10; i++) session.Tolerance = i * 0.02;
        Assert.True(session.IsKeying);
        await session.WhenIdleAsync();
        Assert.Equal(keys + 1, engine.ColorKeyCalls);
        Assert.Equal(refines + 1, engine.RefineCalls);
        Assert.Equal("20", session.ToleranceText);

        for (int i = 1; i <= 10; i++) session.Feather = i;
        Assert.True(session.IsRefining);
        await session.WhenIdleAsync();
        Assert.Equal(refines + 2, engine.RefineCalls);
        Assert.Equal("10 px", session.FeatherText);
        session.Feather = 2.54;
        Assert.Equal("2.5 px", session.FeatherText);

        session.Tolerance = 5;
        Assert.Equal(CutoutSession.MaxTolerance, session.Tolerance);
        session.Feather = -1;
        Assert.Equal(0, session.Feather);
        session.EdgeShift = -3.4;
        Assert.Equal(-3, session.EdgeShift);
        Assert.Equal("-3 px", session.EdgeShiftText);
        session.EdgeShift = 40;
        Assert.Equal(12, session.EdgeShift);
        session.BrushSize = 1000;
        Assert.Equal(160, session.BrushSize);
        session.BrushSize = 0;
        Assert.Equal(4, session.BrushSize);
        Assert.Equal("4 px", session.BrushSizeText);

        // [ and ] step the brush by about a fifth.
        session.BrushSize = 28;
        session.StepBrushSize(1);
        Assert.Equal(34, session.BrushSize);
        session.StepBrushSize(-2);
        Assert.Equal(23, session.BrushSize);
        session.BrushSize = 4;
        session.StepBrushSize(1);
        Assert.Equal(5, session.BrushSize);
        session.StepBrushSize(-5);
        Assert.Equal(4, session.BrushSize);
        session.StepBrushSize(40);
        Assert.Equal(160, session.BrushSize);
        await session.WhenIdleAsync();
    });

    [Fact]
    public Task EdgeRefinementShowsInThePreviewButNotTheKeptFraction() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var photo = CutoutImages.Photo(200, 100);
        var mask = DiscMask(200, 100, 100, 50, 30);
        var (model, id) = CutoutFixture.ModelWith(env, photo, mask);
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        await session.WhenIdleAsync();
        // Default softening of 1 px gives the edge intermediate values.
        Assert.InRange(session.PreviewMask![130, 50], 1, 254);

        session.Feather = 0;
        await session.WhenIdleAsync();
        Assert.Equal(mask, session.PreviewMask);
        double kept = session.KeptFraction;

        session.EdgeShift = 5;
        Assert.Equal(mask, session.PreviewMask); // the plain mask until refining finishes
        await session.WhenIdleAsync();
        Assert.Equal(mask.Shifted(5), session.PreviewMask);
        Assert.Equal(kept, session.KeptFraction);

        // Changing the edge again before refining finishes refines only the latest values.
        long revision = session.Revision;
        session.EdgeShift = -4;
        session.Feather = 3;
        await session.WhenIdleAsync();
        Assert.Equal(mask.Shifted(-4).Feathered(3), session.PreviewMask);
        Assert.True(session.Revision > revision);
    });

    [Fact]
    public Task BrushStrokesCanBeUndoneAndCleared() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var photo = CutoutImages.Photo(300, 200);
        var (model, id) = CutoutFixture.ModelWith(env, photo, DiscMask(300, 200, 150, 100, 60));
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        await session.WhenIdleAsync();
        double start = session.KeptFraction;
        Assert.False(session.HasTouchUps);
        Assert.False(session.CanUndoTouchUp);

        // With the brush off nothing is painted.
        session.Paint(new PointD(150, 100), new PointD(150, 100), 20);
        Assert.Equal(start, session.KeptFraction);

        var changes = new List<MaskRegion?>();
        session.PreviewChanged += (_, e) => changes.Add(e.Region);
        session.Brush = CutoutBrush.Erase;
        Assert.Equal(CutoutClickResult.Painted, session.Click(new PointD(150, 100), 10));
        session.Paint(new PointD(150, 100), new PointD(170, 100), 10);
        Assert.True(session.KeptFraction < start);
        Assert.Contains(changes, r => r is { } region && region.X <= 140 && region.Right >= 180);
        Assert.Equal(0, session.PreviewMask![160, 100]);
        session.FinishStroke();
        double afterErase = session.KeptFraction;

        session.Brush = CutoutBrush.Keep;
        session.Paint(new PointD(10, 10), new PointD(60, 10), 8);
        session.FinishStroke();
        Assert.True(session.KeptFraction > afterErase);
        Assert.True(session.CanUndoTouchUp);

        // Undo takes back one stroke at a time.
        session.UndoTouchUp();
        Assert.Equal(afterErase, session.KeptFraction, 6);
        session.UndoTouchUp();
        Assert.Equal(start, session.KeptFraction, 6);
        Assert.False(session.HasTouchUps);
        Assert.False(session.CanUndoTouchUp);

        // Clear Touch-ups removes every stroke, and can be undone too.
        session.Brush = CutoutBrush.Erase;
        session.Paint(new PointD(150, 0), new PointD(150, 200), 15);
        session.FinishStroke();
        double erased = session.KeptFraction;
        session.ClearTouchUps();
        Assert.Equal(start, session.KeptFraction, 6);
        Assert.False(session.HasTouchUps);
        session.UndoTouchUp();
        Assert.Equal(erased, session.KeptFraction, 6);
        Assert.True(session.HasTouchUps);
        await session.WhenIdleAsync();
    });

    [Fact]
    public Task PickingAColourSwitchesToTheColourKey() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var logo = CutoutImages.Logo();
        var (model, id) = CutoutFixture.ModelWith(env, logo, DiscMask(600, 400, 300, 200, 100));
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        Assert.Equal(CutoutMode.Current, session.Mode);
        Assert.Null(session.Message); // an existing cut-out needs no detection, so no model warning

        session.Contiguous = false; // the bar doesn't touch the edges
        session.Brush = CutoutBrush.Erase;
        session.IsPickingColor = true;
        Assert.Equal(CutoutClickResult.PickedColor, session.Click(new PointD(500, 200), 10)); // the orange bar
        Assert.False(session.IsPickingColor);
        Assert.Equal(CutoutMode.ColorKey, session.Mode);
        Assert.Equal(RGBAColor.BrandOrange.HexString, session.KeyColor.HexString);
        await session.WhenIdleAsync();
        Assert.Equal(0, session.PreviewMask![500, 200]);
        Assert.Equal(255, session.PreviewMask[5, 5]);
        Assert.False(session.HasTouchUps); // picking doesn't paint

        // Choosing a brush stops picking; out-of-range pixels are clamped to the image.
        session.IsPickingColor = true;
        session.Brush = CutoutBrush.Keep;
        Assert.False(session.IsPickingColor);
        Assert.Equal(RGBAColor.White, session.ColorAt(new PointD(-50, 9999)));
        session.KeyColor = RGBAColor.White;
        await session.WhenIdleAsync();
        Assert.Equal(0, session.PreviewMask[5, 5]);
    });

    [Fact]
    public Task ApplyUsesTheLatestColourKeyAndTheFullImageSize() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var big = CutoutImages.Draw(3600, 1200, c =>
        {
            c.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black };
            c.DrawRect(1200, 300, 1200, 600, paint);
        });
        var (model, id) = CutoutFixture.ModelWith(env, big);
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        Assert.Equal(3000, session.WorkingWidth);
        Assert.Equal(1000, session.WorkingHeight);
        Assert.Equal(new SizeD(3600, 1200), session.FullPixelSize);
        session.Feather = 0;

        // Apply straight after a change waits for the new key rather than using the old one.
        session.Tolerance = 0.3;
        Assert.True(session.IsKeying);
        Assert.True(await session.ApplyAsync());
        Assert.True(model.UndoManager.CanUndo);
        var applied = CutoutFixture.AppliedMask(model, id)!;
        Assert.Equal((3600, 1200), (applied.Width, applied.Height));
        Assert.Equal(0, applied[100, 100]);
        Assert.Equal(255, applied[1800, 600]);
        Assert.InRange(applied.Coverage, 0.16, 0.18);
        Assert.Null(session.Message);
        Assert.True(session.CanRestoreOriginal);
    });

    [Fact]
    public Task RestoreOriginalRemovesTheCutOutAsOneStep() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var photo = CutoutImages.Photo(200, 100);
        var (model, id) = CutoutFixture.ModelWith(env, photo, DiscMask(200, 100, 100, 50, 30));
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        Assert.True(session.CanRestoreOriginal);
        var mask = CutoutFixture.Content(model, id).MaskAssetId;
        session.RestoreOriginal();
        Assert.Null(CutoutFixture.Content(model, id).MaskAssetId);
        Assert.False(session.CanRestoreOriginal);
        Assert.Equal("Undo Restore Original", model.UndoManager.UndoMenuItemTitle);
        model.Undo();
        Assert.Equal(mask, CutoutFixture.Content(model, id).MaskAssetId);
        await session.WhenIdleAsync();
    });

    [Fact]
    public Task KeepingEverythingRemovesTheMask() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var photo = CutoutImages.Photo(200, 100);
        var (model, id) = CutoutFixture.ModelWith(env, photo, DiscMask(200, 100, 100, 50, 30));
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        session.Feather = 0;
        session.Brush = CutoutBrush.Keep;
        for (int y = 0; y <= 100; y += 20) session.Paint(new PointD(0, y), new PointD(200, y), 20);
        session.FinishStroke();
        Assert.Equal(1, session.KeptFraction);
        Assert.True(await session.ApplyAsync());
        Assert.Null(CutoutFixture.Content(model, id).MaskAssetId);
        Assert.Equal("Undo Cut Out Background", model.UndoManager.UndoMenuItemTitle);
    });

    [Fact]
    public Task SwitchingAwayFromTheColourKeyDropsAPendingKey() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var logo = CutoutImages.Logo(300, 200);
        var mask = DiscMask(300, 200, 150, 100, 50);
        var (model, id) = CutoutFixture.ModelWith(env, logo, mask);
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        session.Feather = 0;
        session.Mode = CutoutMode.ColorKey;
        Assert.True(session.IsKeying);
        session.Mode = CutoutMode.Current;
        Assert.False(session.IsKeying);
        await session.WhenIdleAsync();
        Assert.Equal(mask, session.PreviewMask); // the key that was under way never replaced the current cut-out
        Assert.Equal(mask.Coverage, session.KeptFraction, 6);
    });

    [Fact]
    public Task ApplyIncludesAStrokeStillBeingPainted() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var photo = CutoutImages.Photo(200, 100);
        var (model, id) = CutoutFixture.ModelWith(env, photo, DiscMask(200, 100, 100, 50, 40));
        using var session = new CutoutSession(model, id, new ScriptedCutoutEngine { Available = false });
        session.Feather = 0;
        session.Brush = CutoutBrush.Erase;
        session.Paint(new PointD(100, 0), new PointD(100, 100), 5); // no FinishStroke
        Assert.True(await session.ApplyAsync());
        var applied = CutoutFixture.AppliedMask(model, id)!;
        Assert.Equal(0, applied[100, 50]);
        Assert.Equal(255, applied[80, 50]);
        Assert.True(session.CanUndoTouchUp);
    });

    [Fact]
    public Task AFailedApplyIsReportedInTheStudio() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        using var photo = CutoutImages.Photo(200, 100);
        var (model, id) = CutoutFixture.ModelWith(env, photo, DiscMask(200, 100, 100, 50, 40));
        using var session = new CutoutSession(model, id, new FailingRefineEngine());
        var design = model.Design;
        Assert.False(await session.ApplyAsync());
        Assert.Same(design, model.Design);
        Assert.True(session.MessageIsError);
        Assert.Equal("The cut-out couldn't be applied. Out of paint.", session.Message);
        Assert.False(session.IsApplying);
        Assert.True(session.CanApply);
    });

    /// The real engine, except that refining the edge always fails.
    sealed class FailingRefineEngine : ICutoutEngine
    {
        public bool IsSubjectDetectionAvailable => false;
        public Task<SubjectAnalysis> AnalyzeSubjectsAsync(SKImage image, CancellationToken cancellationToken) =>
            CutoutEngine.Shared.AnalyzeSubjectsAsync(image, cancellationToken);
        public Task<MaskBitmap> ColorKeyMaskAsync(SKImage image, RGBAColor key, double tolerance, bool contiguous, CancellationToken cancellationToken) =>
            CutoutEngine.Shared.ColorKeyMaskAsync(image, key, tolerance, contiguous, cancellationToken);
        public Task<MaskBitmap> RefineAsync(MaskBitmap mask, int edgeShift, double feather, CancellationToken cancellationToken) =>
            Task.FromException<MaskBitmap>(new InvalidOperationException("Out of paint."));
        public RGBAColor DominantEdgeColor(SKImage image) => CutoutEngine.Shared.DominantEdgeColor(image);
    }

    [Fact]
    public Task UnreadableImageCannotBeApplied() => UiThread.Run(async () =>
    {
        using var env = new TestEnvironment();
        var assetId = Guid.NewGuid();
        var element = new Element(new RectD(0, 0, 100, 100), new ImageContent(assetId, new SizeD(100, 100)));
        var model = env.Model(new Design(new SizeD(500, 500))
        {
            Elements = new ValueList<Element>([element]),
            Assets = new AssetMap { [assetId] = [1, 2, 3, 4] },
        });
        using var session = new CutoutSession(model, element.Id, new ScriptedCutoutEngine());
        Assert.Null(session.Image);
        Assert.False(session.CanApply);
        Assert.True(session.MessageIsError);
        Assert.Equal("The image could not be read.", session.Message);
        Assert.Null(session.RenderPreview());
        Assert.Equal(CutoutClickResult.None, session.Click(new PointD(1, 1), 5));
        Assert.False(await session.ApplyAsync());
        await session.WhenIdleAsync();
    });
}
