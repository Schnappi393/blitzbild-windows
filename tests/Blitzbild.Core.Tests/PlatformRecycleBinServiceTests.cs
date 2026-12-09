using Blitzbild.Core.Files;

namespace Blitzbild.Core.Tests;

public sealed class PlatformRecycleBinServiceTests
{
    [Fact]
    public void LinuxFallbackMovesFileToTrashWithTrashInfo()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "blitzbild-trash-" + Guid.NewGuid().ToString("N"));
        var trashDir = Path.Combine(tempDir, "Trash");
        var sourceFile = Path.Combine(tempDir, "delete me.jpg");
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(sourceFile, "payload");

        try
        {
            var svc = new PlatformRecycleBinService(trashDir);
            svc.MoveToRecycleBin(sourceFile);

            Assert.False(File.Exists(sourceFile));
            Assert.True(File.Exists(Path.Combine(trashDir, "files", "delete me.jpg")));

            var infoPath = Path.Combine(trashDir, "info", "delete me.jpg.trashinfo");
            Assert.True(File.Exists(infoPath));
            var info = File.ReadAllText(infoPath);
            Assert.Contains("[Trash Info]", info);
            Assert.Contains("DeletionDate=", info);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
