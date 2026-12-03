using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// Text styling beyond the font: Canva-style effects, curved text, gradient fills, and the keyboard
/// shortcuts for formatting (the Mac's EditorModel+TextStyle). Commands act on the text being
/// edited, or else on every selected unlocked text element (<see cref="TextTargets"/>); the
/// inspector passes its own element instead. Undo names, coalescing keys and limits are the Mac's.
public sealed partial class EditorModel
{
    /// The text elements formatting commands apply to: the text being edited, or else every
    /// selected text element that isn't locked.
    public IReadOnlyList<Guid> TextTargets =>
        _editingTextId is { } editing
            ? [editing]
            : SelectedElements.Where(e => e.Kind == ElementKind.Text && !e.IsLocked).Select(e => e.Id).ToList();

    public bool HasTextTargets => TextTargets.Count > 0;

    /// The current text of each of <paramref name="ids"/> (the <see cref="TextTargets"/> when null).
    public IReadOnlyList<TextContent> TargetTexts(IReadOnlyCollection<Guid>? ids = null) =>
        (ids ?? TextTargets).Select(id => _design.FindElement(id)?.Content).OfType<TextContent>().ToList();

    /// What the Text menu shows checked for the <see cref="TextTargets"/>.
    public TextFormatState TextFormat
    {
        get
        {
            var texts = TargetTexts();
            if (texts.Count == 0) return TextFormatState.None;
            var traits = texts.Select(FaceTraits).ToList();
            var alignment = texts[0].Alignment;
            return new TextFormatState(
                IsBold: traits.All(t => t.IsBold),
                IsItalic: traits.All(t => t.Italic),
                IsUnderline: texts.All(t => t.Underline),
                IsStrikethrough: texts.All(t => t.Strikethrough),
                IsUppercase: texts.All(t => t.Uppercase),
                Alignment: texts.All(t => t.Alignment == alignment) ? alignment : null,
                IsCurved: texts.All(t => t.IsCurved),
                HasEffect: texts.Any(t => t.Effect is not null));
        }
    }

    /// Changes the text of each of <paramref name="ids"/> (the <see cref="TextTargets"/> when null)
    /// in one undoable step. Changes with the same <paramref name="coalesce"/> key to the same
    /// elements merge, as slider drags do.
    public void ChangeText(string actionName, Action<TextContent> change, string? coalesce = null, IReadOnlyCollection<Guid>? ids = null)
    {
        var targets = (ids ?? TextTargets).ToHashSet();
        if (targets.Count == 0) return;
        var key = coalesce is null ? null : $"{coalesce}-{string.Join("", targets.Select(DesignJson.GuidString).Order(StringComparer.Ordinal))}";
        Perform(actionName, design =>
        {
            foreach (var element in design.Elements)
            {
                if (targets.Contains(element.Id) && element.Content is TextContent text) change(text);
            }
        }, key);
    }

    // MARK: - Effects

    /// Chooses an effect, with its starting settings, for each text (colours picked to suit its
    /// own text colour, or its first gradient colour), or removes the effect when null.
    public void SetTextEffect(TextEffectStyle? style, IReadOnlyCollection<Guid>? ids = null) =>
        ChangeText(style is { } s ? $"{s.DisplayName()} Effect" : "Remove Effect", text =>
        {
            var textColor = text.Gradient is { Colors.Count: > 0 } gradient ? gradient.Colors[0] : text.Color;
            text.Effect = style is { } chosen ? TextEffect.Make(chosen, textColor) : null;
        }, ids: ids);

    /// Changes one setting of the current effect (kept within its range).
    public void SetTextEffectValue(double value, TextEffectControl control, IReadOnlyCollection<Guid>? ids = null) =>
        ChangeText($"Effect {control.DisplayName()}", text => text.Effect?.SetValue(value, control),
                   coalesce: $"effect-{control.Raw()}", ids: ids);

    /// The effect's colour (or Glitch's second colour); null goes back to the text colour.
    public void SetTextEffectColor(RGBAColor? color, bool second = false, IReadOnlyCollection<Guid>? ids = null) =>
        ChangeText("Effect Colour", text =>
        {
            if (text.Effect is not { } effect) return;
            if (second) effect.SecondColor = color;
            else effect.Color = color;
        }, coalesce: second ? "effect-color2" : "effect-color", ids: ids);

    /// Both of Glitch's colours at once (one of <see cref="TextEffect.GlitchPairs"/>).
    public void SetGlitchColors(RGBAColor first, RGBAColor second, IReadOnlyCollection<Guid>? ids = null) =>
        ChangeText("Effect Colour", text =>
        {
            if (text.Effect is not { } effect) return;
            effect.Color = first;
            effect.SecondColor = second;
        }, ids: ids);

    // MARK: - Curve

    /// Bends the text into an arc (−100…100; positive arches up), or straightens it at 0. The box
    /// follows: see <see cref="FitTextHeights"/>.
    public void SetCurve(double value, IReadOnlyCollection<Guid>? ids = null)
    {
        bool wasCurved = TargetTexts(ids).Any(t => t.IsCurved);
        string action = value == 0 ? "Straighten Text" : wasCurved ? "Curve" : "Curve Text";
        double curve = double.IsNaN(value) ? 0 : Math.Clamp(value, -100, 100);
        ChangeText(action, text => text.Curve = curve, coalesce: value == 0 || !wasCurved ? null : "curve", ids: ids);
    }

    /// Curves straight text (by 50) or straightens curved text: the Text menu's Curve Text /
    /// Straighten Text.
    public void ToggleCurve()
    {
        var texts = TargetTexts();
        SetCurve(texts.Count > 0 && texts.All(t => t.IsCurved) ? 0 : 50);
    }

    // MARK: - Gradient

    /// Fills the letters with a gradient starting from the text colour, or goes back to one colour.
    public void SetGradient(bool on, IReadOnlyCollection<Guid>? ids = null) =>
        ChangeText(on ? "Gradient" : "Remove Gradient",
                   text => text.Gradient = on ? text.Gradient ?? TextGradient.Starting(text.Color) : null, ids: ids);

    /// Changes one gradient colour. The first one is also the text colour (used where a gradient
    /// can't be, and when the gradient is turned off).
    public void SetGradientColor(RGBAColor color, int index, IReadOnlyCollection<Guid>? ids = null) =>
        ChangeText("Gradient Colour", text =>
        {
            if (text.Gradient is not { } gradient || index < 0 || index >= gradient.Colors.Count) return;
            gradient.Colors[index] = color;
            if (index == 0) text.Color = color;
        }, coalesce: $"gradient-{index}", ids: ids);

    /// Adds a colour after the last (a lighter version of it), up to <see cref="TextGradient.MaximumColors"/>.
    public void AddGradientColor(IReadOnlyCollection<Guid>? ids = null) =>
        ChangeText("Add Gradient Colour", text =>
        {
            if (text.Gradient is not { Colors.Count: > 0 and < TextGradient.MaximumColors } gradient) return;
            gradient.Colors.Add(gradient.Colors[^1].Lightened(0.5));
        }, ids: ids);

    /// Removes one colour; a gradient keeps at least two.
    public void RemoveGradientColor(int index, IReadOnlyCollection<Guid>? ids = null) =>
        ChangeText("Remove Gradient Colour", text =>
        {
            if (text.Gradient is not { Colors.Count: > 2 } gradient || index < 0 || index >= gradient.Colors.Count) return;
            gradient.Colors.RemoveAt(index);
        }, ids: ids);

    /// The gradient's direction, 0…360° clockwise from left-to-right.
    public void SetGradientAngle(double angle, IReadOnlyCollection<Guid>? ids = null) =>
        ChangeText("Gradient Angle", text =>
        {
            if (text.Gradient is { } gradient) gradient.Angle = double.IsNaN(angle) ? 0 : Math.Clamp(angle, 0, 360);
        }, coalesce: "gradient-angle", ids: ids);

    /// Runs the colours the other way.
    public void ReverseGradient(IReadOnlyCollection<Guid>? ids = null) =>
        ChangeText("Reverse Gradient", text => text.Gradient?.Colors.Reverse(), ids: ids);

    // MARK: - Formatting shortcuts

    /// Bold on for every target (off when they are all bold already), using each family's own
    /// faces. Shows "<Family> has no bold style" when a family has none.
    public void ToggleTextBold() => ToggleTrait(TextTargets, bold: true);

    /// Italic on for every target (off when they are all italic already); see <see cref="ToggleTextBold"/>.
    public void ToggleTextItalic() => ToggleTrait(TextTargets, bold: false);

    public void ToggleTextUnderline()
    {
        bool on = !TargetTexts().All(t => t.Underline);
        ChangeText("Underline", t => t.Underline = on);
    }

    public void ToggleTextStrikethrough()
    {
        bool on = !TargetTexts().All(t => t.Strikethrough);
        ChangeText("Strikethrough", t => t.Strikethrough = on);
    }

    public void ToggleTextUppercase()
    {
        bool on = !TargetTexts().All(t => t.Uppercase);
        ChangeText("All Caps", t => t.Uppercase = on);
    }

    public void SetTextAlignment(TextAlignment alignment) => ChangeText("Alignment", t => t.Alignment = alignment);

    /// Font size up or down by a tenth, to the nearest half point (at least 1); letter spacing and
    /// the older outline scale with it. Effects are sized from the font size, so they follow.
    public void StepFontSize(bool up) =>
        ChangeText(up ? "Bigger Text" : "Smaller Text", text =>
        {
            double stepped = up ? text.FontSize * 1.1 : text.FontSize / 1.1;
            double size = Math.Clamp(Math.Round(stepped * 2, MidpointRounding.AwayFromZero) / 2, 1, MaximumFontSize);
            double scale = text.FontSize > 0 ? size / text.FontSize : 1;
            text.FontSize = size;
            text.LetterSpacing *= scale;
            if (text.Outline is { } outline) outline.Width *= scale;
        }, coalesce: "font-step");

    /// Letter spacing up or down by 2% of the font size, within the inspector's range.
    public void StepLetterSpacing(bool up) =>
        ChangeText("Letter Spacing", text =>
        {
            double step = text.FontSize * 0.02;
            var (minimum, maximum) = LetterSpacingRange(text.FontSize);
            text.LetterSpacing = Math.Clamp(text.LetterSpacing + (up ? step : -step), minimum, maximum);
        }, coalesce: "kern");

    /// Line spacing up or down by 0.1, between 0.5 and 3.
    public void StepLineHeight(bool up) =>
        ChangeText("Line Height", text =>
        {
            double stepped = Math.Round((text.LineHeight + (up ? 0.1 : -0.1)) * 100, MidpointRounding.AwayFromZero) / 100;
            text.LineHeight = Math.Clamp(stepped, 0.5, 3);
        }, coalesce: "lineHeight");

    /// The letter spacing the inspector's slider and the shortcuts allow: −0.2 to 0.8 × the font size.
    public static (double Minimum, double Maximum) LetterSpacingRange(double fontSize) => (-0.2 * fontSize, 0.8 * fontSize);

    /// Largest font size the inspector and the shortcuts set.
    public const double MaximumFontSize = 2000;
}

/// Which of the Text menu's toggles are on for the texts it acts on (each is on only when it is on
/// for all of them).
public sealed record TextFormatState(
    bool IsBold,
    bool IsItalic,
    bool IsUnderline,
    bool IsStrikethrough,
    bool IsUppercase,
    /// Shared by every text, or null when they differ.
    TextAlignment? Alignment,
    bool IsCurved,
    /// At least one of the texts has an effect.
    bool HasEffect)
{
    /// No text to act on.
    public static readonly TextFormatState None = new(false, false, false, false, false, null, false, false);

    /// "Curve Text", or "Straighten Text" when every text is curved.
    public string CurveTitle => IsCurved ? "Straighten Text" : "Curve Text";
}
