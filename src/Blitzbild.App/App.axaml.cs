using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Blitzbild.App.Services;
using Blitzbild.App.ViewModels;
using Blitzbild.App.Views;
using Blitzbild.Core.Persistence;

namespace Blitzbild.App;

public sealed class App : Application
{
    public static AppLaunchOptions LaunchOptions { get; set; } = new(false, null);
    public static AvaloniaBitmapService BitmapService { get; } = new();
    public static AppThemeMode CurrentThemeMode { get; private set; } = AppThemeMode.Dark;
    public static bool UseDynamicWindowsColors { get; private set; } = true;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public static void ApplyAppearance(AppThemeMode mode, bool useDynamicWindowsColors)
    {
        CurrentThemeMode = mode;
        UseDynamicWindowsColors = useDynamicWindowsColors;
        if (Current is { } app)
        {
            DynamicThemeService.Apply(app, mode, useDynamicWindowsColors);
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var prefs = PreferencesStore.Load();
        DynamicThemeService.Initialize(this);
        ApplyAppearance(prefs.ThemeMode, prefs.UseDynamicWindowsColors);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainWindowViewModel(BitmapService);
            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel
            };
            desktop.Exit += (_, _) =>
            {
                viewModel.Dispose();
                BitmapService.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
