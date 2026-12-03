using SkiaSharp;
using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// Text effects, curved text and gradient fills (the Mac's EditorModel+TextStyle), with their
/// undo names, limits and coalescing.
public class TextEffectEditingTests
{
    static TextContent TextOf(EditorModel model, int index = 0) => (TextContent)model.Design.Elements[index].Content;

    [Fact]
    public void ChoosingAnEffectUsesItsStartingSettings()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        var color = TextOf(model).Color;

        model.SetTextEffect(TextEffectStyle.Shadow);
        Assert.Equal(TextEffect.Make(TextEffectStyle.Shadow, color), TextOf(model).Effect);
        Assert.Equal("Undo Shadow Effect", model.UndoManager.UndoMenuItemTitle);
        Assert.True(model.TextFormat.HasEffect);

        model.SetTextEffect(TextEffectStyle.Neon);
        Assert.Equal(TextEffectStyle.Neon, TextOf(model).Effect!.Style);
        Assert.Equal("Undo Neon Effect", model.UndoManager.UndoMenuItemTitle);

        model.SetTextEffect(null);
        Assert.Null(TextOf(model).Effect);
        Assert.Equal("Undo Remove Effect", model.UndoManager.UndoMenuItemTitle);
        Assert.False(model.TextFormat.HasEffect);

        model.Undo();
        Assert.Equal(TextEffectStyle.Neon, TextOf(model).Effect!.Style);
        model.Undo();
        Assert.Equal(TextEffectStyle.Shadow, TextOf(model).Effect!.Style);
    }

    [Fact]
    public void EffectColoursSuitTheFirstGradientColour()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        model.SetGradient(true);
        model.SetGradientColor(RGBAColor.White, 0);

        model.SetTextEffect(TextEffectStyle.Outline);
        // Light text gets a dark outline, as the Mac picks it.
        Assert.Equal(TextEffect.Make(TextEffectStyle.Outline, RGBAColor.White), TextOf(model).Effect);
        Assert.NotEqual(TextEffect.Make(TextEffectStyle.Outline, RGBAColor.Black).Color, TextOf(model).Effect!.Color);
    }

    [Fact]
    public void SlidersAreClampedAndADragIsOneUndoStep()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        model.SetTextEffect(TextEffectStyle.Shadow);

        model.SetTextEffectValue(80, TextEffectControl.Offset);
        model.SetTextEffectValue(250, TextEffectControl.Offset);
        Assert.Equal(100, TextOf(model).Effect!.Offset);
        Assert.Equal("Undo Effect Offset", model.UndoManager.UndoMenuItemTitle);
        model.SetTextEffectValue(-500, TextEffectControl.Direction);
        Assert.Equal(-180, TextOf(model).Effect!.Direction);
        Assert.Equal("Undo Effect Direction", model.UndoManager.UndoMenuItemTitle);
        model.SetTextEffectValue(double.NaN, TextEffectControl.Blur);
        Assert.Equal(0, TextOf(model).Effect!.Blur);

        model.Undo(); // the blur
        model.Undo(); // the direction
        model.Undo(); // both offset changes at once
        Assert.Equal(50, TextOf(model).Effect!.Offset);
        Assert.Equal("Undo Shadow Effect", model.UndoManager.UndoMenuItemTitle);

        // A pause starts a new step.
        model.SetTextEffectValue(60, TextEffectControl.Offset);
        env.Clock.Advance(2);
        model.SetTextEffectValue(70, TextEffectControl.Offset);
        model.Undo();
        Assert.Equal(60, TextOf(model).Effect!.Offset);
    }

    [Fact]
    public void EffectColoursCanGoBackToTheTextColour()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        model.SetTextEffect(TextEffectStyle.Echo);
        Assert.Null(TextOf(model).Effect!.Color);

        model.SetTextEffectColor(RGBAColor.BrandBlue);
        Assert.Equal(RGBAColor.BrandBlue, TextOf(model).Effect!.Color);
        Assert.Equal("Undo Effect Colour", model.UndoManager.UndoMenuItemTitle);
        model.SetTextEffectColor(null);
        Assert.Null(TextOf(model).Effect!.Color);

        model.SetTextEffect(TextEffectStyle.Glitch);
        model.SetGlitchColors(TextEffect.GlitchPairs[1].First, TextEffect.GlitchPairs[1].Second);
        model.SetTextEffectColor(RGBAColor.BrandOrange, second: true);
        Assert.Equal((TextEffect.GlitchPairs[1].First, RGBAColor.BrandOrange), (TextOf(model).Effect!.Color, TextOf(model).Effect!.SecondColor));

        // Without an effect there is nothing to colour.
        model.SetTextEffect(null);
        var steps = model.UndoManager.UndoMenuItemTitle;
        model.SetTextEffectColor(RGBAColor.White);
        Assert.Equal(steps, model.UndoManager.UndoMenuItemTitle);
    }

    [Fact]
    public void EffectsApplyToEverySelectedTextWithItsOwnColourButNotLockedOnes()
    {
        using var env = new TestEnvironment();
        var dark = Make.Text("Dark");
        var light = Make.Text("Light", y: 300);
        ((TextContent)light.Content).Color = RGBAColor.White;
        var locked = Make.Text("Locked", y: 500);
        locked.IsLocked = true;
        var shape = Make.Rect(0, 0, 10, 10);
        var model = env.Model(Make.Design(dark, light, locked, shape));
        model.SelectAll();
        Assert.Equal(new[] { dark.Id, light.Id }.Order(), model.TextTargets.Order());

        model.SetTextEffect(TextEffectStyle.Outline);
        Assert.Equal(TextEffect.Make(TextEffectStyle.Outline, RGBAColor.Black), TextOf(model, 0).Effect);
        Assert.Equal(TextEffect.Make(TextEffectStyle.Outline, RGBAColor.White), TextOf(model, 1).Effect);
        Assert.Null(TextOf(model, 2).Effect);
        Assert.Equal("Undo Outline Effect", model.UndoManager.UndoMenuItemTitle);

        model.Undo();
        Assert.Null(TextOf(model, 0).Effect);
        Assert.Null(TextOf(model, 1).Effect);
    }

    [Fact]
    public void TheGalleryHighlightsAStyleOnlyWhenEveryTextHasIt()
    {
        using var env = new TestEnvironment();
        var a = Make.Text("A");
        var b = Make.Text("B", y: 300);
        var model = env.Model(Make.Design(a, b));
        model.SelectAll();
        var gallery = new TextEffectsViewModel(model);

        gallery.ShowMany(model.TargetTexts());
        Assert.Equal("Text effects (2)", gallery.Title);
        Assert.Equal("None", gallery.Tiles.Single(t => t.IsSelected).Name);

        gallery.Tiles.Single(t => t.Style == TextEffectStyle.Glow).PickCommand.Execute(null);
        gallery.ShowMany(model.TargetTexts());
        Assert.Equal("Glow", gallery.Tiles.Single(t => t.IsSelected).Name);
        Assert.Empty(gallery.Controls); // several texts: the tiles alone
        Assert.Equal(TextEffectStyle.Glow, TextOf(model, 1).Effect!.Style);

        model.SetTextEffect(TextEffectStyle.Neon, [b.Id]);
        gallery.ShowMany(model.TargetTexts());
        Assert.DoesNotContain(gallery.Tiles, t => t.IsSelected);
    }

    [Fact]
    public void CurvingResizesTheBoxAboutItsCentre()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello"); // 100 × 46 of text in a 400-wide box at (100, 100)
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        var center = model.Design.Elements[0].Center;

        model.SetCurve(50);
        var element = model.Design.Elements[0];
        Assert.Equal(50, TextOf(model).Curve);
        Assert.Equal(new SizeD(85, 61), element.Frame.Size); // FakeTextMetrics.ArcSize at 50
        Assert.Equal(center, element.Center);
        Assert.Equal("Undo Curve Text", model.UndoManager.UndoMenuItemTitle);
        Assert.All(CanvasGeometry.Handles(element), h => Assert.True(h.IsCorner()));
        Assert.Equal("Straighten Text", model.TextFormat.CurveTitle);

        model.SetCurve(100);
        model.SetCurve(250);
        element = model.Design.Elements[0];
        Assert.Equal(100, TextOf(model).Curve);
        Assert.Equal(new SizeD(70, 76), element.Frame.Size);
        Assert.Equal(center, element.Center);
        Assert.Equal("Undo Curve", model.UndoManager.UndoMenuItemTitle);
        model.Undo(); // both curve changes at once
        Assert.Equal(50, TextOf(model).Curve);
        model.Redo();

        model.SetCurve(0);
        element = model.Design.Elements[0];
        Assert.False(TextOf(model).IsCurved);
        Assert.Equal("Undo Straighten Text", model.UndoManager.UndoMenuItemTitle);
        // One line again, half a font size wider than the text: 100 + 20.
        Assert.Equal(new RectD(240, 100, 120, 46), element.Frame);
        Assert.Contains(CanvasGeometry.Handles(element), h => !h.IsCorner());
    }

    [Fact]
    public void StraighteningLongTextKeepsItOnTheArtboard()
    {
        using var env = new TestEnvironment();
        var text = Make.Text(new string('a', 60), x: 0, width: 1200); // 1200 wide in one line
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        model.SetCurve(-40);
        var center = model.Design.Elements[0].Center;

        model.SetCurve(0);
        var frame = model.Design.Elements[0].Frame;
        Assert.Equal(972, frame.Width); // nine tenths of the 1080 artboard
        Assert.Equal(92, frame.Height); // wraps onto two lines
        Assert.Equal(center, model.Design.Elements[0].Center);
    }

    [Fact]
    public void CurvedTextBoxesFollowTheRealLayout()
    {
        using var env = new TestEnvironment();
        var services = new EditorServices
        {
            Preferences = env.Preferences, Importer = env.Importer, LogoFolders = env.LogoFolders,
            BackgroundRemover = env.Remover, TextMetrics = CoreTextMetrics.Shared, Time = env.Clock,
        };
        var text = Make.Text("Curved words", width: 600, fontSize: 60);
        var model = new EditorModel(Make.Design(text), services);
        model.Select(text.Id);
        var center = model.Design.Elements[0].Center;

        model.SetCurve(70);
        var element = model.Design.Elements[0];
        var content = TextOf(model);
        var arc = CoreTextMetrics.Shared.LayoutSize(content, element.Frame.Width);
        Assert.Equal(arc.Width, element.Frame.Width, 2);
        Assert.Equal(arc.Height, element.Frame.Height, 2);
        Assert.True(element.Frame.Height > 60 * 1.15, "An arc is taller than one straight line.");
        Assert.Equal(center.X, element.Center.X, 6);
        Assert.Equal(center.Y, element.Center.Y, 6);

        model.SetCurve(0);
        element = model.Design.Elements[0];
        var natural = CoreTextMetrics.Shared.NaturalSize(TextOf(model));
        Assert.Equal(natural.Width + 30, element.Frame.Width, 6);
        Assert.Equal(center.X, element.Center.X, 6);
    }

    [Fact]
    public void CurveTextTogglesAndEditsStraight()
    {
        using var env = new TestEnvironment();
        var a = Make.Text("Hello");
        var b = Make.Text("World", y: 300);
        var model = env.Model(Make.Design(a, b));
        model.Select(a.Id);
        model.SetCurve(-30);
        model.SelectAll();
        Assert.False(model.TextFormat.IsCurved);
        Assert.Equal("Curve Text", model.TextFormat.CurveTitle);

        model.ToggleCurve(); // not all curved: curve them all
        Assert.Equal((50.0, 50.0), (TextOf(model, 0).Curve, TextOf(model, 1).Curve));
        Assert.True(model.TextFormat.IsCurved);
        model.ToggleCurve();
        Assert.Equal((0.0, 0.0), (TextOf(model, 0).Curve, TextOf(model, 1).Curve));

        // In-place editing types curved text straight, at its natural width, on the same centre.
        model.Select(a.Id);
        model.SetCurve(50);
        var session = new CanvasTextSession(model, a.Id);
        var center = model.Design.Elements[0].Center;
        Assert.Equal(new RectD(center.X - 60, center.Y - 23, 120, 46), session.EditorFrame);
        var straight = new CanvasTextSession(model, b.Id);
        Assert.Equal(model.Design.Elements[1].Frame, straight.EditorFrame);
    }

    [Fact]
    public void GradientsKeepTwoToFiveColours()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        var color = TextOf(model).Color;

        model.SetGradient(true);
        Assert.Equal(TextGradient.Starting(color), TextOf(model).Gradient);
        Assert.Equal("Undo Gradient", model.UndoManager.UndoMenuItemTitle);
        int starting = TextOf(model).Gradient!.Colors.Count;
        Assert.InRange(starting, 2, TextGradient.MaximumColors);

        while (TextOf(model).Gradient!.Colors.Count < TextGradient.MaximumColors)
        {
            var last = TextOf(model).Gradient!.Colors[^1];
            model.AddGradientColor();
            Assert.Equal(last.Lightened(0.5), TextOf(model).Gradient!.Colors[^1]);
            Assert.Equal("Undo Add Gradient Colour", model.UndoManager.UndoMenuItemTitle);
        }
        model.SetGradientAngle(10);
        model.AddGradientColor(); // already five: nothing changes
        Assert.Equal(TextGradient.MaximumColors, TextOf(model).Gradient!.Colors.Count);
        Assert.Equal("Undo Gradient Angle", model.UndoManager.UndoMenuItemTitle);

        while (TextOf(model).Gradient!.Colors.Count > 2) model.RemoveGradientColor(0);
        Assert.Equal("Undo Remove Gradient Colour", model.UndoManager.UndoMenuItemTitle);
        model.SetGradientAngle(20);
        model.RemoveGradientColor(0); // two left: nothing changes
        Assert.Equal(2, TextOf(model).Gradient!.Colors.Count);
        Assert.Equal("Undo Gradient Angle", model.UndoManager.UndoMenuItemTitle);

        // The first colour is the text colour too.
        model.SetGradientColor(RGBAColor.BrandBlue, 0);
        Assert.Equal(RGBAColor.BrandBlue, TextOf(model).Color);
        Assert.Equal("Undo Gradient Colour", model.UndoManager.UndoMenuItemTitle);
        model.SetGradientColor(RGBAColor.BrandOrange, 1);
        Assert.Equal(RGBAColor.BrandBlue, TextOf(model).Color);

        model.SetGradientAngle(400);
        Assert.Equal(360, TextOf(model).Gradient!.Angle);
        model.ReverseGradient();
        Assert.Equal([RGBAColor.BrandOrange, RGBAColor.BrandBlue], TextOf(model).Gradient!.Colors.ToList());
        Assert.Equal("Undo Reverse Gradient", model.UndoManager.UndoMenuItemTitle);

        model.SetGradient(false);
        Assert.Null(TextOf(model).Gradient);
        Assert.Equal("Undo Remove Gradient", model.UndoManager.UndoMenuItemTitle);
    }
}

/// The Text menu's commands: they act on the text being edited, or on every selected text that
/// isn't locked.
public class TextShortcutTests
{
    static TextContent TextOf(EditorModel model, int index = 0) => (TextContent)model.Design.Elements[index].Content;

    [Fact]
    public void BoldAndItalicUseEachFamilysOwnFaces()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var mono = Make.Text("Code", y: 300);
        ((TextContent)mono.Content).FontFamily = "Consolas";
        ((TextContent)mono.Content).PostScriptName = "Consolas";
        var model = env.Model(Make.Design(text, mono));

        model.Select(text.Id);
        model.ToggleTextBold();
        Assert.Equal("SegoeUI-Bold", TextOf(model).PostScriptName);
        Assert.True(model.TextFormat.IsBold);
        Assert.Equal("Undo Bold", model.UndoManager.UndoMenuItemTitle);
        model.ToggleTextItalic();
        Assert.Equal("SegoeUI-BoldItalic", TextOf(model).PostScriptName);
        Assert.Equal("Undo Italic", model.UndoManager.UndoMenuItemTitle);

        model.SelectAll();
        Assert.False(model.TextFormat.IsBold);
        model.ToggleTextBold(); // Segoe UI is bold already; Consolas has no bold face
        Assert.Equal("Consolas has no bold style", model.Toast);
        Assert.Equal("Consolas", TextOf(model, 1).PostScriptName);
        Assert.Equal("SegoeUI-BoldItalic", TextOf(model).PostScriptName);
    }

    [Fact]
    public void TogglesTurnOnUnlessEveryTextHasItAlready()
    {
        using var env = new TestEnvironment();
        var a = Make.Text("A");
        var b = Make.Text("B", y: 300);
        ((TextContent)b.Content).Underline = true;
        var model = env.Model(Make.Design(a, b));
        model.SelectAll();

        model.ToggleTextUnderline();
        Assert.True(TextOf(model, 0).Underline && TextOf(model, 1).Underline);
        Assert.True(model.TextFormat.IsUnderline);
        model.ToggleTextUnderline();
        Assert.False(TextOf(model, 0).Underline || TextOf(model, 1).Underline);
        Assert.Equal("Undo Underline", model.UndoManager.UndoMenuItemTitle);

        model.ToggleTextStrikethrough();
        Assert.Equal("Undo Strikethrough", model.UndoManager.UndoMenuItemTitle);
        model.ToggleTextUppercase();
        Assert.Equal("Undo All Caps", model.UndoManager.UndoMenuItemTitle);
        Assert.True(model.TextFormat is { IsStrikethrough: true, IsUppercase: true });

        model.SetTextAlignment(TextAlignment.Justified);
        Assert.Equal(TextAlignment.Justified, model.TextFormat.Alignment);
        Assert.Equal("Undo Alignment", model.UndoManager.UndoMenuItemTitle);
        model.SetTextAlignment(a.Id, TextAlignment.Right);
        Assert.Null(model.TextFormat.Alignment); // they differ
    }

    [Fact]
    public void BiggerAndSmallerStepByATenth()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello", fontSize: 40);
        ((TextContent)text.Content).LetterSpacing = 2;
        ((TextContent)text.Content).Outline = new Stroke(RGBAColor.Black, 4);
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);

        model.StepFontSize(up: true);
        Assert.Equal(44, TextOf(model).FontSize);
        Assert.Equal(2.2, TextOf(model).LetterSpacing, 6);
        Assert.Equal(4.4, TextOf(model).Outline!.Width, 6);
        Assert.Equal("Undo Bigger Text", model.UndoManager.UndoMenuItemTitle);

        model.Undo();
        model.StepFontSize(up: false);
        Assert.Equal(36.5, TextOf(model).FontSize); // 36.36 to the nearest half point
        Assert.Equal("Undo Smaller Text", model.UndoManager.UndoMenuItemTitle);

        model.SetFontSize(text.Id, 1);
        model.StepFontSize(up: false);
        Assert.Equal(1, TextOf(model).FontSize);
    }

    [Fact]
    public void LetterAndLineSpacingStepWithinTheirRanges()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello", fontSize: 40);
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);

        model.StepLetterSpacing(up: true);
        Assert.Equal(0.8, TextOf(model).LetterSpacing, 6); // 2% of 40
        Assert.Equal("Undo Letter Spacing", model.UndoManager.UndoMenuItemTitle);
        model.SetLetterSpacing(text.Id, 31.5);
        model.StepLetterSpacing(up: true);
        Assert.Equal(32, TextOf(model).LetterSpacing, 6); // 0.8 × 40
        model.SetLetterSpacing(text.Id, -7.5);
        model.StepLetterSpacing(up: false);
        Assert.Equal(-8, TextOf(model).LetterSpacing, 6); // −0.2 × 40
        Assert.Equal((-8.0, 32.0), EditorModel.LetterSpacingRange(40));

        model.StepLineHeight(up: true);
        Assert.Equal(1.25, TextOf(model).LineHeight, 6);
        Assert.Equal("Undo Line Height", model.UndoManager.UndoMenuItemTitle);
        model.SetLineHeight(text.Id, 0.55);
        model.StepLineHeight(up: false);
        Assert.Equal(0.5, TextOf(model).LineHeight, 6);
        model.SetLineHeight(text.Id, 3);
        model.StepLineHeight(up: true);
        Assert.Equal(3, TextOf(model).LineHeight, 6);
    }

    [Fact]
    public void CommandsActOnTheTextBeingEditedOrUnlockedSelectedTexts()
    {
        using var env = new TestEnvironment();
        var a = Make.Text("A");
        var b = Make.Text("B", y: 300);
        var locked = Make.Text("Locked", y: 500);
        locked.IsLocked = true;
        var model = env.Model(Make.Design(a, b, locked));

        Assert.False(model.HasTextTargets);
        Assert.Equal(TextFormatState.None, model.TextFormat);
        model.Select(locked.Id);
        Assert.False(model.HasTextTargets);
        model.ToggleTextUnderline();
        Assert.False(TextOf(model, 2).Underline);

        model.SelectAll();
        Assert.Equal(2, model.TextTargets.Count);
        model.BeginTextEditing(b.Id);
        Assert.Equal([b.Id], model.TextTargets);
        model.ToggleTextUppercase();
        Assert.True(TextOf(model, 1).Uppercase);
        Assert.False(TextOf(model, 0).Uppercase);
        model.EndTextEditing(commit: true);
    }
}

/// The inspector's Gradient, Text effects and Curve sections.
public class TextStyleInspectorTests
{
    static TextContent TextOf(EditorModel model, int index = 0) => (TextContent)model.Design.Elements[index].Content;

    [Fact]
    public void TilesNameAndPickEffects()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        var inspector = new TextInspectorViewModel(model, new FakeFontCatalog());
        inspector.Show(text);
        var effects = inspector.Effects;

        Assert.Equal(11, effects.Tiles.Count);
        Assert.Equal(("None", "No effect", "No effect"), (effects.Tiles[0].Name, effects.Tiles[0].AccessibleName, effects.Tiles[0].Summary));
        Assert.Equal(("Shadow", "Shadow effect"), (effects.Tiles[1].Name, effects.Tiles[1].AccessibleName));
        Assert.Equal(TextEffectStyle.Shadow.Summary(), effects.Tiles[1].Summary);
        Assert.Equal("Text effects", effects.Title);
        Assert.True(effects.Tiles[0].IsSelected);
        Assert.False(effects.HasEffect);

        effects.Tiles[1].PickCommand.Execute(null);
        inspector.Show(model.Design.Elements[0]);
        Assert.Equal(TextEffectStyle.Shadow, TextOf(model).Effect!.Style);
        Assert.Equal("Shadow", effects.Tiles.Single(t => t.IsSelected).Name);
        Assert.Equal(["Offset", "Direction", "Blur", "Transparency", "Colour"], effects.Controls.Select(c => c.Label));
        var direction = effects.Controls[1];
        Assert.Equal((-180.0, 180.0), (direction.Minimum, direction.Maximum));
        Assert.Equal(NumberDisplay.WholeDegrees, direction.Display);
        Assert.Equal((0.0, 100.0), (effects.Controls[0].Minimum, effects.Controls[0].Maximum));

        effects.Controls[0].Value = 75;
        Assert.Equal(75, TextOf(model).Effect!.Offset);
        Assert.Equal("Undo Effect Offset", model.UndoManager.UndoMenuItemTitle);

        effects.Tiles[0].PickCommand.Execute(null);
        inspector.Show(model.Design.Elements[0]);
        Assert.Null(TextOf(model).Effect);
        Assert.Empty(effects.Controls);
    }

    [Fact]
    public void EchoStartsInTheTextColour()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        var inspector = new TextInspectorViewModel(model, new FakeFontCatalog());
        inspector.Show(text);
        inspector.Effects.Pick(TextEffectStyle.Echo);
        inspector.Show(model.Design.Elements[0]);

        var color = inspector.Effects.Controls.Single(c => c.IsColor);
        Assert.Equal("Colour (text colour)", color.ColorLabel);
        Assert.Equal(TextOf(model).Color, color.Color);
        Assert.False(color.CanUseTextColor);

        color.Color = RGBAColor.BrandOrange;
        inspector.Show(model.Design.Elements[0]);
        color = inspector.Effects.Controls.Single(c => c.IsColor);
        Assert.Equal("Colour", color.ColorLabel);
        Assert.True(color.CanUseTextColor);

        color.UseTextColorCommand.Execute(null);
        Assert.Null(TextOf(model).Effect!.Color);
    }

    [Fact]
    public void GlitchOffersItsColourPairs()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        var inspector = new TextInspectorViewModel(model, new FakeFontCatalog());
        inspector.Show(text);
        inspector.Effects.Pick(TextEffectStyle.Glitch);
        inspector.Show(model.Design.Elements[0]);

        var pair = inspector.Effects.Controls.Single(c => c.IsColorPair);
        Assert.Equal(["Offset", "Direction", "Colours"], inspector.Effects.Controls.Select(c => c.Label));
        Assert.Equal(["Cyan and pink", "Blue and red"], pair.PairChoices.Select(c => c.Title));
        Assert.Equal("Cyan and pink", pair.SelectedPair?.Title);

        pair.SelectedPair = pair.PairChoices[1];
        Assert.Equal((TextEffect.GlitchPairs[1].First, TextEffect.GlitchPairs[1].Second), (TextOf(model).Effect!.Color, TextOf(model).Effect!.SecondColor));

        inspector.Show(model.Design.Elements[0]);
        pair = inspector.Effects.Controls.Single(c => c.IsColorPair);
        pair.SecondColor = RGBAColor.White;
        inspector.Show(model.Design.Elements[0]);
        pair = inspector.Effects.Controls.Single(c => c.IsColorPair);
        Assert.Equal("Custom", pair.SelectedPair?.Title);
        Assert.Equal(3, pair.PairChoices.Count);
    }

    [Fact]
    public void GradientRows()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        var inspector = new TextInspectorViewModel(model, new FakeFontCatalog());
        inspector.Show(text);
        Assert.Equal("Text colour", inspector.TextColorLabel);

        inspector.HasGradient = true;
        inspector.Show(model.Design.Elements[0]);
        Assert.Equal("Text colour (first gradient colour)", inspector.TextColorLabel);
        Assert.Equal(TextOf(model).Gradient!.Colors.Count, inspector.GradientStops.Count);
        Assert.Equal(("Colour 1", "Remove colour 1"), (inspector.GradientStops[0].Label, inspector.GradientStops[0].RemoveHelp));
        Assert.All(inspector.GradientStops, s => Assert.False(s.CanRemove));
        Assert.True(inspector.CanAddGradientColor);

        inspector.AddGradientColorCommand.Execute(null);
        inspector.Show(model.Design.Elements[0]);
        Assert.All(inspector.GradientStops, s => Assert.True(s.CanRemove));
        inspector.GradientStops[^1].RemoveCommand.Execute(null);
        inspector.Show(model.Design.Elements[0]);
        Assert.Equal(TextOf(model).Gradient!.Colors.Count, inspector.GradientStops.Count);

        inspector.TextColor = RGBAColor.BrandBlue; // the first gradient colour
        Assert.Equal(RGBAColor.BrandBlue, TextOf(model).Gradient!.Colors[0]);
        inspector.GradientStops[1].Color = RGBAColor.BrandOrange;
        Assert.Equal(RGBAColor.BrandOrange, TextOf(model).Gradient!.Colors[1]);
        inspector.GradientAngle = 90;
        Assert.Equal(90, TextOf(model).Gradient!.Angle);
        inspector.ReverseGradientCommand.Execute(null);
        Assert.Equal(RGBAColor.BrandOrange, TextOf(model).Gradient!.Colors[0]);

        inspector.HasGradient = false;
        Assert.Null(TextOf(model).Gradient);
    }

    [Fact]
    public void CurveSwitchAndSlider()
    {
        using var env = new TestEnvironment();
        var text = Make.Text("Hello");
        var model = env.Model(Make.Design(text));
        model.Select(text.Id);
        var inspector = new TextInspectorViewModel(model, new FakeFontCatalog());
        inspector.Show(text);

        inspector.IsCurved = true;
        inspector.Show(model.Design.Elements[0]);
        Assert.Equal(50, inspector.Curve);
        inspector.Curve = 0.3; // the slider never straightens the text
        Assert.Equal(1, TextOf(model).Curve);
        inspector.Curve = -0.2;
        Assert.Equal(-1, TextOf(model).Curve);
        inspector.Curve = 42.6;
        Assert.Equal(43, TextOf(model).Curve);
        inspector.Show(model.Design.Elements[0]);
        inspector.IsCurved = false;
        Assert.Equal(0, TextOf(model).Curve);
    }

    [Fact]
    public void EffectTilesAreDrawnByTheRenderer()
    {
        using var none = PanelPreviews.EffectTile(null, 2)!;
        using var outline = PanelPreviews.EffectTile(TextEffectStyle.Outline, 2)!;
        Assert.Equal((132, 84), (none.Width, none.Height));
        using var bitmap = SKBitmap.FromImage(outline);
        var corner = bitmap.GetPixel(1, 1); // the light card (#f4f4f6), inside the bitmap
        Assert.InRange(corner.Red, 0xf3, 0xf5);
        Assert.InRange(corner.Blue, 0xf5, 0xf7);
        Assert.NotEqual(ImageImport.EncodePng(none), ImageImport.EncodePng(outline));
        Assert.Equal(PanelPreviews.EffectTileInk, PanelPreviews.EffectTileContent(TextEffectStyle.Glow).Color);
        Assert.Equal(PanelPreviews.NeonTileInk, PanelPreviews.EffectTileContent(TextEffectStyle.Neon).Color);
    }
}
