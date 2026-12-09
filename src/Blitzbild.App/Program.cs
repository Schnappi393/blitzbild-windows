using Avalonia;

namespace Blitzbild.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        App.LaunchOptions = AppLaunchOptions.Parse(args);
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
