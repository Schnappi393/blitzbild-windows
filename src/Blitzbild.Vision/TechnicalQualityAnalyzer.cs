using Blitzbild.Imaging;

namespace Blitzbild.Vision;

/// <summary>
/// Fast pure-C# technical quality checks: Laplacian sharpness variance and exposure/clipping diagnostics.
/// </summary>
public static class TechnicalQualityAnalyzer
{
    private const double SoftVarianceThreshold = 45.0;

    public static TechnicalMetrics Analyze(DecodedImage image)
    {
        var (w, h, gray) = GeometryAnalyzer.BuildGrayscaleBuffer(image, 512);
        var total = gray.Length;

        long lumaSum = 0;
        var highlights = 0;
        var shadows = 0;

        for (var i = 0; i < total; i++)
        {
            var v = gray[i];
            lumaSum += v;
            if (v >= 252)
            {
                highlights++;
            }
            else if (v <= 3)
            {
                shadows++;
            }
        }

        var meanLuma = lumaSum / (255.0 * total);
        var highlightRatio = (double)highlights / total;
        var shadowRatio = (double)shadows / total;

        var innerCount = Math.Max(1, (w - 2) * (h - 2));
        var lapSum = 0.0;
        var lapSqSum = 0.0;

        for (var y = 1; y < h - 1; y++)
        {
            var row = y * w;
            for (var x = 1; x < w - 1; x++)
            {
                var idx = row + x;
                var lap = 4.0 * gray[idx] - gray[idx - 1] - gray[idx + 1] - gray[idx - w] - gray[idx + w];
                lapSum += lap;
                lapSqSum += lap * lap;
            }
        }

        var lapMean = lapSum / innerCount;
        var variance = Math.Max(0.0, lapSqSum / innerCount - lapMean * lapMean);
        var sharpnessScore = Math.Clamp(100.0 * Math.Log10(1.0 + variance) / 3.2, 0.0, 100.0);
        var isSoft = variance < SoftVarianceThreshold;

        ExposureStatus exposure;
        if (highlightRatio > 0.12 && shadowRatio > 0.12)
        {
            exposure = ExposureStatus.HighContrastClipping;
        }
        else if (meanLuma < 0.16 && shadowRatio > 0.20)
        {
            exposure = ExposureStatus.Underexposed;
        }
        else if (meanLuma > 0.84 && highlightRatio > 0.18)
        {
            exposure = ExposureStatus.Overexposed;
        }
        else
        {
            exposure = ExposureStatus.Ok;
        }

        return new TechnicalMetrics(
            SharpnessScore: Math.Round(sharpnessScore, 1),
            LaplacianVariance: Math.Round(variance, 1),
            MeanLuminance: Math.Round(meanLuma, 3),
            HighlightClippedRatio: Math.Round(highlightRatio, 3),
            ShadowClippedRatio: Math.Round(shadowRatio, 3),
            IsSoft: isSoft,
            Exposure: exposure);
    }
}
