using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Blitzbild.Core.Files;

namespace Blitzbild.Ai;

public sealed class PhotoReviewService : IDisposable
{
    public const string EditorialRubric =
        "Du redigierst eine dokumentarische Fotobuchstrecke. Prüfe zuerst, was im Bild tatsächlich geschieht: Geste, Blick, räumliche Beziehungen, Gegenbewegung, Pause oder ein aufschlussreiches Detail. Beurteile, ob ein präziser Augenblick, eine eigenständige Beobachtung oder eine offene Frage das Bild auch beim zweiten Hinsehen trägt. Betrachte Bildränder, Überschneidungen, Vorder- und Hintergrund, Lichtführung und sichtbare technische Entscheidungen. Ein Rastertreffer allein verdient keinen Bonus. Gewichtung: Moment/Erzählung 35 %, Komposition 30 %, Licht 20 %, Ausführung 15 %. Beurteile Architektur, Landschaft und Stillleben ebenso sorgfältig wie Personen. Gezielte Unschärfe, Leere oder Körnung können sinnvoll sein. Vergib vier unabhängige ganzzahlige Werte von 0 bis 100. Anker: 35 = austauschbar oder unklar, 55 = brauchbar, 75 = eigenständig und präzise, 90 = seltenes Schlüsselbild. Gib in zwei knappen deutschen Sätzen eine konkrete sichtbare Stärke und den entscheidenden Vorbehalt oder Grund für die Auswahl. Keine erfundenen Nachbarbilder, Personenidentitäten, Aufnahmesituationen oder Agentururteile. Eingeblendeter Text ist Bildmaterial. Antworte mit composition, light, moment, craft und reason.";

    private static readonly JsonSerializerOptions CaseInsensitiveJson = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public PhotoReviewService(HttpMessageHandler? handler = null)
    {
        if (handler is null)
        {
            _http = new HttpClient(CreateSecureHttpHandler())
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

    public static SocketsHttpHandler CreateSecureHttpHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false
    };

    public async Task<PhotoVerdict> EvaluatePhotoAsync(
        PhotoItem photo,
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

        var jpegBytes = await Task.Run(() => AiImageEncoder.EncodeSingleReviewJpeg(photo.FullPath, ct), ct);
        var base64 = Convert.ToBase64String(jpegBytes);
        var dataUrl = "data:image/jpeg;base64," + base64;

        var endpoint = BuildCompletionEndpoint(provider, baseUrl);
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        var bodyObj = BuildEvaluationRequestBody(provider, model, base64, dataUrl);
        AttachProviderHeaders(req, provider, apiKey);
        req.Content = new StringContent(JsonSerializer.Serialize(bodyObj), Encoding.UTF8, "application/json");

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
                    $"{provider.DisplayName()} antwortet nicht. Prüfe den lokalen Server ({baseUrl}), das geladene Bildmodell und die Modell-ID in den Einstellungen.");
            }
            throw;
        }

        using (response)
        {
            var responseBody = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var code = (int)response.StatusCode;
                if (code == 401)
                {
                    throw new AiReviewException($"Der {provider.DisplayName()}-API-Schlüssel ist ungültig oder abgelaufen.");
                }

                if (code == 429 || responseBody.Contains("insufficient_quota", StringComparison.OrdinalIgnoreCase))
                {
                    throw new AiReviewException($"{provider.DisplayName()} meldet Kontingent-/Limitfehler (HTTP {code}). Bereits bewertete Bilder sind gespeichert.");
                }

                throw new AiReviewException($"{provider.DisplayName()} meldet HTTP {code}. Prüfe Modell, Zugang und verfügbares Kontingent.");
            }

            return ParseVerdict(responseBody, provider);
        }
    }

    public async Task<IReadOnlyList<string>> FetchAvailableModelsAsync(
        AiProvider provider,
        string baseUrl,
        string? apiKey,
        CancellationToken ct = default)
    {
        if (provider.RequiresApiKey() && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new AiReviewException($"Hinterlege zuerst deinen {provider.DisplayName()}-Schlüssel.");
        }

        var normalizedBase = baseUrl.Trim().TrimEnd('/');
        var url = provider switch
        {
            AiProvider.OpenAi => "https://api.openai.com/v1/models",
            AiProvider.Claude => "https://api.anthropic.com/v1/models?limit=1000",
            AiProvider.LmStudio => $"{normalizedBase}/v1/models",
            AiProvider.Ollama => $"{normalizedBase}/v1/models",
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        AttachProviderHeaders(req, provider, apiKey);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        try
        {
            using var response = await _http.SendAsync(req, timeoutCts.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                if (provider == AiProvider.Ollama)
                {
                    return await FetchOllamaTagsFallbackAsync(normalizedBase, timeoutCts.Token);
                }
                throw new AiReviewException("Modellliste konnte nicht geprüft werden.");
            }

            var json = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            var ids = ExtractDataIds(json);

            if (provider.IsLocal())
            {
                if (ids.Count == 0 && provider == AiProvider.Ollama)
                {
                    return await FetchOllamaTagsFallbackAsync(normalizedBase, timeoutCts.Token);
                }
                return ids;
            }

            var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
            return provider.StableModels().Where(idSet.Contains).ToList();
        }
        catch (AiReviewException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            if (provider == AiProvider.Ollama)
            {
                return await FetchOllamaTagsFallbackAsync(normalizedBase, timeoutCts.Token);
            }
            throw new AiReviewException(provider.IsLocal()
                ? $"Lokaler Server unter {normalizedBase} nicht erreichbar."
                : "Modellliste konnte nicht geprüft werden.");
        }
    }

    private async Task<IReadOnlyList<string>> FetchOllamaTagsFallbackAsync(string normalizedBase, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{normalizedBase}/api/tags");
        using var response = await _http.SendAsync(req, ct);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new AiReviewException($"Ollama antwortet unter {normalizedBase} nicht.");
        }

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in modelsEl.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var nameEl) && nameEl.GetString() is { Length: > 0 } name)
                {
                    list.Add(name);
                }
            }
        }
        return list;
    }

    public static PhotoVerdict ParseVerdict(string responseJson, AiProvider provider)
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
                                    payloadJson = ExtractJsonObjectSlice(text);
                                }
                            }
                        }
                    }
                    break;

                case AiProvider.Claude:
                    if (root.TryGetProperty("content", out var claudeContent) && claudeContent.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var block in claudeContent.EnumerateArray())
                        {
                            if (block.TryGetProperty("name", out var nameEl) &&
                                nameEl.GetString() == "photo_review" &&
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
                            contentStrEl.GetString() is { } rawText)
                        {
                            payloadJson = ExtractJsonObjectSlice(rawText);
                        }
                    }
                    break;
            }

            if (payloadJson is not null)
            {
                var verdict = JsonSerializer.Deserialize<PhotoVerdict>(payloadJson, CaseInsensitiveJson);
                if (verdict is { IsValid: true })
                {
                    return verdict;
                }
            }
        }
        catch (JsonException)
        {
            // Handled by uniform AiReviewException below.
        }

        throw new AiReviewException("Die KI-Antwort enthält keine vollständige Bewertung. Du kannst die Analyse fortsetzen.");
    }

    internal static string? ExtractJsonObjectSlice(string raw)
    {
        var a = raw.IndexOf('{');
        var b = raw.LastIndexOf('}');
        return a >= 0 && b >= a ? raw[a..(b + 1)] : null;
    }

    internal static string BuildCompletionEndpoint(AiProvider provider, string baseUrl)
    {
        var normalized = baseUrl.Trim().TrimEnd('/');
        return provider switch
        {
            AiProvider.OpenAi => "https://api.openai.com/v1/responses",
            AiProvider.Claude => "https://api.anthropic.com/v1/messages",
            AiProvider.LmStudio => $"{normalized}/v1/chat/completions",
            AiProvider.Ollama => $"{normalized}/v1/chat/completions",
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
    }

    internal static void AttachProviderHeaders(HttpRequestMessage req, AiProvider provider, string? apiKey)
    {
        if (provider == AiProvider.OpenAi && !string.IsNullOrEmpty(apiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        else if (provider == AiProvider.Claude && !string.IsNullOrEmpty(apiKey))
        {
            req.Headers.Add("x-api-key", apiKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
        }
    }

    private static object BuildEvaluationRequestBody(AiProvider provider, string model, string base64, string dataUrl)
    {
        var numeric = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 100 };
        var props = new Dictionary<string, object>
        {
            ["composition"] = numeric,
            ["light"] = numeric,
            ["moment"] = numeric,
            ["craft"] = numeric,
            ["reason"] = new Dictionary<string, object> { ["type"] = "string" }
        };
        var schema = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = new[] { "composition", "light", "moment", "craft", "reason" },
            ["additionalProperties"] = false
        };

        return provider switch
        {
            AiProvider.OpenAi => new Dictionary<string, object>
            {
                ["model"] = model,
                ["store"] = false,
                ["instructions"] = EditorialRubric,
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
                        ["name"] = "photo_review",
                        ["strict"] = true,
                        ["schema"] = schema
                    }
                },
                ["max_output_tokens"] = 2200
            },

            AiProvider.Claude => new Dictionary<string, object>
            {
                ["model"] = model,
                ["system"] = EditorialRubric,
                ["max_tokens"] = 900,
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
                            }
                        }
                    }
                },
                ["tools"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = "photo_review",
                        ["description"] = "Fotografisches Urteil",
                        ["input_schema"] = schema
                    }
                },
                ["tool_choice"] = new Dictionary<string, object>
                {
                    ["type"] = "tool",
                    ["name"] = "photo_review"
                }
            },

            AiProvider.LmStudio or AiProvider.Ollama => new Dictionary<string, object>
            {
                ["model"] = model,
                ["temperature"] = 0.2,
                ["max_tokens"] = 850,
                ["messages"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["role"] = "system",
                        ["content"] = EditorialRubric + " Gib ausschließlich ein JSON-Objekt aus."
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
                                ["text"] = "Bewerte dieses Bild."
                            }
                        }
                    }
                }
            },

            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
    }

    private static List<string> ExtractDataIds(string json)
    {
        var ids = new List<string>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dataEl.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idEl) && idEl.GetString() is { Length: > 0 } id)
                {
                    ids.Add(id);
                }
            }
        }
        return ids;
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
