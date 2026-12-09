using System.Globalization;
using System.Runtime.InteropServices;

namespace Blitzbild.Core.Files;

public sealed class PlatformRecycleBinService : IRecycleBinService
{
    private readonly string? _linuxTrashRootOverride;

    public PlatformRecycleBinService(string? linuxTrashRootOverride = null)
    {
        _linuxTrashRootOverride = linuxTrashRootOverride;
    }

    public void MoveToRecycleBin(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Dateipfad darf nicht leer sein.", nameof(filePath));
        }

        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Datei nicht gefunden.", fullPath);
        }

        if (OperatingSystem.IsWindows())
        {
            MoveToWindowsRecycleBin(fullPath);
        }
        else
        {
            MoveToFreeDesktopTrash(fullPath, _linuxTrashRootOverride);
        }
    }

    private static void MoveToWindowsRecycleBin(string fullPath)
    {
        var op = new ShFileOpStructW
        {
            Hwnd = IntPtr.Zero,
            Func = FoDelete,
            From = fullPath + "\0\0",
            To = null,
            Flags = FofAllowUndo | FofNoConfirmation | FofNoErrorUi | FofSilent,
            AnyOperationsAborted = false,
            NameMappings = IntPtr.Zero,
            ProgressTitle = null
        };

        var result = SHFileOperationW(ref op);
        if (result != 0 || op.AnyOperationsAborted)
        {
            throw new IOException($"Datei konnte nicht in den Papierkorb verschoben werden (Shell-Code {result}).");
        }
    }

    private static void MoveToFreeDesktopTrash(string fullPath, string? trashRootOverride)
    {
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(dataHome))
        {
            dataHome = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local",
                "share");
        }

        var trashRoot = trashRootOverride ?? Path.Combine(dataHome, "Trash");
        var filesDir = Path.Combine(trashRoot, "files");
        var infoDir = Path.Combine(trashRoot, "info");
        Directory.CreateDirectory(filesDir);
        Directory.CreateDirectory(infoDir);

        var baseName = Path.GetFileName(fullPath);
        var nameWithoutExt = Path.GetFileNameWithoutExtension(baseName);
        var ext = Path.GetExtension(baseName);

        var candidate = baseName;
        var counter = 1;
        while (File.Exists(Path.Combine(filesDir, candidate)) ||
               File.Exists(Path.Combine(infoDir, candidate + ".trashinfo")))
        {
            candidate = $"{nameWithoutExt}.{counter}{ext}";
            counter++;
        }

        var destFile = Path.Combine(filesDir, candidate);
        var infoFile = Path.Combine(infoDir, candidate + ".trashinfo");

        var escapedPath = Uri.EscapeDataString(fullPath).Replace("%2F", "/", StringComparison.Ordinal);
        var deletionDate = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var trashInfo = $"[Trash Info]\nPath={escapedPath}\nDeletionDate={deletionDate}\n";

        File.WriteAllText(infoFile, trashInfo);
        try
        {
            File.Move(fullPath, destFile);
        }
        catch
        {
            try
            {
                File.Delete(infoFile);
            }
            catch
            {
                // Ignore cleanup failure.
            }
            throw;
        }
    }

    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;

    // Default sequential alignment (no Pack=1!) is mandatory for x64 SHFILEOPSTRUCTW.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStructW
    {
        public IntPtr Hwnd;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int SHFileOperationW(ref ShFileOpStructW lpFileOp);
}
