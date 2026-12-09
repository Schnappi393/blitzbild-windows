using Blitzbild.Imaging;
using Blitzbild.Vision;

namespace Blitzbild.Core.Tests;

public sealed class SpectralResidualSaliencyTests
{
    [Fact]
    public void LocatesBrightObjectInBottomRightQuadrant()
    {
        const int w = 256;
        const int h = 256;
        var pixels = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var off = i * 4;
            pixels[off] = 18;
            pixels[off + 1] = 18;
            pixels[off + 2] = 18;
            pixels[off + 3] = 255;
        }

        // Bright square in bottom-right quadrant (~75%, 75%)
        for (var y = 168; y < 216; y++)
        {
            for (var x = 168; x < 216; x++)
            {
                var off = (y * w + x) * 4;
                pixels[off] = 245;
                pixels[off + 1] = 245;
                pixels[off + 2] = 245;
            }
        }

        var img = new DecodedImage(pixels, w, h, w * 4);
        var motifs = SpectralResidualSaliency.ExtractMotifs(img);

        Assert.NotEmpty(motifs);
        Assert.Contains(motifs, m => m.NormX > 0.55 && m.NormY > 0.55);
    }
}
