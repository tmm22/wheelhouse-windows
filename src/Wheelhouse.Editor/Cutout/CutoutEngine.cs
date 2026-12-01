using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// The image processing behind the Cut-out Studio. Every method that takes time runs on a
/// background thread; the image passed in must stay alive until its task completes.
/// <see cref="CutoutEngine"/> is the real implementation; tests substitute their own.
public interface ICutoutEngine
{
    /// Whether subject detection can run (the model file is installed).
    bool IsSubjectDetectionAvailable { get; }

    /// Finds the subjects in a photo. Throws <see cref="BackgroundRemovalException"/> when there is
    /// no clear subject or the model is missing, and <see cref="OperationCanceledException"/> when cancelled.
    Task<SubjectAnalysis> AnalyzeSubjectsAsync(SKImage image, CancellationToken cancellationToken);

    /// Makes everything close to <paramref name="key"/> transparent (see <see cref="BackgroundRemover.ColorKeyMask"/>).
    Task<MaskBitmap> ColorKeyMaskAsync(SKImage image, RGBAColor key, double tolerance, bool contiguous, CancellationToken cancellationToken);

    /// Grows or shrinks the edge, then softens it (see <see cref="BackgroundRemover.Refine"/>).
    Task<MaskBitmap> RefineAsync(MaskBitmap mask, int edgeShift, double feather, CancellationToken cancellationToken);

    /// The most common colour around the edges (the likely background).
    RGBAColor DominantEdgeColor(SKImage image);
}

/// Core's on-device <see cref="BackgroundRemover"/>: nothing leaves the computer.
public sealed class CutoutEngine : ICutoutEngine
{
    public static CutoutEngine Shared { get; } = new();

    public bool IsSubjectDetectionAvailable => BackgroundRemover.IsModelAvailable;

    public Task<SubjectAnalysis> AnalyzeSubjectsAsync(SKImage image, CancellationToken cancellationToken) =>
        BackgroundRemover.AnalyzeSubjectsAsync(image, cancellationToken);

    public Task<MaskBitmap> ColorKeyMaskAsync(SKImage image, RGBAColor key, double tolerance, bool contiguous,
                                              CancellationToken cancellationToken) =>
        BackgroundRemover.ColorKeyMaskAsync(image, key, tolerance, contiguous, cancellationToken);

    public Task<MaskBitmap> RefineAsync(MaskBitmap mask, int edgeShift, double feather, CancellationToken cancellationToken) =>
        BackgroundRemover.RefineAsync(mask, edgeShift, feather, cancellationToken);

    public RGBAColor DominantEdgeColor(SKImage image) => BackgroundRemover.DominantEdgeColor(image);
}

/// A finished cut-out mask with its PNG already encoded, so <see cref="EditorModel.ApplyMask"/>
/// doesn't encode a large mask on the UI thread.
sealed class EncodedCutoutMask : ICutoutMask
{
    readonly byte[]? _png;

    EncodedCutoutMask(int width, int height, double coverage, bool isFullyOpaque, byte[]? png)
    {
        Width = width;
        Height = height;
        Coverage = coverage;
        IsFullyOpaque = isFullyOpaque;
        _png = png;
    }

    /// Encodes <paramref name="mask"/> (call off the UI thread for large masks).
    public static EncodedCutoutMask From(MaskBitmap mask)
    {
        bool opaque = mask.IsFullyOpaque;
        return new EncodedCutoutMask(mask.Width, mask.Height, mask.Coverage, opaque, opaque ? null : mask.PngData());
    }

    public int Width { get; }
    public int Height { get; }
    public double Coverage { get; }
    public bool IsFullyOpaque { get; }
    public byte[]? PngData() => _png;
}
