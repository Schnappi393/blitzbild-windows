using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Blitzbild.Core.Commands;
using Blitzbild.Core.Persistence;
using Blitzbild.Core.Updates;

namespace Blitzbild.Core.Tests;

public sealed class UpdateServiceTests
{
    [Fact]
    public void SemVerParsesAndComparesCorrectly()
    {
        Assert.True(SemVer.TryParse("v1.1.0", out var v110));
        Assert.True(SemVer.TryParse("1.0.0", out var v100));
        Assert.True(SemVer.TryParse("1.1.0-beta.2+build42", out var v110Beta2));
        Assert.True(SemVer.TryParse("1.1.0-beta.10", out var v110Beta10));
        Assert.True(SemVer.TryParse("1.0", out var v10Short));

        Assert.Equal(v100, v10Short);
        Assert.True(v110.CompareTo(v100) > 0);
        Assert.True(v110Beta2.CompareTo(v110) < 0);
        Assert.True(v110Beta10.CompareTo(v110Beta2) > 0);
        Assert.Equal("1.1.0", v110.ToString());
        Assert.False(SemVer.TryParse("invalid", out _));
    }

    [Fact]
    public async Task GitHubServiceReturnsNotConfiguredWhenPlaceholdersUsed()
    {
        var placeholder = new UpdateRepositoryConfig("<DEIN-GITHUB-USER>", "<DEIN-REPO>");
        using var service = new GitHubUpdateService(placeholder);
        var result = await service.CheckForUpdateAsync(new SemVer(1, 0, 0));

        Assert.Equal(UpdateCheckStatus.NotConfigured, result.Status);
        Assert.Null(result.Release);

        Assert.True(UpdateRepositoryConfig.Default.IsConfigured);
        Assert.Equal("Schnappi393", UpdateRepositoryConfig.Default.Owner);
        Assert.Equal("blitzbild-windows", UpdateRepositoryConfig.Default.Repo);
    }

    [Fact]
    public async Task GitHubServiceDetectsUpdateSelectsWindowsZipAndVerifiesSha256()
    {
        var payloadBytes = CreateSampleZipBytes("Blitzbild-win-x64/Blitzbild.exe", "MZ-DEMO"u8.ToArray());
        var expectedSha = Convert.ToHexStringLower(SHA256.HashData(payloadBytes));

        var releaseJson = $$"""
            {
              "tag_name": "v1.2.0",
              "name": "Blitzbild v1.2.0",
              "draft": false,
              "html_url": "https://github.com/acme/blitzbild/releases/tag/v1.2.0",
              "published_at": "2026-12-09T20:00:00Z",
              "body": "### Neuheiten\n- Schnelleres **Preloading**\n- Neuer `Updater` [Doku](https://example.org)",
              "assets": [
                {
                  "name": "Blitzbild-macos-arm64.zip",
                  "browser_download_url": "https://downloads.example/mac.zip",
                  "size": 100
                },
                {
                  "name": "Blitzbild-win-x64.zip",
                  "browser_download_url": "https://downloads.example/Blitzbild-win-x64.zip",
                  "size": {{payloadBytes.Length}}
                },
                {
                  "name": "Blitzbild-Setup-win-x64.exe",
                  "browser_download_url": "https://downloads.example/Blitzbild-Setup-win-x64.exe",
                  "size": 500
                },
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://downloads.example/SHA256SUMS.txt",
                  "size": 128
                }
              ]
            }
            """;

        var sumsText = $"""
            {new string('0', 64)}  win-x64/Blitzbild.exe
            {expectedSha}  Blitzbild-win-x64.zip
            """;

        using var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                return JsonResponse(releaseJson);
            }
            if (url.EndsWith("/Blitzbild-win-x64.zip", StringComparison.Ordinal))
            {
                return BytesResponse(payloadBytes);
            }
            if (url.EndsWith("/SHA256SUMS.txt", StringComparison.Ordinal))
            {
                return TextResponse(sumsText);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        var config = new UpdateRepositoryConfig("acme", "blitzbild");
        using var service = new GitHubUpdateService(config, httpClient);

        var check = await service.CheckForUpdateAsync(new SemVer(1, 0, 0));
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, check.Status);
        Assert.NotNull(check.Release);
        Assert.Equal(new SemVer(1, 2, 0), check.Release!.Version);
        Assert.Equal(UpdateAssetKind.ZipArchive, check.Release.AssetKind);
        Assert.Equal("Blitzbild-win-x64.zip", check.Release.Asset.Name);
        Assert.Equal("SHA256SUMS.txt", check.Release.ChecksumAsset?.Name);

        var tempRoot = Path.Combine(Path.GetTempPath(), "blitzbild-upd-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var download = await service.DownloadUpdateAsync(check.Release, tempRoot);
            Assert.True(download.ChecksumVerified);
            Assert.Equal(expectedSha, download.VerifiedSha256);
            Assert.True(File.Exists(download.FilePath));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task GitHubServiceRejectsChecksumMismatchAndCleansUpTempFile()
    {
        var payloadBytes = "corrupted-payload"u8.ToArray();
        var wrongSha = new string('a', 64);

        using var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith(".exe", StringComparison.Ordinal))
            {
                return BytesResponse(payloadBytes);
            }
            return TextResponse(wrongSha);
        });

        using var httpClient = new HttpClient(handler);
        using var service = new GitHubUpdateService(new UpdateRepositoryConfig("acme", "blitzbild"), httpClient);

        var release = new UpdateReleaseInfo(
            new SemVer(1, 1, 0),
            "v1.1.0",
            "v1.1.0",
            string.Empty,
            "https://github.com/acme/blitzbild/releases/tag/v1.1.0",
            null,
            new GitHubReleaseAsset("Blitzbild.exe", "https://downloads.example/Blitzbild.exe", payloadBytes.Length),
            UpdateAssetKind.StandaloneExe,
            new GitHubReleaseAsset("Blitzbild.exe.sha256", "https://downloads.example/Blitzbild.exe.sha256", 64));

        var tempRoot = Path.Combine(Path.GetTempPath(), "blitzbild-mismatch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadUpdateAsync(release, tempRoot));
            Assert.Empty(Directory.GetDirectories(tempRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, null, UpdateCheckStatus.NoReleaseFound)]
    [InlineData(HttpStatusCode.Forbidden, "0", UpdateCheckStatus.RateLimited)]
    public async Task GitHubServiceMapsErrorStatusesWithoutThrowing(
        HttpStatusCode statusCode,
        string? rateRemaining,
        UpdateCheckStatus expectedStatus)
    {
        using var handler = new StubHttpHandler(_ =>
        {
            var msg = new HttpResponseMessage(statusCode);
            if (rateRemaining is not null)
            {
                msg.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", rateRemaining);
            }
            return msg;
        });

        using var httpClient = new HttpClient(handler);
        using var service = new GitHubUpdateService(new UpdateRepositoryConfig("acme", "blitzbild"), httpClient);

        var result = await service.CheckForUpdateAsync(new SemVer(1, 0, 0));
        Assert.Equal(expectedStatus, result.Status);
    }

    [Fact]
    public async Task GitHubServiceReturnsUpToDateWhenSameOrOlderVersion()
    {
        const string json = """
            {
              "tag_name": "v1.0.0",
              "draft": false,
              "assets": []
            }
            """;
        using var handler = new StubHttpHandler(_ => JsonResponse(json));
        using var httpClient = new HttpClient(handler);
        using var service = new GitHubUpdateService(new UpdateRepositoryConfig("acme", "blitzbild"), httpClient);

        var result = await service.CheckForUpdateAsync(new SemVer(1, 0, 0));
        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
    }

    [Fact]
    public void ReleaseNotesParserFormatsHeadingsBulletsAndInlineMarkdown()
    {
        var blocks = ReleaseNotesParser.Parse("""
            ### Neuheiten
            - Schneller **Kontaktbogen** mit `ONNX`
            Siehe [Hinweise](https://example.org) für Details.
            """);

        Assert.Equal(3, blocks.Count);
        Assert.True(blocks[0].IsHeading);
        Assert.Equal("Neuheiten", blocks[0].Text);
        Assert.True(blocks[1].IsBullet);
        Assert.Equal("Schneller Kontaktbogen mit ONNX", blocks[1].Text);
        Assert.True(blocks[2].IsParagraph);
        Assert.Equal("Siehe Hinweise für Details.", blocks[2].Text);

        var emptyFallback = ReleaseNotesParser.Parse("   ");
        Assert.Single(emptyFallback);
        Assert.True(emptyFallback[0].IsParagraph);
    }

    [Fact]
    public void UpdateInstallerExtractsWrappedZipGuardsZipSlipAndGeneratesScript()
    {
        var root = Path.Combine(Path.GetTempPath(), "blitzbild-installer-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var zipPath = Path.Combine(root, "update.zip");
            File.WriteAllBytes(zipPath, CreateSampleZipBytes("Blitzbild-win-x64/Blitzbild.exe", "MZ-NEW"u8.ToArray()));

            var extractDir = Path.Combine(root, "extracted");
            var payloadDir = UpdateInstaller.ExtractZipSafely(zipPath, extractDir);
            Assert.True(File.Exists(Path.Combine(payloadDir, "Blitzbild.exe")));
            Assert.EndsWith("Blitzbild-win-x64", payloadDir);

            // Verify Zip-Slip detection
            var evilZip = Path.Combine(root, "evil.zip");
            File.WriteAllBytes(evilZip, CreateSampleZipBytes("../outside.txt", "bad"u8.ToArray()));
            Assert.Throws<InvalidOperationException>(() =>
                UpdateInstaller.ExtractZipSafely(evilZip, Path.Combine(root, "evil-out")));

            // Verify self-replace .cmd script content
            var script = UpdateInstaller.GenerateWindowsUpdateScript(
                currentProcessId: 4321,
                appDirectory: @"C:\Tools\Blitzbild",
                executablePath: @"C:\Tools\Blitzbild\Blitzbild.exe",
                assetKind: UpdateAssetKind.ZipArchive,
                payloadPath: payloadDir,
                stageDirectory: Path.Combine(root, "stage"),
                preserveSoftwareRender: true);

            Assert.Contains("set \"PID=4321\"", script);
            Assert.Contains("tasklist /FI \"PID eq %PID%\"", script);
            Assert.Contains("xcopy /E /Y /I /Q", script);
            Assert.Contains("--software-render", script);
            Assert.Contains("rmdir /S /Q \"%STAGE_DIR%\"", script);
            Assert.Contains("del /F /Q \"%~f0\"", script);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SimulatedUpdateServiceReturnsNewerVersionAndSupportsCancel()
    {
        var sim = new SimulatedUpdateService();
        Assert.True(sim.IsSimulation);

        var check = await sim.CheckForUpdateAsync(new SemVer(1, 0, 0));
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, check.Status);
        Assert.NotNull(check.Release);
        Assert.True(check.Release!.IsSimulated);
        Assert.Equal(new SemVer(1, 1, 0), check.Release.Version);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var tempRoot = Path.Combine(Path.GetTempPath(), "blitzbild-sim-cancel-" + Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sim.DownloadUpdateAsync(check.Release, tempRoot, cancellationToken: cts.Token));
    }

    [Fact]
    public void PreferencesRoundTripUpdateFlagsAndCommandCatalogIncludesUpdates()
    {
        var path = Path.Combine(Path.GetTempPath(), "blitzbild-upd-prefs-" + Guid.NewGuid().ToString("N"), "prefs.json");
        try
        {
            var initial = PreferencesStore.Load(path);
            Assert.True(initial.AutoCheckUpdates);
            Assert.Null(initial.SkippedUpdateVersion);

            initial.AutoCheckUpdates = false;
            initial.SkippedUpdateVersion = "1.2.0";
            PreferencesStore.Save(initial, path);

            var reloaded = PreferencesStore.Load(path);
            Assert.False(reloaded.AutoCheckUpdates);
            Assert.Equal("1.2.0", reloaded.SkippedUpdateVersion);
        }
        finally
        {
            var dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }

        var matches = SheetCommandCatalog.Filter("Update", _ => true);
        Assert.Contains(matches, m => m.Command.Id == SheetCommandId.CheckForUpdates);
    }

    private static byte[] CreateSampleZipBytes(string entryPath, byte[] content)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryPath);
            using var entryStream = entry.Open();
            entryStream.Write(content, 0, content.Length);
        }
        return ms.ToArray();
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage TextResponse(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(text, Encoding.UTF8, "text/plain")
    };

    private static HttpResponseMessage BytesResponse(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes)
    };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
