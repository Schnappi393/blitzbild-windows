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
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new AiReviewException($"Hinterlege deinen {provider.DisplayName()}-API-Schlüssel in den Einstellungen.");
        }

        var sheetBytes = await Task.Run(() => AiImageEncoder.BuildComparisonContactSheetJpeg(photos, ct), ct);
        var base64 = Convert.ToBase64String(sheetBytes);

        var prompt =
            "Vergleiche die nummerierten Varianten als Fotobuchredaktion anhand des folgenden Buchziels. Wähle genau einen Favoriten. Begründe in zwei deutschen Sätzen mit sichtbaren Details, warum er Platz zwei schlägt. Gib ausschließlich JSON mit ranking (alle Bildnummern absteigend, jede genau einmal) und reason (Text) aus. Buchziel: " +
            goal.Trim();

        var resolvedModel = string.IsNullOrWhiteSpace(model) ? provider.DefaultModel() : model.Trim();
        var (status, body) = await SendComparisonRequestAsync(prompt, base64, resolvedModel, baseUrl, apiKey, ct);

        if (status == HttpStatusCode.NotFound &&
            PhotoReviewService.TryResolveFallbackModel(resolvedModel, body, provider) is { } fallbackModel)
        {
            AppDiagnostics.Warning(
                "Gemini",
                $"Modell '{resolvedModel}' nicht verfügbar (HTTP 404) – wechsle automatisch auf '{fallbackModel}'.",
                body.Length <= 600 ? body : string.Concat(body.AsSpan(0, 600), " …"));

            var (retryStatus, retryBody) = await SendComparisonRequestAsync(prompt, base64, fallbackModel, baseUrl, apiKey, ct);
            if (retryStatus == HttpStatusCode.OK)
            {
                onModelFallback?.Invoke(fallbackModel);
                return ParseVerdict(retryBody, provider, photos.Count);
            }

            status = retryStatus;
            body = retryBody;
            resolvedModel = fallbackModel;
        }

        if (status != HttpStatusCode.OK)
        {
            var code = (int)status;
            var apiMessage = PhotoReviewService.TryExtractGeminiErrorMessage(body);
            AppDiagnostics.Error(
                "Gemini",
                $"Variantenvergleich fehlgeschlagen (HTTP {code}, Modell: {resolvedModel})",
                body.Length <= 600 ? body : string.Concat(body.AsSpan(0, 600), " …"));
            if (code is 401 or 403 ||
                (code == 400 && body.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase)))
            {
                throw new AiReviewException($"Der {provider.DisplayName()}-API-Schlüssel ist ungültig.", alreadyLogged: true);
            }

            if (code == 404)
            {
                var detail = string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $" ({apiMessage})";
                throw new AiReviewException(
                    $"Das Gemini-Modell '{resolvedModel}' ist nicht mehr verfügbar (HTTP 404). Bitte wähle in den Einstellungen unter 'Modelle laden' ein aktuelles Modell.{detail}",
                    alreadyLogged: true);
            }

            var extra = string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $" ({apiMessage})";
            throw new AiReviewException($"Gemini-Vergleich fehlgeschlagen (HTTP {code}). Prüfe Modellnamen und Verbindung.{extra}", alreadyLogged: true);
        }

        return ParseVerdict(body, provider, photos.Count);
    }

    private async Task<(HttpStatusCode StatusCode, string Body)> SendComparisonRequestAsync(
        string prompt,
        string base64,
        string model,
        string baseUrl,
        string? apiKey,
        CancellationToken ct)
    {
        var endpoint = PhotoReviewService.BuildCompletionEndpoint(baseUrl, model);
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        PhotoReviewService.AttachProviderHeaders(req, apiKey);
        req.Content = new StringContent(
            JsonSerializer.Serialize(BuildRequestBody(prompt, base64)),
            Encoding.UTF8,
            "application/json");

        using var response = await _http.SendAsync(req, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        return (response.StatusCode, body);
    }

    public static BookVerdict ParseVerdict(string responseJson, AiProvider provider, int photoCount)
    {
        try
        {
            var payloadText = PhotoReviewService.ExtractGeminiCandidateText(responseJson);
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
            AppDiagnostics.Warning("Gemini", "Ungültiges JSON in Vergleichs-Antwort", exception: ex);
        }

        AppDiagnostics.Warning("Gemini", $"Gemini lieferte keine vollständige Rangfolge für {photoCount} Varianten.");
        throw new AiReviewException("Gemini hat keine vollständige Rangfolge geliefert. Bitte erneut vergleichen.");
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

    private static object BuildRequestBody(string prompt, string base64)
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

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
