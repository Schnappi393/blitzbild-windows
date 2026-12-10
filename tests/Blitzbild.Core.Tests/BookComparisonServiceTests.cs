using Blitzbild.Ai;
using Blitzbild.Core.Files;
using SkiaSharp;

namespace Blitzbild.Core.Tests;

public sealed class BookComparisonServiceTests
{
    private static PhotoItem CreateTestJpeg(string dir, string name, SKColor color)
    {
        var path = Path.Combine(dir, name);
        using (var bmp = new SKBitmap(300, 200))
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(color);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Jpeg, 85);
            using var fs = File.OpenWrite(path);
            data.SaveTo(fs);
        }
        return new PhotoItem(path, name, Path.GetFileNameWithoutExtension(name), DateTime.UtcNow, new FileInfo(path).Length);
    }

    [Fact]
    public void BuildsValidContactSheetJpegAndRejectsFewerThanTwo()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blitzbild-sheet-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var p1 = CreateTestJpeg(dir, "01.jpg", SKColors.Red);
            var p2 = CreateTestJpeg(dir, "02.jpg", SKColors.Green);
            var p3 = CreateTestJpeg(dir, "03.jpg", SKColors.Blue);

            Assert.Throws<AiReviewException>(() => AiImageEncoder.BuildComparisonContactSheetJpeg([p1]));

            var jpegBytes = AiImageEncoder.BuildComparisonContactSheetJpeg([p1, p2, p3]);
            Assert.True(jpegBytes.Length > 1000);
            Assert.Equal(0xFF, jpegBytes[0]);
            Assert.Equal(0xD8, jpegBytes[1]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ParsesAndValidatesGeminiBookComparisonRankings()
    {
        const string geminiJson = """
            {
              "candidates": [
                {
                  "content": {
                    "parts": [
                      { "thought": true, "text": "{\"ranking\":[1,2,3]}" },
                      { "text": "{\"ranking\":[2,1,3],\"reason\":\"Variante 2 zeigt den Blick klarer. Variante 1 wirkt zu gedrängt.\"}" }
                    ]
                  }
                }
              ]
            }
            """;
        var v1 = BookComparisonService.ParseVerdict(geminiJson, AiProvider.Gemini, 3);
        Assert.Equal([2, 1, 3], v1.Ranking);

        const string duplicateRanking = """
            {"candidates":[{"content":{"parts":[{"text":"{\"ranking\":[1,1,2],\"reason\":\"Ungültig.\"}"}]}}]}
            """;
        Assert.Throws<AiReviewException>(() => BookComparisonService.ParseVerdict(duplicateRanking, AiProvider.Gemini, 3));

        const string ollamaComparisonJson = """
            {
              "choices": [
                {
                  "message": {
                    "content": "<think>Vergleiche 1, 2 und 3...</think>{\"ranking\":[3,1,2],\"reason\":\"Variante 3 trifft den Ausdruck am besten. Variante 1 wirkt etwas unruhig.\"}"
                  }
                }
              ]
            }
            """;
        var v2 = BookComparisonService.ParseVerdict(ollamaComparisonJson, AiProvider.Ollama, 3);
        Assert.Equal([3, 1, 2], v2.Ranking);
    }
}
