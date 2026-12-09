using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Blitzbild.Core.Diagnostics;
using Blitzbild.Core.Updates;

namespace Blitzbild.App.Views;

public partial class DiagnosticsWindow : Window
{
    private readonly Func<DiagnosticSystemSnapshot>? _snapshotProvider;
    private readonly ObservableCollection<DiagnosticEntry> _visibleEntries = [];

    private DiagnosticLevel? _levelFilter;
    private string _searchQuery = string.Empty;
    private bool _closed;

    public DiagnosticsWindow()
    {
        InitializeComponent();
        LogItemsControl.ItemsSource = _visibleEntries;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        AppDiagnostics.Default.EntryAdded += OnEntryAdded;
        AppDiagnostics.Default.Cleared += OnStoreCleared;
        Opened += (_, _) => RefreshAll(scrollToEnd: true);
        Closed += (_, _) =>
        {
            _closed = true;
            AppDiagnostics.Default.EntryAdded -= OnEntryAdded;
            AppDiagnostics.Default.Cleared -= OnStoreCleared;
        };
    }

    public DiagnosticsWindow(Func<DiagnosticSystemSnapshot>? snapshotProvider) : this()
    {
        _snapshotProvider = snapshotProvider;
    }

    public void RefreshSnapshotAndEntries() => RefreshAll(scrollToEnd: AutoScrollCheck.IsChecked == true);

    private void RefreshAll(bool scrollToEnd)
    {
        if (_closed)
        {
            return;
        }

        UpdateSnapshotCard();

        var snapshot = AppDiagnostics.GetSnapshot();
        _visibleEntries.Clear();
        foreach (var entry in snapshot)
        {
            if (MatchesFilter(entry))
            {
                _visibleEntries.Add(entry);
            }
        }

        UpdateCounters(snapshot);
        EmptyStateText.IsVisible = _visibleEntries.Count == 0;

        if (scrollToEnd && _visibleEntries.Count > 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_closed)
                {
                    LogScrollViewer.ScrollToEnd();
                }
            }, DispatcherPriority.Background);
        }
    }

    private void UpdateSnapshotCard()
    {
        var info = _snapshotProvider?.Invoke() ??
                   DiagnosticSystemSnapshot.CreateEnvironmentFallback(
                       AppVersionProvider.GetCurrentVersion().ToString(),
                       App.LaunchOptions.SoftwareRender,
                       AppDiagnostics.Default.LogFilePath);

        SnapshotVersionText.Text = info.AppVersion;
        SnapshotOsText.Text = info.OsDescription;
        SnapshotRuntimeText.Text = $"{info.RuntimeVersion} ({info.ProcessArchitecture})";
        SnapshotRenderText.Text = info.SoftwareRender ? "Software-Rendering (aktiv)" : "Hardware-beschleunigt";
        SnapshotWorkspaceText.Text = $"{info.OpenTabsCount} Tabs · {info.LoadedPhotoCount} Fotos";
        SnapshotFolderText.Text = string.IsNullOrWhiteSpace(info.ActiveFolder) ? "Kein Ordner aktiv" : info.ActiveFolder;
        ToolTip.SetTip(SnapshotFolderText, info.ActiveFolder);
        SnapshotGeminiText.Text = string.IsNullOrWhiteSpace(info.AiModel)
            ? (info.HasGeminiApiKey ? "Key konfiguriert" : "Nicht konfiguriert")
            : $"{info.AiModel} · {(info.HasGeminiApiKey ? "Key aktiv" : "kein Key")}";
        SnapshotLogPathText.Text = info.LogFilePath;
        ToolTip.SetTip(SnapshotLogPathText, info.LogFilePath);
    }

    private void UpdateCounters(IReadOnlyList<DiagnosticEntry> allEntries)
    {
        var errors = 0;
        var warnings = 0;
        foreach (var entry in allEntries)
        {
            if (entry.Level == DiagnosticLevel.Error)
            {
                errors++;
            }
            else if (entry.Level == DiagnosticLevel.Warning)
            {
                warnings++;
            }
        }

        ErrorCountText.Text = errors == 1 ? "1 Fehler" : $"{errors} Fehler";
        WarningCountText.Text = warnings == 1 ? "1 Warnung" : $"{warnings} Warnungen";
        TotalCountText.Text = allEntries.Count == 1 ? "1 Eintrag" : $"{allEntries.Count} Einträge";
    }

    private bool MatchesFilter(DiagnosticEntry entry)
    {
        if (_levelFilter is { } level && entry.Level != level)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_searchQuery))
        {
            return true;
        }

        return entry.Category.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)
            || entry.Message.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)
            || (entry.Details?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void OnEntryAdded(DiagnosticEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed)
            {
                return;
            }

            if (MatchesFilter(entry))
            {
                _visibleEntries.Add(entry);
                EmptyStateText.IsVisible = false;
                if (AutoScrollCheck.IsChecked == true)
                {
                    LogScrollViewer.ScrollToEnd();
                }
            }

            UpdateCounters(AppDiagnostics.GetSnapshot());
        });
    }

    private void OnStoreCleared()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed)
            {
                return;
            }

            _visibleEntries.Clear();
            EmptyStateText.IsVisible = true;
            UpdateCounters(Array.Empty<DiagnosticEntry>());
            ActionStatusText.Text = "Protokoll geleert.";
        });
    }

    private void SetFilter(DiagnosticLevel? level)
    {
        _levelFilter = level;
        SetActive(FilterAllButton, level is null);
        SetActive(FilterErrorButton, level == DiagnosticLevel.Error);
        SetActive(FilterWarningButton, level == DiagnosticLevel.Warning);
        SetActive(FilterInfoButton, level == DiagnosticLevel.Info);
        RefreshAll(scrollToEnd: false);
    }

    private void FilterAll_Click(object? sender, RoutedEventArgs e) => SetFilter(null);
    private void FilterError_Click(object? sender, RoutedEventArgs e) => SetFilter(DiagnosticLevel.Error);
    private void FilterWarning_Click(object? sender, RoutedEventArgs e) => SetFilter(DiagnosticLevel.Warning);
    private void FilterInfo_Click(object? sender, RoutedEventArgs e) => SetFilter(DiagnosticLevel.Info);

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        _searchQuery = SearchBox.Text?.Trim() ?? string.Empty;
        RefreshAll(scrollToEnd: false);
    }

    private async void CopyReport_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var snapshot = _snapshotProvider?.Invoke() ??
                           DiagnosticSystemSnapshot.CreateEnvironmentFallback(
                               AppVersionProvider.GetCurrentVersion().ToString(),
                               App.LaunchOptions.SoftwareRender,
                               AppDiagnostics.Default.LogFilePath);

            var report = AppDiagnostics.Default.FormatReport(snapshot);
            if (Clipboard is not null)
            {
                await Clipboard.SetTextAsync(report);
                ActionStatusText.Text = "Diagnose-Bericht in Zwischenablage kopiert.";
            }
            else
            {
                ActionStatusText.Text = "Zwischenablage nicht verfügbar.";
            }
        }
        catch (Exception ex)
        {
            ActionStatusText.Text = $"Kopieren fehlgeschlagen: {ex.Message}";
        }
    }

    private void OpenLogFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dir = AppDiagnostics.Default.LogDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            ActionStatusText.Text = "Log-Ordner geöffnet.";
        }
        catch (Exception ex)
        {
            ActionStatusText.Text = $"Ordner konnte nicht geöffnet werden: {ex.Message}";
        }
    }

    private void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        RefreshAll(scrollToEnd: AutoScrollCheck.IsChecked == true);
        ActionStatusText.Text = "Aktualisiert.";
    }

    private void Clear_Click(object? sender, RoutedEventArgs e) => AppDiagnostics.Clear();

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private static void SetActive(Button btn, bool active)
    {
        if (active)
        {
            if (!btn.Classes.Contains("active"))
            {
                btn.Classes.Add("active");
            }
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
