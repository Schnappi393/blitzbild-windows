using Blitzbild.Imaging;
using Blitzbild.Vision;

namespace Blitzbild.Core.Tests;

public sealed class TechnicalQualityAnalyzerTests
{
    private static DecodedImage CreateUniform(int w, int h, byte value)
    {
        var pixels = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var off = i * 4;
            pixels[off] = value;
            pixels[off + 1] = value;
            pixels[off + 2] = value;
            pixels[off + 3] = 255;
        }
        return new DecodedImage(pixels, w, h, w * 4);
    }

    [Fact]
    public void DistinguishesSharpCheckerboardFromSmoothImage()
    {
        const int w = 256;
        const int h = 256;
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var val = ((x / 4 + y / 4) % 2 == 0) ? (byte)220 : (byte)35;
                var off = (y * w + x) * 4;
                pixels[off] = val;
                pixels[off + 1] = val;
                pixels[off + 2] = val;
                pixels[off + 3] = 255;
            }
        }

        var sharp = TechnicalQualityAnalyzer.Analyze(new DecodedImage(pixels, w, h, w * 4));
        var soft = TechnicalQualityAnalyzer.Analyze(CreateUniform(w, h, 128));

        Assert.False(sharp.IsSoft);
        Assert.True(soft.IsSoft);
        Assert.True(sharp.SharpnessScore > soft.SharpnessScore);
        Assert.Equal(ExposureStatus.Ok, soft.Exposure);
    }

    [Fact]
    public void DetectsOverexposedAndUnderexposedImages()
    {
        var over = TechnicalQualityAnalyzer.Analyze(CreateUniform(128, 128, 254));
        var under = TechnicalQualityAnalyzer.Analyze(CreateUniform(128, 128, 1));

        Assert.Equal(ExposureStatus.Overexposed, over.Exposure);
        Assert.Equal(ExposureStatus.Underexposed, under.Exposure);
    }
}
