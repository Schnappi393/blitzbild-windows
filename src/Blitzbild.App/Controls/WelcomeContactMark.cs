using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Blitzbild.Core.Geometry;

namespace Blitzbild.App.Controls;

/// <summary>
/// Renders the 2x3 contact-sheet emblem with diagonals, golden ratio, and the red pencil circle
/// mirroring Welcome.swift.
/// </summary>
public sealed class WelcomeContactMark : Control
{
    private static readonly IBrush TileFillEven = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.FromArgb(20, 140, 140, 140), 0),
            new GradientStop(Color.FromArgb(52, 140, 140, 140), 0.5),
            new GradientStop(Color.FromArgb(14, 140, 140, 140), 1)
        ]
    };

    private static readonly IBrush TileFillHighlight = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.FromArgb(22, 160, 160, 160), 0),
            new GradientStop(Color.FromArgb(72, 160, 160, 160), 0.5),
            new GradientStop(Color.FromArgb(16, 160, 160, 160), 1)
        ]
    };

    private static readonly IPen TileBorderPen = new Pen(new SolidColorBrush(Color.FromArgb(46, 150, 150, 150)), 0.7);
    private static readonly IPen FramePen = new Pen(new SolidColorBrush(Color.FromArgb(140, 150, 150, 150)), 0.9);
    private static readonly IPen GoldenPen = new Pen(new SolidColorBrush(Color.FromRgb(217, 186, 61)), 1.0);
    private static readonly IPen PencilPen = new Pen(new SolidColorBrush(Color.FromRgb(224, 64, 48)), 1.9, lineCap: PenLineCap.Round);

    private int _visibleTiles = 6;
    private double _ringProgress = 1.0;
    private DispatcherTimer? _timer;
    private DateTime _animStartUtc;

    public WelcomeContactMark()
    {
        Width = 112;
        Height = 76;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        StartAnimation();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer?.Stop();
        _timer = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void StartAnimation()
    {
        _timer?.Stop();
        _visibleTiles = 0;
        _ringProgress = 0;
        _animStartUtc = DateTime.UtcNow;

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(24), DispatcherPriority.Render, (_, _) =>
        {
            var elapsed = (DateTime.UtcNow - _animStartUtc).TotalMilliseconds;
            _visibleTiles = Math.Clamp((int)(elapsed / 80.0) + 1, 0, 6);

            if (elapsed > 680)
            {
                var t = Math.Clamp((elapsed - 680.0) / 560.0, 0.0, 1.0);
                // EaseInOut cubic
                _ringProgress = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            }

            InvalidateVisual();

            if (_visibleTiles >= 6 && _ringProgress >= 1.0)
            {
                _timer?.Stop();
                _timer = null;
            }
        });
        _timer.Start();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        const double tileW = 32;
        const double tileH = 32;
        const double spacing = 3;
        var gridW = 3 * tileW + 2 * spacing;
        var gridH = 2 * tileH + spacing;
        var offsetX = (Bounds.Width - gridW) / 2.0;
        var offsetY = (Bounds.Height - gridH) / 2.0;

        for (var row = 0; row < 2; row++)
        {
            for (var col = 0; col < 3; col++)
            {
                var idx = row * 3 + col;
                if (idx >= _visibleTiles)
                {
                    continue;
                }

                var rect = new Rect(
                    offsetX + col * (tileW + spacing),
                    offsetY + row * (tileH + spacing),
                    tileW,
                    tileH);
                context.DrawRectangle(idx == 1 ? TileFillHighlight : TileFillEven, TileBorderPen, rect);
            }
        }

        var bounds = new Rect(1, 1, Bounds.Width - 2, Bounds.Height - 2);
        context.DrawLine(FramePen, bounds.TopLeft, bounds.BottomRight);
        context.DrawLine(FramePen, bounds.TopRight, bounds.BottomLeft);

        double[] ratios = [CompositionGeometry.Phi, 1.0 - CompositionGeometry.Phi];
        foreach (var f in ratios)
        {
            var gx = bounds.Left + f * bounds.Width;
            var gy = bounds.Top + f * bounds.Height;
            context.DrawLine(GoldenPen, new Point(gx, bounds.Top), new Point(gx, bounds.Bottom));
            context.DrawLine(GoldenPen, new Point(bounds.Left, gy), new Point(bounds.Right, gy));
        }

        context.DrawRectangle(null, FramePen, bounds, 3, 3);

        if (_ringProgress > 0.01)
        {
            DrawPencilCircle(context, _ringProgress);
        }
    }

    private void DrawPencilCircle(DrawingContext context, double progress)
    {
        const double rw = 38;
        const double rh = 37;
        var cx = Bounds.Width / 2.0;
        var cy = Bounds.Height / 2.0 - 17.5;

        Point P(double x, double y) => new(x * rw, y * rh);

        var geom = new StreamGeometry();
        using (var gctx = geom.Open())
        {
            gctx.BeginFigure(P(0.82, 0.10), isFilled: false);
            gctx.CubicBezierTo(P(0.53, -0.05), P(0.08, 0.01), P(0.03, 0.48));
            if (progress > 0.25)
            {
                gctx.CubicBezierTo(P(-0.02, 0.80), P(0.18, 0.98), P(0.52, 0.96));
            }
            if (progress > 0.50)
            {
                gctx.CubicBezierTo(P(0.83, 0.96), P(0.97, 0.77), P(0.97, 0.48));
            }
            if (progress > 0.75)
            {
                gctx.CubicBezierTo(P(0.99, 0.28), P(0.87, 0.12), P(0.75, 0.07));
            }
            gctx.EndFigure(isClosed: false);
        }

        var transform =
            Matrix.CreateTranslation(-rw / 2.0, -rh / 2.0) *
            Matrix.CreateRotation(-8.0 * Math.PI / 180.0) *
            Matrix.CreateTranslation(cx, cy);

        using (context.PushTransform(transform))
        using (context.PushOpacity(Math.Min(1.0, progress * 1.25)))
        {
            context.DrawGeometry(null, PencilPen, geom);
        }
    }
}
