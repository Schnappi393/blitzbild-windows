using Avalonia;
using Blitzbild.Core.Diagnostics;
using Blitzbild.Core.Updates;

namespace Blitzbild.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        App.LaunchOptions = AppLaunchOptions.Parse(args);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            AppDiagnostics.Error(
                "Absturz",
                $"Unbehandelte Ausnahme (Terminating={e.IsTerminating})",
                ex is null ? e.ExceptionObject?.ToString() : null,
                ex);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppDiagnostics.Error(
                "Hintergrund-Task",
                "Unbeachtete Task-Ausnahme abgefangen",
                exception: e.Exception);
        };

        AppDiagnostics.Info(
            "App",
            $"Blitzbild gestartet (Version {AppVersionProvider.GetCurrentVersion()})",
            $"Software-Rendering: {(App.LaunchOptions.SoftwareRender ? "Aktiv" : "Aus")}");

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var softwareRender = App.LaunchOptions.SoftwareRender;
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new Win32PlatformOptions
            {
                RenderingMode = softwareRender
                    ? [Win32RenderingMode.Software]
                    : [Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software],
                CompositionMode = softwareRender
                    ? [Win32CompositionMode.RedirectionSurface]
                    : [Win32CompositionMode.WinUIComposition, Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface]
            })
            .LogToTrace();
    }
}
