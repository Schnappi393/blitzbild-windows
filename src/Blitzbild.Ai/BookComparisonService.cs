using System.Net;
using System.Text;
using System.Text.Json;
using Blitzbild.Core.Diagnostics;
using Blitzbild.Core.Files;

namespace Blitzbild.Ai;

public sealed class BookComparisonService : IDisposable
{
    private static readonly JsonSerializerOptions CaseInsensitiveJson = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly TimeSpan[] ServiceUnavailableBackoff =
    [
        TimeSpan.FromSeconds(3),
        TimeSpan.FromSeconds(6)
    ];

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public BookComparisonService(HttpMessageHandler? handler = null)
    {
        if (handler is null)
        {
            _http = new HttpClient(PhotoReviewService.CreateSecureHttpHandler())
            {
                Timeout = TimeSpan.FromSeconds(240)
            };
            _ownsHttp = true;
        }
        else
        {
            _http = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(240)
            };
            _ownsHttp = false;
        }
    }

    internal TimeSpan? RetryDelayOverride { get; set; }

    public async Task<BookVerdict> CompareAsync(
        IReadOnlyList<PhotoItem> photos,
        string goal,
        AiProvider provider,
        string model,
        string baseUrl,
        string? apiKey,
        CancellationToken ct = default,
        Action<string>? onModelFallback = null)
    {
        if (provider.RequiresApiKey() && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new AiReviewException($"Hinterlege deinen {provider.DisplayName()}-API-Schlüssel in den Einstellungen.");
        }

        var sheetBytes = await Task.Run(() => AiImageEncoder.BuildComparisonContactSheetJpeg(photos, ct), ct);
        var base64 = Convert.ToBase64String(sheetBytes);

        var prompt =
            "Vergleiche die nummerierten Varianten als Fotobuchredaktion anhand des folgenden Buchziels. Wähle genau einen Favoriten. Begründe in zwei deutschen Sätzen mit sichtbaren Details, warum er Platz zwei schlägt. Gib ausschließlich JSON mit ranking (alle Bildnummern absteigend, jede genau einmal) und reason (Text) aus. Buchziel: " +
            goal.Trim();

        var resolvedModel = string.IsNullOrWhiteSpace(model) ? provider.DefaultModel() : model.Trim();
        var resolvedBaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? provider.DefaultBaseUrl() : baseUrl.Trim().TrimEnd('/');

        var serviceUnavailableRetries = 0;
        var fallbackAttempted = false;
        HttpStatusCode status;
        string body;

        while (true)
        {
            (status, body) = await SendComparisonRequestAsync(provider, resolvedBaseUrl, prompt, base64, resolvedModel, apiKey, ct);
            if (status == HttpStatusCode.OK)
            {
                return ParseVerdict(body, provider, photos.Count);
            }

            if (provider == AiProvider.Gemini)
            {
                if (status == HttpStatusCode.ServiceUnavailable &&
                    serviceUnavailableRetries < ServiceUnavailableBackoff.Length)
                {
                    var waitDelay = RetryDelayOverride ?? ServiceUnavailableBackoff[serviceUnavailableRetries];
                    serviceUnavailableRetries++;
                    AppDiagnostics.Warning(
                        "Gemini",
                        $"Variantenvergleich HTTP 503 (Modell '{resolvedModel}') – Versuch {serviceUnavailableRetries}/{ServiceUnavailableBackoff.Length}.");
                    await Task.Delay(waitDelay, ct);
                    continue;
                }

                if (status == HttpStatusCode.NotFound &&
                    !fallbackAttempted &&
                    PhotoReviewService.TryResolveFallbackModel(resolvedModel, body, provider) is { } fallbackModel)
                {
                    fallbackAttempted = true;
                    AppDiagnostics.Warning(
                        "Gemini",
                        $"Modell '{resolvedModel}' nicht verfügbar (HTTP 404) – wechsle automatisch auf '{fallbackModel}'.",
                        body.Length <= 600 ? body : string.Concat(body.AsSpan(0, 600), " …"));
                    resolvedModel = fallbackModel;

                    var (retryStatus, retryBody) = await SendComparisonRequestAsync(provider, resolvedBaseUrl, prompt, base64, resolvedModel, apiKey, ct);
                    if (retryStatus == HttpStatusCode.OK)
                    {
                        onModelFallback?.Invoke(resolvedModel);
                        return ParseVerdict(retryBody, provider, photos.Count);
                    }

                    status = retryStatus;
                    body = retryBody;
                }
            }

            break;
        }

        PhotoReviewService.ThrowForHttpError(provider, resolvedModel, resolvedBaseUrl, "Variantenvergleich", status, body, isComparison: true);
        throw new InvalidOperationException();
    }

    private async Task<(HttpStatusCode StatusCode, string Body)> SendComparisonRequestAsync(
        AiProvider provider,
        string baseUrl,
        string prompt,
        string base64,
        string model,
        string? apiKey,
        CancellationToken ct)
    {
        var endpoint = PhotoReviewService.BuildCompletionEndpoint(provider, baseUrl, model);
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        PhotoReviewService.AttachProviderHeaders(req, provider, apiKey);
        req.Content = new StringContent(
            JsonSerializer.Serialize(BuildRequestBody(provider, model, prompt, base64)),
            Encoding.UTF8,
            "application/json");

        try
        {
            using var response = await _http.SendAsync(req, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            return (response.StatusCode, body);
        }
        catch (HttpRequestException ex) when (provider.IsLocal())
        {
            AppDiagnostics.Error(
                provider.DisplayName(),
                $"Lokaler {provider.DisplayName()}-Server unter '{baseUrl}' nicht erreichbar.",
                exception: ex);
            throw new AiReviewException(
                $"Lokaler {provider.DisplayName()}-Server unter {baseUrl} nicht erreichbar. Ist {provider.DisplayName()} gestartet?",
                alreadyLogged: true);
        }
    }

    public static BookVerdict ParseVerdict(string responseJson, AiProvider provider, int photoCount)
    {
        try
        {
            var payloadText = provider == AiProvider.Gemini
                ? PhotoReviewService.ExtractGeminiCandidateText(responseJson)
                : PhotoReviewService.ExtractOpenAiMessageText(responseJson);
            var payloadJson = payloadText is not null ? PhotoReviewService.ExtractJsonObjectSlice(payloadText) : null;
            if (payloadJson is not null)
            {
                var verdict = JsonSerializer.Deserialize<BookVerdict>(payloadJson, CaseInsensitiveJson);
                if (verdict is not null && IsValidBookVerdict(verdict, photoCount))
                {
                    return verdict;
                }
            }
        }
        catch (JsonException ex)
        {
            AppDiagnostics.Warning(provider.DisplayName(), "Ungültiges JSON in Vergleichs-Antwort", exception: ex);
        }

        AppDiagnostics.Warning(provider.DisplayName(), $"{provider.DisplayName()} lieferte keine vollständige Rangfolge für {photoCount} Varianten.");
        throw new AiReviewException($"{provider.DisplayName()} hat keine vollständige Rangfolge geliefert. Bitte erneut vergleichen.");
    }

    private static bool IsValidBookVerdict(BookVerdict verdict, int photoCount)
    {
        if (string.IsNullOrWhiteSpace(verdict.Reason) || verdict.Ranking is null || verdict.Ranking.Count != photoCount)
        {
            return false;
        }

        var seen = new HashSet<int>();
        foreach (var rank in verdict.Ranking)
        {
            if (rank < 1 || rank > photoCount || !seen.Add(rank))
            {
                return false;
            }
        }

        return seen.Count == photoCount;
    }

    private static object BuildRequestBody(AiProvider provider, string model, string prompt, string base64)
    {
        if (provider == AiProvider.Gemini)
        {
            var schema = new Dictionary<string, object>
            {
                ["type"] = "OBJECT",
                ["properties"] = new Dictionary<string, object>
                {
                    ["ranking"] = new Dictionary<string, object>
                    {
                        ["type"] = "ARRAY",
                        ["items"] = new Dictionary<string, object> { ["type"] = "INTEGER" }
                    },
                    ["reason"] = new Dictionary<string, object> { ["type"] = "STRING" }
                },
                ["required"] = new[] { "ranking", "reason" }
            };

            return new Dictionary<string, object>
            {
                ["systemInstruction"] = new Dictionary<string, object>
                {
                    ["parts"] = new object[]
                    {
                        new Dictionary<string, object> { ["text"] = prompt }
                    }
                },
                ["contents"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["role"] = "user",
                        ["parts"] = new object[]
                        {
                            new Dictionary<string, object>
                            {
                                ["inlineData"] = new Dictionary<string, object>
                                {
                                    ["mimeType"] = "image/jpeg",
                                    ["data"] = base64
                                }
                            },
                            new Dictionary<string, object>
                            {
                                ["text"] = "Vergleiche diese Varianten."
                            }
                        }
                    }
                },
                ["generationConfig"] = new Dictionary<string, object>
                {
                    ["responseMimeType"] = "application/json",
                    ["responseSchema"] = schema
                }
            };
        }

        return new Dictionary<string, object>
        {
            ["model"] = model,
            ["max_tokens"] = 900,
            ["messages"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["role"] = "system",
                    ["content"] = prompt
                },
                new Dictionary<string, object>
                {
                    ["role"] = "user",
                    ["content"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new Dictionary<string, object>
                            {
                                ["url"] = $"data:image/jpeg;base64,{base64}"
                            }
                        },
                        new Dictionary<string, object>
                        {
                            ["type"] = "text",
                            ["text"] = "Vergleiche diese Varianten."
                        }
                    }
                }
            }
        };
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
