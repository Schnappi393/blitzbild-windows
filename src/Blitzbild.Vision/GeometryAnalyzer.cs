using Blitzbild.Core.Geometry;
using Blitzbild.Imaging;

namespace Blitzbild.Vision;

/// <summary>
/// 1:1 port of Analysis.swift Sobel edge map, golden/harmonic line strength, and motif proximity scoring.
/// </summary>
public static class GeometryAnalyzer
{
    public static (int Width, int Height, byte[] Gray) BuildGrayscaleBuffer(DecodedImage image, int targetMaxPixels)
    {
        var srcW = image.Width;
        var srcH = image.Height;
        var scale = (double)targetMaxPixels / Math.Max(srcW, srcH);
        var w = Math.Max(8, (int)(srcW * Math.Min(1.0, scale)));
        var h = Math.Max(8, (int)(srcH * Math.Min(1.0, scale)));

        var gray = new byte[w * h];
        var px = image.Pixels;
        var stride = image.Stride;

        for (var y = 0; y < h; y++)
        {
            var sy = Math.Min(srcH - 1, (int)((y + 0.5) * srcH / h));
            var rowBase = sy * stride;
            var dstBase = y * w;
            for (var x = 0; x < w; x++)
            {
                var sx = Math.Min(srcW - 1, (int)((x + 0.5) * srcW / w));
                var off = rowBase + sx * 4;
                var b = px[off];
                var g = px[off + 1];
                var r = px[off + 2];
                gray[dstBase + x] = (byte)Math.Clamp((int)Math.Round(0.299 * r + 0.587 * g + 0.114 * b), 0, 255);
            }
        }

        return (w, h, gray);
    }

    public static (int Width, int Height, double[] Edges) BuildEdgeMap(DecodedImage image)
    {
        var (w, h, gray) = BuildGrayscaleBuffer(image, 320);
        var edges = new double[w * h];

        double G(int x, int y) => gray[y * w + x];

        for (var y = 1; y < h - 1; y++)
        {
            for (var x = 1; x < w - 1; x++)
            {
                var gx = -G(x - 1, y - 1) - 2.0 * G(x - 1, y) - G(x - 1, y + 1)
                         + G(x + 1, y - 1) + 2.0 * G(x + 1, y) + G(x + 1, y + 1);
                var gy = -G(x - 1, y - 1) - 2.0 * G(x, y - 1) - G(x + 1, y - 1)
                         + G(x - 1, y + 1) + 2.0 * G(x, y + 1) + G(x + 1, y + 1);
                edges[y * w + x] = double.Hypot(gx, gy);
            }
        }

        return (w, h, edges);
    }

    public static double LineStrength(int w, int h, double[] edges, LineSegment seg, double refMean)
    {
        const int n = 240;
        var sum = 0.0;
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / (n - 1);
            var x = (int)Math.Round(seg.X1 + (seg.X2 - seg.X1) * t);
            var y = (int)Math.Round(seg.Y1 + (seg.Y2 - seg.Y1) * t);
            var best = 0.0;
            for (var dy = -2; dy <= 2; dy++)
            {
                for (var dx = -2; dx <= 2; dx++)
                {
                    var xx = x + dx;
                    var yy = y + dy;
                    if (xx > 0 && yy > 0 && xx < w - 1 && yy < h - 1)
                    {
                        var val = edges[yy * w + xx];
                        if (val > best)
                        {
                            best = val;
                        }
                    }
                }
            }

            sum += best;
        }

        return (sum / n) / Math.Max(refMean, 1.0);
    }

    public static double DistToSegment(double px, double py, LineSegment s)
    {
        var vx = s.X2 - s.X1;
        var vy = s.Y2 - s.Y1;
        var wx = px - s.X1;
        var wy = py - s.Y1;
        var denom = vx * vx + vy * vy;
        var t = denom <= 1e-12 ? 0.0 : Math.Clamp((vx * wx + vy * wy) / denom, 0.0, 1.0);
        return double.Hypot(px - (s.X1 + t * vx), py - (s.Y1 + t * vy));
    }

    public static CompositionMetrics Evaluate(
        DecodedImage image,
        IReadOnlyList<MotifPoint> motifs,
        double? aesthetic)
    {
        var (w, h, edges) = BuildEdgeMap(image);
        double width = w;
        double height = h;

        var sortedEdges = (double[])edges.Clone();
        Array.Sort(sortedEdges);
        var refMean = sortedEdges[(int)(sortedEdges.Length * 0.8)];

        var goldenSegs = CompositionGeometry.GoldenLines(width, height);
        var harmonicSegs = CompositionGeometry.HarmonicLines(width, height);

        var gl = goldenSegs.Select(s => LineStrength(w, h, edges, s, refMean)).OrderByDescending(v => v).ToArray();
        var dl = harmonicSegs.Select(s => LineStrength(w, h, edges, s, refMean)).OrderByDescending(v => v).ToArray();

        var gEdge = (gl[0] + gl[1]) / 2.0;
        var dEdge = (dl[0] + dl[1]) / 2.0;

        var shortSide = Math.Min(width, height);
        var sigma = 0.06 * shortSide;
        var twoSigmaSq = 2.0 * sigma * sigma;

        double Near(IReadOnlyList<LineSegment> lines, (double X, double Y)[] extra)
        {
            if (motifs.Count == 0)
            {
                return 0.25;
            }

            var s = 0.0;
            var wSum = 0.0;
            foreach (var m in motifs)
            {
                var qx = m.NormX * width;
                var qy = m.NormY * height;

                var minD = shortSide;
                foreach (var seg in lines)
                {
                    var d = DistToSegment(qx, qy, seg);
                    if (d < minD)
                    {
                        minD = d;
                    }
                }

                foreach (var pt in extra)
                {
                    var d = double.Hypot(qx - pt.X, qy - pt.Y) * 0.7;
                    if (d < minD)
                    {
                        minD = d;
                    }
                }

                s += m.Weight * Math.Exp(-(minD * minD) / twoSigmaSq);
                wSum += m.Weight;
            }

            return wSum <= 0 ? 0.25 : s / wSum;
        }

        double[] phiPair = [CompositionGeometry.Phi, 1.0 - CompositionGeometry.Phi];
        var powerPts = new (double X, double Y)[4];
        var idx = 0;
        foreach (var fx in phiPair)
        {
            foreach (var fy in phiPair)
            {
                powerPts[idx++] = (width * fx, height * fy);
            }
        }

        var gMot = Near(goldenSegs, powerPts);
        var dMot = Near(harmonicSegs, []);

        return new CompositionMetrics(
            Golden: 0.5 * gEdge + 1.25 * gMot,
            Diagonal: 0.5 * dEdge + 1.25 * dMot,
            Aesthetic: aesthetic);
    }
}
