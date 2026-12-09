using System.Net;
using System.Text;
using System.Text.Json;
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
        CancellationToken ct = default)
    {
        if (provider.RequiresApiKey() && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new AiReviewException($"Hinterlege deinen {provider.DisplayName()}-Schlüssel in den Einstellungen.");
        }

        var sheetBytes = await Task.Run(() => AiImageEncoder.BuildComparisonContactSheetJpeg(photos, ct), ct);
        var base64 = Convert.ToBase64String(sheetBytes);
        var dataUrl = "data:image/jpeg;base64," + base64;

        var prompt =
            "Vergleiche die nummerierten Varianten als Fotobuchredaktion anhand des folgenden Buchziels. Wähle genau einen Favoriten. Begründe in zwei deutschen Sätzen mit sichtbaren Details, warum er Platz zwei schlägt. Gib ausschließlich JSON mit ranking (alle Bildnummern absteigend, jede genau einmal) und reason (Text) aus. Buchziel: " +
            goal.Trim();

        var endpoint = PhotoReviewService.BuildCompletionEndpoint(provider, baseUrl);
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        PhotoReviewService.AttachProviderHeaders(req, provider, apiKey);
        req.Content = new StringContent(
            JsonSerializer.Serialize(BuildRequestBody(provider, model, prompt, base64, dataUrl)),
            Encoding.UTF8,
            "application/json");

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(req, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            if (provider.IsLocal())
            {
                throw new AiReviewException(
                    $"{provider.DisplayName()} antwortet nicht. Prüfe den lokalen Server ({baseUrl}) und das geladene Bildmodell.");
            }
            throw;
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new AiReviewException($"Vergleich fehlgeschlagen (HTTP {(int)response.StatusCode}). Prüfe Modell und Verbindung.");
            }

            return ParseVerdict(body, provider, photos.Count);
        }
    }

    public static BookVerdict ParseVerdict(string responseJson, AiProvider provider, int photoCount)
    {
        string? payloadJson = null;

        try
        {
            using var doc = JsonDocument.Parse(responseJson);
            var root = doc.RootElement;

            switch (provider)
            {
                case AiProvider.OpenAi:
                    if (root.TryGetProperty("output", out var outputEl) && outputEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in outputEl.EnumerateArray())
                        {
                            if (!item.TryGetProperty("content", out var contentEl) || contentEl.ValueKind != JsonValueKind.Array)
                            {
                                continue;
                            }
                            foreach (var part in contentEl.EnumerateArray())
                            {
                                if (part.TryGetProperty("text", out var textEl) && textEl.GetString() is { } text)
                                {
                                    payloadJson = PhotoReviewService.ExtractJsonObjectSlice(text);
                                    break;
                                }
                            }
                            if (payloadJson is not null) break;
                        }
                    }
                    break;

                case AiProvider.Claude:
                    if (root.TryGetProperty("content", out var claudeContent) && claudeContent.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var block in claudeContent.EnumerateArray())
                        {
                            if (block.TryGetProperty("name", out var nameEl) &&
                                nameEl.GetString() == "book_comparison" &&
                                block.TryGetProperty("input", out var inputEl))
                            {
                                payloadJson = inputEl.GetRawText();
                                break;
                            }
                        }
                    }
                    break;

                case AiProvider.LmStudio:
                case AiProvider.Ollama:
                    if (root.TryGetProperty("choices", out var choicesEl) &&
                        choicesEl.ValueKind == JsonValueKind.Array &&
                        choicesEl.GetArrayLength() > 0)
                    {
                        var first = choicesEl[0];
                        if (first.TryGetProperty("message", out var msgEl) &&
                            msgEl.TryGetProperty("content", out var contentStrEl) &&
                            contentStrEl.GetString() is { } text)
                        {
                            payloadJson = PhotoReviewService.ExtractJsonObjectSlice(text);
                        }
                    }
                    break;
            }

            if (payloadJson is not null)
            {
                var verdict = JsonSerializer.Deserialize<BookVerdict>(payloadJson, CaseInsensitiveJson);
                if (verdict is not null && IsValidBookVerdict(verdict, photoCount))
                {
                    return verdict;
                }
            }
        }
        catch (JsonException)
        {
            // Handled below.
        }

        throw new AiReviewException("Das Modell hat keine vollständige Rangfolge geliefert. Bitte erneut vergleichen.");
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

    private static object BuildRequestBody(AiProvider provider, string model, string prompt, string base64, string dataUrl)
    {
        var schema = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object>
            {
                ["ranking"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["type"] = "integer" }
                },
                ["reason"] = new Dictionary<string, object> { ["type"] = "string" }
            },
            ["required"] = new[] { "ranking", "reason" },
            ["additionalProperties"] = false
        };

        return provider switch
        {
            AiProvider.OpenAi => new Dictionary<string, object>
            {
                ["model"] = model,
                ["store"] = false,
                ["instructions"] = prompt,
                ["input"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["role"] = "user",
                        ["content"] = new object[]
                        {
                            new Dictionary<string, object>
                            {
                                ["type"] = "input_image",
                                ["image_url"] = dataUrl,
                                ["detail"] = "high"
                            }
                        }
                    }
                },
                ["text"] = new Dictionary<string, object>
                {
                    ["format"] = new Dictionary<string, object>
                    {
                        ["type"] = "json_schema",
                        ["name"] = "book_comparison",
                        ["strict"] = true,
                        ["schema"] = schema
                    }
                },
                ["max_output_tokens"] = 2200
            },

            AiProvider.Claude => new Dictionary<string, object>
            {
                ["model"] = model,
                ["system"] = prompt,
                ["max_tokens"] = 1000,
                ["messages"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["role"] = "user",
                        ["content"] = new object[]
                        {
                            new Dictionary<string, object>
                            {
                                ["type"] = "image",
                                ["source"] = new Dictionary<string, object>
                                {
                                    ["type"] = "base64",
                                    ["media_type"] = "image/jpeg",
                                    ["data"] = base64
                                }
                            },
                            new Dictionary<string, object>
                            {
                                ["type"] = "text",
                                ["text"] = "Vergleiche diese Varianten."
                            }
                        }
                    }
                },
                ["tools"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = "book_comparison",
                        ["description"] = "Fotobuch-Variantenvergleich",
                        ["input_schema"] = schema
                    }
                },
                ["tool_choice"] = new Dictionary<string, object>
                {
                    ["type"] = "tool",
                    ["name"] = "book_comparison"
                }
            },

            AiProvider.LmStudio or AiProvider.Ollama => new Dictionary<string, object>
            {
                ["model"] = model,
                ["temperature"] = 0.2,
                ["max_tokens"] = 700,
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
                                ["image_url"] = new Dictionary<string, object> { ["url"] = dataUrl }
                            },
                            new Dictionary<string, object>
                            {
                                ["type"] = "text",
                                ["text"] = "Vergleiche diese Varianten."
                            }
                        }
                    }
                }
            },

            _ => throw new ArgumentOutOfRangeException(nameof(provider))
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
