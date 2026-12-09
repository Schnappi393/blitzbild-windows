using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Blitzbild.Core.Updates;

public static partial class ChecksumVerifier
{
    [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial Regex Hex64Regex();

    public static bool TryExtractExpectedSha256(
        string? checksumFileContent,
        string targetAssetName,
        out string sha256Hex)
    {
        sha256Hex = string.Empty;
        if (string.IsNullOrWhiteSpace(checksumFileContent) || string.IsNullOrWhiteSpace(targetAssetName))
        {
            return false;
        }

        var lines = checksumFileContent.Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (lines.Length == 1)
        {
            var singleToken = lines[0].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (singleToken.Length == 1 && Hex64Regex().IsMatch(singleToken[0]))
            {
                sha256Hex = singleToken[0].ToLowerInvariant();
                return true;
            }
        }

        var targetFileName = Path.GetFileName(targetAssetName.Trim());
        foreach (var line in lines)
        {
            var parts = line.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || !Hex64Regex().IsMatch(parts[0]))
            {
                continue;
            }

            var entryName = parts[1].Trim().TrimStart('*');
            var entryFileName = Path.GetFileName(entryName.Replace('\\', '/'));
            if (string.Equals(entryName, targetAssetName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entryFileName, targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                sha256Hex = parts[0].ToLowerInvariant();
                return true;
            }
        }

        return false;
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash);
    }
}
