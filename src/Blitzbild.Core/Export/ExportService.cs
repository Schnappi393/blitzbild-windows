using System.Text;
using Blitzbild.Core.Files;

namespace Blitzbild.Core.Export;

public static class ExportService
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static string ExportSelection(
        string sourceFolder,
        IReadOnlyList<PhotoItem> picks,
        PhotoItem? bestShot = null)
    {
        if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
        {
            throw new DirectoryNotFoundException($"Quellordner nicht gefunden: {sourceFolder}");
        }

        if (picks.Count == 0)
        {
            throw new InvalidOperationException("Es sind keine Bilder für den Export ausgewählt.");
        }

        var stageDir = Path.Combine(sourceFolder, ".kontaktbogen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stageDir);

        try
        {
            var hasBest = bestShot is not null;
            var manifest = new StringBuilder();
            manifest.Append(hasBest ? "Position\tDateiname\tBest Shot\n" : "Position\tDateiname\n");

            for (var i = 0; i < picks.Count; i++)
            {
                var item = picks[i];
                var targetName = $"{i + 1:D4} \u2013 {item.FileName}";
                var destPath = Path.Combine(stageDir, targetName);
                File.Copy(item.FullPath, destPath, overwrite: false);

                var safeName = item.FileName
                    .Replace('\t', ' ')
                    .Replace('\r', ' ')
                    .Replace('\n', ' ');

                manifest.Append(i + 1).Append('\t').Append(safeName);
                if (hasBest)
                {
                    var isBest = string.Equals(item.FullPath, bestShot!.FullPath, StringComparison.OrdinalIgnoreCase);
                    manifest.Append(isBest ? "\tBest Shot" : "\t");
                }
                manifest.Append('\n');
            }

            File.WriteAllText(Path.Combine(stageDir, "Auswahl.tsv"), manifest.ToString(), Utf8NoBom);

            var n = 1;
            while (true)
            {
                var folderName = n == 1 ? "Fotobuch-Auswahl" : $"Fotobuch-Auswahl ({n})";
                var targetDir = Path.Combine(sourceFolder, folderName);
                if (!Directory.Exists(targetDir) && !File.Exists(targetDir))
                {
                    try
                    {
                        Directory.Move(stageDir, targetDir);
                        return targetDir;
                    }
                    catch (IOException) when (Directory.Exists(targetDir) || File.Exists(targetDir))
                    {
                        // Retry with next suffix on race condition.
                    }
                }

                n++;
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(stageDir))
                {
                    Directory.Delete(stageDir, recursive: true);
                }
            }
            catch
            {
                // Ignore best-effort staging cleanup errors.
            }
        }
    }
}
