using Blitzbild.Core.Books;
using Blitzbild.Core.Files;
using Blitzbild.Core.Persistence;

namespace Blitzbild.Core.Tests;

public sealed class FolderSessionTests
{
    private static List<PhotoItem> SamplePhotos(params string[] names) =>
        names.Select(n => new PhotoItem(
            Path.Combine("/tmp/photos", n),
            n,
            Path.GetFileNameWithoutExtension(n),
            DateTime.UtcNow,
            1024)).ToList();

    [Fact]
    public void BestShotAutoPicksAndUnpickClearsBestShot()
    {
        var photos = SamplePhotos("A.jpg", "B.jpg");
        var state = new FolderState();
        state.Books.Add(new BookDefinition("original", "Urlaub", ""));
        var session = new FolderSession("/tmp/photos", photos, state);

        session.ToggleBestShot("A.jpg");
        Assert.True(session.IsBestShot("A.jpg"));
        Assert.True(session.IsPicked("A.jpg"));

        session.TogglePick("A.jpg");
        Assert.False(session.IsPicked("A.jpg"));
        Assert.False(session.IsBestShot("A.jpg"));
    }

    [Fact]
    public void RejectAndRestorePreservesPickPositionAndBestShot()
    {
        var photos = SamplePhotos("A.jpg", "B.jpg", "C.jpg");
        var state = new FolderState();
        state.Books.Add(new BookDefinition("original", "Urlaub", ""));
        var session = new FolderSession("/tmp/photos", photos, state);

        session.TogglePick("A.jpg");
        session.TogglePick("B.jpg");
        session.TogglePick("C.jpg");
        session.ToggleBestShot("B.jpg");

        session.Reject("B.jpg");
        Assert.Equal(["A.jpg", "C.jpg"], session.GetVisiblePhotos().Select(p => p.FileName).ToArray());
        Assert.Equal(["A.jpg", "C.jpg"], session.ActiveBookState.Picks);
        Assert.Null(session.ActiveBookState.BestFileName);

        var restored = session.RestoreLastRejected();
        Assert.NotNull(restored);
        Assert.Equal("B.jpg", restored!.FileName);
        Assert.Equal(["A.jpg", "B.jpg", "C.jpg"], session.ActiveBookState.Picks);
        Assert.Equal("B.jpg", session.ActiveBookState.BestFileName);
    }

    [Fact]
    public void MultiBookIsolatesPicksAndSharesProtectedNames()
    {
        var photos = SamplePhotos("A.jpg", "B.jpg");
        var state = new FolderState();
        state.Books.Add(new BookDefinition("original", "Buch 1", ""));
        var session = new FolderSession("/tmp/photos", photos, state);

        session.TogglePick("A.jpg");
        session.ToggleProtected("B.jpg");

        session.SaveBook("book-2", "Buch 2", "Architektur");
        Assert.Empty(session.ActiveBookState.Picks);
        Assert.True(session.IsProtected("B.jpg"));

        session.TogglePick("B.jpg");
        session.SwitchBook("original");
        Assert.Equal(["A.jpg"], session.ActiveBookState.Picks);
        Assert.True(session.IsProtected("B.jpg"));
    }

    [Fact]
    public void MoveAndReorderUpdateBookSequence()
    {
        var photos = SamplePhotos("A.jpg", "B.jpg", "C.jpg");
        var state = new FolderState();
        state.Books.Add(new BookDefinition("original", "Buch", ""));
        var session = new FolderSession("/tmp/photos", photos, state);

        session.TogglePick("A.jpg");
        session.TogglePick("B.jpg");
        session.TogglePick("C.jpg");

        Assert.True(session.MovePick("C.jpg", -1));
        Assert.Equal(["A.jpg", "C.jpg", "B.jpg"], session.ActiveBookState.Picks);

        Assert.True(session.ReorderPick("B.jpg", "A.jpg"));
        Assert.Equal(["B.jpg", "A.jpg", "C.jpg"], session.ActiveBookState.Picks);
    }

    [Fact]
    public void FolderStateStoreRoundTripsAtomically()
    {
        var tempStateDir = Path.Combine(Path.GetTempPath(), "blitzbild-state-" + Guid.NewGuid().ToString("N"));
        var folderPath = Path.Combine(Path.GetTempPath(), "sample-album");
        try
        {
            var initial = FolderStateStore.Load(folderPath, "Sample", tempStateDir);
            Assert.Single(initial.Books);
            initial.ProtectedNames.Add("private.jpg");
            initial.BookStates[initial.ActiveBookId].Picks.Add("01.jpg");
            initial.BookStates[initial.ActiveBookId].BestFileName = "01.jpg";

            FolderStateStore.Save(folderPath, initial, tempStateDir);

            var reloaded = FolderStateStore.Load(folderPath, "Sample", tempStateDir);
            Assert.Contains("private.jpg", reloaded.ProtectedNames);
            Assert.Equal(["01.jpg"], reloaded.BookStates[reloaded.ActiveBookId].Picks);
            Assert.Equal("01.jpg", reloaded.BookStates[reloaded.ActiveBookId].BestFileName);
        }
        finally
        {
            if (Directory.Exists(tempStateDir))
            {
                Directory.Delete(tempStateDir, recursive: true);
            }
        }
    }
}
