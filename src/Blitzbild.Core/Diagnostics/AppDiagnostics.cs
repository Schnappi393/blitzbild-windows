using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Blitzbild.Core.Diagnostics;

public enum DiagnosticLevel
{
    Info,
    Warning,
    Error
}

public sealed record DiagnosticEntry(
    long Id,
    DateTimeOffset Timestamp,
    DiagnosticLevel Level,
    string Category,
    string Message,
    string? Details = null)
{
    public string TimestampText => Timestamp.LocalDateTime.ToString("HH:mm:ss.fff");

    public string LevelLabel => Level switch
    {
        DiagnosticLevel.Error => "FEHLER",
        DiagnosticLevel.Warning => "WARNUNG",
        _ => "INFO"
    };

    public bool IsInfo => Level == DiagnosticLevel.Info;
    public bool IsWarning => Level == DiagnosticLevel.Warning;
    public bool IsError => Level == DiagnosticLevel.Error;
    public bool HasDetails => !string.IsNullOrWhiteSpace(Details);
}

public sealed record DiagnosticSystemSnapshot(
    string AppVersion,
    string OsDescription,
    string RuntimeVersion,
    string ProcessArchitecture,
    bool SoftwareRender,
    int OpenTabsCount,
    string? ActiveFolder,
    int LoadedPhotoCount,
    string? AiModel,
    bool HasGeminiApiKey,
    string LogFilePath)
{
    public static DiagnosticSystemSnapshot CreateEnvironmentFallback(string appVersion, bool softwareRender, string logFilePath) =>
        new(
            AppVersion: appVersion,
            OsDescription: RuntimeInformation.OSDescription,
            RuntimeVersion: RuntimeInformation.FrameworkDescription,
            ProcessArchitecture: RuntimeInformation.ProcessArchitecture.ToString(),
            SoftwareRender: softwareRender,
            OpenTabsCount: 0,
            ActiveFolder: null,
            LoadedPhotoCount: 0,
            AiModel: null,
            HasGeminiApiKey: false,
            LogFilePath: logFilePath);
}

public sealed partial class DiagnosticLogStore
{
    public const int DefaultMaxEntries = 1000;
    public const long DefaultMaxFileBytes = 512 * 1024;

    private readonly object _gate = new();
    private readonly List<DiagnosticEntry> _entries = [];
    private readonly int _maxEntries;
    private readonly long _maxFileBytes;
    private long _nextId;

    public DiagnosticLogStore(
        string? logFilePath = null,
        int maxEntries = DefaultMaxEntries,
        long maxFileBytes = DefaultMaxFileBytes)
    {
        LogFilePath = string.IsNullOrWhiteSpace(logFilePath)
            ? GetDefaultLogFilePath()
            : logFilePath;
        _maxEntries = Math.Max(1, maxEntries);
        _maxFileBytes = Math.Max(1024, maxFileBytes);
    }

    public string LogFilePath { get; }

    public string LogDirectory => Path.GetDirectoryName(LogFilePath) ?? AppContext.BaseDirectory;

    public event Action<DiagnosticEntry>? EntryAdded;
    public event Action? Cleared;

    public int TotalCount
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public int ErrorCount
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count(e => e.Level == DiagnosticLevel.Error);
            }
        }
    }

    public int WarningCount
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count(e => e.Level == DiagnosticLevel.Warning);
            }
        }
    }

    public DiagnosticEntry Log(
        DiagnosticLevel level,
        string category,
        string message,
        string? details = null,
        Exception? exception = null)
    {
        var safeCategory = string.IsNullOrWhiteSpace(category) ? "Allgemein" : category.Trim();
        var safeMessage = RedactSecrets(string.IsNullOrWhiteSpace(message) ? "(keine Meldung)" : message.Trim());

        var combinedDetails = CombineDetails(details, exception);
        var safeDetails = string.IsNullOrWhiteSpace(combinedDetails) ? null : RedactSecrets(combinedDetails);

        DiagnosticEntry entry;
        lock (_gate)
        {
            entry = new DiagnosticEntry(
                Id: ++_nextId,
                Timestamp: DateTimeOffset.UtcNow,
                Level: level,
                Category: safeCategory,
                Message: safeMessage,
                Details: safeDetails);

            _entries.Add(entry);
            while (_entries.Count > _maxEntries)
            {
                _entries.RemoveAt(0);
            }

            WriteEntryToFileLocked(entry);
        }

        EntryAdded?.Invoke(entry);
        return entry;
    }

    public IReadOnlyList<DiagnosticEntry> GetSnapshot()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            try
            {
                if (File.Exists(LogFilePath))
                {
                    File.WriteAllText(LogFilePath, string.Empty, Encoding.UTF8);
                }
            }
            catch
            {
                // Logging cleanup must never crash the application.
            }
        }

        Cleared?.Invoke();
    }

    public string FormatReport(DiagnosticSystemSnapshot? system = null)
    {
        DiagnosticEntry[] snapshot;
        int errors;
        int warnings;
        lock (_gate)
        {
            snapshot = _entries.ToArray();
            errors = _entries.Count(e => e.Level == DiagnosticLevel.Error);
            warnings = _entries.Count(e => e.Level == DiagnosticLevel.Warning);
        }

        var sb = new StringBuilder();
        sb.AppendLine("=== Blitzbild Diagnose-Bericht ===");
        sb.AppendLine($"Erstellt: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");

        if (system is not null)
        {
            sb.AppendLine($"App-Version: {system.AppVersion}");
            sb.AppendLine($"Betriebssystem: {system.OsDescription}");
            sb.AppendLine($".NET Runtime: {system.RuntimeVersion} ({system.ProcessArchitecture})");
            sb.AppendLine($"Software-Rendering: {(system.SoftwareRender ? "Aktiv" : "Aus")}");
            sb.AppendLine($"Geöffnete Ordner-Tabs: {system.OpenTabsCount}");
            sb.AppendLine($"Aktiver Ordner: {(string.IsNullOrWhiteSpace(system.ActiveFolder) ? "-" : system.ActiveFolder)}");
            sb.AppendLine($"Geladene Fotos im Tab: {system.LoadedPhotoCount}");
            sb.AppendLine($"Gemini-Modell: {(string.IsNullOrWhiteSpace(system.AiModel) ? "-" : system.AiModel)}");
            sb.AppendLine($"Gemini-API-Key konfiguriert: {(system.HasGeminiApiKey ? "Ja" : "Nein")}");
            sb.AppendLine($"Log-Datei: {system.LogFilePath}");
        }
        else
        {
            sb.AppendLine($"Betriebssystem: {RuntimeInformation.OSDescription}");
            sb.AppendLine($".NET Runtime: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");
            sb.AppendLine($"Log-Datei: {LogFilePath}");
        }

        sb.AppendLine($"Einträge gesamt: {snapshot.Length} (Fehler: {errors}, Warnungen: {warnings})");
        sb.AppendLine();
        sb.AppendLine("--- Ereignisprotokoll ---");

        if (snapshot.Length == 0)
        {
            sb.AppendLine("(Keine Diagnose-Einträge vorhanden)");
        }
        else
        {
            foreach (var entry in snapshot)
            {
                sb.AppendLine($"[{entry.Timestamp.LocalDateTime:yyyy-MM-dd HH:mm:ss.fff}] [{entry.LevelLabel}] [{entry.Category}] {entry.Message}");
                if (!string.IsNullOrWhiteSpace(entry.Details))
                {
                    foreach (var line in entry.Details.Replace("\r\n", "\n").Split('\n'))
                    {
                        sb.AppendLine($"    {line}");
                    }
                }
            }
        }

        return RedactSecrets(sb.ToString());
    }

    public static string RedactSecrets(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        var redacted = GoogleApiKeyRegex().Replace(input, "[REDACTED_API_KEY]");
        redacted = HeaderApiKeyRegex().Replace(redacted, "$1[REDACTED]");
        redacted = QueryApiKeyRegex().Replace(redacted, "$1[REDACTED]");
        redacted = BearerTokenRegex().Replace(redacted, "$1[REDACTED]");
        return redacted;
    }

    private static string GetDefaultLogFilePath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = Path.GetTempPath();
        }

        return Path.Combine(baseDir, "Blitzbild", "blitzbild.log");
    }

    private static string? CombineDetails(string? details, Exception? exception)
    {
        var hasDetails = !string.IsNullOrWhiteSpace(details);
        if (!hasDetails && exception is null)
        {
            return null;
        }

        if (hasDetails && exception is null)
        {
            return details!.Trim();
        }

        if (!hasDetails && exception is not null)
        {
            return exception.ToString();
        }

        return $"{details!.Trim()}\n{exception}";
    }

    private void WriteEntryToFileLocked(DiagnosticEntry entry)
    {
        try
        {
            var dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (File.Exists(LogFilePath))
            {
                var info = new FileInfo(LogFilePath);
                if (info.Length >= _maxFileBytes)
                {
                    var rotatedPath = $"{LogFilePath}.1";
                    File.Move(LogFilePath, rotatedPath, overwrite: true);
                }
            }

            var sb = new StringBuilder();
            sb.Append('[')
              .Append(entry.Timestamp.ToString("O"))
              .Append("] [")
              .Append(entry.LevelLabel)
              .Append("] [")
              .Append(entry.Category)
              .Append("] ")
              .AppendLine(entry.Message);

            if (!string.IsNullOrWhiteSpace(entry.Details))
            {
                foreach (var line in entry.Details.Replace("\r\n", "\n").Split('\n'))
                {
                    sb.Append("    ").AppendLine(line);
                }
            }

            File.AppendAllText(LogFilePath, sb.ToString(), Encoding.UTF8);
        }
        catch
        {
            // Never let file I/O break runtime diagnostics or caller flow.
        }
    }

    [GeneratedRegex(@"AIza[0-9A-Za-z_\-]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"(x-goog-api-key\s*[:=]\s*)([^\s,;'\""\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderApiKeyRegex();

    [GeneratedRegex(@"([?&]key=)([^&\s'""]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QueryApiKeyRegex();

    [GeneratedRegex(@"(Bearer\s+)([A-Za-z0-9\-._~+/]+=*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();
}

public static class AppDiagnostics
{
    public static DiagnosticLogStore Default { get; } = new();

    public static DiagnosticEntry Log(
        DiagnosticLevel level,
        string category,
        string message,
        string? details = null,
        Exception? exception = null) =>
        Default.Log(level, category, message, details, exception);

    public static DiagnosticEntry Info(string category, string message, string? details = null) =>
        Default.Log(DiagnosticLevel.Info, category, message, details);

    public static DiagnosticEntry Warning(
        string category,
        string message,
        string? details = null,
        Exception? exception = null) =>
        Default.Log(DiagnosticLevel.Warning, category, message, details, exception);

    public static DiagnosticEntry Error(
        string category,
        string message,
        string? details = null,
        Exception? exception = null) =>
        Default.Log(DiagnosticLevel.Error, category, message, details, exception);

    public static IReadOnlyList<DiagnosticEntry> GetSnapshot() => Default.GetSnapshot();

    public static void Clear() => Default.Clear();
}
