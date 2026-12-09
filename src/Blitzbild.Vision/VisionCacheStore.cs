using System.Text.Json;
using Blitzbild.Core.Persistence;

namespace Blitzbild.Vision;

public static class VisionCacheStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    public static string DefaultCacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Blitzbild",
        "Cache",
        "Vision");

    public static string GetCachePath(string folderPath, string? cacheBaseDir = null) =>
        Path.Combine(cacheBaseDir ?? DefaultCacheDirectory, $"{FolderStateStore.ComputeFolderHash(folderPath)}-vision3.json");

    public static Dictionary<string, VisionCacheEntry> Load(string folderPath, string? cacheBaseDir = null)
    {
        var path = GetCachePath(folderPath, cacheBaseDir);
        try
        {
            if (!File.Exists(path))
            {
                return new Dictionary<string, VisionCacheEntry>(StringComparer.OrdinalIgnoreCase);
            }

            var json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, VisionCacheEntry>>(json, JsonOptions);
            return parsed is null
                ? new Dictionary<string, VisionCacheEntry>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, VisionCacheEntry>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, VisionCacheEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static void Save(
        string folderPath,
        IReadOnlyDictionary<string, VisionCacheEntry> entries,
        string? cacheBaseDir = null)
    {
        var path = GetCachePath(folderPath, cacheBaseDir);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var json = JsonSerializer.Serialize(entries, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}
