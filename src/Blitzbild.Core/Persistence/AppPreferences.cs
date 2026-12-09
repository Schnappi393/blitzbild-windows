using System.Text.Json;

namespace Blitzbild.Core.Persistence;

public enum AppThemeMode
{
    Dark,
    Light,
    System
}

public sealed class AppPreferences
{
    public const double MinTileWidth = 100.0;
    public const double MaxTileWidth = 380.0;
    public const double DefaultTileWidth = 205.0;

    public string? LastImageFolder { get; set; }
    public List<string> OpenFolders { get; set; } = [];
    public bool IsSidebarOpen { get; set; } = true;
    public double TileWidth { get; set; } = DefaultTileWidth;
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.Dark;
    public bool UseDynamicWindowsColors { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public string? SkippedUpdateVersion { get; set; }

    public void Clamp()
    {
        if (double.IsNaN(TileWidth) || double.IsInfinity(TileWidth))
        {
            TileWidth = DefaultTileWidth;
        }
        else
        {
            TileWidth = Math.Clamp(TileWidth, MinTileWidth, MaxTileWidth);
        }

        if (!Enum.IsDefined(ThemeMode))
        {
            ThemeMode = AppThemeMode.Dark;
        }

        OpenFolders = NormalizeFolderList(OpenFolders);
    }

    public static string NormalizeFolderPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        var trimmed = rawPath.Trim();
        var root = Path.GetPathRoot(trimmed);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(
                trimmed.TrimEnd('/', '\\'),
                root.TrimEnd('/', '\\'),
                StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        return trimmed.TrimEnd('/', '\\');
    }

    private static List<string> NormalizeFolderList(IEnumerable<string>? paths)
    {
        var list = new List<string>();
        if (paths is null)
        {
            return list;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in paths)
        {
            var normalized = NormalizeFolderPath(raw);
            if (!string.IsNullOrEmpty(normalized) && seen.Add(normalized))
            {
                list.Add(normalized);
            }
        }
        return list;
    }
}

public static class PreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Blitzbild",
        "preferences.json");

    public static AppPreferences Load(string? filePath = null)
    {
        var path = filePath ?? DefaultFilePath;
        try
        {
            if (!File.Exists(path))
            {
                return new AppPreferences();
            }

            var json = File.ReadAllText(path);
            var prefs = JsonSerializer.Deserialize<AppPreferences>(json, JsonOptions) ?? new AppPreferences();
            prefs.Clamp();
            return prefs;
        }
        catch
        {
            return new AppPreferences();
        }
    }

    public static void Save(AppPreferences preferences, string? filePath = null)
    {
        preferences.Clamp();
        var path = filePath ?? DefaultFilePath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var json = JsonSerializer.Serialize(preferences, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}
