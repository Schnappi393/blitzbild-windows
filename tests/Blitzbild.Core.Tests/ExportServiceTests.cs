using Blitzbild.Core.Export;
using Blitzbild.Core.Files;

namespace Blitzbild.Core.Tests;

public sealed class ExportServiceTests
{
    [Fact]
    public void ExportsNumberedCopiesAndManifestWithConflictResolution()
    {
        var root = Path.Combine(Path.GetTempPath(), "blitzbild-exp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var f1 = Path.Combine(root, "IMG_1.jpg");
            var f2 = Path.Combine(root, "IMG\t2.jpg");
            File.WriteAllText(f1, "one");
            File.WriteAllText(f2, "two");

            var p1 = new PhotoItem(f1, Path.GetFileName(f1), "IMG_1", DateTime.UtcNow, 3);
            var p2 = new PhotoItem(f2, Path.GetFileName(f2), "IMG_2", DateTime.UtcNow, 3);

            var out1 = ExportService.ExportSelection(root, [p1, p2], bestShot: p2);
            Assert.Equal("Fotobuch-Auswahl", Path.GetFileName(out1));
            Assert.True(File.Exists(Path.Combine(out1, "0001 \u2013 IMG_1.jpg")));
            Assert.True(File.Exists(Path.Combine(out1, "0002 \u2013 IMG\t2.jpg")));

            var tsv = File.ReadAllText(Path.Combine(out1, "Auswahl.tsv"));
            Assert.Equal("Position\tDateiname\tBest Shot\n1\tIMG_1.jpg\t\n2\tIMG 2.jpg\tBest Shot\n", tsv);

            var out2 = ExportService.ExportSelection(root, [p1]);
            Assert.Equal("Fotobuch-Auswahl (2)", Path.GetFileName(out2));

            var leftovers = Directory.GetDirectories(root, ".kontaktbogen-*");
            Assert.Empty(leftovers);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
