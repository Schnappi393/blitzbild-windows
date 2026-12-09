using Avalonia;
using Avalonia.Media;
using Blitzbild.Core.Geometry;

namespace Blitzbild.App.Controls;

public static class GuideRenderer
{
    private static readonly IPen DiagonalPen = new Pen(new SolidColorBrush(Color.FromArgb(209, 255, 255, 255)), 1.3);
    private static readonly IPen GoldenPen = new Pen(new SolidColorBrush(Color.FromRgb(255, 214, 10)), 1.3);

    public static void DrawGuides(DrawingContext context, GuideMode mode, double width, double height)
    {
        if (mode == GuideMode.Off || width <= 2 || height <= 2)
        {
            return;
        }

        if (mode is GuideMode.Diagonal or GuideMode.Both)
        {
            foreach (var seg in CompositionGeometry.HarmonicLines(width, height))
            {
                context.DrawLine(DiagonalPen, new Point(seg.X1, seg.Y1), new Point(seg.X2, seg.Y2));
            }
        }

        if (mode is GuideMode.Gold or GuideMode.Both)
        {
            foreach (var seg in CompositionGeometry.GoldenLines(width, height))
            {
                context.DrawLine(GoldenPen, new Point(seg.X1, seg.Y1), new Point(seg.X2, seg.Y2));
            }
        }
    }
}
