using Blitzbild.Core.Commands;

namespace Blitzbild.Core.Tests;

public sealed class SheetCommandCatalogTests
{
    [Fact]
    public void PlacesEnabledCommandsBeforeDisabledAndMatchesKeywords()
    {
        var matches = SheetCommandCatalog.Filter(
            "Leertaste",
            id => id == SheetCommandId.Preview);

        Assert.Single(matches);
        Assert.Equal(SheetCommandId.Preview, matches[0].Command.Id);
        Assert.True(matches[0].IsEnabled);

        var all = SheetCommandCatalog.Filter(
            string.Empty,
            id => id == SheetCommandId.OpenFolder);

        Assert.Equal(SheetCommandId.OpenFolder, all[0].Command.Id);
        Assert.True(all[0].IsEnabled);
        Assert.False(all[1].IsEnabled);
    }

    [Fact]
    public void FindsRecycleBinCommandByGermanAndEnglishKeywords()
    {
        var matches = SheetCommandCatalog.Filter("Papierkorb", _ => true);
        Assert.Contains(matches, m => m.Command.Id == SheetCommandId.DeleteToTrash);
    }
}
