using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Blitzbild.Ai;

public sealed class DpapiSecretStore : ISecretStore
{
    private const string DpapiPrefix = "DPAPI1:";
    private const string LocalPrefix = "LOCAL1:";
    private static readonly byte[] Entropy = "Blitzbild.Secrets.v1"u8.ToArray();
    private static readonly byte[] LocalSalt = "Blitzbild.LocalAes.v1"u8.ToArray();

    private readonly string _storagePath;
    private readonly object _gate = new();

    public DpapiSecretStore(string? storagePath = null)
    {
        _storagePath = storagePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Blitzbild",
            "secrets.dat");
    }

    public string? ReadKey(AiProvider provider)
    {
        lock (_gate)
        {
            var map = ReadAllInternal();
            return map.TryGetValue(provider.DisplayName(), out var value) && !string.IsNullOrEmpty(value)
                ? value
                : null;
        }
    }

    public void WriteKey(AiProvider provider, string apiKey)
    {
        var trimmed = apiKey.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            DeleteKey(provider);
            return;
        }

        lock (_gate)
        {
            var map = ReadAllInternal();
            map[provider.DisplayName()] = trimmed;
            WriteAllInternal(map);
        }
    }

    public void DeleteKey(AiProvider provider)
    {
        lock (_gate)
        {
            var map = ReadAllInternal();
            if (map.Remove(provider.DisplayName()))
            {
                WriteAllInternal(map);
            }
        }
    }

    private Dictionary<string, string> ReadAllInternal()
    {
        if (!File.Exists(_storagePath))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var payload = File.ReadAllText(_storagePath, Encoding.UTF8).Trim();
            if (string.IsNullOrEmpty(payload))
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            byte[] plainBytes;
            if (payload.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                if (!OperatingSystem.IsWindows())
                {
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                var cipher = Convert.FromBase64String(payload[DpapiPrefix.Length..]);
                plainBytes = UnprotectDpapi(cipher);
            }
            else if (payload.StartsWith(LocalPrefix, StringComparison.Ordinal))
            {
                var blob = Convert.FromBase64String(payload[LocalPrefix.Length..]);
                plainBytes = UnprotectLocalAes(blob);
            }
            else
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(plainBytes);
            return parsed is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void WriteAllInternal(Dictionary<string, string> map)
    {
        var dir = Path.GetDirectoryName(_storagePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var plainBytes = JsonSerializer.SerializeToUtf8Bytes(map);
        string encoded;

        if (OperatingSystem.IsWindows())
        {
            try
            {
                encoded = DpapiPrefix + Convert.ToBase64String(ProtectDpapi(plainBytes));
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
            {
                encoded = LocalPrefix + Convert.ToBase64String(ProtectLocalAes(plainBytes));
            }
        }
        else
        {
            encoded = LocalPrefix + Convert.ToBase64String(ProtectLocalAes(plainBytes));
        }

        var tempPath = _storagePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tempPath, encoded, Encoding.UTF8);
        File.Move(tempPath, _storagePath, overwrite: true);
    }

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectDpapi(byte[] data) =>
        ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectDpapi(byte[] data) =>
        ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);

    private static byte[] DeriveLocalKey()
    {
        var identity = $"{Environment.UserName}|{Environment.MachineName}|{_storagePathFallbackTag()}";
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(identity),
            LocalSalt,
            iterations: 60_000,
            HashAlgorithmName.SHA256,
            outputLength: 32);
    }

    private static string _storagePathFallbackTag() =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static byte[] ProtectLocalAes(byte[] plainBytes)
    {
        var key = DeriveLocalKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plainBytes, cipher, tag);

        var blob = new byte[12 + 16 + cipher.Length];
        Buffer.BlockCopy(nonce, 0, blob, 0, 12);
        Buffer.BlockCopy(tag, 0, blob, 12, 16);
        Buffer.BlockCopy(cipher, 0, blob, 28, cipher.Length);
        return blob;
    }

    private static byte[] UnprotectLocalAes(byte[] blob)
    {
        if (blob.Length < 28)
        {
            throw new CryptographicException("Invalid secret payload.");
        }

        var key = DeriveLocalKey();
        var nonce = blob.AsSpan(0, 12);
        var tag = blob.AsSpan(12, 16);
        var cipher = blob.AsSpan(28);
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }
}
