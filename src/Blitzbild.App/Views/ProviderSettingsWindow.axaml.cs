using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Blitzbild.Ai;
using Blitzbild.App.ViewModels;
using Blitzbild.Core.Diagnostics;
using Blitzbild.Core.Persistence;

namespace Blitzbild.App.Views;

public partial class ProviderSettingsWindow : Window
{
    private const string GoogleAiStudioApiKeyUrl = "https://aistudio.google.com/apikey";

    private readonly AiSettingsStore _settingsStore = new();
    private readonly ISecretStore _secretStore = new DpapiSecretStore();
    private readonly PhotoReviewService _reviewService = new();
    private readonly Action<AppThemeMode>? _onThemeChanged;
    private readonly Action<bool>? _onDynamicColorsChanged;
    private readonly UpdateViewModel? _updater;
    private readonly Action? _onOpenDiagnostics;

    private AiSettings _settings = new();
    private AppThemeMode _themeMode = AppThemeMode.Dark;
    private bool _useDynamicColors = true;
    private CancellationTokenSource? _verifyCts;
    private bool _suppressAutoUpdateToggle;
    private bool _suppressDynamicColorsToggle;

    public ProviderSettingsWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Closed += (_, _) =>
        {
            if (_updater is not null)
            {
                _updater.PropertyChanged -= OnUpdaterPropertyChanged;
            }
            _verifyCts?.Cancel();
            _verifyCts?.Dispose();
            _reviewService.Dispose();
        };
    }

    public ProviderSettingsWindow(
        AiSettingsStore settingsStore,
        ISecretStore secretStore,
        AiProvider initialProvider = AiProvider.Gemini,
        AppThemeMode initialTheme = AppThemeMode.Dark,
        Action<AppThemeMode>? onThemeChanged = null,
        bool initialDynamicColors = true,
        Action<bool>? onDynamicColorsChanged = null,
        UpdateViewModel? updater = null,
        Action? onOpenDiagnostics = null) : this()
    {
        _ = initialProvider;
        _settingsStore = settingsStore;
        _secretStore = secretStore;
        _settings = _settingsStore.Load();
        _themeMode = initialTheme;
        _onThemeChanged = onThemeChanged;
        _useDynamicColors = initialDynamicColors;
        _onDynamicColorsChanged = onDynamicColorsChanged;
        _updater = updater;
        _onOpenDiagnostics = onOpenDiagnostics;
        OpenDiagnosticsButton.IsVisible = onOpenDiagnostics is not null;

        if (_updater is not null)
        {
            _updater.PropertyChanged += OnUpdaterPropertyChanged;
        }

        Opened += (_, _) =>
        {
            UpdateThemeButtons();
            _suppressDynamicColorsToggle = true;
            DynamicColorsToggle.IsChecked = _useDynamicColors;
            _suppressDynamicColorsToggle = false;

            RefreshUpdateSection();
            LoadGeminiSettings();
        };
    }

    private void LoadGeminiSettings()
    {
        var models = AiProvider.Gemini.StableModels().ToList();
        var configured = _settings.GetModel(AiProvider.Gemini);
        if (!models.Contains(configured, StringComparer.Ordinal))
        {
            models.Insert(0, configured);
        }

        GeminiModelCombo.ItemsSource = models;
        GeminiModelCombo.SelectedItem = configured;
        GeminiModelCombo.Text = configured;

        var key = _secretStore.ReadKey(AiProvider.Gemini);
        var hasKey = !string.IsNullOrWhiteSpace(key);
        DeleteKeyButton.IsVisible = hasKey;
        ApiKeyGuideExpander.IsExpanded = !hasKey;
        SecretBox.Text = string.Empty;
        StatusText.Text = hasKey
            ? "Google Gemini eingerichtet"
            : "Kein Gemini-API-Schlüssel hinterlegt";
    }

    private async void FetchGeminiModels_Click(object? sender, RoutedEventArgs e)
    {
        var pendingKey = SecretBox.Text?.Trim();
        var apiKey = !string.IsNullOrEmpty(pendingKey) ? pendingKey : _secretStore.ReadKey(AiProvider.Gemini);

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            StatusText.Text = "Bitte zuerst einen Gemini-API-Schlüssel eingeben.";
            return;
        }

        _verifyCts?.Cancel();
        _verifyCts?.Dispose();
        var cts = new CancellationTokenSource();
        _verifyCts = cts;

        FetchModelsButton.IsEnabled = false;
        StatusText.Text = "Lade verfügbare Gemini-Modelle …";

        try
        {
            var models = await _reviewService.FetchAvailableModelsAsync(
                AiProvider.Gemini,
                AiSettings.DefaultGeminiBaseUrl,
                apiKey,
                cts.Token);

            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (models.Count > 0)
            {
                var current = GetSelectedGeminiModel();
                var list = models.ToList();
                GeminiModelCombo.ItemsSource = list;
                var nextSelection = list.Contains(current, StringComparer.Ordinal) ? current : list[0];
                GeminiModelCombo.SelectedItem = nextSelection;
                GeminiModelCombo.Text = nextSelection;
                StatusText.Text = $"{list.Count} Gemini-Modell(e) geladen";
            }
            else
            {
                StatusText.Text = "Keine kompatiblen Gemini-Modelle in Antwort gefunden.";
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore superseded fetch.
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                StatusText.Text = ex.Message;
            }
        }
        finally
        {
            FetchModelsButton.IsEnabled = true;
        }
    }

    private string GetSelectedGeminiModel()
    {
        var typed = GeminiModelCombo.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(typed))
        {
            return typed;
        }

        return GeminiModelCombo.SelectedItem as string ?? _settings.GetModel(AiProvider.Gemini);
    }

    private void DeleteKey_Click(object? sender, RoutedEventArgs e)
    {
        _secretStore.DeleteKey(AiProvider.Gemini);
        DeleteKeyButton.IsVisible = false;
        ApiKeyGuideExpander.IsExpanded = true;
        SecretBox.Text = string.Empty;
        StatusText.Text = "Gemini-API-Schlüssel entfernt";
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var newSecret = SecretBox.Text?.Trim();
            if (!string.IsNullOrEmpty(newSecret))
            {
                _secretStore.WriteKey(AiProvider.Gemini, newSecret);
                SecretBox.Text = string.Empty;
            }

            _settings.SetModel(AiProvider.Gemini, GetSelectedGeminiModel());
            _settingsStore.Save(_settings);

            var hasKey = !string.IsNullOrWhiteSpace(_secretStore.ReadKey(AiProvider.Gemini));
            DeleteKeyButton.IsVisible = hasKey;
            if (hasKey)
            {
                ApiKeyGuideExpander.IsExpanded = false;
            }
            StatusText.Text = hasKey
                ? $"Gespeichert · {_settings.GetModel(AiProvider.Gemini)}"
                : "Gespeichert · noch kein Gemini-Schlüssel hinterlegt";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Speichern fehlgeschlagen: {ex.Message}";
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private void ThemeTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<AppThemeMode>(tag, out var mode))
        {
            _themeMode = mode;
            UpdateThemeButtons();
            _onThemeChanged?.Invoke(mode);
        }
    }

    private void DynamicColorsToggle_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressDynamicColorsToggle)
        {
            return;
        }

        _useDynamicColors = DynamicColorsToggle.IsChecked == true;
        _onDynamicColorsChanged?.Invoke(_useDynamicColors);
    }

    private void UpdateThemeButtons()
    {
        SetActive(BtnThemeDark, _themeMode == AppThemeMode.Dark);
        SetActive(BtnThemeLight, _themeMode == AppThemeMode.Light);
        SetActive(BtnThemeSystem, _themeMode == AppThemeMode.System);
    }

    private void OnUpdaterPropertyChanged(object? sender, PropertyChangedEventArgs e) => RefreshUpdateSection();

    private void RefreshUpdateSection()
    {
        if (_updater is null)
        {
            UpdatesSection.IsVisible = false;
            return;
        }

        UpdatesSection.IsVisible = true;
        UpdateVersionText.Text = _updater.IsSimulationMode
            ? $"{_updater.CurrentVersionText} (Testmodus)"
            : _updater.CurrentVersionText;
        UpdateStatusLabel.Text = _updater.SettingsStatusText;

        _suppressAutoUpdateToggle = true;
        AutoCheckUpdatesToggle.IsChecked = _updater.AutoCheckUpdates;
        _suppressAutoUpdateToggle = false;

        CheckUpdatesButton.IsEnabled = _updater.CanCheckNow;

        UpdateDownloadPanel.IsVisible = _updater.IsDownloading;
        UpdateProgressBar.Value = _updater.DownloadPercent;
        UpdateProgressLabel.Text = _updater.DownloadStatusText;

        InstallUpdateButton.IsVisible = _updater.HasAvailableUpdate;
        InstallUpdateButton.IsEnabled = _updater.CanStartDownload;
        OpenUpdateDetailsButton.IsVisible = _updater.HasAvailableUpdate;
        OpenGitHubReleaseButton.IsVisible = _updater.IsReadOnlyWarningVisible || _updater.HasAvailableUpdate;

        ResetSkippedVersionButton.IsVisible = _updater.HasSkippedVersion;
        ResetSkippedVersionButton.Content = _updater.HasSkippedVersion
            ? $"Übersprungene v{_updater.SkippedUpdateVersion} zurücksetzen"
            : string.Empty;
    }

    private async void CheckUpdates_Click(object? sender, RoutedEventArgs e)
    {
        if (_updater is not null)
        {
            await _updater.CheckForUpdatesManualAsync();
        }
    }

    private async void InstallUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (_updater is not null)
        {
            await _updater.DownloadAndInstallAsync();
        }
    }

    private void CancelUpdateDownload_Click(object? sender, RoutedEventArgs e) => _updater?.CancelDownload();

    private async void OpenUpdateDetails_Click(object? sender, RoutedEventArgs e)
    {
        if (_updater is null)
        {
            return;
        }

        var dialog = new UpdateDialogWindow(_updater);
        await dialog.ShowDialog(this);
    }

    private void OpenGitHubRelease_Click(object? sender, RoutedEventArgs e) => _updater?.OpenReleaseInBrowser();

    private void ResetSkippedVersion_Click(object? sender, RoutedEventArgs e) => _updater?.ResetSkippedVersion();

    private void AutoCheckUpdatesToggle_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressAutoUpdateToggle || _updater is null)
        {
            return;
        }

        _updater.AutoCheckUpdates = AutoCheckUpdatesToggle.IsChecked == true;
    }

    private static void SetActive(Button btn, bool active)
    {
        if (active)
        {
            if (!btn.Classes.Contains("active")) btn.Classes.Add("active");
        }
        else
        {
            btn.Classes.Remove("active");
        }
    }

    private void OpenAiStudio_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(GoogleAiStudioApiKeyUrl) { UseShellExecute = true });
            StatusText.Text = "Google AI Studio im Browser geöffnet.";
        }
        catch (Exception ex)
        {
            AppDiagnostics.Warning("Einstellungen", "Google AI Studio konnte nicht im Browser geöffnet werden.", exception: ex);
            StatusText.Text = $"Browser konnte nicht geöffnet werden: {ex.Message}";
        }
    }

    private async void CopyAiStudioUrl_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard is not null)
            {
                await Clipboard.SetTextAsync(GoogleAiStudioApiKeyUrl);
                StatusText.Text = "Link zu Google AI Studio in die Zwischenablage kopiert.";
            }
            else
            {
                StatusText.Text = "Zwischenablage nicht verfügbar.";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Link konnte nicht kopiert werden: {ex.Message}";
        }
    }

    private void OpenDiagnostics_Click(object? sender, RoutedEventArgs e) => _onOpenDiagnostics?.Invoke();

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
