using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Blitzbild.App.Services;
using Blitzbild.App.ViewModels;
using Blitzbild.App.Views;
using Blitzbild.Core.Persistence;
using FluentAvalonia.Styling;

namespace Blitzbild.App;

public sealed class App : Application
{
    public static AppLaunchOptions LaunchOptions { get; set; } = new(false, null);
    public static AvaloniaBitmapService BitmapService { get; } = new();
    public static AppThemeMode CurrentThemeMode { get; private set; } = AppThemeMode.Dark;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public static void ApplyTheme(AppThemeMode mode)
    {
        CurrentThemeMode = mode;
        if (Current is not { } app)
        {
            return;
        }

        var faTheme = app.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault();
        switch (mode)
        {
            case AppThemeMode.Dark:
                if (faTheme is not null) faTheme.PreferSystemTheme = false;
                app.RequestedThemeVariant = ThemeVariant.Dark;
                break;

            case AppThemeMode.Light:
                if (faTheme is not null) faTheme.PreferSystemTheme = false;
                app.RequestedThemeVariant = ThemeVariant.Light;
                break;

            case AppThemeMode.System:
                app.RequestedThemeVariant = ThemeVariant.Default;
                if (faTheme is not null) faTheme.PreferSystemTheme = true;
                break;
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var prefs = PreferencesStore.Load();
        ApplyTheme(prefs.ThemeMode);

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
