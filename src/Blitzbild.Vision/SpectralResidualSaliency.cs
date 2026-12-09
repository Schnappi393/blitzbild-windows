using System.Numerics;
using Blitzbild.Imaging;

namespace Blitzbild.Vision;

/// <summary>
/// Pure-C# Spectral Residual Saliency (Hou &amp; Zhang, 2007) on a 64x64 grayscale grid.
/// Serves as a 0-MB offline fallback when ONNX models have not been downloaded.
/// </summary>
public static class SpectralResidualSaliency
{
    private const int N = 64;

    public static IReadOnlyList<MotifPoint> ExtractMotifs(DecodedImage image)
    {
        var map = ComputeSaliencyMap64(image);
        return ExtractTopRegions(map, N, N, thresholdSigma: 1.5, minPixels: 3, maxMotifs: 3, weight: 0.8);
    }

    public static double[] ComputeSaliencyMap64(DecodedImage image)
    {
        var srcW = image.Width;
        var srcH = image.Height;
        var px = image.Pixels;
        var stride = image.Stride;

        var grid = new Complex[N * N];
        for (var y = 0; y < N; y++)
        {
            var sy = Math.Min(srcH - 1, (int)((y + 0.5) * srcH / N));
            var rowBase = sy * stride;
            for (var x = 0; x < N; x++)
            {
                var sx = Math.Min(srcW - 1, (int)((x + 0.5) * srcW / N));
                var off = rowBase + sx * 4;
                var luma = 0.299 * px[off + 2] + 0.587 * px[off + 1] + 0.114 * px[off];
                grid[y * N + x] = new Complex(luma / 255.0, 0.0);
            }
        }

        Fft2D(grid, N, inverse: false);

        var logAmp = new double[N * N];
        var cosPhase = new double[N * N];
        var sinPhase = new double[N * N];

        for (var i = 0; i < grid.Length; i++)
        {
            var mag = grid[i].Magnitude;
            logAmp[i] = Math.Log(1.0 + mag);
            if (mag > 1e-12)
            {
                cosPhase[i] = grid[i].Real / mag;
                sinPhase[i] = grid[i].Imaginary / mag;
            }
            else
            {
                cosPhase[i] = 1.0;
                sinPhase[i] = 0.0;
            }
        }

        var avgLogAmp = BoxBlur3x3(logAmp, N, N);
        for (var i = 0; i < grid.Length; i++)
        {
            var residual = Math.Exp(logAmp[i] - avgLogAmp[i]);
            grid[i] = new Complex(residual * cosPhase[i], residual * sinPhase[i]);
        }

        Fft2D(grid, N, inverse: true);

        var energy = new double[N * N];
        for (var i = 0; i < grid.Length; i++)
        {
            var m = grid[i].Magnitude;
            energy[i] = m * m;
        }

        var smoothed = BoxBlur3x3(energy, N, N);
        return BoxBlur3x3(smoothed, N, N);
    }

    internal static IReadOnlyList<MotifPoint> ExtractTopRegions(
        double[] map,
        int width,
        int height,
        double thresholdSigma,
        int minPixels,
        int maxMotifs,
        double weight)
    {
        var n = map.Length;
        var sum = 0.0;
        for (var i = 0; i < n; i++)
        {
            sum += map[i];
        }

        var mean = sum / n;
        var varSum = 0.0;
        for (var i = 0; i < n; i++)
        {
            var d = map[i] - mean;
            varSum += d * d;
        }

        var std = Math.Sqrt(varSum / n);
        var threshold = mean + thresholdSigma * std;
        if (std < 1e-9)
        {
            return [];
        }

        var visited = new bool[n];
        var queue = new Queue<int>();
        var regions = new List<(double Score, double Cx, double Cy)>();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var startIdx = y * width + x;
                if (visited[startIdx] || map[startIdx] < threshold)
                {
                    continue;
                }

                visited[startIdx] = true;
                queue.Enqueue(startIdx);

                var count = 0;
                var mass = 0.0;
                var wx = 0.0;
                var wy = 0.0;

                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    var cy = cur / width;
                    var cx = cur % width;
                    var val = map[cur];

                    count++;
                    mass += val;
                    wx += cx * val;
                    wy += cy * val;

                    for (var dy = -1; dy <= 1; dy++)
                    {
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0)
                            {
                                continue;
                            }

                            var nx = cx + dx;
                            var ny = cy + dy;
                            if ((uint)nx >= (uint)width || (uint)ny >= (uint)height)
                            {
                                continue;
                            }

                            var nIdx = ny * width + nx;
                            if (!visited[nIdx] && map[nIdx] >= threshold)
                            {
                                visited[nIdx] = true;
                                queue.Enqueue(nIdx);
                            }
                        }
                    }
                }

                if (count >= minPixels && mass > 0)
                {
                    regions.Add((mass, (wx / mass + 0.5) / width, (wy / mass + 0.5) / height));
                }
            }
        }

        return regions
            .OrderByDescending(r => r.Score)
            .Take(maxMotifs)
            .Select(r => new MotifPoint(r.Cx, r.Cy, weight))
            .ToList();
    }

    private static double[] BoxBlur3x3(double[] src, int w, int h)
    {
        var dst = new double[src.Length];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var acc = 0.0;
                var cnt = 0;
                for (var dy = -1; dy <= 1; dy++)
                {
                    var yy = y + dy;
                    if ((uint)yy >= (uint)h)
                    {
                        continue;
                    }

                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var xx = x + dx;
                        if ((uint)xx >= (uint)w)
                        {
                            continue;
                        }

                        acc += src[yy * w + xx];
                        cnt++;
                    }
                }

                dst[y * w + x] = acc / cnt;
            }
        }

        return dst;
    }

    private static void Fft2D(Complex[] data, int n, bool inverse)
    {
        var rowBuf = new Complex[n];
        for (var y = 0; y < n; y++)
        {
            var offset = y * n;
            Array.Copy(data, offset, rowBuf, 0, n);
            Fft1D(rowBuf, inverse);
            Array.Copy(rowBuf, 0, data, offset, n);
        }

        var colBuf = new Complex[n];
        for (var x = 0; x < n; x++)
        {
            for (var y = 0; y < n; y++)
            {
                colBuf[y] = data[y * n + x];
            }

            Fft1D(colBuf, inverse);
            for (var y = 0; y < n; y++)
            {
                data[y * n + x] = colBuf[y];
            }
        }
    }

    private static void Fft1D(Complex[] buffer, bool inverse)
    {
        var n = buffer.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (buffer[i], buffer[j]) = (buffer[j], buffer[i]);
            }
        }

        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = 2.0 * Math.PI / len * (inverse ? 1.0 : -1.0);
            var wLen = new Complex(Math.Cos(angle), Math.Sin(angle));
            for (var i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (var j = 0; j < len / 2; j++)
                {
                    var u = buffer[i + j];
                    var v = buffer[i + j + len / 2] * w;
                    buffer[i + j] = u + v;
                    buffer[i + j + len / 2] = u - v;
                    w *= wLen;
                }
            }
        }

        if (inverse)
        {
            for (var i = 0; i < n; i++)
            {
                buffer[i] /= n;
            }
        }
    }
}
