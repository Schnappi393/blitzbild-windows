using Blitzbild.Core.Files;

namespace Blitzbild.Core.Books;

public sealed class FolderSession
{
    private readonly List<PhotoItem> _allPhotos;

    public FolderSession(string folderPath, IReadOnlyList<PhotoItem> allPhotos, FolderState state)
    {
        FolderPath = folderPath;
        _allPhotos = [.. allPhotos];
        State = state;
        EnsureActiveBookState();
    }

    public string FolderPath { get; }
    public IReadOnlyList<PhotoItem> AllPhotos => _allPhotos;
    public FolderState State { get; }

    public BookDefinition ActiveBook =>
        State.Books.FirstOrDefault(b => string.Equals(b.Id, State.ActiveBookId, StringComparison.Ordinal))
        ?? State.Books[0];

    public BookSelectionState ActiveBookState => EnsureActiveBookState();

    public IReadOnlyList<PhotoItem> GetVisiblePhotos()
    {
        var rejected = new HashSet<string>(ActiveBookState.Rejected, StringComparer.OrdinalIgnoreCase);
        if (rejected.Count == 0)
        {
            return _allPhotos;
        }

        return _allPhotos.Where(p => !rejected.Contains(p.FileName)).ToList();
    }

    public IReadOnlyList<PhotoItem> GetPickedPhotos(bool bookOrder)
    {
        var visible = GetVisiblePhotos();
        if (visible.Count == 0 || ActiveBookState.Picks.Count == 0)
        {
            return [];
        }

        if (bookOrder)
        {
            var byName = visible.ToDictionary(p => p.FileName, StringComparer.OrdinalIgnoreCase);
            var ordered = new List<PhotoItem>(ActiveBookState.Picks.Count);
            foreach (var name in ActiveBookState.Picks)
            {
                if (byName.TryGetValue(name, out var item))
                {
                    ordered.Add(item);
                }
            }
            return ordered;
        }

        var pickSet = new HashSet<string>(ActiveBookState.Picks, StringComparer.OrdinalIgnoreCase);
        return visible.Where(p => pickSet.Contains(p.FileName)).ToList();
    }

    public PhotoItem? GetBestShotPhoto()
    {
        var bestName = ActiveBookState.BestFileName;
        if (string.IsNullOrEmpty(bestName))
        {
            return null;
        }

        return GetVisiblePhotos().FirstOrDefault(p => string.Equals(p.FileName, bestName, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsPicked(string fileName) => GetPickIndex(fileName) >= 0;

    public int GetPickIndex(string fileName)
    {
        var picks = ActiveBookState.Picks;
        for (var i = 0; i < picks.Count; i++)
        {
            if (string.Equals(picks[i], fileName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    public bool IsBestShot(string fileName) =>
        !string.IsNullOrEmpty(ActiveBookState.BestFileName) &&
        string.Equals(ActiveBookState.BestFileName, fileName, StringComparison.OrdinalIgnoreCase);

    public bool IsProtected(string fileName) =>
        State.ProtectedNames.Contains(fileName);

    public void TogglePick(string fileName)
    {
        var bookState = ActiveBookState;
        var idx = GetPickIndex(fileName);
        if (idx >= 0)
        {
            bookState.Picks.RemoveAt(idx);
            if (IsBestShot(fileName))
            {
                bookState.BestFileName = null;
            }
        }
        else if (ContainsPhoto(fileName))
        {
            bookState.Picks.Add(fileName);
        }
    }

    public void EnsurePicked(string fileName)
    {
        if (!IsPicked(fileName) && ContainsPhoto(fileName))
        {
            ActiveBookState.Picks.Add(fileName);
        }
    }

    public void ToggleBestShot(string fileName)
    {
        if (!ContainsPhoto(fileName))
        {
            return;
        }

        var bookState = ActiveBookState;
        if (IsBestShot(fileName))
        {
            bookState.BestFileName = null;
        }
        else
        {
            bookState.BestFileName = fileName;
            EnsurePicked(fileName);
        }
    }

    public void ToggleProtected(string fileName)
    {
        if (!State.ProtectedNames.Remove(fileName))
        {
            State.ProtectedNames.Add(fileName);
        }
    }

    public void Reject(string fileName)
    {
        if (!ContainsPhoto(fileName))
        {
            return;
        }

        var bookState = ActiveBookState;
        if (bookState.Rejected.Any(r => string.Equals(r, fileName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var pickIdx = GetPickIndex(fileName);
        bookState.UndoHistory[fileName] = new RejectedUndoEntry(
            pickIdx >= 0 ? pickIdx : null,
            IsBestShot(fileName));

        bookState.Rejected.Add(fileName);
        if (pickIdx >= 0)
        {
            TogglePick(fileName);
        }
    }

    public PhotoItem? RestoreLastRejected()
    {
        var bookState = ActiveBookState;
        if (bookState.Rejected.Count == 0)
        {
            return null;
        }

        var fileName = bookState.Rejected[^1];
        bookState.Rejected.RemoveAt(bookState.Rejected.Count - 1);

        var photo = _allPhotos.FirstOrDefault(p => string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase));
        if (photo is null)
        {
            bookState.UndoHistory.Remove(fileName);
            return null;
        }

        if (bookState.UndoHistory.TryGetValue(fileName, out var undo))
        {
            if (undo.PreviousPickIndex is { } prevIdx && !IsPicked(photo.FileName))
            {
                var insertAt = Math.Clamp(prevIdx, 0, bookState.Picks.Count);
                bookState.Picks.Insert(insertAt, photo.FileName);

                if (string.IsNullOrEmpty(bookState.BestFileName) && undo.WasBestShot)
                {
                    bookState.BestFileName = photo.FileName;
                }
            }

            bookState.UndoHistory.Remove(fileName);
        }

        return photo;
    }

    public void RemoveDeletedPhoto(string fileName)
    {
        _allPhotos.RemoveAll(p => string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase));
        State.ProtectedNames.Remove(fileName);

        foreach (var bookState in State.BookStates.Values)
        {
            bookState.Picks.RemoveAll(n => string.Equals(n, fileName, StringComparison.OrdinalIgnoreCase));
            bookState.Rejected.RemoveAll(n => string.Equals(n, fileName, StringComparison.OrdinalIgnoreCase));
            bookState.UndoHistory.Remove(fileName);
            if (!string.IsNullOrEmpty(bookState.BestFileName) &&
                string.Equals(bookState.BestFileName, fileName, StringComparison.OrdinalIgnoreCase))
            {
                bookState.BestFileName = null;
            }
        }
    }

    public bool MovePick(string fileName, int delta)
    {
        var picks = ActiveBookState.Picks;
        var index = GetPickIndex(fileName);
        var targetIndex = index + delta;
        if (index < 0 || (uint)targetIndex >= (uint)picks.Count)
        {
            return false;
        }

        (picks[index], picks[targetIndex]) = (picks[targetIndex], picks[index]);
        return true;
    }

    public bool ReorderPick(string sourceFileName, string targetFileName)
    {
        var picks = ActiveBookState.Picks;
        var from = GetPickIndex(sourceFileName);
        var to = GetPickIndex(targetFileName);
        if (from < 0 || to < 0 || from == to)
        {
            return false;
        }

        var moved = picks[from];
        picks.RemoveAt(from);
        picks.Insert(to, moved);
        return true;
    }

    public void SaveBook(string id, string name, string goal)
    {
        var cleanName = name.Trim();
        var cleanGoal = goal.Trim();
        var updated = new BookDefinition(id, cleanName, cleanGoal);

        var idx = State.Books.FindIndex(b => string.Equals(b.Id, id, StringComparison.Ordinal));
        if (idx >= 0)
        {
            State.Books[idx] = updated;
        }
        else
        {
            State.Books.Add(updated);
        }

        SwitchBook(id);
    }

    public void SwitchBook(string bookId)
    {
        if (State.Books.Any(b => string.Equals(b.Id, bookId, StringComparison.Ordinal)))
        {
            State.ActiveBookId = bookId;
            EnsureActiveBookState();
        }
    }

    public void RememberExportFolder(string exportPath) =>
        ActiveBookState.LastExportFolder = exportPath;

    private bool ContainsPhoto(string fileName) =>
        _allPhotos.Any(p => string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase));

    private BookSelectionState EnsureActiveBookState()
    {
        if (!State.BookStates.TryGetValue(State.ActiveBookId, out var bookState) || bookState is null)
        {
            bookState = new BookSelectionState();
            State.BookStates[State.ActiveBookId] = bookState;
        }
        return bookState;
    }
}
