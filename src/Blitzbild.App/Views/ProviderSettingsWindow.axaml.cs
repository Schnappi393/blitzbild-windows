using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Blitzbild.Ai;
using Blitzbild.App.ViewModels;
using Blitzbild.Core.Persistence;

namespace Blitzbild.App.Views;

public partial class ProviderSettingsWindow : Window
{
    private readonly AiSettingsStore _settingsStore = new();
    private readonly ISecretStore _secretStore = new DpapiSecretStore();
    private readonly PhotoReviewService _reviewService = new();
    private readonly Action<AppThemeMode>? _onThemeChanged;
    private readonly UpdateViewModel? _updater;

    private AiSettings _settings = new();
    private AiProvider _provider = AiProvider.OpenAi;
    private AppThemeMode _themeMode = AppThemeMode.Dark;
    private CancellationTokenSource? _verifyCts;
    private bool _suppressAutoUpdateToggle;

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
        AiProvider initialProvider = AiProvider.OpenAi,
        AppThemeMode initialTheme = AppThemeMode.Dark,
        Action<AppThemeMode>? onThemeChanged = null,
        UpdateViewModel? updater = null) : this()
    {
        _settingsStore = settingsStore;
        _secretStore = secretStore;
        _settings = _settingsStore.Load();
        _provider = initialProvider;
        _themeMode = initialTheme;
        _onThemeChanged = onThemeChanged;
        _updater = updater;

        if (_updater is not null)
        {
            _updater.PropertyChanged += OnUpdaterPropertyChanged;
        }

        Opened += (_, _) =>
        {
            UpdateThemeButtons();
            RefreshUpdateSection();
            SelectProvider(_provider);
        };
    }

    private void OnUpdaterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshUpdateSection();
    }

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

    private void CancelUpdateDownload_Click(object? sender, RoutedEventArgs e)
    {
        _updater?.CancelDownload();
    }

    private async void OpenUpdateDetails_Click(object? sender, RoutedEventArgs e)
    {
        if (_updater is null)
        {
            return;
        }

        var dialog = new UpdateDialogWindow(_updater);
        await dialog.ShowDialog(this);
    }

    private void OpenGitHubRelease_Click(object? sender, RoutedEventArgs e)
    {
        _updater?.OpenReleaseInBrowser();
    }

    private void ResetSkippedVersion_Click(object? sender, RoutedEventArgs e)
    {
        _updater?.ResetSkippedVersion();
    }

    private void AutoCheckUpdatesToggle_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressAutoUpdateToggle || _updater is null)
        {
            return;
        }

        _updater.AutoCheckUpdates = AutoCheckUpdatesToggle.IsChecked == true;
    }

    private void ProviderTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<AiProvider>(tag, out var provider))
        {
            SelectProvider(provider);
        }
    }

    private void SelectProvider(AiProvider provider)
    {
        _verifyCts?.Cancel();
        _verifyCts?.Dispose();
        _verifyCts = null;

        _provider = provider;
        UpdateTabHighlight();

        var isLocal = provider.IsLocal();
        LocalSection.IsVisible = isLocal;
        CloudSection.IsVisible = !isLocal;
        SecretBox.Text = string.Empty;
        LocalModelsPickerPanel.IsVisible = false;

        if (isLocal)
        {
            BaseUrlBox.Text = _settings.GetBaseUrl(provider);
            LocalModelBox.Watermark = provider.DefaultModel();
            LocalModelBox.Text = _settings.GetModel(provider);
            LocalHintText.Text = provider == AiProvider.LmStudio
                ? "Starte in LM Studio ein Vision-Modell und den lokalen Server (Standard: Port 1234)."
                : "Starte Ollama mit einem Vision-Modell (Standard: Port 11434, z. B. qwen2.5vl:7b).";
            StatusText.Text = $"Lokaler Server · {_settings.GetBaseUrl(provider)}";
        }
        else
        {
            var models = provider.StableModels().ToList();
            var configured = _settings.GetModel(provider);
            if (!models.Contains(configured, StringComparer.Ordinal))
            {
                models.Insert(0, configured);
            }

            CloudModelCombo.ItemsSource = models;
            CloudModelCombo.SelectedItem = configured;

            var key = _secretStore.ReadKey(provider);
            var hasKey = !string.IsNullOrWhiteSpace(key);
            DeleteKeyButton.IsVisible = hasKey;
            StatusText.Text = hasKey
                ? "API-Schlüssel eingerichtet"
                : $"Kein {provider.DisplayName()}-Schlüssel hinterlegt";

            if (hasKey)
            {
                _ = VerifyCloudModelsAsync(provider, key!);
            }
        }
    }

    private async Task VerifyCloudModelsAsync(AiProvider provider, string apiKey)
    {
        var cts = new CancellationTokenSource();
        _verifyCts = cts;

        try
        {
            var verified = await _reviewService.FetchAvailableModelsAsync(
                provider,
                _settings.GetBaseUrl(provider),
                apiKey,
                cts.Token);

            if (cts.IsCancellationRequested || _provider != provider)
            {
                return;
            }

            if (verified.Count > 0)
            {
                var current = CloudModelCombo.SelectedItem as string ?? _settings.GetModel(provider);
                CloudModelCombo.ItemsSource = verified.ToList();
                CloudModelCombo.SelectedItem = verified.Contains(current, StringComparer.Ordinal) ? current : verified[0];
                StatusText.Text = $"API geprüft · {verified.Count} stabile Bildmodelle";
            }
            else
            {
                StatusText.Text = "API geprüft · keine bekannten stabilen Modelle in Antwort";
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore superseded verification.
        }
        catch
        {
            if (!cts.IsCancellationRequested && _provider == provider)
            {
                StatusText.Text = "Modellliste nicht verifiziert · empfohlene Modelle angezeigt";
            }
        }
    }

    private async void FetchLocalModels_Click(object? sender, RoutedEventArgs e)
    {
        var provider = _provider;
        if (!provider.IsLocal())
        {
            return;
        }

        var url = BaseUrlBox.Text?.Trim() ?? _settings.GetBaseUrl(provider);
        StatusText.Text = $"Frage {provider.DisplayName()} ab …";
        FetchModelsButton.IsEnabled = false;

        try
        {
            var models = await _reviewService.FetchAvailableModelsAsync(provider, url, null);
            if (_provider != provider)
            {
                return;
            }

            if (models.Count > 0)
            {
                LocalModelsCombo.ItemsSource = models;
                LocalModelsPickerPanel.IsVisible = true;
                StatusText.Text = $"{models.Count} Modell(e) gefunden – wähle ein Vision-Modell.";
            }
            else
            {
                LocalModelsPickerPanel.IsVisible = false;
                StatusText.Text = "Kein Modell geladen.";
            }
        }
        catch (Exception ex)
        {
            if (_provider == provider)
            {
                LocalModelsPickerPanel.IsVisible = false;
                StatusText.Text = ex.Message;
            }
        }
        finally
        {
            FetchModelsButton.IsEnabled = true;
        }
    }

    private void LocalModelsCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (LocalModelsCombo.SelectedItem is string id && !string.IsNullOrWhiteSpace(id))
        {
            LocalModelBox.Text = id;
        }
    }

    private void DeleteKey_Click(object? sender, RoutedEventArgs e)
    {
        if (_provider.RequiresApiKey())
        {
            _secretStore.DeleteKey(_provider);
            DeleteKeyButton.IsVisible = false;
            SecretBox.Text = string.Empty;
            StatusText.Text = $"{_provider.DisplayName()}-Schlüssel entfernt";
        }
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_provider.IsLocal())
            {
                _settings.SetBaseUrl(_provider, BaseUrlBox.Text);
                _settings.SetModel(_provider, LocalModelBox.Text);
                _settingsStore.Save(_settings);
                StatusText.Text = $"Gespeichert · {_settings.GetBaseUrl(_provider)}";
            }
            else
            {
                var newSecret = SecretBox.Text?.Trim();
                if (!string.IsNullOrEmpty(newSecret))
                {
                    _secretStore.WriteKey(_provider, newSecret);
                    SecretBox.Text = string.Empty;
                }

                if (CloudModelCombo.SelectedItem is string selectedModel)
                {
                    _settings.SetModel(_provider, selectedModel);
                }

                _settingsStore.Save(_settings);
                var hasKey = !string.IsNullOrWhiteSpace(_secretStore.ReadKey(_provider));
                DeleteKeyButton.IsVisible = hasKey;
                StatusText.Text = hasKey
                    ? "Gespeichert · API-Schlüssel eingerichtet"
                    : "Gespeichert · noch kein Schlüssel hinterlegt";

                if (!string.IsNullOrEmpty(newSecret))
                {
                    _ = VerifyCloudModelsAsync(_provider, newSecret);
                }
            }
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

    private void UpdateThemeButtons()
    {
        SetActive(BtnThemeDark, _themeMode == AppThemeMode.Dark);
        SetActive(BtnThemeLight, _themeMode == AppThemeMode.Light);
        SetActive(BtnThemeSystem, _themeMode == AppThemeMode.System);
    }

    private void UpdateTabHighlight()
    {
        SetActive(BtnOpenAi, _provider == AiProvider.OpenAi);
        SetActive(BtnClaude, _provider == AiProvider.Claude);
        SetActive(BtnLmStudio, _provider == AiProvider.LmStudio);
        SetActive(BtnOllama, _provider == AiProvider.Ollama);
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

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
