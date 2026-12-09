using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Blitzbild.Core.Persistence;
using FluentAvalonia.Styling;

namespace Blitzbild.App.Services;

public static class DynamicThemeService
{
    private static readonly Color WindowsDefaultBlue = Color.Parse("#FF0078D4");
    private static readonly Color StaticFallbackRed = Color.Parse("#FFD64F3D");

    private static Application? _app;
    private static IPlatformSettings? _platformSettings;
    private static bool _useDynamicColors = true;

    public static event Action? PaletteChanged;

    public static void Initialize(Application app)
    {
        if (ReferenceEquals(_app, app))
        {
            return;
        }

        _app = app;
        _app.ActualThemeVariantChanged += (_, _) => ApplyDynamicPalette();

        _platformSettings = app.PlatformSettings;
        if (_platformSettings is not null)
        {
            _platformSettings.ColorValuesChanged += OnPlatformColorValuesChanged;
        }
    }

    public static void Apply(Application app, AppThemeMode mode, bool useDynamicColors)
    {
        Initialize(app);
        _useDynamicColors = useDynamicColors;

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

        if (faTheme is not null)
        {
            faTheme.PreferUserAccentColor = useDynamicColors;
            faTheme.CustomAccentColor = useDynamicColors ? null : StaticFallbackRed;
        }

        ApplyDynamicPalette();
    }

    private static void OnPlatformColorValuesChanged(object? sender, PlatformColorValues e)
    {
        if (!_useDynamicColors)
        {
            return;
        }

        Dispatcher.UIThread.Post(ApplyDynamicPalette);
    }

    private static void ApplyDynamicPalette()
    {
        if (_app is null)
        {
            return;
        }

        var isDark = _app.ActualThemeVariant != ThemeVariant.Light;
        var accent = _useDynamicColors ? ResolveSystemAccentColor(_app) : StaticFallbackRed;

        // Ensure good contrast on dark/light surfaces for interactive controls & progress bars.
        var readableAccent = isDark
            ? Blend(accent, Colors.White, 0.22)
            : Blend(accent, Colors.Black, 0.14);

        var accentSoft = Color.FromArgb((byte)(isDark ? 48 : 34), accent.R, accent.G, accent.B);
        var accentBorder = Color.FromArgb((byte)(isDark ? 190 : 175), readableAccent.R, readableAccent.G, readableAccent.B);

        Color surface;
        Color micaSurface;
        Color chrome;
        Color card;
        Color cardHover;
        Color border;
        Color mutedText;

        if (_useDynamicColors)
        {
            if (isDark)
            {
                surface = Blend(Color.Parse("#FF1A1A1E"), accent, 0.055);
                micaSurface = Color.FromArgb(0xD8, surface.R, surface.G, surface.B);
                chrome = Blend(Color.Parse("#FF131317"), accent, 0.045);
                card = Blend(Color.Parse("#FF242429"), accent, 0.075);
                cardHover = Blend(Color.Parse("#FF2D2D34"), accent, 0.11);
                border = Blend(Color.Parse("#FF33333B"), accent, 0.12);
                mutedText = Blend(Color.Parse("#FFA6A6B2"), accent, 0.10);
            }
            else
            {
                surface = Blend(Color.Parse("#FFF4F4F7"), accent, 0.045);
                micaSurface = Color.FromArgb(0xD8, surface.R, surface.G, surface.B);
                chrome = Blend(Color.Parse("#FFEBEBF0"), accent, 0.06);
                card = Blend(Colors.White, accent, 0.03);
                cardHover = Blend(Color.Parse("#FFF5F5F9"), accent, 0.08);
                border = Blend(Color.Parse("#FFD2D2DA"), accent, 0.14);
                mutedText = Blend(Color.Parse("#FF585862"), accent, 0.08);
            }
        }
        else
        {
            if (isDark)
            {
                surface = Color.Parse("#FF1C1C1F");
                micaSurface = Color.Parse("#D81C1C1F");
                chrome = Color.Parse("#FF151517");
                card = Color.Parse("#FF26262A");
                cardHover = Color.Parse("#FF303036");
                border = Color.Parse("#FF34343A");
                mutedText = Color.Parse("#FFA8A8B2");
            }
            else
            {
                surface = Color.Parse("#FFF3F3F5");
                micaSurface = Color.Parse("#D8F3F3F5");
                chrome = Color.Parse("#FFEAEAEF");
                card = Colors.White;
                cardHover = Color.Parse("#FFF7F7FA");
                border = Color.Parse("#FFD6D6DC");
                mutedText = Color.Parse("#FF5C5C66");
            }
        }

        var res = _app.Resources;
        res["AppAccentBrush"] = new SolidColorBrush(readableAccent);
        res["AppAccentSoftBrush"] = new SolidColorBrush(accentSoft);
        res["AppAccentBorderBrush"] = new SolidColorBrush(accentBorder);
        res["AppSurfaceBrush"] = new SolidColorBrush(surface);
        res["AppMicaSurfaceBrush"] = new SolidColorBrush(micaSurface);
        res["AppChromeBrush"] = new SolidColorBrush(chrome);
        res["AppCardBrush"] = new SolidColorBrush(card);
        res["AppCardHoverBrush"] = new SolidColorBrush(cardHover);
        res["AppSubtleBorderBrush"] = new SolidColorBrush(border);
        res["AppMutedTextBrush"] = new SolidColorBrush(mutedText);

        PaletteChanged?.Invoke();
    }

    private static Color ResolveSystemAccentColor(Application app)
    {
        try
        {
            var colors = app.PlatformSettings?.GetColorValues();
            if (colors is { AccentColor1: var accent } && accent.A > 0)
            {
                return Color.FromArgb(255, accent.R, accent.G, accent.B);
            }
        }
        catch
        {
            // Fall through to resource lookup.
        }

        if (app.TryGetResource("SystemAccentColor", app.ActualThemeVariant, out var res) && res is Color c && c.A > 0)
        {
            return Color.FromArgb(255, c.R, c.G, c.B);
        }

        return WindowsDefaultBlue;
    }

    private static Color Blend(Color baseColor, Color tintColor, double tintRatio)
    {
        var t = Math.Clamp(tintRatio, 0.0, 1.0);
        var r = (byte)Math.Clamp(Math.Round(baseColor.R + (tintColor.R - baseColor.R) * t), 0, 255);
        var g = (byte)Math.Clamp(Math.Round(baseColor.G + (tintColor.G - baseColor.G) * t), 0, 255);
        var b = (byte)Math.Clamp(Math.Round(baseColor.B + (tintColor.B - baseColor.B) * t), 0, 255);
        return Color.FromArgb(baseColor.A, r, g, b);
    }
}
