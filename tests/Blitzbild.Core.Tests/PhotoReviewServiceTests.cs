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

    [Fact]
    public async Task EvaluatePhotoSupportsOllamaAndStripsThinkTags()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), "blitzbild-ollama-" + Guid.NewGuid().ToString("N") + ".jpg");
        try
        {
            using (var bmp = new SKBitmap(200, 150))
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.ForestGreen);
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 85);
                using var fs = File.OpenWrite(tempFile);
                data.SaveTo(fs);
            }

            var handler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "choices": [
                        {
                          "message": {
                            "content": "<think>Prüfe zuerst Vordergrund und Licht...</think>\n```json\n{\"composition\":85,\"light\":80,\"moment\":75,\"craft\":80,\"reason\":\"Klare Linienführung. Angenehmes Seitenlicht.\"}\n```"
                          }
                        }
                      ]
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            });

            using var svc = new PhotoReviewService(handler);
            var item = new PhotoItem(tempFile, Path.GetFileName(tempFile), "test", DateTime.UtcNow, new FileInfo(tempFile).Length);
            var verdict = await svc.EvaluatePhotoAsync(
                item,
                AiProvider.Ollama,
                "gemma4:12b",
                AiSettings.DefaultOllamaBaseUrl,
                apiKey: null);

            Assert.Equal(80, verdict.Score);
            Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", handler.LastRequest?.RequestUri?.ToString());
            Assert.Null(handler.LastRequest?.Headers.Authorization);
            Assert.Contains("data:image/jpeg;base64,", handler.LastBody);
            Assert.Contains("gemma4:12b", handler.LastBody);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task FetchAvailableModelsWorksForOllamaTagsAndLmStudio()
    {
        const string ollamaJson = """
            {
              "models": [
                { "name": "qwen3-vl:8b" },
                { "name": "nomic-embed-text:latest" },
                { "name": "gemma4:12b" },
                { "name": "llava:13b" }
              ]
            }
            """;

        var ollamaHandler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ollamaJson, Encoding.UTF8, "application/json")
        });

        using var ollamaSvc = new PhotoReviewService(ollamaHandler);
        var ollamaModels = await ollamaSvc.FetchAvailableModelsAsync(
            AiProvider.Ollama,
            AiSettings.DefaultOllamaBaseUrl,
            null);

        Assert.Equal(["gemma4:12b", "qwen3-vl:8b", "llava:13b"], ollamaModels);
        Assert.Equal("http://127.0.0.1:11434/api/tags", ollamaHandler.LastRequest?.RequestUri?.ToString());

        const string lmsJson = """
            {
              "data": [
                { "id": "text-embedding-bge-small" },
                { "id": "qwen3-vl-8b" },
                { "id": "custom-vision-model" }
              ]
            }
            """;

        var lmsHandler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(lmsJson, Encoding.UTF8, "application/json")
        });

        using var lmsSvc = new PhotoReviewService(lmsHandler);
        var lmsModels = await lmsSvc.FetchAvailableModelsAsync(
            AiProvider.LmStudio,
            AiSettings.DefaultLmStudioBaseUrl,
            null);

        Assert.Equal(["qwen3-vl-8b", "custom-vision-model"], lmsModels);
        Assert.Equal("http://127.0.0.1:1234/v1/models", lmsHandler.LastRequest?.RequestUri?.ToString());
    }

    [Fact]
    public async Task EvaluatePhotoRetriesOnGemini503And429RetryDelay()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), "blitzbild-retry-" + Guid.NewGuid().ToString("N") + ".jpg");
        try
        {
            using (var bmp = new SKBitmap(200, 150))
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.SteelBlue);
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 85);
                using var fs = File.OpenWrite(tempFile);
                data.SaveTo(fs);
            }

            var attempt = 0;
            var notices = new List<string>();
            var handler = new MockHttpHandler(_ =>
            {
                attempt++;
                if (attempt <= 2)
                {
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    {
                        Content = new StringContent(
                            """{"error":{"code":503,"message":"This model is currently experiencing high demand.","status":"UNAVAILABLE"}}""",
                            Encoding.UTF8,
                            "application/json")
                    };
                }

                if (attempt == 3)
                {
                    return new HttpResponseMessage((HttpStatusCode)429)
                    {
                        Content = new StringContent(
                            """{"error":{"code":429,"message":"Rate limit exceeded. Please retry in 12.5s.","status":"RESOURCE_EXHAUSTED"}}""",
                            Encoding.UTF8,
                            "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"candidates":[{"content":{"parts":[{"text":"{\"composition\":78,\"light\":82,\"moment\":80,\"craft\":76,\"reason\":\"Saubere Bildwirkung. Gute Tiefe.\"}"}]}}]}""",
                        Encoding.UTF8,
                        "application/json")
                };
            });

            using var svc = new PhotoReviewService(handler) { RetryDelayOverride = TimeSpan.FromMilliseconds(1) };
            var item = new PhotoItem(tempFile, Path.GetFileName(tempFile), "test", DateTime.UtcNow, new FileInfo(tempFile).Length);
            var verdict = await svc.EvaluatePhotoAsync(
                item,
                AiProvider.Gemini,
                "gemini-3.5-flash-lite",
                AiSettings.DefaultGeminiBaseUrl,
                "AIzaTestKey123",
                onStatusNotice: msg => notices.Add(msg));

            Assert.Equal(79, verdict.Score);
            Assert.Equal(4, attempt);
            Assert.Equal(3, notices.Count);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EvaluatePhotoDoesNotRetryZeroQuota429()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), "blitzbild-zero-" + Guid.NewGuid().ToString("N") + ".jpg");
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

            var calls = 0;
            var handler = new MockHttpHandler(_ =>
            {
                calls++;
                return new HttpResponseMessage((HttpStatusCode)429)
                {
                    Content = new StringContent(
                        """{"error":{"code":429,"message":"Quota exceeded for metric: generate_content_free_tier_requests, limit: 0, model: gemini-3.1-pro"}}""",
                        Encoding.UTF8,
                        "application/json")
                };
            });

            using var svc = new PhotoReviewService(handler) { RetryDelayOverride = TimeSpan.FromMilliseconds(1) };
            var item = new PhotoItem(tempFile, Path.GetFileName(tempFile), "test", DateTime.UtcNow, new FileInfo(tempFile).Length);
            var ex = await Assert.ThrowsAsync<AiReviewException>(() => svc.EvaluatePhotoAsync(
                item,
                AiProvider.Gemini,
                "gemini-3.1-pro-preview",
                AiSettings.DefaultGeminiBaseUrl,
                "AIzaTestKey123"));

            Assert.Equal(1, calls);
            Assert.Contains("limit: 0", ex.Message, StringComparison.Ordinal);
            Assert.Contains("Ollama", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
