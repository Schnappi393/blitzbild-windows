using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Blitzbild.App.Controls;

/// <summary>
/// Draws the hand-drawn red pencil circle around the Best Shot tile (matching PencilCircle in App.swift).
/// </summary>
public sealed class PencilCircleOverlay : Control
{
    private static readonly IPen PencilPen = new Pen(
        new SolidColorBrush(Color.FromRgb(214, 79, 61)),
        3.0,
        lineCap: PenLineCap.Round);

    public PencilCircleOverlay()
    {
        IsHitTestVisible = false;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width - 6;
        var h = Bounds.Height - 6;
        if (w <= 4 || h <= 4)
        {
            return;
        }

        Point P(double x, double y) => new(3 + w * x, 3 + h * y);

        var geom = new StreamGeometry();
        using (var gctx = geom.Open())
        {
            gctx.BeginFigure(P(0.82, 0.10), isFilled: false);
            gctx.CubicBezierTo(P(0.53, -0.05), P(0.08, 0.01), P(0.03, 0.48));
            gctx.CubicBezierTo(P(-0.02, 0.80), P(0.18, 0.98), P(0.52, 0.96));
            gctx.CubicBezierTo(P(0.83, 0.96), P(0.97, 0.77), P(0.97, 0.48));
            gctx.CubicBezierTo(P(0.99, 0.28), P(0.87, 0.12), P(0.75, 0.07));
            gctx.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, PencilPen, geom);
    }
}
