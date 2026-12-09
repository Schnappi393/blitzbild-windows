namespace Blitzbild.Core.Geometry;

public readonly record struct LineSegment(double X1, double Y1, double X2, double Y2);

public enum GuideMode
{
    Off,
    Gold,
    Diagonal,
    Both
}

public static class CompositionGeometry
{
    public const double Phi = 0.381966;

    public static GuideMode ToggleGold(GuideMode current) => current switch
    {
        GuideMode.Diagonal => GuideMode.Both,
        GuideMode.Both => GuideMode.Diagonal,
        GuideMode.Gold => GuideMode.Off,
        _ => GuideMode.Gold
    };

    public static GuideMode ToggleDiagonal(GuideMode current) => current switch
    {
        GuideMode.Gold => GuideMode.Both,
        GuideMode.Both => GuideMode.Gold,
        GuideMode.Diagonal => GuideMode.Off,
        _ => GuideMode.Diagonal
    };

    public static IReadOnlyList<LineSegment> GoldenLines(double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            return [];
        }

        double[] ratios = [Phi, 1.0 - Phi];
        var segments = new LineSegment[4];
        var index = 0;
        foreach (var ratio in ratios)
        {
            var x = width * ratio;
            var y = height * ratio;
            segments[index++] = new LineSegment(x, 0, x, height);
            segments[index++] = new LineSegment(0, y, width, y);
        }

        return segments;
    }

    public static IReadOnlyList<LineSegment> HarmonicLines(double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            return [];
        }

        LineSegment Reciprocal(double cx, double cy)
        {
            var dx = (cx == 0 ? 1.0 : -1.0) * height;
            var dy = (cy == 0 ? 1.0 : -1.0) * width;
            var t = Math.Min(Math.Abs(width / dx), Math.Abs(height / dy));
            return new LineSegment(cx, cy, cx + dx * t, cy + dy * t);
        }

        return
        [
            new LineSegment(0, 0, width, height),
            new LineSegment(width, 0, 0, height),
            Reciprocal(0, 0),
            Reciprocal(width, 0),
            Reciprocal(0, height),
            Reciprocal(width, height)
        ];
    }
}
