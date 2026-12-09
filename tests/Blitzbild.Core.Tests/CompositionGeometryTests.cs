using Blitzbild.Core.Geometry;

namespace Blitzbild.Core.Tests;

public sealed class CompositionGeometryTests
{
    [Fact]
    public void GoldenLinesReturnsFourExpectedSegments()
    {
        var lines = CompositionGeometry.GoldenLines(1000, 500);
        Assert.Equal(4, lines.Count);

        var x1 = 1000 * CompositionGeometry.Phi;
        var x2 = 1000 * (1.0 - CompositionGeometry.Phi);
        var y1 = 500 * CompositionGeometry.Phi;
        var y2 = 500 * (1.0 - CompositionGeometry.Phi);

        Assert.Contains(lines, l => Math.Abs(l.X1 - x1) < 0.01 && Math.Abs(l.X2 - x1) < 0.01 && l.Y1 == 0 && l.Y2 == 500);
        Assert.Contains(lines, l => Math.Abs(l.X1 - x2) < 0.01 && Math.Abs(l.X2 - x2) < 0.01 && l.Y1 == 0 && l.Y2 == 500);
        Assert.Contains(lines, l => Math.Abs(l.Y1 - y1) < 0.01 && Math.Abs(l.Y2 - y1) < 0.01 && l.X1 == 0 && l.X2 == 1000);
        Assert.Contains(lines, l => Math.Abs(l.Y1 - y2) < 0.01 && Math.Abs(l.Y2 - y2) < 0.01 && l.X1 == 0 && l.X2 == 1000);
    }

    [Theory]
    [InlineData(1500, 1000)]
    [InlineData(1000, 1500)]
    [InlineData(1000, 1000)]
    public void HarmonicLinesReturnsSixSegmentsWithinBounds(double w, double h)
    {
        var lines = CompositionGeometry.HarmonicLines(w, h);
        Assert.Equal(6, lines.Count);

        foreach (var line in lines)
        {
            Assert.InRange(line.X1, -0.001, w + 0.001);
            Assert.InRange(line.X2, -0.001, w + 0.001);
            Assert.InRange(line.Y1, -0.001, h + 0.001);
            Assert.InRange(line.Y2, -0.001, h + 0.001);
        }
    }

    [Fact]
    public void GuideTogglesComposeAndUnsetCleanly()
    {
        var mode = GuideMode.Off;
        mode = CompositionGeometry.ToggleGold(mode);
        Assert.Equal(GuideMode.Gold, mode);

        mode = CompositionGeometry.ToggleDiagonal(mode);
        Assert.Equal(GuideMode.Both, mode);

        mode = CompositionGeometry.ToggleGold(mode);
        Assert.Equal(GuideMode.Diagonal, mode);

        mode = CompositionGeometry.ToggleDiagonal(mode);
        Assert.Equal(GuideMode.Off, mode);
    }
}
