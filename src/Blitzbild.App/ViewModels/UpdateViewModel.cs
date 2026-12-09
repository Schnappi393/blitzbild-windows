using System.Globalization;
using Avalonia.Threading;
using Blitzbild.Core.Diagnostics;
using Blitzbild.Core.Persistence;
using Blitzbild.Core.Updates;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentAvalonia.UI.Controls;

namespace Blitzbild.App.ViewModels;

public sealed partial class UpdateViewModel : ObservableObject, IDisposable
{
    private static readonly CultureInfo DeCulture = CultureInfo.GetCultureInfo("de-DE");

    private readonly IUpdateService _updateService;
    private readonly AppPreferences _preferences;
    private readonly Action _savePreferences;
    private readonly string _appDirectory;
    private CancellationTokenSource? _checkCts;
    private CancellationTokenSource? _downloadCts;
    private bool _disposed;

    public UpdateViewModel(
        IUpdateService updateService,
        AppPreferences preferences,
        Action savePreferences,
        SemVer? currentVersion = null,
        string? appDirectory = null)
    {
        _updateService = updateService;
        _preferences = preferences;
        _savePreferences = savePreferences;
        CurrentVersion = currentVersion ?? AppVersionProvider.GetCurrentVersion();
        _appDirectory = string.IsNullOrWhiteSpace(appDirectory) ? AppContext.BaseDirectory : appDirectory;
        _autoCheckUpdates = preferences.AutoCheckUpdates;
        _skippedUpdateVersion = string.IsNullOrWhiteSpace(preferences.SkippedUpdateVersion)
            ? null
            : preferences.SkippedUpdateVersion.Trim();
        _settingsStatusText = IsSimulationMode
            ? "Testmodus aktiv (--simulate-update) · Demo-Update bereit."
            : UpdateRepositoryConfig.Default.IsConfigured
                ? $"Repository: {UpdateConfig.Owner}/{UpdateConfig.Repo}"
                : "GitHub-Repository noch nicht hinterlegt (UpdateConfig.cs).";
    }

    public SemVer CurrentVersion { get; }

    public string CurrentVersionText => $"Aktuelle Version: v{CurrentVersion}";

    public bool IsSimulationMode => _updateService.IsSimulation;

    public bool IsLiveCheckConfigured => IsSimulationMode || UpdateRepositoryConfig.Default.IsConfigured;

    [ObservableProperty]
    private bool _autoCheckUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSkippedVersion))]
    [NotifyPropertyChangedFor(nameof(SkippedVersionLabel))]
    private string? _skippedUpdateVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdate))]
    [NotifyPropertyChangedFor(nameof(CanStartDownload))]
    [NotifyPropertyChangedFor(nameof(UpdateHeadline))]
    [NotifyPropertyChangedFor(nameof(AssetInfoText))]
    [NotifyPropertyChangedFor(nameof(ReleasePageUrl))]
    [NotifyPropertyChangedFor(nameof(ReleaseNoteBlocks))]
    private UpdateReleaseInfo? _availableRelease;

    [ObservableProperty]
    private bool _isBannerOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReleaseNotesToggleLabel))]
    private bool _isReleaseNotesExpanded;

    [ObservableProperty]
    private string _bannerTitle = "Update verfügbar";

    [ObservableProperty]
    private string _bannerMessage = string.Empty;

    [ObservableProperty]
    private InfoBarSeverity _bannerSeverity = InfoBarSeverity.Informational;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckNow))]
    private bool _isChecking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartDownload))]
    [NotifyPropertyChangedFor(nameof(CanCheckNow))]
    private bool _isDownloading;

    [ObservableProperty]
    private double _downloadPercent;

    [ObservableProperty]
    private string _downloadStatusText = string.Empty;

    [ObservableProperty]
    private string _settingsStatusText;

    [ObservableProperty]
    private bool _isReadOnlyWarningVisible;

    [ObservableProperty]
    private string _readOnlyWarningText = string.Empty;

    public bool HasAvailableUpdate => AvailableRelease is not null;
    public bool CanCheckNow => !IsChecking && !IsDownloading;
    public bool CanStartDownload => AvailableRelease is not null && !IsDownloading;
    public bool HasSkippedVersion => !string.IsNullOrWhiteSpace(SkippedUpdateVersion);
    public string SkippedVersionLabel => HasSkippedVersion ? $"Übersprungene Version: v{SkippedUpdateVersion}" : string.Empty;
    public string ReleaseNotesToggleLabel => IsReleaseNotesExpanded ? "Hinweise ausblenden" : "Release Notes";

    public string UpdateHeadline => AvailableRelease is { } rel
        ? (rel.IsSimulated
            ? $"Neue Version v{rel.Version} verfügbar (Simulation)"
            : $"Neue Version v{rel.Version} verfügbar")
        : "Kein Update ausgewählt";

    public string AssetInfoText => AvailableRelease is { } rel
        ? FormatAssetInfo(rel)
        : string.Empty;

    public string ReleasePageUrl => AvailableRelease?.HtmlUrl ?? UpdateRepositoryConfig.Default.ReleasesPageUrl;

    public IReadOnlyList<ReleaseNoteBlock> ReleaseNoteBlocks => AvailableRelease is { } rel
        ? ReleaseNotesParser.Parse(rel.ReleaseNotesMarkdown)
        : [];

    public event Action<string>? RequestOpenUrl;
    public event Action? RequestOpenUpdateDialog;
    public event Action? RequestShutdownForUpdate;

    partial void OnAutoCheckUpdatesChanged(bool value)
    {
        if (_preferences.AutoCheckUpdates == value)
        {
            return;
        }

        _preferences.AutoCheckUpdates = value;
        _savePreferences();
    }

    public async Task CheckForUpdatesOnStartupAsync()
    {
        UpdateInstaller.CleanupOldTempUpdates();

        if (!AutoCheckUpdates && !IsSimulationMode)
        {
            return;
        }

        await RunCheckAsync(isManual: false);
    }

    [RelayCommand]
    public Task CheckForUpdatesManualAsync() => RunCheckAsync(isManual: true);

    private async Task RunCheckAsync(bool isManual)
    {
        if (_disposed || IsChecking || IsDownloading)
        {
            return;
        }

        _checkCts?.Cancel();
        _checkCts?.Dispose();
        var cts = new CancellationTokenSource();
        _checkCts = cts;

        IsChecking = true;
        if (isManual)
        {
            SettingsStatusText = "Prüfe GitHub Releases auf neue Version …";
        }

        try
        {
            var result = await _updateService.CheckForUpdateAsync(CurrentVersion, cts.Token);
            if (_disposed || cts.IsCancellationRequested)
            {
                return;
            }

            switch (result.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when result.Release is { } release:
                    AvailableRelease = release;
                    IsReadOnlyWarningVisible = false;
                    ReadOnlyWarningText = string.Empty;

                    var skipped = !IsSimulationMode &&
                                  !isManual &&
                                  string.Equals(SkippedUpdateVersion, release.Version.ToString(), StringComparison.OrdinalIgnoreCase);

                    AppDiagnostics.Info(
                        "Updater",
                        $"Update v{release.Version} gefunden (aktuell v{CurrentVersion}, übersprungen={skipped}, simulation={release.IsSimulated}).");

                    BannerSeverity = InfoBarSeverity.Informational;
                    BannerTitle = release.IsSimulated
                        ? $"Update v{release.Version} verfügbar (Simulation)"
                        : $"Blitzbild v{release.Version} ist verfügbar";
                    BannerMessage = $"Aktuell installiert: v{CurrentVersion}. {FormatAssetInfo(release)}";
                    SettingsStatusText = $"Update verfügbar: v{release.Version} (aktuell: v{CurrentVersion}).";

                    if (!skipped)
                    {
                        IsBannerOpen = true;
                    }
                    break;

                case UpdateCheckStatus.UpToDate:
                    AvailableRelease = null;
                    SettingsStatusText = $"Blitzbild ist aktuell (v{CurrentVersion}).";
                    if (isManual)
                    {
                        IsBannerOpen = false;
                    }
                    break;

                case UpdateCheckStatus.NotConfigured:
                    SettingsStatusText = isManual
                        ? "GitHub-Repository noch nicht konfiguriert (Owner/Repo in UpdateConfig.cs setzen). Test per --simulate-update möglich."
                        : "GitHub-Repository noch nicht konfiguriert.";
                    break;

                case UpdateCheckStatus.Offline:
                    if (isManual)
                    {
                        SettingsStatusText = result.Message ?? "Keine Verbindung zu GitHub (offline oder Zeitüberschreitung).";
                    }
                    break;

                case UpdateCheckStatus.RateLimited:
                    if (isManual)
                    {
                        SettingsStatusText = result.Message ?? "GitHub-API-Rate-Limit erreicht. Bitte später erneut versuchen.";
                    }
                    break;

                case UpdateCheckStatus.NoReleaseFound:
                    if (isManual)
                    {
                        SettingsStatusText = result.Message ?? "Noch kein Release auf GitHub veröffentlicht.";
                    }
                    break;

                default:
                    if (isManual)
                    {
                        SettingsStatusText = result.Message ?? "Update-Prüfung fehlgeschlagen.";
                    }
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore cancelled check.
        }
        catch (Exception ex)
        {
            if (isManual)
            {
                SettingsStatusText = $"Update-Prüfung fehlgeschlagen: {ex.Message}";
            }
        }
        finally
        {
            IsChecking = false;
        }
    }

    [RelayCommand]
    public async Task DownloadAndInstallAsync()
    {
        if (AvailableRelease is not { } release || IsDownloading)
        {
            return;
        }

        IsReadOnlyWarningVisible = false;
        ReadOnlyWarningText = string.Empty;

        // If installed under a write-protected location (e.g. C:\Program Files) and not running a setup executable or simulation:
        if (!release.IsSimulated &&
            release.AssetKind != UpdateAssetKind.InstallerExe &&
            !UpdateInstaller.CanWriteToDirectory(_appDirectory))
        {
            IsReadOnlyWarningVisible = true;
            ReadOnlyWarningText =
                "Der Programmordner ist schreibgeschützt (z. B. C:\\Program Files). " +
                "Bitte lade die neue Version direkt über die GitHub-Release-Seite herunter oder installiere das Setup erneut.";
            AppDiagnostics.Warning("Updater", $"Automatische Selbst-Aktualisierung nicht möglich: Schreibschutz in '{_appDirectory}'.");
            BannerSeverity = InfoBarSeverity.Warning;
            BannerTitle = $"Manuelles Update auf v{release.Version} erforderlich";
            BannerMessage = ReadOnlyWarningText;
            SettingsStatusText = "Programmordner schreibgeschützt · manueller Download über GitHub nötig.";
            return;
        }

        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _downloadCts = cts;

        IsDownloading = true;
        DownloadPercent = 0;
        DownloadStatusText = $"Lade {release.Asset.Name} …";
        SettingsStatusText = DownloadStatusText;
        BannerSeverity = InfoBarSeverity.Informational;

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!cts.IsCancellationRequested)
                {
                    DownloadPercent = p.Percent;
                    DownloadStatusText = p.StatusLabel;
                    SettingsStatusText = p.StatusLabel;
                }
            });
        });

        try
        {
            var download = await _updateService.DownloadUpdateAsync(
                release,
                UpdateInstaller.DefaultTempRoot,
                progress,
                cts.Token);

            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (release.IsSimulated)
            {
                DownloadPercent = 100;
                var checkLabel = download.ChecksumVerified ? "SHA-256 geprüft" : "ohne Prüfsumme";
                AppDiagnostics.Info("Updater", $"Update-Simulation v{release.Version} abgeschlossen ({checkLabel}).");
                DownloadStatusText = $"Simulation abgeschlossen ({checkLabel}). Im Echtbetrieb würde Blitzbild jetzt neu starten.";
                SettingsStatusText = DownloadStatusText;
                BannerSeverity = InfoBarSeverity.Success;
                BannerTitle = $"Update-Simulation v{release.Version} erfolgreich";
                BannerMessage = DownloadStatusText;
                return;
            }

            var targetExe = ResolveTargetExecutablePath(_appDirectory);
            AppDiagnostics.Info("Updater", $"Starte Update-Installer für v{release.Version} und beende Blitzbild für den Neustart.");
            UpdateInstaller.PrepareAndLaunchWindowsUpdate(
                download,
                release.AssetKind,
                _appDirectory,
                targetExe,
                App.LaunchOptions.SoftwareRender);

            SettingsStatusText = "Update vorbereitet · Blitzbild startet neu …";
            RequestShutdownForUpdate?.Invoke();
        }
        catch (OperationCanceledException)
        {
            AppDiagnostics.Warning("Updater", "Update-Download vom Benutzer abgebrochen.");
            DownloadPercent = 0;
            DownloadStatusText = "Download abgebrochen.";
            SettingsStatusText = "Update-Download abgebrochen.";
        }
        catch (Exception ex)
        {
            AppDiagnostics.Error("Updater", $"Update auf v{release.Version} fehlgeschlagen: {ex.Message}", exception: ex);
            DownloadPercent = 0;
            DownloadStatusText = $"Update fehlgeschlagen: {ex.Message}";
            SettingsStatusText = DownloadStatusText;
            BannerSeverity = InfoBarSeverity.Error;
            BannerTitle = "Update fehlgeschlagen";
            BannerMessage = ex.Message;
            IsBannerOpen = true;
        }
        finally
        {
            IsDownloading = false;
        }
    }

    [RelayCommand]
    public void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    [RelayCommand]
    public void RemindLater()
    {
        IsBannerOpen = false;
    }

    [RelayCommand]
    public void SkipThisVersion()
    {
        if (AvailableRelease is { } release)
        {
            SkippedUpdateVersion = release.Version.ToString();
            _preferences.SkippedUpdateVersion = SkippedUpdateVersion;
            _savePreferences();
            SettingsStatusText = $"Version v{SkippedUpdateVersion} wird bei automatischen Prüfungen übersprungen.";
        }

        IsBannerOpen = false;
    }

    [RelayCommand]
    public void ResetSkippedVersion()
    {
        SkippedUpdateVersion = null;
        _preferences.SkippedUpdateVersion = null;
        _savePreferences();
        SettingsStatusText = "Übersprungene Version zurückgesetzt.";
    }

    [RelayCommand]
    public void ToggleReleaseNotes()
    {
        IsReleaseNotesExpanded = !IsReleaseNotesExpanded;
    }

    [RelayCommand]
    public void OpenUpdateDialog() => RequestOpenUpdateDialog?.Invoke();

    [RelayCommand]
    public void OpenReleaseInBrowser() => RequestOpenUrl?.Invoke(ReleasePageUrl);

    private static string ResolveTargetExecutablePath(string appDirectory)
    {
        var currentProcess = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(currentProcess) &&
            string.Equals(Path.GetFileName(currentProcess), "Blitzbild.exe", StringComparison.OrdinalIgnoreCase))
        {
            return currentProcess;
        }

        return Path.Combine(appDirectory, "Blitzbild.exe");
    }

    private static string FormatAssetInfo(UpdateReleaseInfo release)
    {
        var sizeText = release.Asset.SizeBytes > 0
            ? string.Format(DeCulture, " ({0:0.0} MB)", release.Asset.SizeBytes / (1024.0 * 1024.0))
            : string.Empty;
        var checksumText = release.ChecksumAsset is not null ? " · mit SHA-256-Prüfung" : string.Empty;
        return $"{release.Asset.Name}{sizeText}{checksumText}";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _checkCts?.Cancel();
        _checkCts?.Dispose();
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        if (_updateService is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
