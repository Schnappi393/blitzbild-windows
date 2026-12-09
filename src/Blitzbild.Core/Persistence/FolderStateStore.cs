using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blitzbild.Core.Books;

namespace Blitzbild.Core.Persistence;

public static class FolderStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string DefaultStateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Blitzbild",
        "state");

    public static string ComputeFolderHash(string folderPath)
    {
        var normalized = Path.GetFullPath(folderPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows())
        {
            normalized = normalized.ToUpperInvariant();
        }

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(hashBytes);
    }

    public static string GetFolderStatePath(string folderPath, string? baseDir = null) =>
        Path.Combine(baseDir ?? DefaultStateDirectory, "folders", $"{ComputeFolderHash(folderPath)}.json");

    public static FolderState Load(string folderPath, string defaultBookName, string? baseDir = null)
    {
        var filePath = GetFolderStatePath(folderPath, baseDir);
        FolderState? state = null;

        try
        {
            if (File.Exists(filePath))
            {
                var json = File.ReadAllText(filePath);
                state = JsonSerializer.Deserialize<FolderState>(json, JsonOptions);
            }
        }
        catch
        {
            state = null;
        }

        state ??= new FolderState();
        NormalizeState(state, defaultBookName);
        return state;
    }

    public static void Save(string folderPath, FolderState state, string? baseDir = null)
    {
        var filePath = GetFolderStatePath(folderPath, baseDir);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var json = JsonSerializer.Serialize(state, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, filePath, overwrite: true);
    }

    private static void NormalizeState(FolderState state, string defaultBookName)
    {
        state.Books ??= [];
        state.ProtectedNames = state.ProtectedNames is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(state.ProtectedNames, StringComparer.OrdinalIgnoreCase);
        state.BookStates ??= new Dictionary<string, BookSelectionState>(StringComparer.Ordinal);

        if (state.Books.Count == 0)
        {
            state.Books.Add(new BookDefinition(FolderState.DefaultBookId, defaultBookName, string.Empty));
        }

        if (string.IsNullOrWhiteSpace(state.ActiveBookId) ||
            state.Books.All(b => !string.Equals(b.Id, state.ActiveBookId, StringComparison.Ordinal)))
        {
            state.ActiveBookId = state.Books[0].Id;
        }

        if (!state.BookStates.TryGetValue(state.ActiveBookId, out var activeBookState) || activeBookState is null)
        {
            activeBookState = new BookSelectionState();
            state.BookStates[state.ActiveBookId] = activeBookState;
        }

        activeBookState.Picks ??= [];
        activeBookState.Rejected ??= [];
        activeBookState.UndoHistory = activeBookState.UndoHistory is null
            ? new Dictionary<string, RejectedUndoEntry>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, RejectedUndoEntry>(activeBookState.UndoHistory, StringComparer.OrdinalIgnoreCase);
    }
}
