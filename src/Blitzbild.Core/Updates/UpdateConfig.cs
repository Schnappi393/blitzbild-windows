namespace Blitzbild.Core.Updates;

/// <summary>
/// Zentrale Repository-Konfiguration für den GitHub-Online-Updater.
/// Owner und Repo hier auf das eigene GitHub-Repository anpassen.
/// </summary>
public static class UpdateConfig
{
    public const string Owner = "Schnappi393";
    public const string Repo = "blitzbild-windows";
    public const string ApiBaseUrl = "https://api.github.com";
    public const string UserAgentProduct = "Blitzbild-Windows";

    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);
}

public sealed record UpdateRepositoryConfig(
    string Owner,
    string Repo,
    string ApiBaseUrl = UpdateConfig.ApiBaseUrl)
{
    public static UpdateRepositoryConfig Default { get; } = new(
        UpdateConfig.Owner,
        UpdateConfig.Repo,
        UpdateConfig.ApiBaseUrl);

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Owner) &&
        !string.IsNullOrWhiteSpace(Repo) &&
        !Owner.Contains('<') && !Owner.Contains('>') &&
        !Repo.Contains('<') && !Repo.Contains('>');

    public string LatestReleaseApiUrl =>
        $"{ApiBaseUrl.TrimEnd('/')}/repos/{Uri.EscapeDataString(Owner.Trim())}/{Uri.EscapeDataString(Repo.Trim())}/releases/latest";

    public string ReleasesPageUrl => IsConfigured
        ? $"https://github.com/{Owner.Trim()}/{Repo.Trim()}/releases"
        : "https://github.com/cmagnussen/blitzbild-app";
}
