using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blitzbild.Core.Files;

namespace Blitzbild.Ai;

public static class ReviewCacheStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    public static string DefaultCacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Blitzbild",
        "Cache",
        "Reviews");

    public static string ComputeSignature(PhotoItem photo, AiProvider provider, string model)
    {
        var unixSeconds = new DateTimeOffset(DateTime.SpecifyKind(photo.LastWriteTimeUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        var source = $"{provider.DisplayName()}|{model}-editorial2|{photo.FullPath}|{unixSeconds}|{photo.FileSize}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(source));
        return Convert.ToHexStringLower(hash);
    }

    public static string GetCacheFilePath(
        PhotoItem photo,
        AiProvider provider,
        string model,
        string? cacheDir = null)
    {
        var dir = cacheDir ?? DefaultCacheDirectory;
        return Path.Combine(dir, $"{ComputeSignature(photo, provider, model)}.json");
    }

    public static PhotoVerdict? TryLoad(
        PhotoItem photo,
        AiProvider provider,
        string model,
        string? cacheDir = null)
    {
        var path = GetCacheFilePath(photo, provider, model, cacheDir);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var json = File.ReadAllText(path);
            var verdict = JsonSerializer.Deserialize<PhotoVerdict>(json, JsonOptions);
            return verdict is { IsValid: true } ? verdict : null;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(
        PhotoItem photo,
        AiProvider provider,
        string model,
        PhotoVerdict verdict,
        string? cacheDir = null)
    {
        var path = GetCacheFilePath(photo, provider, model, cacheDir);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var json = JsonSerializer.Serialize(verdict, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}
