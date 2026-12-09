namespace Blitzbild.Core.Updates;

public enum UpdateAssetKind
{
    ZipArchive,
    StandaloneExe,
    InstallerExe
}

public sealed record GitHubReleaseAsset(
    string Name,
    string DownloadUrl,
    long SizeBytes);

public sealed record UpdateReleaseInfo(
    SemVer Version,
    string TagName,
    string Title,
    string ReleaseNotesMarkdown,
    string HtmlUrl,
    DateTimeOffset? PublishedAt,
    GitHubReleaseAsset Asset,
    UpdateAssetKind AssetKind,
    GitHubReleaseAsset? ChecksumAsset = null,
    bool IsSimulated = false);

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    NotConfigured,
    Offline,
    RateLimited,
    NoReleaseFound,
    Error
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    SemVer CurrentVersion,
    UpdateReleaseInfo? Release = null,
    string? Message = null);

public sealed record UpdateDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double Percent,
    string StatusLabel);

public sealed record UpdateDownloadResult(
    string FilePath,
    string StageDirectory,
    bool ChecksumVerified,
    string? VerifiedSha256);

public enum ReleaseNoteBlockKind
{
    Heading,
    Bullet,
    Paragraph
}

public sealed record ReleaseNoteBlock(ReleaseNoteBlockKind Kind, string Text)
{
    public bool IsHeading => Kind == ReleaseNoteBlockKind.Heading;
    public bool IsBullet => Kind == ReleaseNoteBlockKind.Bullet;
    public bool IsParagraph => Kind == ReleaseNoteBlockKind.Paragraph;
}
