using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Blitzbild.Ai;
using Blitzbild.App.ViewModels;
using Blitzbild.Core.Diagnostics;
using Blitzbild.Core.Persistence;
using Blitzbild.Vision;

namespace Blitzbild.App.Views;

public partial class ProviderSettingsWindow : Window
{
    private const string GoogleAiStudioApiKeyUrl = "https://aistudio.google.com/apikey";
    private const string OllamaDownloadUrl = "https://ollama.com/download";
    private const string LmStudioUrl = "https://lmstudio.ai";

    private readonly AiSettingsStore _settingsStore = new();
    private readonly ISecretStore _secretStore = new DpapiSecretStore();
    private readonly PhotoReviewService _reviewService = new();
    private readonly Action<AppThemeMode>? _onThemeChanged;
    private readonly Action<bool>? _onDynamicColorsChanged;
    private readonly UpdateViewModel? _updater;
    private readonly Action? _onOpenDiagnostics;
    private readonly OnnxModelManager _onnxModelManager = new();

    private AiSettings _settings = new();
    private string _selectedProviderTab = "Gemini";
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
        Action? onOpenDiagnostics = null,
        OnnxModelManager? onnxModelManager = null) : this()
    {
        _settingsStore = settingsStore;
        _secretStore = secretStore;
        _settings = _settingsStore.Load();
        _selectedProviderTab = initialProvider switch
        {
            AiProvider.Ollama => "Ollama",
            AiProvider.LmStudio => "LmStudio",
            _ => "Gemini"
        };
        _themeMode = initialTheme;
        _onThemeChanged = onThemeChanged;
        _useDynamicColors = initialDynamicColors;
        _onDynamicColorsChanged = onDynamicColorsChanged;
        _updater = updater;
        _onOpenDiagnostics = onOpenDiagnostics;
        if (onnxModelManager is not null)
        {
            _onnxModelManager = onnxModelManager;
        }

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
            LoadAllProviderSettings();
            UpdateProviderTabUi();
        };
    }

    private void LoadAllProviderSettings()
    {
        LoadModelCombo(GeminiModelCombo, AiProvider.Gemini);
        LoadModelCombo(OllamaModelCombo, AiProvider.Ollama);
        LoadModelCombo(LmStudioModelCombo, AiProvider.LmStudio);

        OllamaUrlBox.Text = _settings.GetBaseUrl(AiProvider.Ollama);
        LmStudioUrlBox.Text = _settings.GetBaseUrl(AiProvider.LmStudio);

        var key = _secretStore.ReadKey(AiProvider.Gemini);
        var hasKey = !string.IsNullOrWhiteSpace(key);
        DeleteKeyButton.IsVisible = hasKey;
        ApiKeyGuideExpander.IsExpanded = !hasKey;
        SecretBox.Text = string.Empty;

        RefreshOnnxStatus();

        StatusText.Text = hasKey
            ? "Google Gemini eingerichtet · lokale Modi (Ollama / LM Studio / ONNX) verfügbar"
            : "Kein Gemini-Schlüssel hinterlegt · kostenlose lokale Modi sofort nutzbar";
    }

    private void LoadModelCombo(ComboBox combo, AiProvider provider)
    {
        var models = provider.StableModels().ToList();
        var configured = _settings.GetModel(provider);
        if (!models.Contains(configured, StringComparer.Ordinal))
        {
            models.Insert(0, configured);
        }

        combo.ItemsSource = models;
        combo.SelectedItem = configured;
        combo.Text = configured;
    }

    private void RefreshOnnxStatus()
    {
        var allPresent = _onnxModelManager.AreAllModelsPresent();
        var missing = _onnxModelManager.GetMissingModels();
        var approxMb = Math.Round(missing.Sum(m => m.ApproximateBytes) / (1024.0 * 1024.0), 1);

        OnnxStatusText.Text = allPresent
            ? "Alle 4 lokalen ONNX-Modelle installiert (100 % offline einsatzbereit)"
            : $"{4 - missing.Count} von 4 Modellen installiert (~{approxMb:0.0} MB fehlen noch)";
        OnnxPathText.Text = $"Speicherort: {_onnxModelManager.ModelsDirectory}";
    }

    private void ProviderTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            _selectedProviderTab = tag;
            UpdateProviderTabUi();
        }
    }

    private void UpdateProviderTabUi()
    {
        SetActive(BtnProviderGemini, _selectedProviderTab == "Gemini");
        SetActive(BtnProviderOllama, _selectedProviderTab == "Ollama");
        SetActive(BtnProviderLmStudio, _selectedProviderTab == "LmStudio");
        SetActive(BtnProviderOnnx, _selectedProviderTab == "Onnx");

        GeminiPanel.IsVisible = _selectedProviderTab == "Gemini";
        OllamaPanel.IsVisible = _selectedProviderTab == "Ollama";
        LmStudioPanel.IsVisible = _selectedProviderTab == "LmStudio";
        OnnxPanel.IsVisible = _selectedProviderTab == "Onnx";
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

        await FetchProviderModelsAsync(AiProvider.Gemini, AiSettings.DefaultGeminiBaseUrl, apiKey, GeminiModelCombo, FetchModelsButton);
    }

    private async void FetchOllamaModels_Click(object? sender, RoutedEventArgs e)
    {
        var baseUrl = string.IsNullOrWhiteSpace(OllamaUrlBox.Text)
            ? AiSettings.DefaultOllamaBaseUrl
            : OllamaUrlBox.Text.Trim();
        await FetchProviderModelsAsync(AiProvider.Ollama, baseUrl, null, OllamaModelCombo, FetchOllamaModelsButton);
    }

    private async void FetchLmStudioModels_Click(object? sender, RoutedEventArgs e)
    {
        var baseUrl = string.IsNullOrWhiteSpace(LmStudioUrlBox.Text)
            ? AiSettings.DefaultLmStudioBaseUrl
            : LmStudioUrlBox.Text.Trim();
        await FetchProviderModelsAsync(AiProvider.LmStudio, baseUrl, null, LmStudioModelCombo, FetchLmStudioModelsButton);
    }

    private async Task FetchProviderModelsAsync(
        AiProvider provider,
        string baseUrl,
        string? apiKey,
        ComboBox combo,
        Button triggerButton)
    {
        _verifyCts?.Cancel();
        _verifyCts?.Dispose();
        var cts = new CancellationTokenSource();
        _verifyCts = cts;

        triggerButton.IsEnabled = false;
        StatusText.Text = $"Lade {provider.DisplayName()}-Modelle …";

        try
        {
            var models = await _reviewService.FetchAvailableModelsAsync(
                provider,
                baseUrl,
                apiKey,
                cts.Token);

            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (models.Count > 0)
            {
                var current = GetSelectedModel(combo, provider);
                var list = models.ToList();
                combo.ItemsSource = list;
                var nextSelection = list.Contains(current, StringComparer.Ordinal) ? current : list[0];
                combo.SelectedItem = nextSelection;
                combo.Text = nextSelection;
                StatusText.Text = $"{list.Count} {provider.DisplayName()}-Modell(e) geladen";
            }
            else
            {
                StatusText.Text = $"Keine {provider.DisplayName()}-Modelle gefunden.";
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
            triggerButton.IsEnabled = true;
        }
    }

    private string GetSelectedModel(ComboBox combo, AiProvider provider)
    {
        var typed = combo.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(typed))
        {
            return typed;
        }

        return combo.SelectedItem as string ?? _settings.GetModel(provider);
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

            _settings.SetModel(AiProvider.Gemini, GetSelectedModel(GeminiModelCombo, AiProvider.Gemini));
            _settings.SetModel(AiProvider.Ollama, GetSelectedModel(OllamaModelCombo, AiProvider.Ollama));
            _settings.SetModel(AiProvider.LmStudio, GetSelectedModel(LmStudioModelCombo, AiProvider.LmStudio));

            _settings.SetBaseUrl(AiProvider.Ollama, OllamaUrlBox.Text);
            _settings.SetBaseUrl(AiProvider.LmStudio, LmStudioUrlBox.Text);

            if (_selectedProviderTab == "Ollama")
            {
                _settings.PreferredLlmProvider = AiProvider.Ollama;
            }
            else if (_selectedProviderTab == "LmStudio")
            {
                _settings.PreferredLlmProvider = AiProvider.LmStudio;
            }
            else if (_selectedProviderTab == "Gemini")
            {
                _settings.PreferredLlmProvider = AiProvider.Gemini;
            }

            _settingsStore.Save(_settings);

            var hasKey = !string.IsNullOrWhiteSpace(_secretStore.ReadKey(AiProvider.Gemini));
            DeleteKeyButton.IsVisible = hasKey;
            if (hasKey)
            {
                ApiKeyGuideExpander.IsExpanded = false;
            }

            StatusText.Text = _selectedProviderTab switch
            {
                "Ollama" => $"Gespeichert · Ollama ({_settings.GetModel(AiProvider.Ollama)})",
                "LmStudio" => $"Gespeichert · LM Studio ({_settings.GetModel(AiProvider.LmStudio)})",
                "Onnx" => "Einstellungen gespeichert · ONNX bereit (Strg+2)",
                _ => hasKey
                    ? $"Gespeichert · Gemini ({_settings.GetModel(AiProvider.Gemini)})"
                    : "Gespeichert · lokale Modi & Gemini-Modell aktualisiert"
            };
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Speichern fehlgeschlagen: {ex.Message}";
        }
    }

    private async void DownloadOnnxModels_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new ModelDownloadDialogWindow(_onnxModelManager);
        await dialog.ShowDialog<ModelSetupChoice>(this);
        RefreshOnnxStatus();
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

    private void OpenAiStudio_Click(object? sender, RoutedEventArgs e) =>
        OpenExternalUrl(GoogleAiStudioApiKeyUrl, "Google AI Studio im Browser geöffnet.");

    private async void CopyAiStudioUrl_Click(object? sender, RoutedEventArgs e) =>
        await CopyTextAsync(GoogleAiStudioApiKeyUrl, "Link zu Google AI Studio in die Zwischenablage kopiert.");

    private void OpenOllamaDownload_Click(object? sender, RoutedEventArgs e) =>
        OpenExternalUrl(OllamaDownloadUrl, "Ollama-Downloadseite im Browser geöffnet.");

    private async void CopyOllamaPullCommand_Click(object? sender, RoutedEventArgs e) =>
        await CopyTextAsync("ollama pull gemma4:12b", "Terminal-Befehl „ollama pull gemma4:12b“ in die Zwischenablage kopiert.");

    private void OpenLmStudioWebsite_Click(object? sender, RoutedEventArgs e) =>
        OpenExternalUrl(LmStudioUrl, "LM Studio Webseite im Browser geöffnet.");

    private void OpenExternalUrl(string url, string statusMessage)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            StatusText.Text = statusMessage;
        }
        catch (Exception ex)
        {
            AppDiagnostics.Warning("Einstellungen", $"URL '{url}' konnte nicht geöffnet werden.", exception: ex);
            StatusText.Text = $"Browser konnte nicht geöffnet werden: {ex.Message}";
        }
    }

    private async Task CopyTextAsync(string text, string statusMessage)
    {
        try
        {
            if (Clipboard is not null)
            {
                await Clipboard.SetTextAsync(text);
                StatusText.Text = statusMessage;
            }
            else
            {
                StatusText.Text = "Zwischenablage nicht verfügbar.";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Kopieren fehlgeschlagen: {ex.Message}";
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
