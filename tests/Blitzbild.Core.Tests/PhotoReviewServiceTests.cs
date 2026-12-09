using System.Net;
using System.Text;
using Blitzbild.Ai;
using Blitzbild.Core.Files;
using SkiaSharp;

namespace Blitzbild.Core.Tests;

public sealed class PhotoReviewServiceTests
{
    private sealed class MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : null;
            return responder(request);
        }
    }

    [Fact]
    public void SecureHandlerDisablesRedirectsAndCookies()
    {
        using var handler = PhotoReviewService.CreateSecureHttpHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
    }

    [Fact]
    public void ParsesOpenAiClaudeAndLocalPayloadsAndValidatesRanges()
    {
        const string openAiJson = """
            {"output":[{"content":[{"type":"output_text","text":"{\"composition\":80,\"light\":70,\"moment\":90,\"craft\":60,\"reason\":\"Starker Augenblick mit klarer Diagonale. Leichte Bewegungsunschärfe am Rand.\"}"}]}]}
            """;
        var v1 = PhotoReviewService.ParseVerdict(openAiJson, AiProvider.OpenAi);
        // 80*0.30 + 70*0.20 + 90*0.35 + 60*0.15 = 24 + 14 + 31.5 + 9 = 78.5 -> 79
        Assert.Equal(79, v1.Score);

        const string claudeJson = """
            {"content":[{"type":"tool_use","name":"photo_review","input":{"composition":55,"light":60,"moment":75,"craft":50,"reason":"Gute Geste im Vordergrund. Hintergrund etwas unruhig."}}]}
            """;
        var v2 = PhotoReviewService.ParseVerdict(claudeJson, AiProvider.Claude);
        Assert.Equal(75, v2.Moment);

        const string localJson = """
            {"choices":[{"message":{"content":"```json\n{\"composition\":70,\"light\":80,\"moment\":80,\"craft\":70,\"reason\":\"Klares Licht auf dem Gesicht. Etwas enger Beschnitt oben.\"}\n```"}}]}
            """;
        var v3 = PhotoReviewService.ParseVerdict(localJson, AiProvider.Ollama);
        Assert.Equal(76, v3.Score);

        const string outOfRange = """
            {"choices":[{"message":{"content":"{\"composition\":105,\"light\":80,\"moment\":80,\"craft\":70,\"reason\":\"Ungültig.\"}"}}]}
            """;
        Assert.Throws<AiReviewException>(() => PhotoReviewService.ParseVerdict(outOfRange, AiProvider.LmStudio));
    }

    [Fact]
    public async Task EvaluatePhotoSendsJpegAndParsesMockedResponse()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), "blitzbild-rev-" + Guid.NewGuid().ToString("N") + ".jpg");
        try
        {
            using (var bmp = new SKBitmap(200, 150))
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.DarkSlateBlue);
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 85);
                using var fs = File.OpenWrite(tempFile);
                data.SaveTo(fs);
            }

            var handler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"choices":[{"message":{"content":"{\"composition\":75,\"light\":70,\"moment\":80,\"craft\":72,\"reason\":\"Präziser Moment. Guter Aufbau.\"}"}}]}""",
                    Encoding.UTF8,
                    "application/json")
            });

            using var svc = new PhotoReviewService(handler);
            var item = new PhotoItem(tempFile, Path.GetFileName(tempFile), "test", DateTime.UtcNow, new FileInfo(tempFile).Length);
            var verdict = await svc.EvaluatePhotoAsync(item, AiProvider.Ollama, "qwen2.5vl:7b", "http://127.0.0.1:11434", null);

            Assert.Equal(75, verdict.Score);
            Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", handler.LastRequest?.RequestUri?.ToString());
            Assert.Contains("data:image/jpeg;base64,", handler.LastBody);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
