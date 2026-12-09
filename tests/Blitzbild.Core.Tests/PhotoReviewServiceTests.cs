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
    public void ParsesGeminiPayloadsSkipsThinkingPartsAndValidatesRanges()
    {
        const string geminiJson = """
            {
              "candidates": [
                {
                  "content": {
                    "parts": [
                      { "thought": true, "text": "{\"composition\":10} thinking trace" },
                      { "text": "{\"composition\":80,\"light\":70,\"moment\":90,\"craft\":60,\"reason\":\"Starker Augenblick mit klarer Diagonale. Leichte Bewegungsunschärfe am Rand.\"}" }
                    ]
                  }
                }
              ]
            }
            """;
        var v1 = PhotoReviewService.ParseVerdict(geminiJson, AiProvider.Gemini);
        // 80*0.30 + 70*0.20 + 90*0.35 + 60*0.15 = 24 + 14 + 31.5 + 9 = 78.5 -> 79
        Assert.Equal(79, v1.Score);

        const string fencedJson = """
            {
              "candidates": [
                {
                  "content": {
                    "parts": [
                      { "text": "```json\n{\"composition\":70,\"light\":80,\"moment\":80,\"craft\":70,\"reason\":\"Klares Licht auf dem Gesicht. Etwas enger Beschnitt oben.\"}\n```" }
                    ]
                  }
                }
              ]
            }
            """;
        var v2 = PhotoReviewService.ParseVerdict(fencedJson, AiProvider.Gemini);
        Assert.Equal(76, v2.Score);

        const string outOfRange = """
            {"candidates":[{"content":{"parts":[{"text":"{\"composition\":105,\"light\":80,\"moment\":80,\"craft\":70,\"reason\":\"Ungültig.\"}"}]}}]}
            """;
        Assert.Throws<AiReviewException>(() => PhotoReviewService.ParseVerdict(outOfRange, AiProvider.Gemini));
    }

    [Fact]
    public async Task EvaluatePhotoSendsGeminiRequestWithHeaderAndInlineJpeg()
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
                    """{"candidates":[{"content":{"parts":[{"text":"{\"composition\":75,\"light\":70,\"moment\":80,\"craft\":72,\"reason\":\"Präziser Moment. Guter Aufbau.\"}"}]}}]}""",
                    Encoding.UTF8,
                    "application/json")
            });

            using var svc = new PhotoReviewService(handler);
            var item = new PhotoItem(tempFile, Path.GetFileName(tempFile), "test", DateTime.UtcNow, new FileInfo(tempFile).Length);
            var verdict = await svc.EvaluatePhotoAsync(
                item,
                AiProvider.Gemini,
                "gemini-2.5-flash",
                AiSettings.DefaultGeminiBaseUrl,
                "AIzaTestKey123");

            Assert.Equal(75, verdict.Score);
            Assert.Equal(
                "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent",
                handler.LastRequest?.RequestUri?.ToString());
            Assert.Equal("AIzaTestKey123", handler.LastRequest?.Headers.GetValues("x-goog-api-key").Single());
            Assert.Contains("\"inlineData\"", handler.LastBody);
            Assert.Contains("\"responseSchema\"", handler.LastBody);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task FetchAvailableModelsFiltersNonTextVisionModels()
    {
        const string modelsJson = """
            {
              "models": [
                { "name": "models/gemini-2.5-flash", "supportedGenerationMethods": ["generateContent"] },
                { "name": "models/gemini-2.5-pro", "supportedGenerationMethods": ["generateContent"] },
                { "name": "models/gemini-2.5-flash-preview-tts", "supportedGenerationMethods": ["generateContent"] },
                { "name": "models/text-embedding-004", "supportedGenerationMethods": ["embedContent"] },
                { "name": "models/gemini-embedding-001", "supportedGenerationMethods": ["embedContent"] }
              ]
            }
            """;

        var handler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(modelsJson, Encoding.UTF8, "application/json")
        });

        using var svc = new PhotoReviewService(handler);
        var models = await svc.FetchAvailableModelsAsync(
            AiProvider.Gemini,
            AiSettings.DefaultGeminiBaseUrl,
            "AIzaTestKey123");

        Assert.Equal(["gemini-2.5-flash", "gemini-2.5-pro"], models);
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models?pageSize=200",
            handler.LastRequest?.RequestUri?.ToString());
    }
}
