using SkiaSharp;

namespace Wheelhouse.Core;

// CONTRACT STUB — owned by the rendering port. Keep these signatures; add members freely.

/// Builds the outline of a basic shape inside a box of the given size (local coordinates).
public static class ShapeGeometry
{
    /// Main outline (filled for closed shapes, stroked for all) and optional arrowhead.
    /// Caller disposes both paths.
    public sealed record ShapePaths(SKPath Body, SKPath? Head);

    public static ShapePaths Paths(ShapeContent shape, SizeD size) => throw new NotImplementedException();
}
