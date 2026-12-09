using Blitzbild.Core.Commands;
using Blitzbild.Core.Diagnostics;

namespace Blitzbild.Core.Tests;

public sealed class DiagnosticsTests
{
    [Fact]
    public void RingBufferAndCountsTrackEntriesAndEvents()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"blitzbild-diag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var logPath = Path.Combine(tempDir, "blitzbild.log");
            var store = new DiagnosticLogStore(logPath, maxEntries: 3);

            DiagnosticEntry? lastAdded = null;
            var clearedCount = 0;
            store.EntryAdded += e => lastAdded = e;
            store.Cleared += () => clearedCount++;

            store.Log(DiagnosticLevel.Info, "App", "Start");
            store.Log(DiagnosticLevel.Warning, "Updater", "Warnung 1");
            store.Log(DiagnosticLevel.Error, "Gemini", "Fehler 1");
            store.Log(DiagnosticLevel.Error, "Gemini", "Fehler 2");

            var snapshot = store.GetSnapshot();
            Assert.Equal(3, snapshot.Count);
            Assert.Equal("Warnung 1", snapshot[0].Message);
            Assert.Equal("Fehler 2", lastAdded?.Message);
            Assert.Equal(2, store.ErrorCount);
            Assert.Equal(1, store.WarningCount);
            Assert.True(File.Exists(logPath));

            store.Clear();
            Assert.Empty(store.GetSnapshot());
            Assert.Equal(0, store.ErrorCount);
            Assert.Equal(0, store.WarningCount);
            Assert.Equal(1, clearedCount);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RedactsApiKeysAndSecretsBeforeStorageAndReport()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"blitzbild-diag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var logPath = Path.Combine(tempDir, "blitzbild.log");
            var store = new DiagnosticLogStore(logPath);

            var secretKey = "AIzaSyD1234567890abcdefghijkLMNOPQRSTU";
            var entry = store.Log(
                DiagnosticLevel.Error,
                "Gemini",
                $"Anfrage mit {secretKey} fehlgeschlagen",
                details: $"x-goog-api-key: {secretKey}\nhttps://example.test/v1?key={secretKey}");

            Assert.DoesNotContain(secretKey, entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(secretKey, entry.Details ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("[REDACTED_API_KEY]", entry.Message, StringComparison.Ordinal);

            var diskText = File.ReadAllText(logPath);
            Assert.DoesNotContain(secretKey, diskText, StringComparison.Ordinal);

            var snapshot = DiagnosticSystemSnapshot.CreateEnvironmentFallback("1.3.0", softwareRender: true, logPath);
            var report = store.FormatReport(snapshot);
            Assert.Contains("Blitzbild Diagnose-Bericht", report, StringComparison.Ordinal);
            Assert.Contains("1.3.0", report, StringComparison.Ordinal);
            Assert.DoesNotContain(secretKey, report, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RotatesLogFileWhenSizeThresholdIsExceeded()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"blitzbild-diag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var logPath = Path.Combine(tempDir, "blitzbild.log");
            var store = new DiagnosticLogStore(logPath, maxEntries: 100, maxFileBytes: 1024);

            var filler = new string('x', 300);
            for (var i = 0; i < 8; i++)
            {
                store.Log(DiagnosticLevel.Info, "Rotation", $"Eintrag {i}", filler);
            }

            Assert.True(File.Exists(logPath));
            Assert.True(File.Exists($"{logPath}.1"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CommandCatalogIncludesOpenDiagnosticsShortcut()
    {
        var results = SheetCommandCatalog.Filter("Diagnose", _ => true);
        var diagMatch = Assert.Single(results, m => m.Command.Id == SheetCommandId.OpenDiagnostics);
        Assert.True(diagMatch.IsEnabled);
        Assert.Equal("Strg+Shift+D", diagMatch.Command.KeyDisplay);
    }
}
