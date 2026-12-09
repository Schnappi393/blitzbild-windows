using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Blitzbild.Core.Diagnostics;

namespace Blitzbild.Core.Updates;

public sealed class GitHubUpdateService : IUpdateService, IDisposable
{
    private static readonly CultureInfo DeCulture = CultureInfo.GetCultureInfo("de-DE");

    private readonly UpdateRepositoryConfig _config;
    private readonly HttpClient _httpClient;
    private readonly bool _disposeClient;
    private bool _disposed;

    public GitHubUpdateService(
        UpdateRepositoryConfig? config = null,
        HttpClient? httpClient = null)
    {
        _config = config ?? UpdateRepositoryConfig.Default;
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _disposeClient = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                UseCookies = false
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = UpdateConfig.DownloadTimeout
            };
            _disposeClient = true;
        }
    }

    public bool IsSimulation => false;

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        SemVer currentVersion,
        CancellationToken cancellationToken = default)
    {
        if (!_config.IsConfigured)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.NotConfigured,
                currentVersion,
                Message: "GitHub-Repository ist noch nicht konfiguriert (UpdateConfig.Owner / Repo anpassen).");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(UpdateConfig.CheckTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _config.LatestReleaseApiUrl);
            ApplyGitHubHeaders(request, currentVersion);

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseContentRead,
                timeoutCts.Token);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                LogSilently("Auf GitHub wurde noch kein veröffentlichtes Release gefunden.", DiagnosticLevel.Info);
                return new UpdateCheckResult(
                    UpdateCheckStatus.NoReleaseFound,
                    currentVersion,
                    Message: "Auf GitHub wurde noch kein veröffentlichtes Release gefunden.");
            }

            if (IsRateLimited(response))
            {
                LogSilently("GitHub API Rate-Limit erreicht.");
                return new UpdateCheckResult(
                    UpdateCheckStatus.RateLimited,
                    currentVersion,
                    Message: "GitHub-API-Limit erreicht. Bitte später erneut versuchen.");
            }

            if (!response.IsSuccessStatusCode)
            {
                var statusMsg = $"GitHub-Abfrage fehlgeschlagen (HTTP {(int)response.StatusCode}).";
                LogSilently(statusMsg);
                return new UpdateCheckResult(
                    UpdateCheckStatus.Error,
                    currentVersion,
                    Message: statusMsg);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token);
            var root = doc.RootElement;

            if (root.TryGetProperty("draft", out var draftProp) &&
                draftProp.ValueKind == JsonValueKind.True)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NoReleaseFound,
                    currentVersion,
                    Message: "Kein veröffentlichtes Release vorhanden.");
            }

            var tagName = GetString(root, "tag_name");
            var name = GetString(root, "name");
            var versionRaw = !string.IsNullOrWhiteSpace(tagName) ? tagName : name;
            if (!SemVer.TryParse(versionRaw, out var releaseVersion))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Error,
                    currentVersion,
                    Message: $"Release-Tag konnte nicht als Version gelesen werden: '{versionRaw}'.");
            }

            if (releaseVersion.CompareTo(currentVersion) <= 0)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.UpToDate,
                    currentVersion,
                    Message: $"Blitzbild ist aktuell (Version {currentVersion}).");
            }

            var assets = ParseAssets(root);
            if (!TrySelectWindowsAsset(assets, out var selectedAsset, out var assetKind))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Error,
                    currentVersion,
                    Message: $"Release v{releaseVersion} enthält kein passendes Windows-x64-Paket.");
            }

            var checksumAsset = SelectChecksumAsset(assets, selectedAsset.Name);
            var body = GetString(root, "body");
            var htmlUrl = GetString(root, "html_url");
            if (string.IsNullOrWhiteSpace(htmlUrl))
            {
                htmlUrl = _config.ReleasesPageUrl;
            }

            DateTimeOffset? publishedAt = null;
            var publishedRaw = GetString(root, "published_at");
            if (!string.IsNullOrWhiteSpace(publishedRaw) &&
                DateTimeOffset.TryParse(publishedRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            {
                publishedAt = dto;
            }

            var title = string.IsNullOrWhiteSpace(name) ? $"Blitzbild v{releaseVersion}" : name;
            var releaseInfo = new UpdateReleaseInfo(
                releaseVersion,
                string.IsNullOrWhiteSpace(tagName) ? $"v{releaseVersion}" : tagName,
                title,
                body,
                htmlUrl,
                publishedAt,
                selectedAsset,
                assetKind,
                checksumAsset,
                IsSimulated: false);

            return new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable,
                currentVersion,
                releaseInfo,
                $"Update verfügbar: Version {releaseVersion}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            LogSilently($"Update-Prüfung Zeitüberschreitung: {ex.Message}", DiagnosticLevel.Warning, ex);
            return new UpdateCheckResult(
                UpdateCheckStatus.Offline,
                currentVersion,
                Message: "Zeitüberschreitung bei der Verbindung zu GitHub.");
        }
        catch (HttpRequestException ex)
        {
            LogSilently($"Update-Prüfung Netzwerkfehler: {ex.Message}", DiagnosticLevel.Warning, ex);
            return new UpdateCheckResult(
                UpdateCheckStatus.Offline,
                currentVersion,
                Message: "Keine Verbindung zu GitHub (offline oder blockiert).");
        }
        catch (Exception ex)
        {
            LogSilently($"Update-Prüfung Fehler: {ex.Message}", DiagnosticLevel.Error, ex);
            return new UpdateCheckResult(
                UpdateCheckStatus.Error,
                currentVersion,
                Message: $"Update-Prüfung fehlgeschlagen: {ex.Message}");
        }
    }

    public async Task<UpdateDownloadResult> DownloadUpdateAsync(
        UpdateReleaseInfo release,
        string tempRootDirectory,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (string.IsNullOrWhiteSpace(tempRootDirectory))
        {
            tempRootDirectory = UpdateInstaller.DefaultTempRoot;
        }

        var folderToken = $"{release.Version}-{Guid.NewGuid():N}";
        var stageDir = Path.Combine(tempRootDirectory, folderToken[..Math.Min(folderToken.Length, 32)]);
        Directory.CreateDirectory(stageDir);

        var safeFileName = Path.GetFileName(release.Asset.Name);
        if (string.IsNullOrWhiteSpace(safeFileName))
        {
            safeFileName = release.AssetKind == UpdateAssetKind.ZipArchive ? "Blitzbild-win-x64.zip" : "Blitzbild.exe";
        }

        var targetPath = Path.Combine(stageDir, safeFileName);
        var currentVersion = AppVersionProvider.GetCurrentVersion();

        try
        {
            AppDiagnostics.Info("Updater", $"Lade Update-Asset '{release.Asset.Name}' für v{release.Version} …");
            using var request = new HttpRequestMessage(HttpMethod.Get, release.Asset.DownloadUrl);
            ApplyDownloadHeaders(request, currentVersion);

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength
                ?? (release.Asset.SizeBytes > 0 ? release.Asset.SizeBytes : null);

            await using var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using (var localStream = new FileStream(
                targetPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 65536,
                useAsync: true))
            {
                var buffer = new byte[65536];
                long received = 0;
                var lastReportTick = Environment.TickCount64 - 200;

                while (true)
                {
                    var read = await remoteStream.ReadAsync(buffer, cancellationToken);
                    if (read <= 0)
                    {
                        break;
                    }

                    await localStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    received += read;

                    var now = Environment.TickCount64;
                    if (now - lastReportTick >= 80 || (totalBytes.HasValue && received >= totalBytes.Value))
                    {
                        lastReportTick = now;
                        progress?.Report(FormatProgress(received, totalBytes));
                    }
                }

                await localStream.FlushAsync(cancellationToken);
                progress?.Report(FormatProgress(received, totalBytes ?? received));
            }

            if (release.ChecksumAsset is not { } checksumAsset)
            {
                return new UpdateDownloadResult(targetPath, stageDir, ChecksumVerified: false, VerifiedSha256: null);
            }

            progress?.Report(new UpdateDownloadProgress(
                totalBytes ?? release.Asset.SizeBytes,
                totalBytes ?? release.Asset.SizeBytes,
                100.0,
                "Prüfe SHA-256-Prüfsumme …"));

            var checksumContent = await FetchTextAsync(checksumAsset.DownloadUrl, currentVersion, cancellationToken);
            if (!ChecksumVerifier.TryExtractExpectedSha256(checksumContent, release.Asset.Name, out var expectedSha))
            {
                throw new InvalidOperationException(
                    $"Prüfsummen-Datei '{checksumAsset.Name}' enthält keinen gültigen SHA-256-Wert für '{release.Asset.Name}'.");
            }

            var actualSha = await ChecksumVerifier.ComputeFileSha256Async(targetPath, cancellationToken);
            if (!string.Equals(expectedSha, actualSha, StringComparison.OrdinalIgnoreCase))
            {
                var shaMsg = $"SHA-256-Prüfsumme stimmt nicht überein (erwartet {expectedSha[..12]}…, erhalten {actualSha[..12]}…).";
                LogSilently(shaMsg, DiagnosticLevel.Error);
                throw new InvalidOperationException(shaMsg);
            }

            AppDiagnostics.Info("Updater", $"Update-Download v{release.Version} abgeschlossen und SHA-256 verifiziert.");
            return new UpdateDownloadResult(targetPath, stageDir, ChecksumVerified: true, VerifiedSha256: actualSha);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSilently($"Update-Download fehlgeschlagen: {ex.Message}", DiagnosticLevel.Error, ex);
            TryDeleteDirectory(stageDir);
            throw;
        }
        catch
        {
            TryDeleteDirectory(stageDir);
            throw;
        }
    }

    public static bool TrySelectWindowsAsset(
        IReadOnlyList<GitHubReleaseAsset> assets,
        out GitHubReleaseAsset selectedAsset,
        out UpdateAssetKind kind)
    {
        selectedAsset = default!;
        kind = UpdateAssetKind.ZipArchive;

        if (assets.Count == 0)
        {
            return false;
        }

        // 1. Exact portable ZIP match, then Windows x64 ZIP candidates.
        var zipExact = assets.FirstOrDefault(a =>
            string.Equals(a.Name, "Blitzbild-win-x64.zip", StringComparison.OrdinalIgnoreCase));
        if (zipExact is not null)
        {
            selectedAsset = zipExact;
            kind = UpdateAssetKind.ZipArchive;
            return true;
        }

        var zipCandidate = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
            !IsForeignPlatformAsset(a.Name) &&
            (a.Name.Contains("win-x64", StringComparison.OrdinalIgnoreCase) ||
             a.Name.Contains("win64", StringComparison.OrdinalIgnoreCase) ||
             a.Name.Contains("windows", StringComparison.OrdinalIgnoreCase) ||
             a.Name.Contains("blitzbild", StringComparison.OrdinalIgnoreCase)));
        if (zipCandidate is not null)
        {
            selectedAsset = zipCandidate;
            kind = UpdateAssetKind.ZipArchive;
            return true;
        }

        // 2. Standalone Blitzbild.exe (or non-setup Blitzbild*.exe).
        var exeExact = assets.FirstOrDefault(a =>
            string.Equals(a.Name, "Blitzbild.exe", StringComparison.OrdinalIgnoreCase));
        if (exeExact is not null)
        {
            selectedAsset = exeExact;
            kind = UpdateAssetKind.StandaloneExe;
            return true;
        }

        var exeCandidate = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            a.Name.Contains("blitzbild", StringComparison.OrdinalIgnoreCase) &&
            !IsInstallerName(a.Name) &&
            !IsForeignPlatformAsset(a.Name));
        if (exeCandidate is not null)
        {
            selectedAsset = exeCandidate;
            kind = UpdateAssetKind.StandaloneExe;
            return true;
        }

        // 3. Setup/Installer .exe fallback.
        var setupExact = assets.FirstOrDefault(a =>
            string.Equals(a.Name, "Blitzbild-Setup-win-x64.exe", StringComparison.OrdinalIgnoreCase));
        if (setupExact is not null)
        {
            selectedAsset = setupExact;
            kind = UpdateAssetKind.InstallerExe;
            return true;
        }

        var setupCandidate = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            IsInstallerName(a.Name) &&
            !IsForeignPlatformAsset(a.Name));
        if (setupCandidate is not null)
        {
            selectedAsset = setupCandidate;
            kind = UpdateAssetKind.InstallerExe;
            return true;
        }

        return false;
    }

    public static GitHubReleaseAsset? SelectChecksumAsset(
        IReadOnlyList<GitHubReleaseAsset> assets,
        string targetAssetName)
    {
        var exactSha = assets.FirstOrDefault(a =>
            string.Equals(a.Name, targetAssetName + ".sha256", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.Name, targetAssetName + ".sha256.txt", StringComparison.OrdinalIgnoreCase));
        if (exactSha is not null)
        {
            return exactSha;
        }

        var anySha = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase));
        if (anySha is not null)
        {
            return anySha;
        }

        return assets.FirstOrDefault(a =>
            string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.Name, "SHA256SUMS", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<string> FetchTextAsync(
        string url,
        SemVer currentVersion,
        CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyDownloadHeaders(req, currentVersion);
        using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancellationToken);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(cancellationToken);
    }

    private static IReadOnlyList<GitHubReleaseAsset> ParseAssets(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<GitHubReleaseAsset>();
        foreach (var item in assetsProp.EnumerateArray())
        {
            var name = GetString(item, "name");
            var url = GetString(item, "browser_download_url");
            var size = item.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var s) ? s : 0L;

            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(url))
            {
                list.Add(new GitHubReleaseAsset(name, url, size));
            }
        }
        return list;
    }

    private static bool IsForeignPlatformAsset(string name) =>
        name.Contains("macos", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("darwin", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("osx", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("linux", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("arm64", StringComparison.OrdinalIgnoreCase);

    private static bool IsInstallerName(string name) =>
        name.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("installer", StringComparison.OrdinalIgnoreCase);

    private static bool IsRateLimited(HttpResponseMessage response)
    {
        if ((int)response.StatusCode == 429)
        {
            return true;
        }

        if (response.StatusCode == HttpStatusCode.Forbidden &&
            response.Headers.TryGetValues("X-RateLimit-Remaining", out var values))
        {
            return values.Any(v => string.Equals(v.Trim(), "0", StringComparison.Ordinal));
        }

        return false;
    }

    private static void ApplyGitHubHeaders(HttpRequestMessage request, SemVer currentVersion)
    {
        request.Headers.UserAgent.ParseAdd($"{UpdateConfig.UserAgentProduct}/{currentVersion}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
    }

    private static void ApplyDownloadHeaders(HttpRequestMessage request, SemVer currentVersion)
    {
        request.Headers.UserAgent.ParseAdd($"{UpdateConfig.UserAgentProduct}/{currentVersion}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
    }

    private static string GetString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString() ?? string.Empty;
        }
        return string.Empty;
    }

    private static UpdateDownloadProgress FormatProgress(long received, long? total)
    {
        var receivedMb = received / (1024.0 * 1024.0);
        if (total is > 0)
        {
            var totalMb = total.Value / (1024.0 * 1024.0);
            var pct = Math.Clamp(received * 100.0 / total.Value, 0.0, 100.0);
            var label = string.Format(
                DeCulture,
                "{0:0} % · {1:0.0} MB / {2:0.0} MB",
                pct,
                receivedMb,
                totalMb);
            return new UpdateDownloadProgress(received, total, pct, label);
        }

        var openLabel = string.Format(DeCulture, "{0:0.0} MB geladen …", receivedMb);
        return new UpdateDownloadProgress(received, null, 0.0, openLabel);
    }

    private static void LogSilently(string message, DiagnosticLevel level = DiagnosticLevel.Warning, Exception? exception = null)
    {
        AppDiagnostics.Log(level, "Updater", message, exception: exception);
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Blitzbild");
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "update.log");

            if (File.Exists(logPath) && new FileInfo(logPath).Length > 64 * 1024)
            {
                File.WriteAllText(logPath, string.Empty);
            }

            File.AppendAllText(logPath, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Never surface logging errors during update checks.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_disposeClient)
        {
            _httpClient.Dispose();
        }
    }
}
