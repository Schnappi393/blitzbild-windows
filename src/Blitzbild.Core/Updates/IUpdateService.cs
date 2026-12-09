namespace Blitzbild.Core.Updates;

public interface IUpdateService
{
    bool IsSimulation { get; }

    Task<UpdateCheckResult> CheckForUpdateAsync(
        SemVer currentVersion,
        CancellationToken cancellationToken = default);

    Task<UpdateDownloadResult> DownloadUpdateAsync(
        UpdateReleaseInfo release,
        string tempRootDirectory,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
