using Blitzbild.Core.Commands;
using Blitzbild.Core.Files;
using Blitzbild.Core.Persistence;

namespace Blitzbild.Core.Tests;

public sealed class ThemeAndPreferencesTests
{
    [Fact]
    public void PreferencesDefaultToDarkModeDynamicColorsAndRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), "blitzbild-prefs-" + Guid.NewGuid().ToString("N"), "prefs.json");
        try
        {
            var initial = PreferencesStore.Load(path);
            Assert.Equal(AppThemeMode.Dark, initial.ThemeMode);
            Assert.True(initial.UseDynamicWindowsColors);
            Assert.True(initial.IsSidebarOpen);
            Assert.Empty(initial.OpenFolders);

            initial.ThemeMode = AppThemeMode.Light;
            initial.UseDynamicWindowsColors = false;
            initial.IsSidebarOpen = false;
            initial.OpenFolders =
            [
                "C:\\Fotos\\Urlaub/",
                "C:\\Fotos\\Urlaub",
                "  ",
                "D:\\Hochzeit\\"
            ];
            PreferencesStore.Save(initial, path);
            var reloadedLight = PreferencesStore.Load(path);
            Assert.Equal(AppThemeMode.Light, reloadedLight.ThemeMode);
            Assert.False(reloadedLight.UseDynamicWindowsColors);
            Assert.False(reloadedLight.IsSidebarOpen);
            Assert.Equal(2, reloadedLight.OpenFolders.Count);
            Assert.Equal("D:\\Hochzeit", reloadedLight.OpenFolders[1]);

            initial.ThemeMode = AppThemeMode.System;
            initial.UseDynamicWindowsColors = true;
            PreferencesStore.Save(initial, path);
            var reloadedSys = PreferencesStore.Load(path);
            Assert.Equal(AppThemeMode.System, reloadedSys.ThemeMode);
            Assert.True(reloadedSys.UseDynamicWindowsColors);
        }
        finally
        {
            var dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CommandCatalogFindsLocalAndGeminiProvidersAndRecognizesRawHeic()
    {
        var darkMatches = SheetCommandCatalog.Filter("Dark Mode", _ => true);
        Assert.Contains(darkMatches, m => m.Command.Id == SheetCommandId.CycleTheme);

        var geminiMatches = SheetCommandCatalog.Filter("Gemini", _ => true);
        Assert.Contains(geminiMatches, m => m.Command.Id == SheetCommandId.GeminiMode);

        var onnxMatches = SheetCommandCatalog.Filter("ONNX", _ => true);
        Assert.Contains(onnxMatches, m => m.Command.Id == SheetCommandId.LocalVisionMode);

        var ollamaMatches = SheetCommandCatalog.Filter("Ollama", _ => true);
        Assert.Contains(ollamaMatches, m => m.Command.Id == SheetCommandId.OllamaMode);

        var lmStudioMatches = SheetCommandCatalog.Filter("LM Studio", _ => true);
        Assert.Contains(lmStudioMatches, m => m.Command.Id == SheetCommandId.LmStudioMode);

        var sidebarMatches = SheetCommandCatalog.Filter("Seitenleiste", _ => true);
        Assert.Contains(sidebarMatches, m => m.Command.Id == SheetCommandId.ToggleSidebar);

        Assert.DoesNotContain(SheetCommandCatalog.All, c =>
            c.Title.Contains("OpenAI", StringComparison.OrdinalIgnoreCase) ||
            c.Title.Contains("Claude", StringComparison.OrdinalIgnoreCase));

        Assert.True(ImageCatalog.IsRawExtension(".cr3"));
        Assert.True(ImageCatalog.IsRawExtension(".RAF"));
        Assert.True(ImageCatalog.IsHeifExtension(".heic"));
        Assert.True(ImageCatalog.IsHeifExtension(".AVIF"));
        Assert.Contains(".dng", ImageCatalog.SupportedExtensions);
        Assert.Contains(".heic", ImageCatalog.SupportedExtensions);
    }
}
