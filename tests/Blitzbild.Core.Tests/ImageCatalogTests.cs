using Blitzbild.Core.Files;

namespace Blitzbild.Core.Tests;

public sealed class ImageCatalogTests
{
    [Fact]
    public void FiltersSupportedNonHiddenFilesAndSortsNaturally()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "blitzbild-cat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "DSC_10.JPG"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempDir, "DSC_2.jpg"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempDir, "photo.png"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempDir, ".hidden.jpg"), [1, 2, 3]);
            File.WriteAllText(Path.Combine(tempDir, "notes.txt"), "ignore");
            Directory.CreateDirectory(Path.Combine(tempDir, "nested"));
            File.WriteAllBytes(Path.Combine(tempDir, "nested", "inner.jpg"), [1, 2, 3]);

            var items = ImageCatalog.ScanFolder(tempDir);

            Assert.Equal(3, items.Count);
            Assert.Equal(["DSC_2.jpg", "DSC_10.JPG", "photo.png"], items.Select(i => i.FileName).ToArray());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
