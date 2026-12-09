using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace Blitzbild.Core.Updates;

public static class UpdateInstaller
{
    public static string DefaultTempRoot => Path.Combine(Path.GetTempPath(), "BlitzbildUpdate");

    public static bool CanWriteToDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        var probePath = Path.Combine(directory, $".blitzbild-write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.WriteByte(0);
            }
            File.Delete(probePath);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static string ExtractZipSafely(string zipPath, string extractDirectory)
    {
        Directory.CreateDirectory(extractDirectory);
        var fullRoot = Path.GetFullPath(extractDirectory);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullRoot += Path.DirectorySeparatorChar;
        }

        using (var archive = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in archive.Entries)
            {
                var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                var destinationPath = Path.GetFullPath(Path.Combine(extractDirectory, relative));
                if (!destinationPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(destinationPath + Path.DirectorySeparatorChar, fullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Unsicherer ZIP-Eintrag erkannt: {entry.FullName}");
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destinationPath);
                    continue;
                }

                var parentDir = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                entry.ExtractToFile(destinationPath, overwrite: true);
            }
        }

        // Unwrap single top-level folder (e.g. "Blitzbild-win-x64/Blitzbild.exe").
        var topDirs = Directory.GetDirectories(extractDirectory);
        var topFiles = Directory.GetFiles(extractDirectory);
        if (topFiles.Length == 0 && topDirs.Length == 1)
        {
            var nestedExe = Path.Combine(topDirs[0], "Blitzbild.exe");
            if (File.Exists(nestedExe))
            {
                return topDirs[0];
            }
        }

        return extractDirectory;
    }

    public static string GenerateWindowsUpdateScript(
        int currentProcessId,
        string appDirectory,
        string executablePath,
        UpdateAssetKind assetKind,
        string payloadPath,
        string stageDirectory,
        bool preserveSoftwareRender)
    {
        var restartArgs = preserveSoftwareRender ? " --software-render" : string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine("setlocal enableextensions");
        sb.AppendLine($"set \"PID={currentProcessId}\"");
        sb.AppendLine($"set \"APP_DIR={appDirectory.TrimEnd('\\', '/')}\"");
        sb.AppendLine($"set \"TARGET_EXE={executablePath}\"");
        sb.AppendLine($"set \"PAYLOAD={payloadPath.TrimEnd('\\', '/')}\"");
        sb.AppendLine($"set \"STAGE_DIR={stageDirectory.TrimEnd('\\', '/')}\"");
        sb.AppendLine();
        sb.AppendLine("rem Wait until the current Blitzbild process exits (max ~60s)");
        sb.AppendLine("set /a WAIT_COUNT=0");
        sb.AppendLine(":wait_loop");
        sb.AppendLine("tasklist /FI \"PID eq %PID%\" 2>nul | find /I \"%PID%\" >nul");
        sb.AppendLine("if errorlevel 1 goto apply_update");
        sb.AppendLine("set /a WAIT_COUNT+=1");
        sb.AppendLine("if %WAIT_COUNT% GEQ 60 goto apply_update");
        sb.AppendLine("ping 127.0.0.1 -n 2 >nul");
        sb.AppendLine("goto wait_loop");
        sb.AppendLine();
        sb.AppendLine(":apply_update");
        if (assetKind == UpdateAssetKind.InstallerExe)
        {
            sb.AppendLine("\"%PAYLOAD%\" /SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS");
        }
        else
        {
            sb.AppendLine("set /a RETRIES=0");
            sb.AppendLine(":retry_copy");
            if (assetKind == UpdateAssetKind.StandaloneExe)
            {
                sb.AppendLine("copy /Y \"%PAYLOAD%\" \"%TARGET_EXE%\" >nul 2>&1");
            }
            else
            {
                sb.AppendLine("xcopy /E /Y /I /Q \"%PAYLOAD%\\*\" \"%APP_DIR%\\\" >nul 2>&1");
            }
            sb.AppendLine("if not errorlevel 1 goto restart_app");
            sb.AppendLine("set /a RETRIES+=1");
            sb.AppendLine("if %RETRIES% GEQ 15 goto cleanup");
            sb.AppendLine("ping 127.0.0.1 -n 2 >nul");
            sb.AppendLine("goto retry_copy");
            sb.AppendLine();
            sb.AppendLine(":restart_app");
            sb.AppendLine($"start \"\" \"%TARGET_EXE%\"{restartArgs}");
        }

        sb.AppendLine();
        sb.AppendLine(":cleanup");
        sb.AppendLine("rmdir /S /Q \"%STAGE_DIR%\" >nul 2>&1");
        sb.AppendLine("(goto) 2>nul & del /F /Q \"%~f0\"");
        return sb.ToString();
    }

    public static void PrepareAndLaunchWindowsUpdate(
        UpdateDownloadResult download,
        UpdateAssetKind assetKind,
        string appDirectory,
        string executablePath,
        bool preserveSoftwareRender)
    {
        var payloadPath = download.FilePath;
        if (assetKind == UpdateAssetKind.ZipArchive)
        {
            var extractDir = Path.Combine(download.StageDirectory, "extracted");
            payloadPath = ExtractZipSafely(download.FilePath, extractDir);
        }

        var tempRoot = Path.GetDirectoryName(download.StageDirectory) ?? DefaultTempRoot;
        Directory.CreateDirectory(tempRoot);
        var scriptPath = Path.Combine(tempRoot, $"apply-update-{Guid.NewGuid():N}.cmd");

        var scriptContent = GenerateWindowsUpdateScript(
            Environment.ProcessId,
            appDirectory,
            executablePath,
            assetKind,
            payloadPath,
            download.StageDirectory,
            preserveSoftwareRender);

        File.WriteAllText(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var psi = new ProcessStartInfo("cmd.exe", $"/C \"{scriptPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = tempRoot
        };

        Process.Start(psi);
    }

    public static void CleanupOldTempUpdates(string? tempRoot = null)
    {
        var root = string.IsNullOrWhiteSpace(tempRoot) ? DefaultTempRoot : tempRoot;
        if (!Directory.Exists(root))
        {
            return;
        }

        var cutoff = DateTime.UtcNow.AddHours(-24);
        try
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                try
                {
                    if (Directory.GetCreationTimeUtc(dir) < cutoff)
                    {
                        Directory.Delete(dir, recursive: true);
                    }
                }
                catch
                {
                    // Ignore locked temp items.
                }
            }

            foreach (var file in Directory.GetFiles(root, "apply-update-*.cmd"))
            {
                try
                {
                    if (File.GetCreationTimeUtc(file) < cutoff)
                    {
                        File.Delete(file);
                    }
                }
                catch
                {
                    // Ignore locked scripts.
                }
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }
}
