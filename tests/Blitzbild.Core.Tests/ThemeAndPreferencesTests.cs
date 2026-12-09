using Blitzbild.Core.Commands;
using Blitzbild.Core.Files;
using Blitzbild.Core.Persistence;

namespace Blitzbild.Core.Tests;

public sealed class ThemeAndPreferencesTests
{
    [Fact]
    public void PreferencesDefaultToDarkModeAndRoundTripThemes()
    {
        var path = Path.Combine(Path.GetTempPath(), "blitzbild-prefs-" + Guid.NewGuid().ToString("N"), "prefs.json");
        try
        {
            var initial = PreferencesStore.Load(path);
            Assert.Equal(AppThemeMode.Dark, initial.ThemeMode);

            initial.ThemeMode = AppThemeMode.Light;
            PreferencesStore.Save(initial, path);
            Assert.Equal(AppThemeMode.Light, PreferencesStore.Load(path).ThemeMode);

            initial.ThemeMode = AppThemeMode.System;
            PreferencesStore.Save(initial, path);
            Assert.Equal(AppThemeMode.System, PreferencesStore.Load(path).ThemeMode);
        }
        finally
        {
            var dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CommandCatalogFindsDarkModeAndCatalogRecognizesRawAndHeic()
    {
        var matches = SheetCommandCatalog.Filter("Dark Mode", _ => true);
        Assert.Contains(matches, m => m.Command.Id == SheetCommandId.CycleTheme);

        Assert.True(ImageCatalog.IsRawExtension(".cr3"));
        Assert.True(ImageCatalog.IsRawExtension(".RAF"));
        Assert.True(ImageCatalog.IsHeifExtension(".heic"));
        Assert.True(ImageCatalog.IsHeifExtension(".AVIF"));
        Assert.Contains(".dng", ImageCatalog.SupportedExtensions);
        Assert.Contains(".heic", ImageCatalog.SupportedExtensions);
    }
}
