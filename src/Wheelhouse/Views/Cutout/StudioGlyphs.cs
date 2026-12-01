using System.Windows.Media;
using Wheelhouse.Core;

namespace Wheelhouse.Views.Cutout;

/// Segoe Fluent Icons (Segoe MDL2 Assets on Windows 10) used by the studio and export windows, in
/// place of the Mac's SF Symbols (cursorarrow, eraser, paintbrush.pointed, eyedropper…).
public static class StudioGlyphs
{
    public const string Select = "";   // TouchPointer
    public const string Erase = "";    // EraseTool
    public const string Keep = "";     // Personalize (a paintbrush)
    public const string Pick = "";     // Color
    public const string ZoomIn = "";
    public const string ZoomOut = "";
    public const string Warning = "";
    public const string OpenFolder = ""; // FolderOpen
}

/// A colour offered as a one-click swatch.
public sealed record ColorSwatch(string Name, RGBAColor Color)
{
    public Brush Brush { get; } = ColorBrushConverter.ToBrush(Color);
}
