using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Shape outlines must be built like Core Graphics builds them (same start points, directions and
/// Bézier arcs), so dashes start where they do on the Mac and exported SVG paths match. Expected
/// segments were dumped from CGPath on the Mac.
public class RenderShapeTests
{
    static string Svg(SKPath path) => PathData.FromSKPath(path).SvgString(3);

    static ShapeGeometry.ShapePaths Paths(ShapeContent shape, double w, double h) => ShapeGeometry.Paths(shape, new SizeD(w, h));

    [Fact]
    public void RectanglesMatchCoreGraphics()
    {
        var plain = Paths(new ShapeContent(ShapeKind.Rectangle), 220, 140);
        Assert.Equal("M0,0L220,0L220,140L0,140Z", Svg(plain.Body));
        Assert.Null(plain.Head);
        // CGPath(roundedRect:cornerWidth:cornerHeight:)
        var rounded = Paths(new ShapeContent(ShapeKind.Rectangle) { CornerRadius = 20 }, 220, 140);
        Assert.Equal("M220,70L220,120C220,131.046 211.046,140 200,140L20,140C8.954,140 0,131.046 0,120L0,20" +
                     "C0,8.954 8.954,0 20,0L200,0C211.046,0 220,8.954 220,20Z", Svg(rounded.Body));
        // Radius is limited to half the shorter side.
        var pill = Paths(new ShapeContent(ShapeKind.Rectangle) { CornerRadius = 500 }, 100, 40);
        Assert.Equal(new SKRect(0, 0, 100, 40), pill.Body.TightBounds);
        Assert.StartsWith("M100,20L100,20C", Svg(pill.Body));
    }

    [Fact]
    public void EllipseMatchesCoreGraphics()
    {
        var ellipse = Paths(new ShapeContent(ShapeKind.Ellipse), 140, 100);
        Assert.Equal("M140,50C140,77.614 108.66,100 70,100C31.34,100 0,77.614 0,50C0,22.386 31.34,0 70,0C108.66,0 140,22.386 140,50Z",
                     Svg(ellipse.Body));
    }

    [Fact]
    public void SpeechBubbleMatchesCoreGraphics()
    {
        var bubble = Paths(new ShapeContent(ShapeKind.SpeechBubble) { CornerRadius = 16 }, 150, 110);
        Assert.Equal("M150,42.9L150,69.8C150,78.637 142.837,85.8 134,85.8L16,85.8C7.163,85.8 0,78.637 0,69.8L0,16" +
                     "C0,7.163 7.163,0 16,0L134,0C142.837,0 150,7.163 150,16Z" +
                     "M30,84.8L21,110L57,84.8Z", Svg(bubble.Body));
    }

    [Fact]
    public void TangentArcsMatchCoreGraphics()
    {
        // CGMutablePath: move(5,0), addArc(tangent1End: (10,0), tangent2End: (10,10), radius: 3).
        using var b = new SKPathBuilder();
        b.MoveTo(5, 0);
        var end = ShapeGeometry.AddArcTangent(b, new PointD(5, 0), new PointD(10, 0), new PointD(10, 10), 3);
        using var path = b.Detach();
        Assert.Equal("M5,0L7,0C8.657,0 10,1.343 10,3", Svg(path));
        Assert.Equal(10, end.X, 9);
        Assert.Equal(3, end.Y, 9);
    }

    [Fact]
    public void RoundedPolygonsMatchCoreGraphics()
    {
        Assert.Equal("M55,0L110,100L0,100Z", Svg(Paths(new ShapeContent(ShapeKind.Triangle), 110, 100).Body));
        // Corners rounded with tangent arcs; arcs over 90° are a quarter circle plus the remainder.
        Assert.Equal("M27.5,50L49.743,9.559C51.34,6.655 54.988,5.596 57.892,7.193C58.888,7.741 59.709,8.562 60.257,9.559L105.11,91.108C106.707,94.012 105.647,97.66 102.744,99.257C101.858,99.745 100.863,100 99.852,100L10.148,100C6.834,100 4.148,97.314 4.148,94C4.148,92.989 4.403,91.994 4.89,91.108Z",
                     Svg(Paths(new ShapeContent(ShapeKind.Triangle) { CornerRadius = 6 }, 110, 100).Body));
        Assert.Equal("M31.184,13.75L50,2.887C53.094,1.1 56.906,1.1 60,2.887L97.631,24.613C100.725,26.4 102.631,29.701 102.631,33.274L102.631,76.726C102.631,80.299 100.725,83.6 97.631,85.387L60,107.113C56.906,108.9 53.094,108.9 50,107.113L12.369,85.387C9.275,83.6 7.369,80.299 7.369,76.726L7.369,33.274C7.369,29.701 9.275,26.4 12.369,24.613Z",
                     Svg(Paths(new ShapeContent(ShapeKind.Polygon) { CornerRadius = 10, Sides = 6 }, 110, 110).Body));
        Assert.Equal("M60.742,22.258L66.307,8.88C67.155,6.84 69.496,5.874 71.536,6.723C72.512,7.128 73.287,7.904 73.693,8.88L87.577,42.26C88.153,43.645 89.455,44.591 90.951,44.711L126.988,47.6C129.19,47.777 130.832,49.705 130.655,51.907C130.571,52.961 130.073,53.938 129.27,54.625L101.814,78.145C100.675,79.12 100.177,80.652 100.525,82.111L108.914,117.276C109.426,119.425 108.1,121.583 105.951,122.095C104.923,122.341 103.84,122.169 102.938,121.618L72.085,102.774C70.805,101.992 69.195,101.992 67.915,102.774L37.062,121.618C35.177,122.77 32.715,122.175 31.564,120.29C31.013,119.388 30.841,118.304 31.086,117.276L39.475,82.111C39.823,80.652 39.325,79.12 38.186,78.145L10.73,54.625C9.052,53.188 8.857,50.663 10.294,48.985C10.982,48.183 11.959,47.685 13.012,47.6L49.049,44.711C50.545,44.591 51.847,43.645 52.423,42.26Z",
                     Svg(Paths(new ShapeContent(ShapeKind.Star) { CornerRadius = 4, Sides = 5 }, 140, 140).Body));

        var polygon = PathData.FromSKPath(Paths(new ShapeContent(ShapeKind.Polygon) { Sides = 2 }, 100, 100).Body);
        Assert.Equal(new PointD(50, 0), polygon.Commands[0].P1); // at least 3 sides, first vertex at the top
        Assert.Equal(3, polygon.Commands.Count(c => c.Kind is PathCommandKind.Move or PathCommandKind.Line));
        var star = PathData.FromSKPath(Paths(new ShapeContent(ShapeKind.Star) { Sides = 5, InnerRadius = 2 }, 100, 100).Body);
        Assert.Equal(10, star.Commands.Count(c => c.Kind is PathCommandKind.Move or PathCommandKind.Line));
        // Inner radius clamped to 0.95; point 1 is the first inner point, 36° after the top.
        Assert.Equal(50 + Math.Sin(-Math.PI / 2 + Math.PI / 5) * 50 * 0.95, star.Commands[1].P1.Y, 3);
    }

    [Fact]
    public void LinesArrowsAndHearts()
    {
        Assert.Equal("M0,10L200,10", Svg(Paths(new ShapeContent(ShapeKind.Line), 200, 20).Body));
        var arrow = Paths(new ShapeContent(ShapeKind.Arrow) { Stroke = new Stroke(RGBAColor.Black, 6) }, 200, 60);
        // headLength = min(w/2, max(12, 6·4)) = 24; headHalf = max(8, 6·2.6) = 15.6
        Assert.Equal("M0,30L178.4,30", Svg(arrow.Body));
        Assert.Equal("M176,14.4L200,30L176,45.6Z", Svg(arrow.Head!));
        var noStroke = Paths(new ShapeContent(ShapeKind.Arrow), 200, 60);
        Assert.Equal("M184,19.6L200,30L184,40.4Z", Svg(noStroke.Head!)); // default stroke width 4
        var heart = Paths(new ShapeContent(ShapeKind.Heart), 120, 110);
        Assert.Equal("M60,110C24,88 0,60.5 0,33C0,2.2 45.6,-4.4 60,19.8C74.4,-4.4 120,2.2 120,33C120,60.5 96,88 60,110Z",
                     Svg(heart.Body));
    }
}
