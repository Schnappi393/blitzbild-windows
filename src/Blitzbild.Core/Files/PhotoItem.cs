namespace Blitzbild.Core.Files;

public sealed record PhotoItem(
    string FullPath,
    string FileName,
    string DisplayName,
    DateTime LastWriteTimeUtc,
    long FileSize);
