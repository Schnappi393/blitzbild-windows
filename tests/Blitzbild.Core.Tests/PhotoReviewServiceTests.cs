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
                "gemini-3.5-flash-lite",
                AiSettings.DefaultGeminiBaseUrl,
                "AIzaTestKey123");

            Assert.Equal(75, verdict.Score);
            Assert.Equal(
                "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent",
                handler.LastRequest?.RequestUri?.ToString());
            Assert.Equal("AIzaTestKey123", handler.LastRequest?.Headers.GetValues("x-goog-api-key").Single());
            Assert.Contains("\"inlineData\"", handler.LastBody);
            Assert.Contains("\"responseSchema\"", handler.LastBody);
            Assert.DoesNotContain("\"temperature\"", handler.LastBody);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EvaluatePhotoRetriesOnHttp404WithRecommendedModel()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), "blitzbild-rev404-" + Guid.NewGuid().ToString("N") + ".jpg");
        try
        {
            using (var bmp = new SKBitmap(200, 150))
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.SeaGreen);
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 85);
                using var fs = File.OpenWrite(tempFile);
                data.SaveTo(fs);
            }

            var requestedUris = new List<string>();
            var handler = new MockHttpHandler(req =>
            {
                var uri = req.RequestUri?.ToString() ?? string.Empty;
                requestedUris.Add(uri);

                if (uri.Contains("gemini-2.5-flash", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = new StringContent(
                            """
                            {
                              "error": {
                                "code": 404,
                                "message": "This model models/gemini-2.5-flash is no longer available to new users. Please update your code to use models/gemini-3.5-flash-lite for the latest features and improvements.",
                                "status": "NOT_FOUND"
                              }
                            }
                            """,
                            Encoding.UTF8,
                            "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"candidates":[{"content":{"parts":[{"text":"{\"composition\":82,\"light\":78,\"moment\":84,\"craft\":76,\"reason\":\"Starkes Licht. Klare Bildaufteilung.\"}"}]}}]}""",
                        Encoding.UTF8,
                        "application/json")
                };
            });

            string? fallbackModel = null;
            using var svc = new PhotoReviewService(handler);
            var item = new PhotoItem(tempFile, Path.GetFileName(tempFile), "test", DateTime.UtcNow, new FileInfo(tempFile).Length);
            var verdict = await svc.EvaluatePhotoAsync(
                item,
                AiProvider.Gemini,
                "gemini-2.5-flash",
                AiSettings.DefaultGeminiBaseUrl,
                "AIzaTestKey123",
                onModelFallback: m => fallbackModel = m);

            Assert.Equal(81, verdict.Score);
            Assert.Equal("gemini-3.5-flash-lite", fallbackModel);
            Assert.Equal(2, requestedUris.Count);
            Assert.Contains("gemini-2.5-flash:generateContent", requestedUris[0]);
            Assert.Contains("gemini-3.5-flash-lite:generateContent", requestedUris[1]);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EvaluatePhotoThrowsClear404MessageWhenRetryAlsoFails()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), "blitzbild-rev404fail-" + Guid.NewGuid().ToString("N") + ".jpg");
        try
        {
            using (var bmp = new SKBitmap(200, 150))
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.Gray);
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 85);
                using var fs = File.OpenWrite(tempFile);
                data.SaveTo(fs);
            }

            var handler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent(
                    """{"error":{"code":404,"message":"Requested entity was not found.","status":"NOT_FOUND"}}""",
                    Encoding.UTF8,
                    "application/json")
            });

            using var svc = new PhotoReviewService(handler);
            var item = new PhotoItem(tempFile, Path.GetFileName(tempFile), "test", DateTime.UtcNow, new FileInfo(tempFile).Length);
            var ex = await Assert.ThrowsAsync<AiReviewException>(() => svc.EvaluatePhotoAsync(
                item,
                AiProvider.Gemini,
                "gemini-3.5-flash-lite",
                AiSettings.DefaultGeminiBaseUrl,
                "AIzaTestKey123"));

            Assert.True(ex.AlreadyLogged);
            Assert.Contains("HTTP 404", ex.Message, StringComparison.Ordinal);
            Assert.Contains("Modelle laden", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task FetchAvailableModelsFiltersNonTextVisionAndRetiredModels()
    {
        const string modelsJson = """
            {
              "models": [
                { "name": "models/gemini-2.5-flash", "supportedGenerationMethods": ["generateContent"] },
                { "name": "models/gemini-2.0-flash", "supportedGenerationMethods": ["generateContent"] },
                { "name": "models/gemini-3.8-flash", "supportedGenerationMethods": ["generateContent"] },
                { "name": "models/gemini-3.5-flash-lite", "supportedGenerationMethods": ["generateContent"] },
                { "name": "models/gemini-3.5-flash-preview-tts", "supportedGenerationMethods": ["generateContent"] },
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

        Assert.Equal(["gemini-3.5-flash-lite", "gemini-3.8-flash"], models);
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models?pageSize=200",
            handler.LastRequest?.RequestUri?.ToString());
    }
}
