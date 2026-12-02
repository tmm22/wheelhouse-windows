using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// The same cases as the Mac's SpacingGuidesTests.
public class SpacingGuidesTests
{
    static readonly RectD Artboard = new(0, 0, 1000, 600);

    static SpacingMeasurement H(double start, double end, double position, SpacingKind kind) => new(true, start, end, position, kind);
    static SpacingMeasurement V(double start, double end, double position, SpacingKind kind) => new(false, start, end, position, kind);

    [Fact]
    public void MeasuresToNeighboursAndTheArtboard()
    {
        var a = new RectD(100, 100, 100, 100);
        var b = new RectD(400, 100, 100, 100);
        var moving = new RectD(250, 120, 100, 60);
        var found = SpacingGuides.Measurements(moving, [a, b], Artboard, 0.5);
        Assert.Equal([
            H(200, 250, 150, SpacingKind.Neighbour),
            H(350, 400, 150, SpacingKind.Neighbour),
            V(0, 120, 300, SpacingKind.Edge),
            V(180, 600, 300, SpacingKind.Edge),
        ], found);
        Assert.Equal(50, found[0].Distance);
        Assert.Equal(new PointD(225, 150), found[0].MidPoint);
        Assert.Equal(new PointD(300, 0), found[2].StartPoint);
    }

    [Fact]
    public void ShowsGapsThatMatch()
    {
        RectD[] others = [new(100, 100, 100, 100), new(250, 100, 100, 100), new(400, 100, 100, 100)];
        var moving = new RectD(550, 100, 100, 100);
        var found = SpacingGuides.Measurements(moving, others, Artboard, 0.5);
        Assert.Equal([H(200, 250, 150, SpacingKind.MatchingGap), H(350, 400, 150, SpacingKind.MatchingGap)],
                     found.Where(f => f.Kind == SpacingKind.MatchingGap));
        Assert.Contains(H(500, 550, 150, SpacingKind.Neighbour), found);
        Assert.Contains(H(650, 1000, 150, SpacingKind.Edge), found);

        // A gap 2 units different doesn't match.
        var off = SpacingGuides.Measurements(moving.OffsetBy(2, 0), others, Artboard, 0.5);
        Assert.DoesNotContain(off, f => f.Kind == SpacingKind.MatchingGap);
    }

    [Fact]
    public void SnapsToMatchAGapOnEitherSide()
    {
        RectD[] others = [new(100, 100, 100, 100), new(300, 100, 100, 100)];
        // 97 from B's right edge; the A–B gap is 100.
        var right = new RectD(497, 110, 100, 80);
        Assert.Equal(3, SpacingGuides.Snap(right, others, horizontal: true, threshold: 6));
        Assert.Null(SpacingGuides.Snap(right, others, horizontal: true, threshold: 2));
        Assert.Null(SpacingGuides.Snap(right, others, horizontal: false, threshold: 6));
        // 104 from A's left edge.
        var left = new RectD(-104, 110, 100, 80);
        Assert.Equal(4, SpacingGuides.Snap(left, others, horizontal: true, threshold: 6));
    }

    [Fact]
    public void SnapsMidwayBetweenTwoNeighbours()
    {
        RectD[] others = [new(0, 0, 100, 100), new(300, 0, 100, 100)];
        var moving = new RectD(148, 20, 100, 50);
        Assert.Equal(2, SpacingGuides.Snap(moving, others, horizontal: true, threshold: 6));
        var found = SpacingGuides.Measurements(moving.OffsetBy(2, 0), others, Artboard, 0.5);
        Assert.Equal([50.0, 50.0], found.Where(f => f.IsHorizontal).Select(f => f.Distance));
        // The A–B gap holds the moving box, so it isn't offered as a match.
        Assert.DoesNotContain(found, f => f.Kind == SpacingKind.MatchingGap);
    }

    [Fact]
    public void WorksDownAColumn()
    {
        RectD[] others = [new(100, 100, 100, 100), new(100, 260, 100, 100)];
        var moving = new RectD(120, 418, 60, 100);
        Assert.Equal(2, SpacingGuides.Snap(moving, others, horizontal: false, threshold: 6));
        var found = SpacingGuides.Measurements(moving.OffsetBy(0, 2), others, Artboard, 0.5);
        Assert.Contains(V(360, 420, 150, SpacingKind.Neighbour), found);
        Assert.Contains(V(200, 260, 150, SpacingKind.MatchingGap), found);
        Assert.Contains(V(520, 600, 150, SpacingKind.Edge), found);
    }

    [Fact]
    public void MeasuresInsideAContainingElement()
    {
        RectD[] others = [new(50, 50, 400, 300), new(600, 100, 50, 50)];
        var moving = new RectD(100, 100, 50, 50);
        Assert.Equal([
            H(50, 100, 125, SpacingKind.Edge),
            H(150, 450, 125, SpacingKind.Edge),
            V(50, 100, 125, SpacingKind.Edge),
            V(150, 350, 125, SpacingKind.Edge),
        ], SpacingGuides.Measurements(moving, others, Artboard, 0.5));
    }

    [Fact]
    public void FlatLinesStillHaveNeighbours()
    {
        var line = new RectD(100, 100, 200, 0);
        var found = SpacingGuides.Measurements(line, [new RectD(0, 50, 50, 100)], Artboard, 0.5);
        Assert.Equal(H(50, 100, 100, SpacingKind.Neighbour), found[0]);
    }

    [Fact]
    public void NothingOffTheArtboard()
    {
        var moving = new RectD(-50, -50, 20, 20);
        Assert.Empty(SpacingGuides.Measurements(moving, [], Artboard, 0.5));
        Assert.Null(SpacingGuides.Snap(moving, [], horizontal: true, threshold: 6));
        Assert.Empty(SpacingGuides.Measurements(RectD.Null, [new RectD(0, 0, 10, 10)], Artboard, 0.5));
    }
}
