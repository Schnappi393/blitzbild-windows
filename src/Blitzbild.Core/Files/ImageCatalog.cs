namespace Blitzbild.Core.Files;

public static class ImageCatalog
{
    public static IReadOnlySet<string> StandardExtensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg",
        ".jpeg",
        ".png",
        ".webp",
        ".bmp",
        ".gif",
        ".tif",
        ".tiff"
    };

    public static IReadOnlySet<string> HeifExtensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".heic",
        ".heif",
        ".avif"
    };

    public static IReadOnlySet<string> RawExtensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".dng",
        ".cr2",
        ".cr3",
        ".nef",
        ".nrw",
        ".arw",
        ".raf",
        ".orf",
        ".rw2",
        ".pef",
        ".srw"
    };

    public static IReadOnlySet<string> SupportedExtensions { get; } = new HashSet<string>(
        StandardExtensions.Concat(HeifExtensions).Concat(RawExtensions),
        StringComparer.OrdinalIgnoreCase);

    public static bool IsRawExtension(string? extension) =>
        !string.IsNullOrEmpty(extension) && RawExtensions.Contains(extension);

    public static bool IsHeifExtension(string? extension) =>
        !string.IsNullOrEmpty(extension) && HeifExtensions.Contains(extension);

    public static IReadOnlyList<PhotoItem> ScanFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return [];
        }

        var dir = new DirectoryInfo(folderPath);
        if (!dir.Exists)
        {
            throw new DirectoryNotFoundException($"Ordner nicht gefunden: {folderPath}");
        }

        var items = new List<PhotoItem>();
        foreach (var file in dir.EnumerateFiles())
        {
            if (file.Name.StartsWith('.'))
            {
                continue;
            }

            if ((file.Attributes & FileAttributes.Hidden) != 0)
            {
                continue;
            }

            if (!SupportedExtensions.Contains(file.Extension))
            {
                continue;
            }

            items.Add(new PhotoItem(
                file.FullName,
                file.Name,
                Path.GetFileNameWithoutExtension(file.Name),
                file.LastWriteTimeUtc,
                file.Length));
        }

        items.Sort((a, b) => NaturalStringComparer.Instance.Compare(a.FileName, b.FileName));
        return items;
    }
}
