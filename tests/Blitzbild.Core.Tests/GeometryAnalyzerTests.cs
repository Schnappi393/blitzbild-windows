using Blitzbild.Core.Geometry;
using Blitzbild.Imaging;
using Blitzbild.Vision;

namespace Blitzbild.Core.Tests;

public sealed class GeometryAnalyzerTests
{
    private static DecodedImage CreateSolidImage(int w, int h, byte luma)
    {
        var pixels = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var off = i * 4;
            pixels[off] = luma;
            pixels[off + 1] = luma;
            pixels[off + 2] = luma;
            pixels[off + 3] = 255;
        }
        return new DecodedImage(pixels, w, h, w * 4);
    }

    [Fact]
    public void StrongGoldenLineEdgeOutscoresFlatImage()
    {
        const int w = 320;
        const int h = 240;
        var goldenImg = CreateSolidImage(w, h, 30);
        var gx = (int)Math.Round(w * CompositionGeometry.Phi);
        for (var y = 0; y < h; y++)
        {
            for (var x = gx; x < w; x++)
            {
                var off = (y * w + x) * 4;
                goldenImg.Pixels[off] = 230;
                goldenImg.Pixels[off + 1] = 230;
                goldenImg.Pixels[off + 2] = 230;
            }
        }

        var flatImg = CreateSolidImage(w, h, 128);

        var goldenMetrics = GeometryAnalyzer.Evaluate(goldenImg, [], null);
        var flatMetrics = GeometryAnalyzer.Evaluate(flatImg, [], null);

        Assert.True(goldenMetrics.Golden > flatMetrics.Golden);
    }

    [Fact]
    public void MotifAtPowerPointIncreasesGoldenScore()
    {
        var img = CreateSolidImage(320, 240, 128);
        var onPowerPoint = GeometryAnalyzer.Evaluate(
            img,
            [new MotifPoint(CompositionGeometry.Phi, CompositionGeometry.Phi, 1.0)],
            aesthetic: null);
        var offPowerPoint = GeometryAnalyzer.Evaluate(
            img,
            [new MotifPoint(0.5, 0.05, 1.0)],
            aesthetic: null);

        Assert.True(onPowerPoint.Golden > offPowerPoint.Golden);
    }
}
