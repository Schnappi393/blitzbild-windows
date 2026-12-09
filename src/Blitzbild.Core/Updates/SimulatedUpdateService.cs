using System.Globalization;
using System.Security.Cryptography;

namespace Blitzbild.Core.Updates;

public sealed class SimulatedUpdateService : IUpdateService
{
    private static readonly CultureInfo DeCulture = CultureInfo.GetCultureInfo("de-DE");

    public bool IsSimulation => true;

    public Task<UpdateCheckResult> CheckForUpdateAsync(
        SemVer currentVersion,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var nextVersion = new SemVer(currentVersion.Major, currentVersion.Minor + 1, 0);
        const long simulatedSize = 19_293_798; // ~18,4 MB

        var notes = """
            ### Neuheiten in dieser Version
            - Noch schnelleres Durchschalten bei großen RAW- und HEIC-Serien durch optimiertes Preloading
            - Verbesserte Darstellung der Kompositionslinien im High-DPI-Dark-Mode
            - Verfeinerte KI-Prompt-Struktur für den Buch-Variantenvergleich

            ### Fehlerbehebungen
            - Kleinere Stabilitätsverbesserungen beim Export mit langen Dateinamen
            """;

        var release = new UpdateReleaseInfo(
            Version: nextVersion,
            TagName: $"v{nextVersion}",
            Title: $"Blitzbild v{nextVersion} (Simulation)",
            ReleaseNotesMarkdown: notes,
            HtmlUrl: UpdateRepositoryConfig.Default.ReleasesPageUrl,
            PublishedAt: DateTimeOffset.UtcNow,
            Asset: new GitHubReleaseAsset(
                "Blitzbild-win-x64.zip",
                "https://github.com/example/blitzbild-sim/releases/download/v" + nextVersion + "/Blitzbild-win-x64.zip",
                simulatedSize),
            AssetKind: UpdateAssetKind.ZipArchive,
            ChecksumAsset: new GitHubReleaseAsset(
                "Blitzbild-win-x64.zip.sha256",
                "https://github.com/example/blitzbild-sim/releases/download/v" + nextVersion + "/Blitzbild-win-x64.zip.sha256",
                96),
            IsSimulated: true);

        return Task.FromResult(new UpdateCheckResult(
            UpdateCheckStatus.UpdateAvailable,
            currentVersion,
            release,
            $"Simuliertes Update verfügbar: v{nextVersion}"));
    }

    public async Task<UpdateDownloadResult> DownloadUpdateAsync(
        UpdateReleaseInfo release,
        string tempRootDirectory,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tempRootDirectory))
        {
            tempRootDirectory = UpdateInstaller.DefaultTempRoot;
        }

        var stageDir = Path.Combine(tempRootDirectory, $"sim-{release.Version}-{Guid.NewGuid():N}"[..24]);
        Directory.CreateDirectory(stageDir);
        var filePath = Path.Combine(stageDir, release.Asset.Name);

        try
        {
            const int steps = 25;
            var totalBytes = release.Asset.SizeBytes > 0 ? release.Asset.SizeBytes : 19_293_798L;
            var totalMb = totalBytes / (1024.0 * 1024.0);

            for (var i = 1; i <= steps; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(85, cancellationToken);

                var pct = i * 100.0 / steps;
                var received = (long)(totalBytes * (i / (double)steps));
                var receivedMb = received / (1024.0 * 1024.0);
                var label = string.Format(
                    DeCulture,
                    "{0:0} % · {1:0.0} MB / {2:0.0} MB (Simulation)",
                    pct,
                    receivedMb,
                    totalMb);

                progress?.Report(new UpdateDownloadProgress(received, totalBytes, pct, label));
            }

            var demoBytes = "Blitzbild Simulated Update Package\n"u8.ToArray();
            await File.WriteAllBytesAsync(filePath, demoBytes, cancellationToken);
            var sha = Convert.ToHexStringLower(SHA256.HashData(demoBytes));

            return new UpdateDownloadResult(filePath, stageDir, ChecksumVerified: true, VerifiedSha256: sha);
        }
        catch
        {
            try
            {
                if (Directory.Exists(stageDir))
                {
                    Directory.Delete(stageDir, recursive: true);
                }
            }
            catch
            {
                // Best effort cleanup.
            }
            throw;
        }
    }
}
