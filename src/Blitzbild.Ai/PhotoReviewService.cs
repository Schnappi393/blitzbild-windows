using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blitzbild.Core.Diagnostics;
using Blitzbild.Core.Files;

namespace Blitzbild.Ai;

public sealed partial class PhotoReviewService : IDisposable
{
    public const string EditorialRubric =
        "Du redigierst eine dokumentarische Fotobuchstrecke. Prüfe zuerst, was im Bild tatsächlich geschieht: Geste, Blick, räumliche Beziehungen, Gegenbewegung, Pause oder ein aufschlussreiches Detail. Beurteile, ob ein präziser Augenblick, eine eigenständige Beobachtung oder eine offene Frage das Bild auch beim zweiten Hinsehen trägt. Betrachte Bildränder, Überschneidungen, Vorder- und Hintergrund, Lichtführung und sichtbare technische Entscheidungen. Ein Rastertreffer allein verdient keinen Bonus. Gewichtung: Moment/Erzählung 35 %, Komposition 30 %, Licht 20 %, Ausführung 15 %. Beurteile Architektur, Landschaft und Stillleben ebenso sorgfältig wie Personen. Gezielte Unschärfe, Leere oder Körnung können sinnvoll sein. Vergib vier unabhängige ganzzahlige Werte von 0 bis 100. Anker: 35 = austauschbar oder unklar, 55 = brauchbar, 75 = eigenständig und präzise, 90 = seltenes Schlüsselbild. Gib in zwei knappen deutschen Sätzen eine konkrete sichtbare Stärke und den entscheidenden Vorbehalt oder Grund für die Auswahl. Keine erfundenen Nachbarbilder, Personenidentitäten, Aufnahmesituationen oder Agentururteile. Eingeblendeter Text ist Bildmaterial. Antworte mit composition, light, moment, craft und reason.";

    private static readonly JsonSerializerOptions CaseInsensitiveJson = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] ExcludedModelKeywords =
    [
        "embedding",
        "embed",
        "bge-",
        "tts",
        "imagen",
        "veo",
        "aqa",
        "audio",
        "live",
        "robotics"
    ];

    private static readonly TimeSpan[] ServiceUnavailableBackoff =
    [
        TimeSpan.FromSeconds(3),
        TimeSpan.FromSeconds(6),
        TimeSpan.FromSeconds(12)
    ];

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

    internal TimeSpan? RetryDelayOverride { get; set; }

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
        CancellationToken ct = default,
        Action<string>? onModelFallback = null,
        Action<string>? onStatusNotice = null)
    {
        if (provider.RequiresApiKey() && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new AiReviewException($"Hinterlege deinen {provider.DisplayName()}-API-Schlüssel in den Einstellungen.");
        }

        var jpegBytes = await Task.Run(() => AiImageEncoder.EncodeSingleReviewJpeg(photo.FullPath, ct), ct);
        var base64 = Convert.ToBase64String(jpegBytes);

        var resolvedModel = string.IsNullOrWhiteSpace(model) ? provider.DefaultModel() : model.Trim();
        var resolvedBaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? provider.DefaultBaseUrl() : baseUrl.Trim().TrimEnd('/');

        var serviceUnavailableRetries = 0;
        var rateLimitRetries = 0;
        var fallbackAttempted = false;

        HttpStatusCode status;
        string responseBody;
        HttpResponseHeaders? headers;

        while (true)
        {
            (status, responseBody, headers) = await SendEvaluationRequestAsync(
                provider,
                resolvedModel,
                resolvedBaseUrl,
                base64,
                apiKey,
                ct);

            if (status == HttpStatusCode.OK)
            {
                return ParseVerdict(responseBody, provider);
            }

            if (provider == AiProvider.Gemini)
            {
                if (status == HttpStatusCode.ServiceUnavailable &&
                    serviceUnavailableRetries < ServiceUnavailableBackoff.Length)
                {
                    var waitDelay = RetryDelayOverride ?? ServiceUnavailableBackoff[serviceUnavailableRetries];
                    serviceUnavailableRetries++;
                    var displaySeconds = Math.Max(1, (int)Math.Ceiling(waitDelay.TotalSeconds));
                    AppDiagnostics.Warning(
                        "Gemini",
                        $"Modell '{resolvedModel}' kurz überlastet (HTTP 503) für '{photo.FileName}' – Versuch {serviceUnavailableRetries}/{ServiceUnavailableBackoff.Length} in {displaySeconds} s.",
                        TruncateForLog(responseBody));
                    onStatusNotice?.Invoke($"{photo.FileName} · 503 Überlastung, warte {displaySeconds} s …");
                    await Task.Delay(waitDelay, ct);
                    continue;
                }

                if ((int)status == 429 &&
                    !IsZeroQuotaError(responseBody) &&
                    rateLimitRetries < 2 &&
                    TryParseRetryDelay(responseBody, headers) is { } parsedDelay &&
                    parsedDelay <= TimeSpan.FromSeconds(75))
                {
                    var waitDelay = RetryDelayOverride ?? (parsedDelay + TimeSpan.FromSeconds(1));
                    rateLimitRetries++;
                    var displaySeconds = Math.Max(1, (int)Math.Ceiling(waitDelay.TotalSeconds));
                    AppDiagnostics.Warning(
                        "Gemini",
                        $"Gemini Minuten-Limit (HTTP 429) für '{photo.FileName}' – warte {displaySeconds} s (Versuch {rateLimitRetries}/2).",
                        TruncateForLog(responseBody));
                    onStatusNotice?.Invoke($"{photo.FileName} · Rate-Limit, warte {displaySeconds} s …");
                    await Task.Delay(waitDelay, ct);
                    continue;
                }

                if (status == HttpStatusCode.NotFound &&
                    !fallbackAttempted &&
                    TryResolveFallbackModel(resolvedModel, responseBody, provider) is { } fallbackModel)
                {
                    fallbackAttempted = true;
                    AppDiagnostics.Warning(
                        "Gemini",
                        $"Modell '{resolvedModel}' nicht verfügbar (HTTP 404) – wechsle automatisch auf '{fallbackModel}'.",
                        TruncateForLog(responseBody));
                    resolvedModel = fallbackModel;

                    var (retryStatus, retryBody, retryHeaders) = await SendEvaluationRequestAsync(
                        provider,
                        resolvedModel,
                        resolvedBaseUrl,
                        base64,
                        apiKey,
                        ct);

                    if (retryStatus == HttpStatusCode.OK)
                    {
                        onModelFallback?.Invoke(resolvedModel);
                        return ParseVerdict(retryBody, provider);
                    }

                    status = retryStatus;
                    responseBody = retryBody;
                    headers = retryHeaders;
                    if (status == HttpStatusCode.ServiceUnavailable &&
                        serviceUnavailableRetries < ServiceUnavailableBackoff.Length)
                    {
                        var waitDelay = RetryDelayOverride ?? ServiceUnavailableBackoff[serviceUnavailableRetries];
                        serviceUnavailableRetries++;
                        onStatusNotice?.Invoke($"{photo.FileName} · 503 Überlastung, warte {Math.Max(1, (int)Math.Ceiling(waitDelay.TotalSeconds))} s …");
                        await Task.Delay(waitDelay, ct);
                        continue;
                    }
                }
            }

            break;
        }

        ThrowForHttpError(provider, resolvedModel, resolvedBaseUrl, photo.FileName, status, responseBody, isComparison: false);
        throw new InvalidOperationException();
    }

    private async Task<(HttpStatusCode StatusCode, string Body, HttpResponseHeaders Headers)> SendEvaluationRequestAsync(
        AiProvider provider,
        string model,
        string baseUrl,
        string base64,
        string? apiKey,
        CancellationToken ct)
    {
        var endpoint = BuildCompletionEndpoint(provider, baseUrl, model);
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        AttachProviderHeaders(req, provider, apiKey);
        var bodyObj = BuildEvaluationRequestBody(provider, model, base64);
        req.Content = new StringContent(JsonSerializer.Serialize(bodyObj), Encoding.UTF8, "application/json");

        try
        {
            using var response = await _http.SendAsync(req, ct);
            var responseBody = await response.Content.ReadAsStringAsync(ct);
            return (response.StatusCode, responseBody, response.Headers);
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

    internal static void ThrowForHttpError(
        AiProvider provider,
        string resolvedModel,
        string resolvedBaseUrl,
        string contextName,
        HttpStatusCode status,
        string responseBody,
        bool isComparison)
    {
        var code = (int)status;
        var apiMessage = TryExtractErrorMessage(responseBody);
        var prefix = isComparison ? "Variantenvergleich fehlgeschlagen" : $"Einzelbild-Bewertung HTTP {code} für '{contextName}'";
        AppDiagnostics.Error(
            provider.DisplayName(),
            $"{prefix} (HTTP {code}, Modell: {resolvedModel})",
            TruncateForLog(responseBody));

        if (provider == AiProvider.Gemini)
        {
            if (code is 401 or 403 ||
                (code == 400 && responseBody.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase)))
            {
                throw new AiReviewException(
                    "Der Gemini-API-Schlüssel ist ungültig oder hat keine Berechtigung.",
                    alreadyLogged: true);
            }

            if (code == 429 && IsZeroQuotaError(responseBody))
            {
                throw new AiReviewException(
                    $"Das Modell '{resolvedModel}' ist im kostenlosen Gemini Free Tier nicht freigeschaltet (limit: 0). Nutze z. B. gemini-3.5-flash-lite, aktiviere Billing in Google AI Studio oder wechsle auf lokales Ollama / LM Studio / ONNX.",
                    alreadyLogged: true);
            }

            if (code == 429 || responseBody.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase))
            {
                throw new AiReviewException(
                    $"Gemini meldet Kontingent-/Limitfehler (HTTP {code}). Bereits bewertete Bilder sind gespeichert.",
                    alreadyLogged: true);
            }

            if (code == 503)
            {
                throw new AiReviewException(
                    $"Gemini-Modell '{resolvedModel}' ist aktuell stark ausgelastet (HTTP 503). Bereits bewertete Bilder sind gespeichert — starte die Analyse gleich erneut oder wechsle auf ein lokales Modell.",
                    alreadyLogged: true);
            }

            if (code == 404)
            {
                var detail = string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $" ({TruncateForMessage(apiMessage)})";
                throw new AiReviewException(
                    $"Das Gemini-Modell '{resolvedModel}' ist nicht mehr verfügbar (HTTP 404). Bitte wähle in den Einstellungen unter 'Modelle laden' ein aktuelles Modell.{detail}",
                    alreadyLogged: true);
            }
        }
        else if (code == 404)
        {
            throw new AiReviewException(
                $"Das Modell '{resolvedModel}' wurde auf dem {provider.DisplayName()}-Server ({resolvedBaseUrl}) nicht gefunden. Lade es zuerst herunter oder klicke in den Einstellungen auf 'Modelle laden'.",
                alreadyLogged: true);
        }

        var extra = string.IsNullOrWhiteSpace(apiMessage) ? string.Empty : $" ({TruncateForMessage(apiMessage)})";
        throw new AiReviewException(
            $"{provider.DisplayName()} meldet HTTP {code}. Prüfe Modellnamen, Server/Schlüssel und Kontingent.{extra}",
            alreadyLogged: true);
    }

    public async Task<IReadOnlyList<string>> FetchAvailableModelsAsync(
        AiProvider provider,
        string baseUrl,
        string? apiKey,
        CancellationToken ct = default)
    {
        if (provider.RequiresApiKey() && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new AiReviewException($"Hinterlege zuerst deinen {provider.DisplayName()}-API-Schlüssel.");
        }

        var normalizedBase = string.IsNullOrWhiteSpace(baseUrl)
            ? provider.DefaultBaseUrl()
            : baseUrl.Trim().TrimEnd('/');

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        try
        {
            if (provider == AiProvider.Gemini)
            {
                var url = $"{normalizedBase}/v1beta/models?pageSize=200";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                AttachProviderHeaders(req, provider, apiKey);

                using var response = await _http.SendAsync(req, timeoutCts.Token);
                var json = await response.Content.ReadAsStringAsync(timeoutCts.Token);
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    AppDiagnostics.Warning(
                        "Gemini",
                        $"Modellliste konnte nicht abgerufen werden (HTTP {(int)response.StatusCode})",
                        TruncateForLog(json));
                    if ((int)response.StatusCode is 401 or 403 ||
                        json.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new AiReviewException("Der Gemini-API-Schlüssel ist ungültig.", alreadyLogged: true);
                    }
                    throw new AiReviewException("Gemini-Modellliste konnte nicht abgerufen werden.", alreadyLogged: true);
                }

                var models = ExtractGeminiModels(json, provider.StableModels());
                AppDiagnostics.Info("Gemini", $"{models.Count} Gemini-Modelle geladen.");
                return models;
            }

            if (provider == AiProvider.Ollama)
            {
                var tagsModels = await TryFetchOllamaTagsAsync(normalizedBase, apiKey, provider.StableModels(), timeoutCts.Token);
                if (tagsModels is { Count: > 0 })
                {
                    AppDiagnostics.Info("Ollama", $"{tagsModels.Count} Ollama-Modelle geladen.");
                    return tagsModels;
                }
            }

            var v1Url = $"{normalizedBase}/v1/models";
            using var v1Req = new HttpRequestMessage(HttpMethod.Get, v1Url);
            AttachProviderHeaders(v1Req, provider, apiKey);

            using var v1Response = await _http.SendAsync(v1Req, timeoutCts.Token);
            var v1Json = await v1Response.Content.ReadAsStringAsync(timeoutCts.Token);
            if (v1Response.StatusCode != HttpStatusCode.OK)
            {
                AppDiagnostics.Warning(
                    provider.DisplayName(),
                    $"Modellliste konnte nicht abgerufen werden (HTTP {(int)v1Response.StatusCode})",
                    TruncateForLog(v1Json));
                throw new AiReviewException($"{provider.DisplayName()}-Server unter {normalizedBase} lieferte HTTP {(int)v1Response.StatusCode}.", alreadyLogged: true);
            }

            var localModels = ExtractOpenAiModels(v1Json, provider.StableModels());
            AppDiagnostics.Info(provider.DisplayName(), $"{localModels.Count} {provider.DisplayName()}-Modelle geladen.");
            return localModels;
        }
        catch (AiReviewException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var msg = provider.IsLocal()
                ? $"Lokaler {provider.DisplayName()}-Server unter {normalizedBase} nicht erreichbar."
                : "Gemini-Modellliste konnte nicht geprüft werden.";
            AppDiagnostics.Warning(provider.DisplayName(), msg, exception: ex);
            throw new AiReviewException(msg, alreadyLogged: true);
        }
    }

    private async Task<IReadOnlyList<string>?> TryFetchOllamaTagsAsync(
        string normalizedBase,
        string? apiKey,
        IReadOnlyList<string> preferredOrder,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{normalizedBase}/api/tags");
            AttachProviderHeaders(req, AiProvider.Ollama, apiKey);
            using var response = await _http.SendAsync(req, ct);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("models", out var modelsEl) || modelsEl.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var found = new List<string>();
            foreach (var item in modelsEl.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || IsExcludedLocalModel(name))
                {
                    continue;
                }

                found.Add(name.Trim());
            }

            return OrderLocalModels(found, preferredOrder);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public static PhotoVerdict ParseVerdict(string responseJson, AiProvider provider)
    {
        try
        {
            var payloadText = provider == AiProvider.Gemini
                ? ExtractGeminiCandidateText(responseJson)
                : ExtractOpenAiMessageText(responseJson);
            var payloadJson = payloadText is not null ? ExtractJsonObjectSlice(payloadText) : null;
            if (payloadJson is not null)
            {
                var verdict = JsonSerializer.Deserialize<PhotoVerdict>(payloadJson, CaseInsensitiveJson);
                if (verdict is { IsValid: true })
                {
                    return verdict;
                }
            }
        }
        catch (JsonException ex)
        {
            AppDiagnostics.Warning(provider.DisplayName(), "Ungültiges JSON in Einzelbild-Antwort", TruncateForLog(responseJson), ex);
        }

        AppDiagnostics.Warning(provider.DisplayName(), $"{provider.DisplayName()}-Antwort enthielt keine vollständige Bewertung.", TruncateForLog(responseJson));
        throw new AiReviewException($"Die {provider.DisplayName()}-Antwort enthält keine vollständige Bewertung. Du kannst die Analyse fortsetzen.");
    }

    internal static string StripThinkingTags(string raw) =>
        string.IsNullOrEmpty(raw) ? raw : ThinkBlockRegex().Replace(raw, string.Empty).Trim();

    internal static string? ExtractOpenAiMessageText(string responseJson)
    {
        using var doc = JsonDocument.Parse(responseJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("choices", out var choicesEl) ||
            choicesEl.ValueKind != JsonValueKind.Array ||
            choicesEl.GetArrayLength() == 0)
        {
            return null;
        }

        var first = choicesEl[0];
        if (!first.TryGetProperty("message", out var msgEl) ||
            !msgEl.TryGetProperty("content", out var contentEl))
        {
            return null;
        }

        if (contentEl.ValueKind == JsonValueKind.String)
        {
            var text = StripThinkingTags(contentEl.GetString() ?? string.Empty);
            return text.Length > 0 ? text : null;
        }

        if (contentEl.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in contentEl.EnumerateArray())
            {
                if (part.TryGetProperty("type", out var typeEl) &&
                    string.Equals(typeEl.GetString(), "text", StringComparison.OrdinalIgnoreCase) &&
                    part.TryGetProperty("text", out var textEl) &&
                    textEl.GetString() is { Length: > 0 } chunk)
                {
                    if (sb.Length > 0)
                    {
                        sb.AppendLine();
                    }
                    sb.Append(chunk);
                }
            }

            var cleaned = StripThinkingTags(sb.ToString());
            return cleaned.Length > 0 ? cleaned : null;
        }

        return null;
    }

    private static string TruncateForLog(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        const int maxLen = 600;
        return text.Length <= maxLen ? text : string.Concat(text.AsSpan(0, maxLen), " …");
    }

    private static string TruncateForMessage(string text)
    {
        var singleLine = text.Replace("\r", " ").Replace("\n", " ").Trim();
        const int maxLen = 220;
        return singleLine.Length <= maxLen ? singleLine : string.Concat(singleLine.AsSpan(0, maxLen), " …");
    }

    internal static string? TryExtractErrorMessage(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.TryGetProperty("error", out var errorEl))
            {
                if (errorEl.ValueKind == JsonValueKind.Object &&
                    errorEl.TryGetProperty("message", out var msgEl) &&
                    msgEl.ValueKind == JsonValueKind.String)
                {
                    return msgEl.GetString();
                }

                if (errorEl.ValueKind == JsonValueKind.String)
                {
                    return errorEl.GetString();
                }
            }
        }
        catch (JsonException)
        {
            // Non-JSON error bodies are handled via fallback checks.
        }

        return null;
    }

    internal static string? TryExtractGeminiErrorMessage(string responseBody) => TryExtractErrorMessage(responseBody);

    internal static bool IsZeroQuotaError(string responseBody) =>
        !string.IsNullOrWhiteSpace(responseBody) &&
        ZeroQuotaRegex().IsMatch(responseBody);

    internal static TimeSpan? TryParseRetryDelay(string responseBody, HttpResponseHeaders? headers = null)
    {
        if (headers?.RetryAfter is { } retryAfter)
        {
            if (retryAfter.Delta is { } delta && delta > TimeSpan.Zero)
            {
                return delta;
            }

            if (retryAfter.Date is { } date)
            {
                var diff = date - DateTimeOffset.UtcNow;
                if (diff > TimeSpan.Zero)
                {
                    return diff;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(responseBody))
        {
            var match = RetrySecondsRegex().Match(responseBody);
            if (match.Success &&
                double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                seconds > 0)
            {
                return TimeSpan.FromSeconds(seconds);
            }
        }

        return null;
    }

    internal static string? TryResolveFallbackModel(string requestedModel, string responseBody, AiProvider provider)
    {
        if (provider != AiProvider.Gemini)
        {
            return null;
        }

        var searchText = TryExtractErrorMessage(responseBody) ?? responseBody;
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            foreach (Match match in SuggestedModelRegex().Matches(searchText))
            {
                var candidate = match.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(candidate) &&
                    !string.Equals(candidate, requestedModel, StringComparison.OrdinalIgnoreCase) &&
                    !AiProviderMetadata.IsRetiredLegacyModel(candidate))
                {
                    return candidate;
                }
            }
        }

        var defaultModel = provider.DefaultModel();
        return !string.Equals(requestedModel, defaultModel, StringComparison.OrdinalIgnoreCase)
            ? defaultModel
            : null;
    }

    internal static string? ExtractGeminiCandidateText(string responseJson)
    {
        using var doc = JsonDocument.Parse(responseJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("candidates", out var candidatesEl) ||
            candidatesEl.ValueKind != JsonValueKind.Array ||
            candidatesEl.GetArrayLength() == 0)
        {
            return null;
        }

        var firstCandidate = candidatesEl[0];
        if (!firstCandidate.TryGetProperty("content", out var contentEl) ||
            !contentEl.TryGetProperty("parts", out var partsEl) ||
            partsEl.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var sb = new StringBuilder();
        foreach (var part in partsEl.EnumerateArray())
        {
            if (part.TryGetProperty("thought", out var thoughtEl) &&
                thoughtEl.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            if (part.TryGetProperty("text", out var textEl) &&
                textEl.GetString() is { Length: > 0 } text)
            {
                if (sb.Length > 0)
                {
                    sb.AppendLine();
                }
                sb.Append(text);
            }
        }

        return sb.Length > 0 ? sb.ToString() : null;
    }

    internal static string? ExtractJsonObjectSlice(string raw)
    {
        var a = raw.IndexOf('{');
        var b = raw.LastIndexOf('}');
        return a >= 0 && b >= a ? raw[a..(b + 1)] : null;
    }

    internal static string BuildCompletionEndpoint(string baseUrl, string model) =>
        BuildCompletionEndpoint(AiProvider.Gemini, baseUrl, model);

    internal static string BuildCompletionEndpoint(AiProvider provider, string baseUrl, string model)
    {
        var normalized = string.IsNullOrWhiteSpace(baseUrl)
            ? provider.DefaultBaseUrl()
            : baseUrl.Trim().TrimEnd('/');

        if (provider == AiProvider.Gemini)
        {
            var safeModel = Uri.EscapeDataString(string.IsNullOrWhiteSpace(model) ? provider.DefaultModel() : model.Trim());
            return $"{normalized}/v1beta/models/{safeModel}:generateContent";
        }

        return $"{normalized}/v1/chat/completions";
    }

    internal static void AttachProviderHeaders(HttpRequestMessage req, string? apiKey) =>
        AttachProviderHeaders(req, AiProvider.Gemini, apiKey);

    internal static void AttachProviderHeaders(HttpRequestMessage req, AiProvider provider, string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return;
        }

        if (provider == AiProvider.Gemini)
        {
            req.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey.Trim());
        }
        else
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }
    }

    private static object BuildEvaluationRequestBody(AiProvider provider, string model, string base64)
    {
        if (provider == AiProvider.Gemini)
        {
            var schema = new Dictionary<string, object>
            {
                ["type"] = "OBJECT",
                ["properties"] = new Dictionary<string, object>
                {
                    ["composition"] = new Dictionary<string, object> { ["type"] = "INTEGER" },
                    ["light"] = new Dictionary<string, object> { ["type"] = "INTEGER" },
                    ["moment"] = new Dictionary<string, object> { ["type"] = "INTEGER" },
                    ["craft"] = new Dictionary<string, object> { ["type"] = "INTEGER" },
                    ["reason"] = new Dictionary<string, object> { ["type"] = "STRING" }
                },
                ["required"] = new[] { "composition", "light", "moment", "craft", "reason" }
            };

            return new Dictionary<string, object>
            {
                ["systemInstruction"] = new Dictionary<string, object>
                {
                    ["parts"] = new object[]
                    {
                        new Dictionary<string, object> { ["text"] = EditorialRubric }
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
                                ["text"] = "Bewerte dieses Bild."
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
                    ["content"] = EditorialRubric + " Gib ausschließlich ein gültiges JSON-Objekt mit composition, light, moment, craft (je 0-100) und reason (2 deutsche Sätze) aus."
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
                            ["text"] = "Bewerte dieses Bild."
                        }
                    }
                }
            }
        };
    }

    internal static IReadOnlyList<string> ExtractGeminiModels(string json, IReadOnlyList<string> preferredOrder)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in modelsEl.EnumerateArray())
            {
                var rawName = item.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(rawName) ||
                    !rawName.StartsWith("models/gemini-", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var modelId = rawName["models/".Length..];
                if (AiProviderMetadata.IsRetiredLegacyModel(modelId) ||
                    ExcludedModelKeywords.Any(kw => modelId.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (!SupportsGenerateContent(item))
                {
                    continue;
                }

                found.Add(modelId);
            }
        }

        var ordered = new List<string>(found.Count);
        foreach (var preferred in preferredOrder)
        {
            if (found.Remove(preferred))
            {
                ordered.Add(preferred);
            }
        }

        ordered.AddRange(found.OrderByDescending(m => m, StringComparer.OrdinalIgnoreCase));
        return ordered;
    }

    internal static IReadOnlyList<string> ExtractOpenAiModels(string json, IReadOnlyList<string> preferredOrder)
    {
        var found = new List<string>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dataEl.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id) || IsExcludedLocalModel(id))
                {
                    continue;
                }

                found.Add(id.Trim());
            }
        }

        return OrderLocalModels(found, preferredOrder);
    }

    private static bool IsExcludedLocalModel(string modelId) =>
        ExcludedModelKeywords.Any(kw => modelId.Contains(kw, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<string> OrderLocalModels(
        IEnumerable<string> rawModels,
        IReadOnlyList<string> preferredOrder)
    {
        var set = new HashSet<string>(rawModels, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>(set.Count);

        foreach (var preferred in preferredOrder)
        {
            var match = set.FirstOrDefault(m => string.Equals(m, preferred, StringComparison.OrdinalIgnoreCase));
            if (match is not null && set.Remove(match))
            {
                ordered.Add(match);
            }
        }

        ordered.AddRange(set.OrderBy(m => m, StringComparer.OrdinalIgnoreCase));
        return ordered;
    }

    private static bool SupportsGenerateContent(JsonElement modelElement)
    {
        if (!modelElement.TryGetProperty("supportedGenerationMethods", out var methodsEl) ||
            methodsEl.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var method in methodsEl.EnumerateArray())
        {
            if (string.Equals(method.GetString(), "generateContent", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    [GeneratedRegex(@"models/(gemini-[a-zA-Z0-9._-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SuggestedModelRegex();

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"""?limit""?\s*:\s*0(?:\D|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ZeroQuotaRegex();

    [GeneratedRegex(@"retry\s+in\s+(\d+(?:\.\d+)?)s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RetrySecondsRegex();

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
