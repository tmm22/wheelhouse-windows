using System.Text.Json;

namespace Wheelhouse.Editor;

/// Widths (in DIPs) and visibility of a design window's sidebar and inspector. The last layout is
/// remembered across windows and launches, like the Mac's split view autosave, in
/// <c>%APPDATA%\Wheelhouse\panes.json</c> beside the window position.
public sealed record PaneLayout
{
    public const double DefaultSidebarWidth = 300, SidebarMinWidth = 280, SidebarMaxWidth = 400;
    public const double DefaultInspectorWidth = 320, InspectorMinWidth = 290, InspectorMaxWidth = 380;

    public static PaneLayout Default { get; } = new();

    public double SidebarWidth { get; init; } = DefaultSidebarWidth;
    public double InspectorWidth { get; init; } = DefaultInspectorWidth;
    public bool SidebarVisible { get; init; } = true;
    public bool InspectorVisible { get; init; } = true;

    /// The layout with both widths inside the panes' limits (a damaged or hand-edited file can hold
    /// anything; missing numbers become the defaults).
    public PaneLayout Clamped() => this with
    {
        SidebarWidth = Clamp(SidebarWidth, DefaultSidebarWidth, SidebarMinWidth, SidebarMaxWidth),
        InspectorWidth = Clamp(InspectorWidth, DefaultInspectorWidth, InspectorMinWidth, InspectorMaxWidth),
    };

    static double Clamp(double value, double fallback, double min, double max) =>
        double.IsFinite(value) && value > 0 ? Math.Clamp(value, min, max) : fallback;

    /// The saved layout, or the default when there is none or it can't be read.
    public static PaneLayout Load(string path)
    {
        try
        {
            return File.Exists(path) ? (JsonSerializer.Deserialize<PaneLayout>(File.ReadAllBytes(path)) ?? Default).Clamped() : Default;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return Default;
        }
    }

    /// Saves the layout (quietly does nothing if it can't be written: it's only a convenience).
    public void Save(string path)
    {
        try
        {
            AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(Clamped()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The next window simply opens with the previous layout.
        }
    }
}
