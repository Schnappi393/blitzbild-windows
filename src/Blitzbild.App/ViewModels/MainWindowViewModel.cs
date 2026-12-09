using System.Collections.ObjectModel;
using Blitzbild.Ai;
using Blitzbild.App.Services;
using Blitzbild.App.Views;
using Blitzbild.Core.Books;
using Blitzbild.Core.Commands;
using Blitzbild.Core.Export;
using Blitzbild.Core.Files;
using Blitzbild.Core.Geometry;
using Blitzbild.Core.Persistence;
using Blitzbild.Core.Updates;
using Blitzbild.Imaging;
using Blitzbild.Vision;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Blitzbild.App.ViewModels;

public enum NavDirection
{
    Left,
    Right,
    Up,
    Down,
    Home,
    End
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly AvaloniaBitmapService _bitmapService;
    private readonly IRecycleBinService _recycleBin;
    private readonly OnnxModelManager _modelManager;
    private readonly OnnxCompositionAnalyzer _visionAnalyzer;
    private readonly CompositeImageDecoder _visionDecoder = new();
    private readonly AiSettingsStore _aiSettingsStore;
    private readonly ISecretStore _secretStore;
    private readonly PhotoReviewService _photoReviewService;

    private readonly Dictionary<string, int> _rotations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VisionCacheEntry> _visionEntries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _visionScores = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PhotoVerdict> _aiVerdicts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _markedVariantFileNames = [];
    private readonly AppPreferences _preferences;

    private FolderSession? _session;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _savePrefsCts;
    private CancellationTokenSource? _visionCts;
    private CancellationTokenSource? _aiReviewCts;
    private Guid _visionRunToken;
    private Guid _aiRunToken;
    private bool _disposed;

    public MainWindowViewModel(
        AvaloniaBitmapService bitmapService,
        IRecycleBinService? recycleBin = null,
        OnnxModelManager? modelManager = null,
        AiSettingsStore? aiSettingsStore = null,
        ISecretStore? secretStore = null)
    {
        _bitmapService = bitmapService;
        _recycleBin = recycleBin ?? new PlatformRecycleBinService();
        _modelManager = modelManager ?? new OnnxModelManager();
        _visionAnalyzer = new OnnxCompositionAnalyzer(_modelManager);
        _aiSettingsStore = aiSettingsStore ?? new AiSettingsStore();
        _secretStore = secretStore ?? new DpapiSecretStore();
        _photoReviewService = new PhotoReviewService();
        _preferences = PreferencesStore.Load();
        _tileWidth = _preferences.TileWidth;
        _themeMode = _preferences.ThemeMode;

        IUpdateService updateService = App.LaunchOptions.SimulateUpdate
            ? new SimulatedUpdateService()
            : new GitHubUpdateService();
        Updater = new UpdateViewModel(updateService, _preferences, SchedulePreferencesSave);
    }

    public UpdateViewModel Updater { get; }
    public AiSettingsStore AiSettingsStore => _aiSettingsStore;
    public ISecretStore SecretStore => _secretStore;

    public event Action? RequestOpenFolder;
    public event Action<int>? CursorPinnedByKeyboard;
    public event Action<IReadOnlyList<BookDefinition>, string>? RequestOpenBookEditor;
    public event Action? RequestOpenCommandPalette;
    public event Action<AiProvider>? RequestOpenSettings;
    public event Action<PhotoItem>? RequestConfirmDelete;
    public event Action<string>? RequestShowError;
    public event Action<string>? RequestOpenSystemFolder;
    public Func<OnnxModelManager, Task<ModelSetupChoice>>? PromptModelSetupAsync { get; set; }
    public Func<AiProvider, string, int, int, int, AiReviewScope, Task<AiReviewScope?>>? PromptAiReviewAsync { get; set; }
    public Func<BookDefinition, IReadOnlyList<PhotoItem>, AiProvider, Task<VariantComparisonResult?>>? PromptVariantComparisonAsync { get; set; }

    public ObservableCollection<PhotoTileViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolder))]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(CurrentFolderName))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyStateOverlay))]
    [NotifyPropertyChangedFor(nameof(CanStartAnalysis))]
    private string? _currentFolderPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyStateOverlay))]
    private bool _isLoadingFolder;

    [ObservableProperty]
    private string? _folderError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TileImageHeight))]
    [NotifyPropertyChangedFor(nameof(TileTotalHeight))]
    [NotifyPropertyChangedFor(nameof(Columns))]
    [NotifyPropertyChangedFor(nameof(ShowHoverShortcutHint))]
    [NotifyPropertyChangedFor(nameof(ShowPickNextHint))]
    private double _tileWidth = AppPreferences.DefaultTileWidth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Columns))]
    private double _gridViewportWidth = 1040;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivePhoto))]
    [NotifyPropertyChangedFor(nameof(DetailPhoto))]
    [NotifyPropertyChangedFor(nameof(ActiveDetailRotation))]
    [NotifyPropertyChangedFor(nameof(HasActivePhoto))]
    [NotifyPropertyChangedFor(nameof(CanStepPrev))]
    [NotifyPropertyChangedFor(nameof(CanStepNext))]
    [NotifyPropertyChangedFor(nameof(DetailPositionText))]
    [NotifyPropertyChangedFor(nameof(IsActivePicked))]
    [NotifyPropertyChangedFor(nameof(IsActiveBestShot))]
    [NotifyPropertyChangedFor(nameof(IsActiveProtected))]
    [NotifyPropertyChangedFor(nameof(CanCompareWithBest))]
    [NotifyPropertyChangedFor(nameof(CanMarkActiveVariant))]
    [NotifyPropertyChangedFor(nameof(ActivePickLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveBestLabel))]
    [NotifyPropertyChangedFor(nameof(ActiveTechnicalSummary))]
    [NotifyPropertyChangedFor(nameof(HasActiveVisionInfo))]
    [NotifyPropertyChangedFor(nameof(ActiveAiVerdictText))]
    [NotifyPropertyChangedFor(nameof(HasActiveAiVerdict))]
    [NotifyPropertyChangedFor(nameof(ShowZoomHintInDetail))]
    private int _cursorIndex = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailPhoto))]
    [NotifyPropertyChangedFor(nameof(ActiveDetailRotation))]
    [NotifyPropertyChangedFor(nameof(DetailMaxPixels))]
    [NotifyPropertyChangedFor(nameof(IsGridVisible))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(CanStepPrev))]
    [NotifyPropertyChangedFor(nameof(CanStepNext))]
    private bool _isDetailOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomDisplay))]
    [NotifyPropertyChangedFor(nameof(DetailMaxPixels))]
    private double _zoom = 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiagonalActive))]
    [NotifyPropertyChangedFor(nameof(IsGoldenActive))]
    private GuideMode _guide = GuideMode.Off;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveDetailRotation))]
    [NotifyPropertyChangedFor(nameof(BestShotEffectiveRotation))]
    private bool _isInverted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualSequence))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyStateOverlay))]
    [NotifyPropertyChangedFor(nameof(EmptyStateTitle))]
    [NotifyPropertyChangedFor(nameof(EmptyStateDescription))]
    [NotifyPropertyChangedFor(nameof(EmptyStateButtonText))]
    [NotifyPropertyChangedFor(nameof(IsBookOrderSort))]
    [NotifyPropertyChangedFor(nameof(IsNameSort))]
    [NotifyPropertyChangedFor(nameof(IsRankSort))]
    private bool _showSelectionOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualSequence))]
    [NotifyPropertyChangedFor(nameof(IsBookOrderSort))]
    [NotifyPropertyChangedFor(nameof(IsNameSort))]
    [NotifyPropertyChangedFor(nameof(IsRankSort))]
    private bool _useBookOrder = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualModeActive))]
    [NotifyPropertyChangedFor(nameof(IsRankSort))]
    [NotifyPropertyChangedFor(nameof(IsNameSort))]
    [NotifyPropertyChangedFor(nameof(IsBookOrderSort))]
    [NotifyPropertyChangedFor(nameof(IsManualSequence))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(ActiveTechnicalSummary))]
    [NotifyPropertyChangedFor(nameof(HasActiveVisionInfo))]
    [NotifyPropertyChangedFor(nameof(ShowZoomHintInDetail))]
    private bool _useLocalVision;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualModeActive))]
    [NotifyPropertyChangedFor(nameof(IsLmStudioActive))]
    [NotifyPropertyChangedFor(nameof(IsOllamaActive))]
    [NotifyPropertyChangedFor(nameof(IsOpenAiActive))]
    [NotifyPropertyChangedFor(nameof(IsClaudeActive))]
    [NotifyPropertyChangedFor(nameof(IsRankSort))]
    [NotifyPropertyChangedFor(nameof(IsNameSort))]
    [NotifyPropertyChangedFor(nameof(IsBookOrderSort))]
    [NotifyPropertyChangedFor(nameof(IsManualSequence))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(ActiveAiVerdictText))]
    [NotifyPropertyChangedFor(nameof(HasActiveAiVerdict))]
    [NotifyPropertyChangedFor(nameof(ShowZoomHintInDetail))]
    private bool _isOnlineAiMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLmStudioActive))]
    [NotifyPropertyChangedFor(nameof(IsOllamaActive))]
    [NotifyPropertyChangedFor(nameof(IsOpenAiActive))]
    [NotifyPropertyChangedFor(nameof(IsClaudeActive))]
    [NotifyPropertyChangedFor(nameof(AnalysisLabel))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(ActiveAiVerdictText))]
    private AiProvider _activeAiProvider = AiProvider.OpenAi;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRankSort))]
    [NotifyPropertyChangedFor(nameof(IsNameSort))]
    [NotifyPropertyChangedFor(nameof(IsBookOrderSort))]
    [NotifyPropertyChangedFor(nameof(IsManualSequence))]
    private bool _sortByRank;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveTechnicalSummary))]
    [NotifyPropertyChangedFor(nameof(HasActiveVisionInfo))]
    [NotifyPropertyChangedFor(nameof(ShowZoomHintInDetail))]
    private bool _showTechnicalCheck = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnalysisRunning))]
    [NotifyPropertyChangedFor(nameof(CanStartAnalysis))]
    [NotifyPropertyChangedFor(nameof(AnalysisLabel))]
    [NotifyPropertyChangedFor(nameof(AnalysisCurrentFile))]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressCounter))]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressPercent))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isVisionRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressCounter))]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressPercent))]
    private int _visionProcessed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressCounter))]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressPercent))]
    private int _visionTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalysisCurrentFile))]
    private string _visionCurrentFile = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisionModeLabel))]
    [NotifyPropertyChangedFor(nameof(AnalysisLabel))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _usedOnnxInLastRun;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnalysisRunning))]
    [NotifyPropertyChangedFor(nameof(CanStartAnalysis))]
    [NotifyPropertyChangedFor(nameof(AnalysisLabel))]
    [NotifyPropertyChangedFor(nameof(AnalysisCurrentFile))]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressCounter))]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressPercent))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isAiReviewRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressCounter))]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressPercent))]
    private int _aiProcessed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressCounter))]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressPercent))]
    private int _aiTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalysisCurrentFile))]
    private string _aiCurrentFile = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompareVariantsLabel))]
    [NotifyPropertyChangedFor(nameof(CanCompareVariants))]
    private int _markedVariantCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AllTabLabel))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private int _visibleCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PicksTabLabel))]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    private int _pickCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRejected))]
    private int _rejectedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyStateOverlay))]
    [NotifyPropertyChangedFor(nameof(EmptyStateTitle))]
    [NotifyPropertyChangedFor(nameof(EmptyStateDescription))]
    [NotifyPropertyChangedFor(nameof(EmptyStateButtonText))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private int _displayedCount;

    [ObservableProperty]
    private string _activeBookName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBookGoal))]
    private string _activeBookGoal = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportFolder))]
    private string? _lastExportFolder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExportButtonLabel))]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    private bool _isExporting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BestShotEffectiveRotation))]
    [NotifyPropertyChangedFor(nameof(CanCompareWithBest))]
    private PhotoItem? _bestShotPhoto;

    [ObservableProperty]
    private bool _isComparingWithBest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDarkThemeMode))]
    [NotifyPropertyChangedFor(nameof(IsLightThemeMode))]
    [NotifyPropertyChangedFor(nameof(IsSystemThemeMode))]
    [NotifyPropertyChangedFor(nameof(ThemeButtonLabel))]
    [NotifyPropertyChangedFor(nameof(ThemeTooltip))]
    private AppThemeMode _themeMode = AppThemeMode.Dark;

    public bool IsDarkThemeMode => ThemeMode == AppThemeMode.Dark;
    public bool IsLightThemeMode => ThemeMode == AppThemeMode.Light;
    public bool IsSystemThemeMode => ThemeMode == AppThemeMode.System;
    public string ThemeButtonLabel => ThemeMode switch
    {
        AppThemeMode.Dark => "Dunkel",
        AppThemeMode.Light => "Hell",
        AppThemeMode.System => "System",
        _ => "Dunkel"
    };
    public string ThemeTooltip => $"Designmodus: {ThemeButtonLabel} · Klicken oder Strg+Umschalt+T zum Wechseln";

    public bool HasFolder => !string.IsNullOrEmpty(CurrentFolderPath);
    public bool ShowEmptyStateOverlay => HasFolder && !IsLoadingFolder && DisplayedCount == 0;
    public bool IsGridVisible => HasFolder && !ShowEmptyStateOverlay && !IsDetailOpen;
    public bool HasActivePhoto => ActivePhoto is not null;
    public bool HasRejected => RejectedCount > 0;
    public bool HasBookGoal => !string.IsNullOrWhiteSpace(ActiveBookGoal);
    public bool HasExportFolder => !string.IsNullOrEmpty(LastExportFolder) && Directory.Exists(LastExportFolder);
    public bool IsAnalysisRunning => IsVisionRunning || IsAiReviewRunning;
    public bool CanStartAnalysis => HasFolder && !IsAnalysisRunning;

    public bool IsManualModeActive => !IsOnlineAiMode && !UseLocalVision;
    public bool IsLmStudioActive => IsOnlineAiMode && ActiveAiProvider == AiProvider.LmStudio;
    public bool IsOllamaActive => IsOnlineAiMode && ActiveAiProvider == AiProvider.Ollama;
    public bool IsOpenAiActive => IsOnlineAiMode && ActiveAiProvider == AiProvider.OpenAi;
    public bool IsClaudeActive => IsOnlineAiMode && ActiveAiProvider == AiProvider.Claude;

    public bool IsManualSequence => ShowSelectionOnly && UseBookOrder && !SortByRank;
    public bool IsRankSort => SortByRank && (UseLocalVision || IsOnlineAiMode);
    public bool IsBookOrderSort => IsManualSequence;
    public bool IsNameSort => !IsBookOrderSort && !IsRankSort;
    public bool CanExport => PickCount > 0 && !IsExporting;
    public string ExportButtonLabel => IsExporting ? "Kopiert …" : "Auswahl in neuen Ordner";
    public string VisionModeLabel => UsedOnnxInLastRun ? "Lokale KI (ONNX)" : "Lokale KI (Geometrie)";

    public string AnalysisLabel => IsAiReviewRunning ? ActiveAiProvider.DisplayName() : VisionModeLabel;
    public string AnalysisCurrentFile => IsAiReviewRunning ? AiCurrentFile : VisionCurrentFile;
    public string AnalysisProgressCounter => IsAiReviewRunning
        ? $"{AiProcessed} von {AiTotal}"
        : $"{VisionProcessed} von {VisionTotal}";
    public double AnalysisProgressPercent
    {
        get
        {
            var (done, total) = IsAiReviewRunning ? (AiProcessed, AiTotal) : (VisionProcessed, VisionTotal);
            return total <= 0 ? 0.0 : Math.Clamp(100.0 * done / total, 0.0, 100.0);
        }
    }

    public string CompareVariantsLabel => $"Vergleichen ({MarkedVariantCount})";
    public bool CanMarkActiveVariant => ActivePhoto is not null && _session?.IsProtected(ActivePhoto.FileName) != true;
    public bool CanCompareVariants => MarkedVariantCount >= 2;

    public string CurrentFolderName =>
        string.IsNullOrEmpty(CurrentFolderPath)
            ? string.Empty
            : Path.GetFileName(CurrentFolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } name
                ? name
                : CurrentFolderPath;

    public string WindowTitle =>
        HasFolder ? $"{CurrentFolderName} · Blitzbild" : "Blitzbild";

    public string AllTabLabel => $"Alle ({VisibleCount})";
    public string PicksTabLabel => $"Auswahl ({PickCount})";

    public double TileImageHeight => Math.Round(TileWidth / 1.45);
    public double TileTotalHeight => TileImageHeight + 30;
    public bool ShowHoverShortcutHint => TileWidth >= 155;
    public bool ShowPickNextHint => TileWidth >= 215;

    public int Columns =>
        Math.Max(1, (int)Math.Floor((Math.Max(GridViewportWidth - 32.0, 0) + 12.0) / (TileWidth + 12.0)));

    public PhotoItem? ActivePhoto =>
        (uint)CursorIndex < (uint)Items.Count ? Items[CursorIndex].Photo : null;

    public PhotoItem? DetailPhoto => IsDetailOpen ? ActivePhoto : null;

    public int DetailMaxPixels => Zoom > 1.001 ? 4096 : 1600;

    public string ZoomDisplay => $"{(int)Math.Round(Zoom * 100)} %";

    public bool IsDiagonalActive => Guide is GuideMode.Diagonal or GuideMode.Both;
    public bool IsGoldenActive => Guide is GuideMode.Gold or GuideMode.Both;

    public int ActiveDetailRotation => ActivePhoto is null ? 0 : GetEffectiveRotation(ActivePhoto.FullPath);
    public int BestShotEffectiveRotation => BestShotPhoto is null ? 0 : GetEffectiveRotation(BestShotPhoto.FullPath);

    public bool IsActivePicked => ActivePhoto is not null && _session?.IsPicked(ActivePhoto.FileName) == true;
    public bool IsActiveBestShot => ActivePhoto is not null && _session?.IsBestShot(ActivePhoto.FileName) == true;
    public bool IsActiveProtected => ActivePhoto is not null && _session?.IsProtected(ActivePhoto.FileName) == true;
    public bool CanCompareWithBest =>
        ActivePhoto is not null &&
        BestShotPhoto is not null &&
        !string.Equals(ActivePhoto.FullPath, BestShotPhoto.FullPath, StringComparison.OrdinalIgnoreCase);

    public string ActivePickLabel => IsActivePicked ? "Ausgewählt" : "Auswählen";
    public string ActiveBestLabel => "Best Shot";

    public bool CanStepPrev => IsDetailOpen && CursorIndex > 0;
    public bool CanStepNext => IsDetailOpen && CursorIndex >= 0 && CursorIndex < Items.Count - 1;

    public string DetailPositionText =>
        CursorIndex >= 0 && Items.Count > 0
            ? $"{CursorIndex + 1} / {Items.Count}"
            : string.Empty;

    public bool HasActiveAiVerdict =>
        IsOnlineAiMode &&
        ActivePhoto is not null &&
        _session is not null &&
        !_session.IsProtected(ActivePhoto.FileName) &&
        _aiVerdicts.ContainsKey(ActivePhoto.FileName);

    public string ActiveAiVerdictText
    {
        get
        {
            if (!HasActiveAiVerdict || ActivePhoto is null || !_aiVerdicts.TryGetValue(ActivePhoto.FileName, out var verdict))
            {
                return string.Empty;
            }

            return $"{ActiveAiProvider.DisplayName()} · {verdict.Score}/100 · {verdict.Reason}";
        }
    }

    public bool HasActiveVisionInfo =>
        !HasActiveAiVerdict &&
        UseLocalVision &&
        ActivePhoto is not null &&
        _session is not null &&
        !_session.IsProtected(ActivePhoto.FileName) &&
        (_visionScores.ContainsKey(ActivePhoto.FileName) || _visionEntries.ContainsKey(ActivePhoto.FileName));

    public string ActiveTechnicalSummary
    {
        get
        {
            if (!HasActiveVisionInfo || ActivePhoto is null)
            {
                return string.Empty;
            }

            var parts = new List<string>(3);
            if (_visionScores.TryGetValue(ActivePhoto.FileName, out var score))
            {
                parts.Add($"Komposition {score}/100");
            }

            if (ShowTechnicalCheck && _visionEntries.TryGetValue(ActivePhoto.FileName, out var entry))
            {
                var sharpLabel = entry.Technical.IsSoft
                    ? $"Unscharf ({entry.Technical.SharpnessScore:0})"
                    : $"Schärfe {entry.Technical.SharpnessScore:0}";
                parts.Add(sharpLabel);
                parts.Add($"Belichtung: {FormatExposure(entry.Technical.Exposure)}");
            }

            return string.Join(" · ", parts);
        }
    }

    public bool ShowZoomHintInDetail => !HasActiveAiVerdict && !HasActiveVisionInfo;

    public string EmptyStateTitle =>
        ShowSelectionOnly ? "Deine Fotobuchauswahl" : "Keine unterstützten Bilder";

    public string EmptyStateDescription =>
        ShowSelectionOnly
            ? "Markiere Bilder im Kontaktbogen mit X oder P."
            : StatusText;

    public string EmptyStateButtonText =>
        ShowSelectionOnly ? "Alle Bilder zeigen" : "Ordner wählen …";

    public string StatusText
    {
        get
        {
            if (IsLoadingFolder)
            {
                return "Lese Bildordner …";
            }

            if (!HasFolder)
            {
                return "Öffne einen Bildordner.";
            }

            if (FolderError is not null)
            {
                return FolderError;
            }

            if (_session is not null && _session.AllPhotos.Count == 0)
            {
                return "Dieser Ordner enthält keine unterstützten Bilddateien.";
            }

            if (IsAiReviewRunning)
            {
                return $"{ActiveAiProvider.DisplayName()} · {AiProcessed} von {AiTotal} bewertet";
            }

            if (IsVisionRunning)
            {
                return $"{VisionModeLabel} · {VisionProcessed} von {VisionTotal}";
            }

            if (IsOnlineAiMode)
            {
                var loc = ActiveAiProvider.IsLocal() ? "Lokal" : "Cloud";
                return $"{loc} · {ActiveAiProvider.DisplayName()} · {_aiVerdicts.Count} bewertet · {PickCount} ausgewählt";
            }

            if (UseLocalVision)
            {
                return $"{VisionModeLabel} · {_visionScores.Count} von {_session?.AllPhotos.Count ?? 0} bewertet · {PickCount} ausgewählt";
            }

            return $"Lokal · ohne KI · {VisibleCount} sichtbar · {PickCount} ausgewählt";
        }
    }

    public string? GetInitialStartupFolder()
    {
        var cliFolder = App.LaunchOptions.InitialFolder;
        if (!string.IsNullOrWhiteSpace(cliFolder) && Directory.Exists(cliFolder))
        {
            return cliFolder;
        }

        if (!string.IsNullOrWhiteSpace(_preferences.LastImageFolder) && Directory.Exists(_preferences.LastImageFolder))
        {
            return _preferences.LastImageFolder;
        }

        return null;
    }

    partial void OnTileWidthChanged(double value)
    {
        var clamped = Math.Clamp(value, AppPreferences.MinTileWidth, AppPreferences.MaxTileWidth);
        if (Math.Abs(clamped - value) > 0.001)
        {
            TileWidth = clamped;
            return;
        }

        _preferences.TileWidth = clamped;
        var showHint = clamped >= 155;
        var showPickNext = clamped >= 215;
        foreach (var tile in Items)
        {
            tile.ShowHoverShortcutHint = showHint;
            tile.ShowPickNextHint = showPickNext;
        }

        SchedulePreferencesSave();
    }

    partial void OnCursorIndexChanged(int oldValue, int newValue)
    {
        if ((uint)oldValue < (uint)Items.Count)
        {
            Items[oldValue].IsCursor = false;
        }

        if ((uint)newValue < (uint)Items.Count)
        {
            Items[newValue].IsCursor = true;
            if (IsDetailOpen)
            {
                PreloadDetailNeighbors(newValue);
            }
        }

        if (IsComparingWithBest && !CanCompareWithBest)
        {
            IsComparingWithBest = false;
        }
    }

    partial void OnGuideChanged(GuideMode value)
    {
        foreach (var tile in Items)
        {
            tile.Guide = value;
        }
    }

    public bool IsCommandEnabled(SheetCommandId cmd) => cmd switch
    {
        SheetCommandId.Book => HasFolder && _session is not null,
        SheetCommandId.MarkVariant => CanMarkActiveVariant,
        SheetCommandId.CompareVariants => CanCompareVariants,
        SheetCommandId.Pick or SheetCommandId.PickNext or SheetCommandId.BestShot
            or SheetCommandId.Discard or SheetCommandId.DeleteToTrash
            or SheetCommandId.Protect or SheetCommandId.Preview or SheetCommandId.Rotate
            or SheetCommandId.Left or SheetCommandId.Right or SheetCommandId.Up or SheetCommandId.Down
            => HasActivePhoto,
        SheetCommandId.CompareBest => CanCompareWithBest,
        SheetCommandId.Restore => HasRejected,
        SheetCommandId.Export => CanExport,
        SheetCommandId.OpenExportFolder => HasExportFolder,
        SheetCommandId.AllPhotos or SheetCommandId.PickedPhotos or SheetCommandId.ToggleSelection
            or SheetCommandId.SortByName or SheetCommandId.SortByRank => HasFolder,
        SheetCommandId.SortByBookOrder => HasFolder && ShowSelectionOnly,
        SheetCommandId.ManualMode or SheetCommandId.LocalVisionMode
            or SheetCommandId.LmStudioMode or SheetCommandId.OpenAiMode
            or SheetCommandId.ClaudeMode or SheetCommandId.OllamaMode => CanStartAnalysis,
        SheetCommandId.ToggleTechnicalCheck => HasFolder,
        _ => true
    };

    public void ExecuteCommand(SheetCommandId cmd)
    {
        if (!IsCommandEnabled(cmd))
        {
            return;
        }

        switch (cmd)
        {
            case SheetCommandId.OpenFolder:
                OpenFolderDialogCommand.Execute(null);
                break;
            case SheetCommandId.OpenSettings:
                OpenSettings();
                break;
            case SheetCommandId.CycleTheme:
                CycleTheme();
                break;
            case SheetCommandId.CheckForUpdates:
                _ = CheckForUpdatesFromCommandAsync();
                break;
            case SheetCommandId.Preview:
                TogglePreview();
                break;
            case SheetCommandId.Pick:
                TogglePickActive();
                break;
            case SheetCommandId.PickNext:
                PickAndNext();
                break;
            case SheetCommandId.BestShot:
                ToggleBestShotActive();
                break;
            case SheetCommandId.Discard:
                DiscardActive();
                break;
            case SheetCommandId.Restore:
                RestoreLastRejected();
                break;
            case SheetCommandId.DeleteToTrash:
                RequestDeleteActive();
                break;
            case SheetCommandId.CompareBest:
                ToggleCompareBest();
                break;
            case SheetCommandId.Left:
                Navigate(NavDirection.Left);
                break;
            case SheetCommandId.Right:
                Navigate(NavDirection.Right);
                break;
            case SheetCommandId.Up:
                Navigate(NavDirection.Up);
                break;
            case SheetCommandId.Down:
                Navigate(NavDirection.Down);
                break;
            case SheetCommandId.Rotate:
                RotateActive();
                break;
            case SheetCommandId.Invert:
                ToggleInverted();
                break;
            case SheetCommandId.Diagonal:
                ToggleDiagonal();
                break;
            case SheetCommandId.Golden:
                ToggleGolden();
                break;
            case SheetCommandId.Enlarge:
                ZoomIn();
                break;
            case SheetCommandId.Reduce:
                ZoomOut();
                break;
            case SheetCommandId.AllPhotos:
                SetViewMode(selectionOnly: false);
                break;
            case SheetCommandId.PickedPhotos:
                SetViewMode(selectionOnly: true);
                break;
            case SheetCommandId.ToggleSelection:
                SetViewMode(!ShowSelectionOnly);
                break;
            case SheetCommandId.Protect:
                ToggleProtectionActive();
                break;
            case SheetCommandId.SortByName:
                SetSortByName();
                break;
            case SheetCommandId.SortByBookOrder:
                SetSortByBookOrder();
                break;
            case SheetCommandId.SortByRank:
                _ = SetSortByRankAsync();
                break;
            case SheetCommandId.ManualMode:
                SetManualMode();
                break;
            case SheetCommandId.LocalVisionMode:
                _ = ActivateLocalVisionAsync();
                break;
            case SheetCommandId.LmStudioMode:
                _ = BeginAiReviewAsync(AiProvider.LmStudio);
                break;
            case SheetCommandId.OpenAiMode:
                _ = BeginAiReviewAsync(AiProvider.OpenAi);
                break;
            case SheetCommandId.ClaudeMode:
                _ = BeginAiReviewAsync(AiProvider.Claude);
                break;
            case SheetCommandId.OllamaMode:
                _ = BeginAiReviewAsync(AiProvider.Ollama);
                break;
            case SheetCommandId.ToggleTechnicalCheck:
                ToggleTechnicalCheck();
                break;
            case SheetCommandId.Book:
                OpenBookEditor();
                break;
            case SheetCommandId.MarkVariant:
                ToggleVariantMarkActive();
                break;
            case SheetCommandId.CompareVariants:
                _ = OpenVariantComparisonAsync();
                break;
            case SheetCommandId.Export:
                _ = ExportSelectionAsync();
                break;
            case SheetCommandId.OpenExportFolder:
                OpenLastExportFolder();
                break;
        }
    }

    [RelayCommand]
    private void OpenFolderDialog() => RequestOpenFolder?.Invoke();

    [RelayCommand]
    public void OpenCommandPalette() => RequestOpenCommandPalette?.Invoke();

    [RelayCommand]
    public void OpenSettings() => RequestOpenSettings?.Invoke(IsOnlineAiMode ? ActiveAiProvider : AiProvider.OpenAi);

    [RelayCommand]
    public void CycleTheme()
    {
        var next = ThemeMode switch
        {
            AppThemeMode.Dark => AppThemeMode.Light,
            AppThemeMode.Light => AppThemeMode.System,
            _ => AppThemeMode.Dark
        };
        SetThemeMode(next);
    }

    public void SetThemeMode(AppThemeMode mode)
    {
        ThemeMode = mode;
        _preferences.ThemeMode = mode;
        App.ApplyTheme(mode);
        SchedulePreferencesSave();
    }

    [RelayCommand]
    public void OpenBookEditor()
    {
        if (_session is null)
        {
            return;
        }

        RequestOpenBookEditor?.Invoke(_session.State.Books, _session.ActiveBook.Id);
    }

    [RelayCommand]
    public void ShowAllPhotos() => SetViewMode(selectionOnly: false);

    [RelayCommand]
    public void ShowPickedPhotos() => SetViewMode(selectionOnly: true);

    [RelayCommand]
    public void SetManualMode()
    {
        if (_session is null || IsAnalysisRunning)
        {
            return;
        }

        StopAnalysis();
        _session.ActiveBookState.UseVision = false;
        SaveFolderState();

        IsOnlineAiMode = false;
        UseLocalVision = false;
        SortByRank = false;
        _visionEntries.Clear();
        _visionScores.Clear();
        _aiVerdicts.Clear();
        RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
    }

    [RelayCommand]
    public async Task ActivateLocalVisionAsync()
    {
        if (_session is null || IsAnalysisRunning)
        {
            return;
        }

        var allowOnnx = _modelManager.AreAllModelsPresent();
        if (!allowOnnx && PromptModelSetupAsync is not null)
        {
            var choice = await PromptModelSetupAsync(_modelManager);
            if (choice == ModelSetupChoice.Cancel)
            {
                return;
            }

            allowOnnx = choice == ModelSetupChoice.UseOnnx && _modelManager.AreAllModelsPresent();
        }

        _session.ActiveBookState.UseVision = true;
        SaveFolderState();

        IsOnlineAiMode = false;
        UseLocalVision = true;
        UseBookOrder = false;
        SortByRank = true;
        RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);

        await RunLocalVisionAnalysisAsync(allowOnnx);
    }

    [RelayCommand]
    public Task BeginLmStudioReviewAsync() => BeginAiReviewAsync(AiProvider.LmStudio);

    [RelayCommand]
    public Task BeginOllamaReviewAsync() => BeginAiReviewAsync(AiProvider.Ollama);

    [RelayCommand]
    public Task BeginOpenAiReviewAsync() => BeginAiReviewAsync(AiProvider.OpenAi);

    [RelayCommand]
    public Task BeginClaudeReviewAsync() => BeginAiReviewAsync(AiProvider.Claude);

    public async Task BeginAiReviewAsync(AiProvider provider)
    {
        if (_session is null || IsAnalysisRunning)
        {
            return;
        }

        if (provider.RequiresApiKey() && string.IsNullOrWhiteSpace(_secretStore.ReadKey(provider)))
        {
            RequestShowError?.Invoke($"Bitte hinterlege zuerst deinen {provider.DisplayName()}-API-Schlüssel in den Einstellungen.");
            RequestOpenSettings?.Invoke(provider);
            return;
        }

        var settings = _aiSettingsStore.Load();
        var model = settings.GetModel(provider);
        var baseUrl = settings.GetBaseUrl(provider);
        var apiKey = provider.RequiresApiKey() ? _secretStore.ReadKey(provider) : null;

        var singleCount = ActivePhoto is not null && !_session.IsProtected(ActivePhoto.FileName) ? 1 : 0;
        var selectionPhotos = GetAllowedPhotos(_session.GetPickedPhotos(bookOrder: true));
        var folderPhotos = GetAllowedPhotos(_session.GetVisiblePhotos());
        var defaultScope = IsDetailOpen
            ? AiReviewScope.Single
            : (selectionPhotos.Count == 0 ? AiReviewScope.Folder : AiReviewScope.Selection);

        AiReviewScope chosenScope = defaultScope;
        if (PromptAiReviewAsync is not null)
        {
            var confirmed = await PromptAiReviewAsync(
                provider,
                model,
                singleCount,
                selectionPhotos.Count,
                folderPhotos.Count,
                defaultScope);
            if (confirmed is null)
            {
                return;
            }
            chosenScope = confirmed.Value;
        }

        var targetPhotos = chosenScope switch
        {
            AiReviewScope.Single => ActivePhoto is not null && !_session.IsProtected(ActivePhoto.FileName)
                ? [ActivePhoto]
                : Array.Empty<PhotoItem>(),
            AiReviewScope.Selection => selectionPhotos,
            _ => folderPhotos
        };

        if (targetPhotos.Count == 0)
        {
            return;
        }

        StopVisionAnalysis();
        if (!IsOnlineAiMode || ActiveAiProvider != provider)
        {
            _aiVerdicts.Clear();
        }

        IsOnlineAiMode = true;
        ActiveAiProvider = provider;
        UseBookOrder = false;
        SortByRank = true;

        await RunAiReviewBatchAsync(targetPhotos, provider, model, baseUrl, apiKey);
    }

    [RelayCommand]
    public async Task SetSortByRankAsync()
    {
        if (!HasFolder)
        {
            return;
        }

        if (!UseLocalVision && !IsOnlineAiMode)
        {
            await ActivateLocalVisionAsync();
            return;
        }

        UseBookOrder = false;
        SortByRank = true;
        RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
    }

    [RelayCommand]
    public void SetSortByName()
    {
        if (!HasFolder)
        {
            return;
        }

        UseBookOrder = false;
        SortByRank = false;
        RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
    }

    [RelayCommand]
    public void SetSortByBookOrder()
    {
        if (!HasFolder || !ShowSelectionOnly)
        {
            return;
        }

        UseBookOrder = true;
        SortByRank = false;
        RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
    }

    [RelayCommand]
    public void ToggleTechnicalCheck()
    {
        ShowTechnicalCheck = !ShowTechnicalCheck;
        SyncSessionMetadataToTiles();
    }

    [RelayCommand]
    public void StopAnalysis()
    {
        StopVisionAnalysis();
        StopAiReview();
    }

    private void StopVisionAnalysis()
    {
        _visionRunToken = Guid.NewGuid();
        _visionCts?.Cancel();
        _visionCts?.Dispose();
        _visionCts = null;
        IsVisionRunning = false;
    }

    private void StopAiReview()
    {
        _aiRunToken = Guid.NewGuid();
        _aiReviewCts?.Cancel();
        _aiReviewCts?.Dispose();
        _aiReviewCts = null;
        IsAiReviewRunning = false;
    }

    [RelayCommand]
    public void ToggleVariantMarkActive()
    {
        if (ActivePhoto is { } photo)
        {
            ToggleVariantMark(photo);
        }
    }

    public void ToggleVariantMark(PhotoItem photo)
    {
        if (_session is null || _session.IsProtected(photo.FileName))
        {
            return;
        }

        var existingIdx = _markedVariantFileNames.FindIndex(
            n => string.Equals(n, photo.FileName, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0)
        {
            _markedVariantFileNames.RemoveAt(existingIdx);
        }
        else
        {
            _markedVariantFileNames.Add(photo.FileName);
        }

        SyncVariantCountersAndTiles();
    }

    [RelayCommand]
    public async Task OpenVariantComparisonAsync()
    {
        if (_session is null || PromptVariantComparisonAsync is null)
        {
            return;
        }

        var variantPhotos = GetAllowedVariants();
        if (variantPhotos.Count < 2)
        {
            return;
        }

        var initialProvider = IsOnlineAiMode ? ActiveAiProvider : AiProvider.LmStudio;
        var result = await PromptVariantComparisonAsync(_session.ActiveBook, variantPhotos, initialProvider);
        if (result is null)
        {
            return;
        }

        var trimmedGoal = result.UpdatedGoal.Trim();
        if (!string.Equals(trimmedGoal, _session.ActiveBook.Goal, StringComparison.Ordinal))
        {
            _session.SaveBook(_session.ActiveBook.Id, _session.ActiveBook.Name, trimmedGoal);
            SaveFolderState();
            ActiveBookGoal = _session.ActiveBook.Goal;
        }

        if (result.AcceptedFavorite is { } winner)
        {
            _session.EnsurePicked(winner.FileName);
            SaveFolderState();
            SyncSessionMetadataToTiles();

            var idx = FindTileIndex(winner.FullPath);
            if (idx >= 0)
            {
                CursorIndex = idx;
                CursorPinnedByKeyboard?.Invoke(idx);
            }
        }
    }

    [RelayCommand]
    public void HandleEmptyStateAction()
    {
        if (ShowSelectionOnly)
        {
            SetViewMode(selectionOnly: false);
        }
        else
        {
            OpenFolderDialog();
        }
    }

    [RelayCommand]
    public void CloseDetail()
    {
        if (!IsDetailOpen)
        {
            return;
        }

        Zoom = 1.0;
        IsComparingWithBest = false;
        IsDetailOpen = false;
        if (CursorIndex >= 0)
        {
            CursorPinnedByKeyboard?.Invoke(CursorIndex);
        }
    }

    [RelayCommand]
    public void StepPrevious() => StepDetail(-1);

    [RelayCommand]
    public void StepNext() => StepDetail(1);

    [RelayCommand]
    public void RotateActive()
    {
        if (ActivePhoto is { } photo)
        {
            RotatePhoto(photo);
        }
    }

    public void RotatePhoto(PhotoItem photo)
    {
        var next = (_rotations.GetValueOrDefault(photo.FullPath, 0) + 1) % 4;
        _rotations[photo.FullPath] = next;

        var idx = FindTileIndex(photo.FullPath);
        if (idx >= 0)
        {
            Items[idx].EffectiveRotationTurns = GetEffectiveRotation(photo.FullPath);
        }

        OnPropertyChanged(nameof(ActiveDetailRotation));
        OnPropertyChanged(nameof(BestShotEffectiveRotation));
    }

    [RelayCommand]
    public void ToggleInverted()
    {
        IsInverted = !IsInverted;
        foreach (var tile in Items)
        {
            tile.EffectiveRotationTurns = GetEffectiveRotation(tile.Photo.FullPath);
        }

        OnPropertyChanged(nameof(ActiveDetailRotation));
        OnPropertyChanged(nameof(BestShotEffectiveRotation));
    }

    [RelayCommand]
    public void ToggleDiagonal() => Guide = CompositionGeometry.ToggleDiagonal(Guide);

    [RelayCommand]
    public void ToggleGolden() => Guide = CompositionGeometry.ToggleGold(Guide);

    [RelayCommand]
    public void ZoomIn() => AdjustScale(1);

    [RelayCommand]
    public void ZoomOut() => AdjustScale(-1);

    [RelayCommand]
    public void TogglePickActive()
    {
        if (ActivePhoto is { } photo)
        {
            TogglePick(photo);
        }
    }

    [RelayCommand]
    public void ToggleBestShotActive()
    {
        if (ActivePhoto is { } photo)
        {
            ToggleBestShot(photo);
        }
    }

    [RelayCommand]
    public void ToggleProtectionActive()
    {
        if (ActivePhoto is { } photo)
        {
            ToggleProtection(photo);
        }
    }

    [RelayCommand]
    public void DiscardActive()
    {
        if (ActivePhoto is { } photo)
        {
            DiscardPhoto(photo);
        }
    }

    [RelayCommand]
    public void RestoreLastRejected()
    {
        if (_session is null)
        {
            return;
        }

        var restored = _session.RestoreLastRejected();
        if (restored is null)
        {
            return;
        }

        SaveFolderState();
        RebuildVisibleItems(preferredFileName: !ShowSelectionOnly ? restored.FileName : ActivePhoto?.FileName);

        if (UseLocalVision && !IsOnlineAiMode)
        {
            _ = RunLocalVisionAnalysisAsync(_modelManager.AreAllModelsPresent());
        }

        if (!ShowSelectionOnly && CursorIndex >= 0)
        {
            CursorPinnedByKeyboard?.Invoke(CursorIndex);
        }
    }

    [RelayCommand]
    public void RequestDeleteActive()
    {
        if (ActivePhoto is { } photo)
        {
            RequestConfirmDelete?.Invoke(photo);
        }
    }

    [RelayCommand]
    public void ToggleCompareBest()
    {
        if (!CanCompareWithBest)
        {
            return;
        }

        if (!IsDetailOpen && CursorIndex >= 0)
        {
            Inspect(CursorIndex);
        }

        Zoom = 1.0;
        IsComparingWithBest = !IsComparingWithBest;
    }

    [RelayCommand]
    public async Task ExportSelectionAsync()
    {
        if (_session is null || IsExporting || PickCount == 0)
        {
            return;
        }

        var picks = _session.GetPickedPhotos(bookOrder: true);
        if (picks.Count == 0)
        {
            return;
        }

        var sourceFolder = _session.FolderPath;
        var bestShot = _session.GetBestShotPhoto();

        IsExporting = true;
        try
        {
            var destination = await Task.Run(() => ExportService.ExportSelection(sourceFolder, picks, bestShot));
            _session.RememberExportFolder(destination);
            SaveFolderState();
            LastExportFolder = destination;
            RequestOpenSystemFolder?.Invoke(destination);
        }
        catch (Exception ex)
        {
            RequestShowError?.Invoke($"Export fehlgeschlagen: {ex.Message}");
        }
        finally
        {
            IsExporting = false;
        }
    }

    [RelayCommand]
    public void OpenLastExportFolder()
    {
        if (HasExportFolder && LastExportFolder is not null)
        {
            RequestOpenSystemFolder?.Invoke(LastExportFolder);
        }
    }

    public void TogglePick(PhotoItem photo)
    {
        if (_session is null)
        {
            return;
        }

        var oldIndex = FindTileIndex(photo.FullPath);
        _session.TogglePick(photo.FileName);
        SaveFolderState();

        if (ShowSelectionOnly && !_session.IsPicked(photo.FileName))
        {
            var preferred = oldIndex == CursorIndex ? null : ActivePhoto?.FileName;
            RebuildVisibleItems(preferredFileName: preferred, fallbackIndex: oldIndex);
            if (IsDetailOpen && CursorIndex >= 0)
            {
                PreloadDetailNeighbors(CursorIndex);
            }
        }
        else
        {
            SyncSessionMetadataToTiles();
        }
    }

    public void PickAndNext()
    {
        if (_session is null || ActivePhoto is not { } photo)
        {
            return;
        }

        if (!_session.IsPicked(photo.FileName))
        {
            _session.EnsurePicked(photo.FileName);
            SaveFolderState();
            SyncSessionMetadataToTiles();
        }

        Navigate(NavDirection.Right);
    }

    public void ToggleBestShot(PhotoItem photo)
    {
        if (_session is null)
        {
            return;
        }

        _session.ToggleBestShot(photo.FileName);
        SaveFolderState();
        SyncSessionMetadataToTiles();
    }

    public void ToggleProtection(PhotoItem photo)
    {
        if (_session is null)
        {
            return;
        }

        if (IsAiReviewRunning)
        {
            StopAiReview();
        }

        _session.ToggleProtected(photo.FileName);
        SaveFolderState();

        if (_session.IsProtected(photo.FileName))
        {
            _visionEntries.Remove(photo.FileName);
            _visionScores.Remove(photo.FileName);
            _aiVerdicts.Remove(photo.FileName);
            PruneMarkedVariants();
        }

        if (IsOnlineAiMode)
        {
            RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
        }
        else if (UseLocalVision)
        {
            RecomputeVisionScores();
            RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
            _ = RunLocalVisionAnalysisAsync(_modelManager.AreAllModelsPresent());
        }
        else
        {
            SyncSessionMetadataToTiles();
        }
    }

    public void DiscardPhoto(PhotoItem photo)
    {
        if (_session is null)
        {
            return;
        }

        if (IsAiReviewRunning)
        {
            StopAiReview();
        }

        var oldIndex = FindTileIndex(photo.FullPath);
        _session.Reject(photo.FileName);
        PruneMarkedVariants();
        SaveFolderState();

        var preferred = oldIndex == CursorIndex ? null : ActivePhoto?.FileName;
        RebuildVisibleItems(preferredFileName: preferred, fallbackIndex: oldIndex >= 0 ? oldIndex : CursorIndex);

        if (CursorIndex >= 0)
        {
            CursorPinnedByKeyboard?.Invoke(CursorIndex);
        }
    }

    public async Task DeletePhotoToRecycleBinAsync(PhotoItem photo)
    {
        if (_session is null)
        {
            return;
        }

        if (IsAiReviewRunning)
        {
            StopAiReview();
        }

        var oldIndex = FindTileIndex(photo.FullPath);
        try
        {
            await Task.Run(() => _recycleBin.MoveToRecycleBin(photo.FullPath));
        }
        catch (Exception ex)
        {
            RequestShowError?.Invoke(ex.Message);
            return;
        }

        _session.RemoveDeletedPhoto(photo.FileName);
        _visionEntries.Remove(photo.FileName);
        _visionScores.Remove(photo.FileName);
        _aiVerdicts.Remove(photo.FileName);
        PruneMarkedVariants();
        SaveFolderState();

        if (UseLocalVision)
        {
            RecomputeVisionScores();
        }

        var preferred = oldIndex == CursorIndex ? null : ActivePhoto?.FileName;
        RebuildVisibleItems(preferredFileName: preferred, fallbackIndex: oldIndex >= 0 ? oldIndex : CursorIndex);

        if (CursorIndex >= 0)
        {
            CursorPinnedByKeyboard?.Invoke(CursorIndex);
        }
    }

    public void MovePickInBook(PhotoItem photo, int delta)
    {
        if (_session is null || !_session.MovePick(photo.FileName, delta))
        {
            return;
        }

        SaveFolderState();
        RebuildVisibleItems(preferredFileName: photo.FileName);
    }

    public void ReorderPickInBook(string sourcePath, string targetPath)
    {
        if (_session is null)
        {
            return;
        }

        var sourceName = Path.GetFileName(sourcePath);
        var targetName = Path.GetFileName(targetPath);
        if (!_session.ReorderPick(sourceName, targetName))
        {
            return;
        }

        SaveFolderState();
        RebuildVisibleItems(preferredFileName: sourceName);
    }

    public void SaveOrSwitchBook(string id, string name, string goal, bool switchOnly)
    {
        if (_session is null)
        {
            return;
        }

        var previousId = _session.ActiveBook.Id;
        if (switchOnly)
        {
            _session.SwitchBook(id);
        }
        else
        {
            _session.SaveBook(id, name, goal);
        }

        SaveFolderState();

        if (!string.Equals(previousId, _session.ActiveBook.Id, StringComparison.Ordinal))
        {
            StopAnalysis();
            _visionEntries.Clear();
            _visionScores.Clear();
            _aiVerdicts.Clear();
            _markedVariantFileNames.Clear();
            IsDetailOpen = false;
            IsComparingWithBest = false;
            Zoom = 1.0;
            ShowSelectionOnly = false;
            UseBookOrder = true;
            IsOnlineAiMode = false;
            UseLocalVision = _session.ActiveBookState.UseVision;
            SortByRank = UseLocalVision;
            RebuildVisibleItems();

            if (UseLocalVision)
            {
                _ = RunLocalVisionAnalysisAsync(_modelManager.AreAllModelsPresent());
            }
        }
        else
        {
            ActiveBookName = _session.ActiveBook.Name;
            ActiveBookGoal = _session.ActiveBook.Goal;
        }
    }

    public void SetViewMode(bool selectionOnly)
    {
        var previous = ActivePhoto?.FileName;
        if (IsDetailOpen)
        {
            CloseDetail();
        }

        ShowSelectionOnly = selectionOnly;
        UseBookOrder = selectionOnly && !SortByRank;
        RebuildVisibleItems(preferredFileName: previous);

        if (CursorIndex >= 0)
        {
            CursorPinnedByKeyboard?.Invoke(CursorIndex);
        }
    }

    public void AdjustScale(double deltaSteps)
    {
        if (IsDetailOpen)
        {
            var nextZoom = Math.Clamp(Zoom + deltaSteps * 0.5, 1.0, 4.0);
            Zoom = Math.Round(nextZoom * 2.0) / 2.0;
            if (CursorIndex >= 0)
            {
                PreloadDetailNeighbors(CursorIndex);
            }
        }
        else
        {
            TileWidth = Math.Clamp(TileWidth + deltaSteps * 25.0, AppPreferences.MinTileWidth, AppPreferences.MaxTileWidth);
        }
    }

    public void ResetZoom()
    {
        if (IsDetailOpen)
        {
            Zoom = 1.0;
        }
    }

    public void Inspect(int index)
    {
        if ((uint)index >= (uint)Items.Count)
        {
            return;
        }

        foreach (var tile in Items)
        {
            tile.IsHovered = false;
        }

        Zoom = 1.0;
        IsComparingWithBest = false;
        CursorIndex = index;
        IsDetailOpen = true;
        PreloadDetailNeighbors(index);
    }

    public void TogglePreview()
    {
        if (IsDetailOpen)
        {
            CloseDetail();
        }
        else if (CursorIndex >= 0)
        {
            Inspect(CursorIndex);
        }
    }

    public void PinCursorFromPointer(int index)
    {
        if ((uint)index >= (uint)Items.Count)
        {
            return;
        }

        if (CursorIndex != index)
        {
            CursorIndex = index;
        }
    }

    public void SetHovered(int index, bool hovered)
    {
        if ((uint)index >= (uint)Items.Count)
        {
            return;
        }

        if (hovered)
        {
            for (var i = 0; i < Items.Count; i++)
            {
                if (i != index && Items[i].IsHovered)
                {
                    Items[i].IsHovered = false;
                }
            }

            Items[index].IsHovered = true;
            PinCursorFromPointer(index);
        }
        else
        {
            Items[index].IsHovered = false;
        }
    }

    public void Navigate(NavDirection direction)
    {
        if (Items.Count == 0)
        {
            return;
        }

        var current = CursorIndex < 0 ? 0 : CursorIndex;
        var cols = Columns;
        int next;

        switch (direction)
        {
            case NavDirection.Left:
                next = current - 1;
                break;
            case NavDirection.Right:
                next = current + 1;
                break;
            case NavDirection.Up:
                if (current < cols)
                {
                    return;
                }
                next = current - cols;
                break;
            case NavDirection.Down:
                if ((current / cols + 1) * cols >= Items.Count)
                {
                    return;
                }
                next = Math.Min(current + cols, Items.Count - 1);
                break;
            case NavDirection.Home:
                next = 0;
                break;
            case NavDirection.End:
                next = Items.Count - 1;
                break;
            default:
                return;
        }

        if ((uint)next >= (uint)Items.Count)
        {
            return;
        }

        if (IsDetailOpen)
        {
            Zoom = 1.0;
        }

        CursorIndex = next;
        CursorPinnedByKeyboard?.Invoke(next);
    }

    public void StepDetail(int delta)
    {
        if (!IsDetailOpen || Items.Count == 0)
        {
            return;
        }

        var next = CursorIndex + delta;
        if ((uint)next >= (uint)Items.Count)
        {
            return;
        }

        Zoom = 1.0;
        CursorIndex = next;
        CursorPinnedByKeyboard?.Invoke(next);
    }

    public async Task OpenFolderAsync(string folderPath)
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = new CancellationTokenSource();
        _scanCts = cts;

        StopAnalysis();
        _visionEntries.Clear();
        _visionScores.Clear();
        _aiVerdicts.Clear();
        _markedVariantFileNames.Clear();

        IsDetailOpen = false;
        IsComparingWithBest = false;
        Zoom = 1.0;
        ShowSelectionOnly = false;
        UseBookOrder = true;
        IsOnlineAiMode = false;
        UseLocalVision = false;
        SortByRank = false;
        _rotations.Clear();
        _bitmapService.Clear();
        _session = null;
        FolderError = null;
        CurrentFolderPath = folderPath;
        Items.Clear();
        DisplayedCount = 0;
        VisibleCount = 0;
        PickCount = 0;
        RejectedCount = 0;
        MarkedVariantCount = 0;
        BestShotPhoto = null;
        LastExportFolder = null;
        ActiveBookName = CurrentFolderName;
        ActiveBookGoal = string.Empty;
        CursorIndex = -1;
        IsLoadingFolder = true;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsGridVisible));

        try
        {
            var defaultBookName = CurrentFolderName;
            var result = await Task.Run(() =>
            {
                var photos = ImageCatalog.ScanFolder(folderPath);
                var state = FolderStateStore.Load(folderPath, defaultBookName);
                return (photos, state);
            }, cts.Token);

            if (cts.IsCancellationRequested)
            {
                return;
            }

            _session = new FolderSession(folderPath, result.photos, result.state);
            UseLocalVision = _session.ActiveBookState.UseVision;
            SortByRank = UseLocalVision;
            RebuildVisibleItems();

            if (Items.Count > 0)
            {
                var preloadPhotos = Items.Take(24).Select(t => t.Photo).ToArray();
                _bitmapService.PreloadGridRange(preloadPhotos, 0, preloadPhotos.Length, 800);
            }

            _preferences.LastImageFolder = folderPath;
            SchedulePreferencesSave();

            if (UseLocalVision)
            {
                _ = RunLocalVisionAnalysisAsync(_modelManager.AreAllModelsPresent());
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore superseded folder open.
        }
        catch (Exception ex)
        {
            FolderError = $"Ordner konnte nicht gelesen werden: {ex.Message}";
        }
        finally
        {
            if (!cts.IsCancellationRequested)
            {
                IsLoadingFolder = false;
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsGridVisible));
            }
        }
    }

    private async Task RunAiReviewBatchAsync(
        IReadOnlyList<PhotoItem> requestedPhotos,
        AiProvider provider,
        string model,
        string baseUrl,
        string? apiKey)
    {
        StopAiReview();

        var token = Guid.NewGuid();
        _aiRunToken = token;
        var cts = new CancellationTokenSource();
        _aiReviewCts = cts;

        // Pre-load cached verdicts for requested photos so already evaluated images count immediately.
        var pending = new List<PhotoItem>();
        foreach (var photo in requestedPhotos)
        {
            if (_aiVerdicts.ContainsKey(photo.FileName))
            {
                continue;
            }

            var cached = ReviewCacheStore.TryLoad(photo, provider, model);
            if (cached is not null)
            {
                _aiVerdicts[photo.FileName] = cached;
            }
            else
            {
                pending.Add(photo);
            }
        }

        AiTotal = requestedPhotos.Count;
        AiProcessed = requestedPhotos.Count - pending.Count;
        AiCurrentFile = string.Empty;
        IsAiReviewRunning = true;
        RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);

        try
        {
            foreach (var photo in pending)
            {
                cts.Token.ThrowIfCancellationRequested();
                if (_aiRunToken != token)
                {
                    return;
                }

                AiCurrentFile = photo.FileName;
                OnPropertyChanged(nameof(StatusText));

                var cached = ReviewCacheStore.TryLoad(photo, provider, model);
                if (cached is not null)
                {
                    _aiVerdicts[photo.FileName] = cached;
                    AiProcessed++;
                    SyncSessionMetadataToTiles();
                    continue;
                }

                try
                {
                    var verdict = await _photoReviewService.EvaluatePhotoAsync(
                        photo,
                        provider,
                        model,
                        baseUrl,
                        apiKey,
                        cts.Token);

                    if (_aiRunToken != token || cts.IsCancellationRequested)
                    {
                        return;
                    }

                    ReviewCacheStore.Save(photo, provider, model, verdict);
                    _aiVerdicts[photo.FileName] = verdict;
                    AiProcessed++;
                    RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
                }
                catch (AiReviewException ex) when (ex.Message.Contains("Vorschau", StringComparison.OrdinalIgnoreCase))
                {
                    // Skip unreadable image file and continue batch.
                    AiProcessed++;
                }
            }

            if (_aiRunToken == token && !cts.IsCancellationRequested)
            {
                IsAiReviewRunning = false;
                RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
            }
        }
        catch (OperationCanceledException)
        {
            if (_aiRunToken == token)
            {
                IsAiReviewRunning = false;
            }
        }
        catch (Exception ex)
        {
            if (_aiRunToken == token)
            {
                IsAiReviewRunning = false;
                RequestShowError?.Invoke(ex.Message);
            }
        }
    }

    private async Task RunLocalVisionAnalysisAsync(bool allowOnnx)
    {
        if (_session is null)
        {
            return;
        }

        StopVisionAnalysis();

        var session = _session;
        var folderPath = session.FolderPath;
        var photos = session.AllPhotos.ToList();
        var protectedNames = new HashSet<string>(session.State.ProtectedNames, StringComparer.OrdinalIgnoreCase);
        var rejectedNames = new HashSet<string>(session.ActiveBookState.Rejected, StringComparer.OrdinalIgnoreCase);

        var token = Guid.NewGuid();
        _visionRunToken = token;
        var cts = new CancellationTokenSource();
        _visionCts = cts;

        UsedOnnxInLastRun = allowOnnx && _modelManager.AreAllModelsPresent();
        VisionProcessed = 0;
        VisionTotal = photos.Count;
        VisionCurrentFile = string.Empty;
        IsVisionRunning = true;

        var progress = new Progress<(int Done, string FileName)>(p =>
        {
            if (_visionRunToken == token && !cts.IsCancellationRequested)
            {
                VisionProcessed = p.Done;
                VisionCurrentFile = p.FileName;
                OnPropertyChanged(nameof(StatusText));
            }
        });

        try
        {
            var result = await Task.Run(() =>
            {
                var cachedEntries = VisionCacheStore.Load(folderPath);
                var updatedCache = new Dictionary<string, VisionCacheEntry>(cachedEntries, StringComparer.OrdinalIgnoreCase);
                var activeEntries = new Dictionary<string, VisionCacheEntry>(StringComparer.OrdinalIgnoreCase);

                for (var i = 0; i < photos.Count; i++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    var photo = photos[i];

                    if (!protectedNames.Contains(photo.FileName) && !rejectedNames.Contains(photo.FileName))
                    {
                        if (cachedEntries.TryGetValue(photo.FileName, out var cached) &&
                            cached.ModifiedTicksUtc == photo.LastWriteTimeUtc.Ticks &&
                            cached.FileSize == photo.FileSize &&
                            (!allowOnnx || cached.UsedOnnx))
                        {
                            activeEntries[photo.FileName] = cached;
                        }
                        else
                        {
                            var decoded = _visionDecoder.Decode(photo.FullPath, 768, cts.Token);
                            if (decoded is not null)
                            {
                                var analysis = _visionAnalyzer.Analyze(decoded, allowOnnx, cts.Token);
                                var entry = new VisionCacheEntry(
                                    photo.LastWriteTimeUtc.Ticks,
                                    photo.FileSize,
                                    analysis.UsedOnnx,
                                    analysis.Metrics,
                                    analysis.Technical);
                                activeEntries[photo.FileName] = entry;
                                updatedCache[photo.FileName] = entry;
                            }
                        }
                    }

                    if (photos.Count <= 32 || i % 4 == 0 || i == photos.Count - 1)
                    {
                        ((IProgress<(int, string)>)progress).Report((i + 1, photo.FileName));
                    }
                }

                cts.Token.ThrowIfCancellationRequested();
                VisionCacheStore.Save(folderPath, updatedCache);

                var scoreInputs = activeEntries.ToDictionary(
                    kv => kv.Key,
                    kv => kv.Value.Metrics,
                    StringComparer.OrdinalIgnoreCase);
                var scores = PercentileRanker.ComputeScores(scoreInputs);
                var anyOnnx = activeEntries.Values.Any(v => v.UsedOnnx);
                return (activeEntries, scores, anyOnnx);
            }, cts.Token);

            if (_visionRunToken != token || cts.IsCancellationRequested)
            {
                return;
            }

            _visionEntries.Clear();
            foreach (var (k, v) in result.activeEntries)
            {
                _visionEntries[k] = v;
            }

            _visionScores.Clear();
            foreach (var (k, s) in result.scores)
            {
                _visionScores[k] = s;
            }

            UsedOnnxInLastRun = result.anyOnnx || (allowOnnx && _modelManager.AreAllModelsPresent());
            VisionProcessed = photos.Count;
            IsVisionRunning = false;
            RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
        }
        catch (OperationCanceledException)
        {
            if (_visionRunToken == token)
            {
                IsVisionRunning = false;
            }
        }
        catch (Exception ex)
        {
            if (_visionRunToken == token)
            {
                IsVisionRunning = false;
                RequestShowError?.Invoke($"Lokale Bildanalyse fehlgeschlagen: {ex.Message}");
            }
        }
    }

    private void RecomputeVisionScores()
    {
        if (_session is null)
        {
            return;
        }

        var visibleInputs = new Dictionary<string, CompositionMetrics>(StringComparer.OrdinalIgnoreCase);
        foreach (var photo in _session.GetVisiblePhotos())
        {
            if (!_session.IsProtected(photo.FileName) &&
                _visionEntries.TryGetValue(photo.FileName, out var entry))
            {
                visibleInputs[photo.FileName] = entry.Metrics;
            }
        }

        var scores = PercentileRanker.ComputeScores(visibleInputs);
        _visionScores.Clear();
        foreach (var (k, s) in scores)
        {
            _visionScores[k] = s;
        }
    }

    private IReadOnlyList<PhotoItem> GetAllowedPhotos(IReadOnlyList<PhotoItem> photos)
    {
        if (_session is null)
        {
            return [];
        }

        var visibleSet = new HashSet<string>(_session.GetVisiblePhotos().Select(p => p.FileName), StringComparer.OrdinalIgnoreCase);
        return photos.Where(p => visibleSet.Contains(p.FileName) && !_session.IsProtected(p.FileName)).ToList();
    }

    private IReadOnlyList<PhotoItem> GetAllowedVariants()
    {
        if (_session is null || _markedVariantFileNames.Count == 0)
        {
            return [];
        }

        var visibleByName = _session.GetVisiblePhotos().ToDictionary(p => p.FileName, StringComparer.OrdinalIgnoreCase);
        var list = new List<PhotoItem>(_markedVariantFileNames.Count);
        foreach (var name in _markedVariantFileNames)
        {
            if (visibleByName.TryGetValue(name, out var photo) && !_session.IsProtected(name))
            {
                list.Add(photo);
            }
        }
        return list;
    }

    private void PruneMarkedVariants()
    {
        if (_session is null)
        {
            _markedVariantFileNames.Clear();
            MarkedVariantCount = 0;
            return;
        }

        var visibleSet = new HashSet<string>(_session.GetVisiblePhotos().Select(p => p.FileName), StringComparer.OrdinalIgnoreCase);
        _markedVariantFileNames.RemoveAll(n => !visibleSet.Contains(n) || _session.IsProtected(n));
        MarkedVariantCount = _markedVariantFileNames.Count;
    }

    private void SyncVariantCountersAndTiles()
    {
        PruneMarkedVariants();
        var variantSet = new HashSet<string>(_markedVariantFileNames, StringComparer.OrdinalIgnoreCase);
        foreach (var tile in Items)
        {
            tile.IsVariantMarked = variantSet.Contains(tile.Photo.FileName);
        }
    }

    private void RebuildVisibleItems(string? preferredFileName = null, int? fallbackIndex = null)
    {
        if (_session is null)
        {
            Items.Clear();
            DisplayedCount = 0;
            CursorIndex = -1;
            return;
        }

        PruneMarkedVariants();
        var variantSet = new HashSet<string>(_markedVariantFileNames, StringComparer.OrdinalIgnoreCase);

        var visiblePhotos = _session.GetVisiblePhotos();
        var pickedInOrder = _session.GetPickedPhotos(UseBookOrder);
        var baseList = ShowSelectionOnly ? pickedInOrder : visiblePhotos;

        IReadOnlyList<PhotoItem> activeList;
        if (IsRankSort && !IsManualSequence)
        {
            activeList = baseList
                .Select((photo, idx) => (Photo: photo, Index: idx, Score: GetScoreForPhoto(photo.FileName) ?? -1))
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Index)
                .Select(x => x.Photo)
                .ToList();
        }
        else
        {
            activeList = baseList;
        }

        Items.Clear();
        var showHint = ShowHoverShortcutHint;
        var showPickNext = ShowPickNextHint;
        var guide = Guide;
        var manualSeq = IsManualSequence;
        var totalPicks = pickedInOrder.Count;
        var showScore = (UseLocalVision || IsOnlineAiMode) && SortByRank && !manualSeq;

        for (var i = 0; i < activeList.Count; i++)
        {
            var photo = activeList[i];
            var pickIdx = _session.GetPickIndex(photo.FileName);
            var isProtected = _session.IsProtected(photo.FileName);
            var tile = new PhotoTileViewModel(photo, i)
            {
                EffectiveRotationTurns = GetEffectiveRotation(photo.FullPath),
                Guide = guide,
                ShowHoverShortcutHint = showHint,
                ShowPickNextHint = showPickNext,
                IsPicked = pickIdx >= 0,
                IsBestShot = _session.IsBestShot(photo.FileName),
                IsProtected = isProtected,
                IsVariantMarked = variantSet.Contains(photo.FileName),
                PickNumberText = ShowSelectionOnly && pickIdx >= 0 ? $"{pickIdx + 1:D2}" : string.Empty,
                IsManualSequence = manualSeq,
                CanMoveEarlier = manualSeq && pickIdx > 0,
                CanMoveLater = manualSeq && pickIdx >= 0 && pickIdx < totalPicks - 1
            };

            ApplyScoreAndTechnicalToTile(tile, showScore);
            Items.Add(tile);
        }

        DisplayedCount = Items.Count;
        SyncSessionCounters();

        var nextCursor = -1;
        if (!string.IsNullOrEmpty(preferredFileName))
        {
            for (var i = 0; i < Items.Count; i++)
            {
                if (string.Equals(Items[i].Photo.FileName, preferredFileName, StringComparison.OrdinalIgnoreCase))
                {
                    nextCursor = i;
                    break;
                }
            }
        }

        if (nextCursor < 0 && Items.Count > 0)
        {
            nextCursor = fallbackIndex.HasValue
                ? Math.Clamp(fallbackIndex.Value, 0, Items.Count - 1)
                : 0;
        }

        CursorIndex = -1;
        CursorIndex = nextCursor;

        if (Items.Count == 0 && IsDetailOpen)
        {
            IsDetailOpen = false;
            IsComparingWithBest = false;
            Zoom = 1.0;
        }

        OnPropertyChanged(nameof(IsGridVisible));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ActiveTechnicalSummary));
        OnPropertyChanged(nameof(HasActiveVisionInfo));
        OnPropertyChanged(nameof(ActiveAiVerdictText));
        OnPropertyChanged(nameof(HasActiveAiVerdict));
        OnPropertyChanged(nameof(ShowZoomHintInDetail));
    }

    private void SyncSessionMetadataToTiles()
    {
        if (_session is null)
        {
            return;
        }

        PruneMarkedVariants();
        var variantSet = new HashSet<string>(_markedVariantFileNames, StringComparer.OrdinalIgnoreCase);
        var manualSeq = IsManualSequence;
        var totalPicks = _session.GetPickedPhotos(bookOrder: true).Count;
        var showScore = (UseLocalVision || IsOnlineAiMode) && SortByRank && !manualSeq;

        foreach (var tile in Items)
        {
            var fileName = tile.Photo.FileName;
            var pickIdx = _session.GetPickIndex(fileName);
            tile.IsPicked = pickIdx >= 0;
            tile.IsBestShot = _session.IsBestShot(fileName);
            tile.IsProtected = _session.IsProtected(fileName);
            tile.IsVariantMarked = variantSet.Contains(fileName);
            tile.PickNumberText = ShowSelectionOnly && pickIdx >= 0 ? $"{pickIdx + 1:D2}" : string.Empty;
            tile.IsManualSequence = manualSeq;
            tile.CanMoveEarlier = manualSeq && pickIdx > 0;
            tile.CanMoveLater = manualSeq && pickIdx >= 0 && pickIdx < totalPicks - 1;
            ApplyScoreAndTechnicalToTile(tile, showScore);
        }

        SyncSessionCounters();
    }

    private int? GetScoreForPhoto(string fileName)
    {
        if (_session is not null && _session.IsProtected(fileName))
        {
            return null;
        }

        if (IsOnlineAiMode)
        {
            return _aiVerdicts.TryGetValue(fileName, out var verdict) ? verdict.Score : null;
        }

        if (UseLocalVision)
        {
            return _visionScores.TryGetValue(fileName, out var score) ? score : null;
        }

        return null;
    }

    private void ApplyScoreAndTechnicalToTile(PhotoTileViewModel tile, bool showScore)
    {
        if (tile.IsProtected || (!UseLocalVision && !IsOnlineAiMode))
        {
            tile.Score = null;
            tile.ShowScore = false;
            tile.ShowSoftBadge = false;
            tile.ShowExposureBadge = false;
            tile.TechnicalTooltip = string.Empty;
            return;
        }

        tile.Score = GetScoreForPhoto(tile.Photo.FileName);
        tile.ShowScore = showScore && tile.Score.HasValue;

        if (!IsOnlineAiMode && ShowTechnicalCheck && _visionEntries.TryGetValue(tile.Photo.FileName, out var entry))
        {
            tile.ShowSoftBadge = entry.Technical.IsSoft;
            tile.ShowExposureBadge = entry.Technical.Exposure != ExposureStatus.Ok;
            tile.TechnicalTooltip =
                $"Schärfe: {entry.Technical.SharpnessScore:0}/100 ({(entry.Technical.IsSoft ? "Unscharf" : "Scharf")}) · Belichtung: {FormatExposure(entry.Technical.Exposure)}";
        }
        else
        {
            tile.ShowSoftBadge = false;
            tile.ShowExposureBadge = false;
            tile.TechnicalTooltip = string.Empty;
        }
    }

    private void SyncSessionCounters()
    {
        if (_session is null)
        {
            return;
        }

        VisibleCount = _session.GetVisiblePhotos().Count;
        PickCount = _session.GetPickedPhotos(bookOrder: true).Count;
        RejectedCount = _session.ActiveBookState.Rejected.Count;
        ActiveBookName = _session.ActiveBook.Name;
        ActiveBookGoal = _session.ActiveBook.Goal;
        BestShotPhoto = _session.GetBestShotPhoto();

        var exportDir = _session.ActiveBookState.LastExportFolder;
        LastExportFolder = !string.IsNullOrEmpty(exportDir) && Directory.Exists(exportDir) ? exportDir : null;

        OnPropertyChanged(nameof(IsActivePicked));
        OnPropertyChanged(nameof(IsActiveBestShot));
        OnPropertyChanged(nameof(IsActiveProtected));
        OnPropertyChanged(nameof(CanCompareWithBest));
        OnPropertyChanged(nameof(CanMarkActiveVariant));
        OnPropertyChanged(nameof(ActivePickLabel));
        OnPropertyChanged(nameof(ActiveBestLabel));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ActiveTechnicalSummary));
        OnPropertyChanged(nameof(HasActiveVisionInfo));
        OnPropertyChanged(nameof(ActiveAiVerdictText));
        OnPropertyChanged(nameof(HasActiveAiVerdict));
        OnPropertyChanged(nameof(ShowZoomHintInDetail));

        if (IsComparingWithBest && !CanCompareWithBest)
        {
            IsComparingWithBest = false;
        }
    }

    private static string FormatExposure(ExposureStatus status) => status switch
    {
        ExposureStatus.Ok => "OK",
        ExposureStatus.Underexposed => "Unterbelichtet",
        ExposureStatus.Overexposed => "Überbelichtet",
        ExposureStatus.HighContrastClipping => "Lichter/Tiefen beschnitten",
        _ => "OK"
    };

    private int FindTileIndex(string fullPath)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (string.Equals(Items[i].Photo.FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private int GetEffectiveRotation(string fullPath)
    {
        var baseTurns = _rotations.GetValueOrDefault(fullPath, 0);
        return (baseTurns + (IsInverted ? 2 : 0)) % 4;
    }

    private void PreloadDetailNeighbors(int index)
    {
        if (Items.Count == 0)
        {
            return;
        }

        var photos = new PhotoItem[Items.Count];
        for (var i = 0; i < Items.Count; i++)
        {
            photos[i] = Items[i].Photo;
        }

        _bitmapService.PreloadNeighbors(photos, index, DetailMaxPixels);
    }

    private void SaveFolderState()
    {
        if (_session is null)
        {
            return;
        }

        try
        {
            FolderStateStore.Save(_session.FolderPath, _session.State);
        }
        catch
        {
            // Ignore transient disk write failures during rapid sifting.
        }
    }

    private void SchedulePreferencesSave()
    {
        _savePrefsCts?.Cancel();
        _savePrefsCts?.Dispose();
        var cts = new CancellationTokenSource();
        _savePrefsCts = cts;

        var snapshot = new AppPreferences
        {
            LastImageFolder = _preferences.LastImageFolder,
            TileWidth = _preferences.TileWidth,
            ThemeMode = _preferences.ThemeMode,
            AutoCheckUpdates = _preferences.AutoCheckUpdates,
            SkippedUpdateVersion = _preferences.SkippedUpdateVersion
        };

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, cts.Token);
                PreferencesStore.Save(snapshot);
            }
            catch
            {
                // Ignore cancelled or transient preference save failures.
            }
        }, cts.Token);
    }

    private async Task CheckForUpdatesFromCommandAsync()
    {
        await Updater.CheckForUpdatesManualAsync();
        if (!Updater.HasAvailableUpdate)
        {
            OpenSettings();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopAnalysis();
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _savePrefsCts?.Cancel();
        _savePrefsCts?.Dispose();
        _visionAnalyzer.Dispose();
        _photoReviewService.Dispose();
        Updater.Dispose();
    }
}
