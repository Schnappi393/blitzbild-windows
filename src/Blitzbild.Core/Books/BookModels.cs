namespace Blitzbild.Core.Books;

public sealed record BookDefinition(string Id, string Name, string Goal);

public sealed record RejectedUndoEntry(int? PreviousPickIndex, bool WasBestShot);

public sealed class BookSelectionState
{
    public List<string> Picks { get; set; } = [];
    public string? BestFileName { get; set; }
    public List<string> Rejected { get; set; } = [];
    public Dictionary<string, RejectedUndoEntry> UndoHistory { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? LastExportFolder { get; set; }
    public bool UseVision { get; set; }
}

public sealed class FolderState
{
    public const string DefaultBookId = "original";

    public string ActiveBookId { get; set; } = DefaultBookId;
    public List<BookDefinition> Books { get; set; } = [];
    public HashSet<string> ProtectedNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, BookSelectionState> BookStates { get; set; } = new(StringComparer.Ordinal);
}
