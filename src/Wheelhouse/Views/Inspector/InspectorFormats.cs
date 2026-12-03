using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Inspector;

/// How the inspector's number fields and sliders show their values (the Mac's formats).
public static class InspectorFormats
{
    /// One decimal (the Mac's default slider readout).
    public static NumberDisplay Number { get; } = NumberDisplay.Number;

    /// Whole numbers ("6" sides).
    public static NumberDisplay Whole { get; } = new(0);

    /// Font sizes ("24 pt").
    public static NumberDisplay Points { get; } = new(1, "pt");

    /// Opacity and crop amounts ("85%").
    public static NumberDisplay Percent { get; } = NumberDisplay.Percent;

    /// Rotation ("12.5°").
    public static NumberDisplay Degrees { get; } = NumberDisplay.Degrees;

    /// Effect direction, gradient angle ("45°").
    public static NumberDisplay WholeDegrees { get; } = NumberDisplay.WholeDegrees;

    /// Line height ("1.15×").
    public static NumberDisplay Multiplier { get; } = NumberDisplay.Multiplier;
}
