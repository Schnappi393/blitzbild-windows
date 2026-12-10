using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Blitzbild.Ai;
using Blitzbild.App.Services;
using Blitzbild.App.Views;
using Blitzbild.Core.Books;
using Blitzbild.Core.Commands;
using Blitzbild.Core.Diagnostics;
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
    private readonly AiSettingsStore _aiSettingsStore;
    private readonly ISecretStore _secretStore;
    private readonly PhotoReviewService _photoReviewService;
    private readonly OnnxModelManager _modelManager;
    private readonly OnnxCompositionAnalyzer _visionAnalyzer;
    private readonly CompositeImageDecoder _visionDecoder = new();

    private readonly Dictionary<string, int> _rotations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PhotoVerdict> _aiVerdicts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CompositionMetrics> _visionMetrics = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TechnicalMetrics> _visionTechnical = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _visionScores = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _markedVariantFileNames = [];
    private readonly AppPreferences _preferences;

    private FolderSession? _session;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _savePrefsCts;
    private CancellationTokenSource? _aiReviewCts;
    private CancellationTokenSource? _visionCts;
    private Guid _aiRunToken;
    private Guid _visionRunToken;
    private string? _activeAiModel;
    private bool _disposed;

    public MainWindowViewModel(
        AvaloniaBitmapService bitmapService,
        IRecycleBinService? recycleBin = null,
        AiSettingsStore? aiSettingsStore = null,
        ISecretStore? secretStore = null,
        OnnxModelManager? modelManager = null)
    {
        _bitmapService = bitmapService;
        _recycleBin = recycleBin ?? new PlatformRecycleBinService();
        _aiSettingsStore = aiSettingsStore ?? new AiSettingsStore();
        _secretStore = secretStore ?? new DpapiSecretStore();
        _photoReviewService = new PhotoReviewService();
        _modelManager = modelManager ?? new OnnxModelManager();
        _visionAnalyzer = new OnnxCompositionAnalyzer(_modelManager);
        _preferences = PreferencesStore.Load();
        _tileWidth = _preferences.TileWidth;
        _themeMode = _preferences.ThemeMode;
        _useDynamicWindowsColors = _preferences.UseDynamicWindowsColors;
        _isSidebarOpen = _preferences.IsSidebarOpen;
        RestoreSidebarFoldersFromPreferences();

        IUpdateService updateService = App.LaunchOptions.SimulateUpdate
            ? new SimulatedUpdateService()
            : new GitHubUpdateService();
        Updater = new UpdateViewModel(updateService, _preferences, SchedulePreferencesSave);

        _diagnosticErrorCount = AppDiagnostics.Default.ErrorCount;
        _diagnosticWarningCount = AppDiagnostics.Default.WarningCount;
        AppDiagnostics.Default.EntryAdded += OnDiagnosticEntryAdded;
        AppDiagnostics.Default.Cleared += OnDiagnosticsCleared;
    }

    public UpdateViewModel Updater { get; }
    public AiSettingsStore AiSettingsStore => _aiSettingsStore;
    public ISecretStore SecretStore => _secretStore;
    public OnnxModelManager OnnxModelManager => _modelManager;

    public event Action? RequestOpenFolder;
    public event Action<int>? CursorPinnedByKeyboard;
    public event Action<IReadOnlyList<BookDefinition>, string>? RequestOpenBookEditor;
    public event Action? RequestOpenCommandPalette;
    public event Action<AiProvider>? RequestOpenSettings;
    public event Action? RequestOpenDiagnostics;
    public event Action<PhotoItem>? RequestConfirmDelete;
    public event Action<string>? RequestShowError;
    public event Action<string>? RequestOpenSystemFolder;
    public Func<AiProvider, string, int, int, int, AiReviewScope, Task<AiReviewScope?>>? PromptAiReviewAsync { get; set; }
    public Func<BookDefinition, IReadOnlyList<PhotoItem>, AiProvider, Task<VariantComparisonResult?>>? PromptVariantComparisonAsync { get; set; }
    public Func<OnnxModelManager, Task<ModelSetupChoice>>? PromptModelSetupAsync { get; set; }

    public ObservableCollection<PhotoTileViewModel> Items { get; } = [];
    public ObservableCollection<SidebarFolderItem> SidebarFolders { get; } = [];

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
    [NotifyPropertyChangedFor(nameof(ActiveAiVerdictText))]
    [NotifyPropertyChangedFor(nameof(HasActiveAiVerdict))]
    [NotifyPropertyChangedFor(nameof(ShowZoomHintInDetail))]
    private int _cursorIndex = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailPhoto))]
    [NotifyPropertyChangedFor(nameof(ActiveDetailRotation))]
    [NotifyPropertyChangedFor(nameof(DetailMaxPixels))]
    [NotifyPropertyChangedFor(nameof(IsGridVisible))]
    [NotifyPropertyChangedFor(nameof(ShowSidebar))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(CanStepPrev))]
    [NotifyPropertyChangedFor(nameof(CanStepNext))]
    private bool _isDetailOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSidebar))]
    [NotifyPropertyChangedFor(nameof(SidebarToggleTooltip))]
    private bool _isSidebarOpen = true;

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
    [NotifyPropertyChangedFor(nameof(IsAnyAiModeActive))]
    [NotifyPropertyChangedFor(nameof(IsLocalVisionActive))]
    [NotifyPropertyChangedFor(nameof(IsGeminiActive))]
    [NotifyPropertyChangedFor(nameof(IsOllamaActive))]
    [NotifyPropertyChangedFor(nameof(IsLmStudioActive))]
    [NotifyPropertyChangedFor(nameof(AiMenuButtonLabel))]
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
    [NotifyPropertyChangedFor(nameof(IsManualModeActive))]
    [NotifyPropertyChangedFor(nameof(IsAnyAiModeActive))]
    [NotifyPropertyChangedFor(nameof(IsLocalVisionActive))]
    [NotifyPropertyChangedFor(nameof(AiMenuButtonLabel))]
    [NotifyPropertyChangedFor(nameof(IsRankSort))]
    [NotifyPropertyChangedFor(nameof(IsNameSort))]
    [NotifyPropertyChangedFor(nameof(IsBookOrderSort))]
    [NotifyPropertyChangedFor(nameof(IsManualSequence))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(ActiveAiVerdictText))]
    [NotifyPropertyChangedFor(nameof(HasActiveAiVerdict))]
    [NotifyPropertyChangedFor(nameof(ShowZoomHintInDetail))]
    private bool _useLocalVision;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeminiActive))]
    [NotifyPropertyChangedFor(nameof(IsOllamaActive))]
    [NotifyPropertyChangedFor(nameof(IsLmStudioActive))]
    [NotifyPropertyChangedFor(nameof(AiMenuButtonLabel))]
    [NotifyPropertyChangedFor(nameof(AnalysisLabel))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(ActiveAiVerdictText))]
    private AiProvider _activeAiProvider = AiProvider.Gemini;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRankSort))]
    [NotifyPropertyChangedFor(nameof(IsNameSort))]
    [NotifyPropertyChangedFor(nameof(IsBookOrderSort))]
    [NotifyPropertyChangedFor(nameof(IsManualSequence))]
    private bool _sortByRank;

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
    private int _aiProcessed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressCounter))]
    [NotifyPropertyChangedFor(nameof(AnalysisProgressPercent))]
    private int _aiTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AnalysisCurrentFile))]
    private string _aiCurrentFile = string.Empty;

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
    [NotifyPropertyChangedFor(nameof(AiMenuButtonLabel))]
    [NotifyPropertyChangedFor(nameof(AnalysisLabel))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(ActiveAiVerdictText))]
    private bool _usedOnnxInLastRun;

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

    [ObservableProperty]
    private bool _useDynamicWindowsColors = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiagnosticErrors))]
    [NotifyPropertyChangedFor(nameof(DiagnosticsTooltip))]
    private int _diagnosticErrorCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiagnosticsTooltip))]
    private int _diagnosticWarningCount;

    public bool HasDiagnosticErrors => DiagnosticErrorCount > 0;
    public string DiagnosticsTooltip => DiagnosticErrorCount > 0
        ? $"Diagnose, Fehler & Logs ({DiagnosticErrorCount} Fehler · Strg+Umschalt+D)"
        : DiagnosticWarningCount > 0
            ? $"Diagnose, Fehler & Logs ({DiagnosticWarningCount} Warnungen · Strg+Umschalt+D)"
            : "Diagnose, Fehler & Logs (Strg+Umschalt+D)";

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
    public bool ShowSidebar => IsSidebarOpen && !IsDetailOpen;
    public bool HasSidebarFolders => SidebarFolders.Count > 0;
    public string SidebarToggleTooltip => IsSidebarOpen ? "Seitenleiste ausblenden (Strg+B)" : "Seitenleiste einblenden (Strg+B)";
    public bool ShowEmptyStateOverlay => HasFolder && !IsLoadingFolder && DisplayedCount == 0;
    public bool IsGridVisible => HasFolder && !ShowEmptyStateOverlay && !IsDetailOpen;
    public bool HasActivePhoto => ActivePhoto is not null;
    public bool HasRejected => RejectedCount > 0;
    public bool HasBookGoal => !string.IsNullOrWhiteSpace(ActiveBookGoal);
    public bool HasExportFolder => !string.IsNullOrEmpty(LastExportFolder) && Directory.Exists(LastExportFolder);
    public bool IsAnalysisRunning => IsAiReviewRunning || IsVisionRunning;
    public bool CanStartAnalysis => HasFolder && !IsAnalysisRunning;

    public bool IsAnyAiModeActive => IsOnlineAiMode || UseLocalVision;
    public bool IsManualModeActive => !IsOnlineAiMode && !UseLocalVision;
    public bool IsLocalVisionActive => UseLocalVision && !IsOnlineAiMode;
    public bool IsGeminiActive => IsOnlineAiMode && ActiveAiProvider == AiProvider.Gemini;
    public bool IsOllamaActive => IsOnlineAiMode && ActiveAiProvider == AiProvider.Ollama;
    public bool IsLmStudioActive => IsOnlineAiMode && ActiveAiProvider == AiProvider.LmStudio;

    public string AiMenuButtonLabel
    {
        get
        {
            if (IsOnlineAiMode)
            {
                return ActiveAiProvider.DisplayName();
            }

            if (UseLocalVision)
            {
                return UsedOnnxInLastRun ? "Lokal ONNX" : "Geometrie";
            }

            return "KI-Bewertung";
        }
    }

    public bool IsManualSequence => ShowSelectionOnly && UseBookOrder && !SortByRank;
    public bool IsRankSort => SortByRank && (IsOnlineAiMode || UseLocalVision);
    public bool IsBookOrderSort => IsManualSequence;
    public bool IsNameSort => !IsBookOrderSort && !IsRankSort;
    public bool CanExport => PickCount > 0 && !IsExporting;
    public string ExportButtonLabel => IsExporting ? "Kopiert …" : "Auswahl exportieren";

    public string AnalysisLabel => IsVisionRunning
        ? (UsedOnnxInLastRun ? "Lokale KI (ONNX)" : "Lokale Geometrie")
        : ActiveAiProvider.DisplayName();

    public string AnalysisCurrentFile => IsVisionRunning ? VisionCurrentFile : AiCurrentFile;

    public string AnalysisProgressCounter => IsVisionRunning
        ? $"{VisionProcessed} von {VisionTotal}"
        : $"{AiProcessed} von {AiTotal}";

    public double AnalysisProgressPercent
    {
        get
        {
            var processed = IsVisionRunning ? VisionProcessed : AiProcessed;
            var total = IsVisionRunning ? VisionTotal : AiTotal;
            return total <= 0 ? 0.0 : Math.Clamp(100.0 * processed / total, 0.0, 100.0);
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
        ActivePhoto is not null &&
        _session is not null &&
        !_session.IsProtected(ActivePhoto.FileName) &&
        ((IsOnlineAiMode && _aiVerdicts.ContainsKey(ActivePhoto.FileName)) ||
         (UseLocalVision && _visionScores.ContainsKey(ActivePhoto.FileName)));

    public string ActiveAiVerdictText
    {
        get
        {
            if (!HasActiveAiVerdict || ActivePhoto is null)
            {
                return string.Empty;
            }

            if (IsOnlineAiMode && _aiVerdicts.TryGetValue(ActivePhoto.FileName, out var verdict))
            {
                return $"{ActiveAiProvider.DisplayName()} · {verdict.Score}/100 · {verdict.Reason}";
            }

            if (UseLocalVision && _visionScores.TryGetValue(ActivePhoto.FileName, out var score))
            {
                var label = UsedOnnxInLastRun ? "Lokale KI (ONNX)" : "Lokale Geometrie";
                if (_visionTechnical.TryGetValue(ActivePhoto.FileName, out var tech))
                {
                    var tip = BuildTechnicalTooltip(tech);
                    return string.IsNullOrEmpty(tip)
                        ? $"{label} · {score}/100 · Schärfe {tech.SharpnessScore:0} %"
                        : $"{label} · {score}/100 · {tip}";
                }
                return $"{label} · {score}/100";
            }

            return string.Empty;
        }
    }

    public bool ShowZoomHintInDetail => !HasActiveAiVerdict;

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

            if (IsVisionRunning)
            {
                var mode = UsedOnnxInLastRun ? "Lokale KI (ONNX)" : "Lokale Geometrie";
                return $"{mode} · {VisionProcessed} von {VisionTotal} analysiert";
            }

            if (UseLocalVision)
            {
                var mode = UsedOnnxInLastRun ? "Lokale KI (ONNX)" : "Lokale Geometrie";
                return $"{mode} · {_visionScores.Count} bewertet · {PickCount} ausgewählt";
            }

            if (IsAiReviewRunning)
            {
                return $"{ActiveAiProvider.DisplayName()} · {AiProcessed} von {AiTotal} bewertet";
            }

            if (IsOnlineAiMode)
            {
                return $"{ActiveAiProvider.DisplayName()} · {_aiVerdicts.Count} bewertet · {PickCount} ausgewählt";
            }

            return $"{VisibleCount} Bilder · {PickCount} ausgewählt";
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
        SheetCommandId.ManualMode
            or SheetCommandId.LocalVisionMode
            or SheetCommandId.GeminiMode
            or SheetCommandId.OllamaMode
            or SheetCommandId.LmStudioMode => CanStartAnalysis,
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
            case SheetCommandId.ToggleSidebar:
                ToggleSidebar();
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
            case SheetCommandId.OpenDiagnostics:
                OpenDiagnostics();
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
            case SheetCommandId.GeminiMode:
                _ = BeginGeminiReviewAsync();
                break;
            case SheetCommandId.OllamaMode:
                _ = BeginOllamaReviewAsync();
                break;
            case SheetCommandId.LmStudioMode:
                _ = BeginLmStudioReviewAsync();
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
    public void OpenSettings()
    {
        var initial = IsOnlineAiMode ? ActiveAiProvider : _aiSettingsStore.Load().PreferredLlmProvider;
        RequestOpenSettings?.Invoke(initial);
    }

    [RelayCommand]
    public void OpenDiagnostics() => RequestOpenDiagnostics?.Invoke();

    [RelayCommand]
    public void ToggleSidebar()
    {
        IsSidebarOpen = !IsSidebarOpen;
        _preferences.IsSidebarOpen = IsSidebarOpen;
        SchedulePreferencesSave();
    }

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
        App.ApplyAppearance(mode, UseDynamicWindowsColors);
        SchedulePreferencesSave();
    }

    public void SetDynamicWindowsColors(bool enabled)
    {
        UseDynamicWindowsColors = enabled;
        _preferences.UseDynamicWindowsColors = enabled;
        App.ApplyAppearance(ThemeMode, enabled);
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

        UseLocalVision = false;
        IsOnlineAiMode = false;
        SortByRank = false;
        _aiVerdicts.Clear();
        _activeAiModel = null;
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

        StopAiReview();
        IsOnlineAiMode = false;
        UseLocalVision = true;
        UseBookOrder = false;
        SortByRank = true;
        _session.ActiveBookState.UseVision = true;
        SaveFolderState();

        await RunLocalVisionAnalysisAsync(allowOnnx);
    }

    [RelayCommand]
    public Task BeginGeminiReviewAsync() => BeginAiReviewAsync(AiProvider.Gemini);

    [RelayCommand]
    public Task BeginOllamaReviewAsync() => BeginAiReviewAsync(AiProvider.Ollama);

    [RelayCommand]
    public Task BeginLmStudioReviewAsync() => BeginAiReviewAsync(AiProvider.LmStudio);

    public async Task BeginAiReviewAsync(AiProvider provider)
    {
        if (_session is null || IsAnalysisRunning)
        {
            return;
        }

        if (provider.RequiresApiKey() && string.IsNullOrWhiteSpace(_secretStore.ReadKey(provider)))
        {
            NotifyError(provider.DisplayName(), $"Bitte hinterlege zuerst deinen {provider.DisplayName()}-API-Schlüssel in den Einstellungen.");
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

        if (!IsOnlineAiMode ||
            ActiveAiProvider != provider ||
            !string.Equals(_activeAiModel, model, StringComparison.OrdinalIgnoreCase))
        {
            _aiVerdicts.Clear();
        }

        StopVisionAnalysis();
        UseLocalVision = false;
        _session.ActiveBookState.UseVision = false;
        SaveFolderState();

        try
        {
            settings.PreferredLlmProvider = provider;
            _aiSettingsStore.Save(settings);
        }
        catch
        {
            // Preference save failure should not interrupt review.
        }

        IsOnlineAiMode = true;
        ActiveAiProvider = provider;
        _activeAiModel = model;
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

        if (!IsOnlineAiMode && !UseLocalVision)
        {
            var settings = _aiSettingsStore.Load();
            var preferred = settings.PreferredLlmProvider;
            if (!preferred.RequiresApiKey() || !string.IsNullOrWhiteSpace(_secretStore.ReadKey(preferred)))
            {
                await BeginAiReviewAsync(preferred);
            }
            else
            {
                await ActivateLocalVisionAsync();
            }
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
    public void StopAnalysis()
    {
        StopAiReview();
        StopVisionAnalysis();
    }

    private void StopAiReview()
    {
        _aiRunToken = Guid.NewGuid();
        _aiReviewCts?.Cancel();
        _aiReviewCts?.Dispose();
        _aiReviewCts = null;
        IsAiReviewRunning = false;
    }

    private void StopVisionAnalysis()
    {
        _visionRunToken = Guid.NewGuid();
        _visionCts?.Cancel();
        _visionCts?.Dispose();
        _visionCts = null;
        IsVisionRunning = false;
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

        var initialProvider = IsOnlineAiMode ? ActiveAiProvider : _aiSettingsStore.Load().PreferredLlmProvider;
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
            AppDiagnostics.Info("Export", $"Export abgeschlossen ({picks.Count} Bilder): {destination}");
            RequestOpenSystemFolder?.Invoke(destination);
        }
        catch (Exception ex)
        {
            NotifyError("Export", $"Export fehlgeschlagen: {ex.Message}", ex);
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

        if (IsAnalysisRunning)
        {
            StopAnalysis();
        }

        _session.ToggleProtected(photo.FileName);
        SaveFolderState();

        if (_session.IsProtected(photo.FileName))
        {
            _aiVerdicts.Remove(photo.FileName);
            _visionMetrics.Remove(photo.FileName);
            _visionTechnical.Remove(photo.FileName);
            _visionScores.Remove(photo.FileName);
            PruneMarkedVariants();
            if (UseLocalVision)
            {
                RecomputeVisionScores();
            }
        }

        if (IsOnlineAiMode || UseLocalVision)
        {
            RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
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

        if (IsAnalysisRunning)
        {
            StopAnalysis();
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

        if (IsAnalysisRunning)
        {
            StopAnalysis();
        }

        var oldIndex = FindTileIndex(photo.FullPath);
        try
        {
            await Task.Run(() => _recycleBin.MoveToRecycleBin(photo.FullPath));
            AppDiagnostics.Info("Dateien", $"In Papierkorb verschoben: {photo.FileName}");
        }
        catch (Exception ex)
        {
            NotifyError("Dateien", ex.Message, ex);
            return;
        }

        _session.RemoveDeletedPhoto(photo.FileName);
        _aiVerdicts.Remove(photo.FileName);
        _visionMetrics.Remove(photo.FileName);
        _visionTechnical.Remove(photo.FileName);
        _visionScores.Remove(photo.FileName);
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
            _aiVerdicts.Clear();
            _activeAiModel = null;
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

    public async Task OpenFoldersAsync(IEnumerable<string> folderPaths)
    {
        string? firstValid = null;
        string? firstNewlyAdded = null;

        foreach (var raw in folderPaths)
        {
            var normalized = AppPreferences.NormalizeFolderPath(raw);
            if (string.IsNullOrEmpty(normalized) || !Directory.Exists(normalized))
            {
                continue;
            }

            firstValid ??= normalized;
            var existed = SidebarFolders.Any(f => string.Equals(f.FullPath, normalized, StringComparison.OrdinalIgnoreCase));
            EnsureSidebarFolder(normalized);
            if (!existed && firstNewlyAdded is null)
            {
                firstNewlyAdded = normalized;
            }
        }

        var target = firstNewlyAdded ?? firstValid;
        if (target is null)
        {
            return;
        }

        SyncOpenFoldersPreference();
        SchedulePreferencesSave();
        await OpenFolderAsync(target);
    }

    public async Task SelectSidebarFolderAsync(SidebarFolderItem item)
    {
        if (string.Equals(CurrentFolderPath, item.FullPath, StringComparison.OrdinalIgnoreCase) && FolderError is null)
        {
            return;
        }

        await OpenFolderAsync(item.FullPath);
    }

    public async Task RemoveSidebarFolderAsync(SidebarFolderItem item)
    {
        var idx = SidebarFolders.IndexOf(item);
        if (idx < 0)
        {
            return;
        }

        var wasActive = string.Equals(CurrentFolderPath, item.FullPath, StringComparison.OrdinalIgnoreCase);
        SidebarFolders.RemoveAt(idx);
        OnPropertyChanged(nameof(HasSidebarFolders));
        SyncOpenFoldersPreference();

        if (wasActive)
        {
            if (SidebarFolders.Count > 0)
            {
                var nextIdx = Math.Clamp(idx, 0, SidebarFolders.Count - 1);
                await OpenFolderAsync(SidebarFolders[nextIdx].FullPath);
                return;
            }

            CloseCurrentFolder();
        }
        else
        {
            SchedulePreferencesSave();
        }
    }

    private void CloseCurrentFolder()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = null;

        StopAnalysis();
        _aiVerdicts.Clear();
        _activeAiModel = null;
        _visionMetrics.Clear();
        _visionTechnical.Clear();
        _visionScores.Clear();
        _markedVariantFileNames.Clear();
        _rotations.Clear();
        _bitmapService.Clear();
        _session = null;

        IsDetailOpen = false;
        IsComparingWithBest = false;
        Zoom = 1.0;
        ShowSelectionOnly = false;
        UseBookOrder = true;
        IsOnlineAiMode = false;
        UseLocalVision = false;
        SortByRank = false;
        FolderError = null;
        CurrentFolderPath = null;
        Items.Clear();
        DisplayedCount = 0;
        VisibleCount = 0;
        PickCount = 0;
        RejectedCount = 0;
        MarkedVariantCount = 0;
        BestShotPhoto = null;
        LastExportFolder = null;
        ActiveBookName = string.Empty;
        ActiveBookGoal = string.Empty;
        CursorIndex = -1;
        IsLoadingFolder = false;

        _preferences.LastImageFolder = null;
        SyncOpenFoldersPreference();
        SchedulePreferencesSave();

        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsGridVisible));
    }

    public async Task OpenFolderAsync(string folderPath)
    {
        folderPath = AppPreferences.NormalizeFolderPath(folderPath);
        EnsureSidebarFolder(folderPath, activate: true);
        SyncOpenFoldersPreference();

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = new CancellationTokenSource();
        _scanCts = cts;

        StopAnalysis();
        _aiVerdicts.Clear();
        _activeAiModel = null;
        _visionMetrics.Clear();
        _visionTechnical.Clear();
        _visionScores.Clear();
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
            AppDiagnostics.Info("Ordner", $"Ordner geöffnet: {folderPath} ({result.photos.Count} Bilder)");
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

            if (UseLocalVision && _session.AllPhotos.Count > 0)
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
            AppDiagnostics.Error("Ordner", $"Ordner konnte nicht gelesen werden: {folderPath}", exception: ex);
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

        var activeModel = model;
        var providerName = provider.DisplayName();

        // Pre-load cached verdicts for requested photos so already evaluated images count immediately.
        var pending = new List<PhotoItem>();
        foreach (var photo in requestedPhotos)
        {
            if (_aiVerdicts.ContainsKey(photo.FileName))
            {
                continue;
            }

            var cached = ReviewCacheStore.TryLoad(photo, provider, activeModel);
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
        AppDiagnostics.Info(
            providerName,
            $"Starte {providerName}-Bewertung: {pending.Count} offen, {requestedPhotos.Count - pending.Count} aus Cache (Modell: {activeModel}).");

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

                var cached = ReviewCacheStore.TryLoad(photo, provider, activeModel);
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
                        activeModel,
                        baseUrl,
                        apiKey,
                        cts.Token,
                        fallback =>
                        {
                            activeModel = fallback;
                            _activeAiModel = fallback;
                            try
                            {
                                var updated = _aiSettingsStore.Load();
                                updated.SetModel(provider, fallback);
                                _aiSettingsStore.Save(updated);
                            }
                            catch
                            {
                                // Ignore settings persistence errors on automatic model fallback.
                            }
                        },
                        notice => Dispatcher.UIThread.Post(() =>
                        {
                            if (_aiRunToken == token && !cts.IsCancellationRequested)
                            {
                                AiCurrentFile = notice;
                                OnPropertyChanged(nameof(StatusText));
                            }
                        }));

                    if (_aiRunToken != token || cts.IsCancellationRequested)
                    {
                        return;
                    }

                    ReviewCacheStore.Save(photo, provider, activeModel, verdict);
                    _aiVerdicts[photo.FileName] = verdict;
                    AiProcessed++;
                    RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
                }
                catch (AiReviewException ex) when (ex.Message.Contains("Vorschau", StringComparison.OrdinalIgnoreCase))
                {
                    // Skip unreadable image file and continue batch.
                    AppDiagnostics.Warning(providerName, $"Bild übersprungen: {photo.FileName}", exception: ex);
                    AiProcessed++;
                }
            }

            if (_aiRunToken == token && !cts.IsCancellationRequested)
            {
                IsAiReviewRunning = false;
                AppDiagnostics.Info(providerName, $"{providerName}-Bewertung abgeschlossen ({AiProcessed}/{AiTotal}).");
                RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
            }
        }
        catch (OperationCanceledException)
        {
            if (_aiRunToken == token)
            {
                IsAiReviewRunning = false;
                AppDiagnostics.Info(providerName, $"{providerName}-Bewertung abgebrochen.");
            }
        }
        catch (Exception ex)
        {
            if (_aiRunToken == token)
            {
                IsAiReviewRunning = false;
                if (ex is AiReviewException { AlreadyLogged: true })
                {
                    RequestShowError?.Invoke(ex.Message);
                }
                else
                {
                    NotifyError(providerName, ex.Message, ex);
                }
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
        var token = Guid.NewGuid();
        _visionRunToken = token;
        var cts = new CancellationTokenSource();
        _visionCts = cts;

        var session = _session;
        var folderPath = session.FolderPath;
        var candidates = GetAllowedPhotos(session.GetVisiblePhotos());
        var effectiveOnnx = allowOnnx && _modelManager.AreAllModelsPresent();

        UsedOnnxInLastRun = effectiveOnnx;
        _visionMetrics.Clear();
        _visionTechnical.Clear();
        _visionScores.Clear();

        var cachedEntries = await Task.Run(() => VisionCacheStore.Load(folderPath), cts.Token);
        if (_visionRunToken != token || cts.IsCancellationRequested)
        {
            return;
        }

        var pending = new List<PhotoItem>();
        foreach (var photo in candidates)
        {
            var ticks = new DateTimeOffset(DateTime.SpecifyKind(photo.LastWriteTimeUtc, DateTimeKind.Utc)).UtcTicks;
            if (cachedEntries.TryGetValue(photo.FileName, out var cached) &&
                cached.ModifiedTicksUtc == ticks &&
                cached.FileSize == photo.FileSize &&
                (!effectiveOnnx || cached.UsedOnnx))
            {
                _visionMetrics[photo.FileName] = cached.Metrics;
                _visionTechnical[photo.FileName] = cached.Technical;
            }
            else
            {
                pending.Add(photo);
            }
        }

        RecomputeVisionScores();
        VisionTotal = candidates.Count;
        VisionProcessed = candidates.Count - pending.Count;
        VisionCurrentFile = string.Empty;
        IsVisionRunning = pending.Count > 0;
        RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);

        var modeLabel = effectiveOnnx ? "Lokale KI (ONNX)" : "Lokale Geometrie";
        AppDiagnostics.Info(
            modeLabel,
            $"Starte Analyse: {pending.Count} offen, {candidates.Count - pending.Count} aus Cache.");

        if (pending.Count == 0)
        {
            return;
        }

        try
        {
            var updatedCache = new Dictionary<string, VisionCacheEntry>(cachedEntries, StringComparer.OrdinalIgnoreCase);

            await Task.Run(() =>
            {
                var parallelOptions = new ParallelOptions
                {
                    CancellationToken = cts.Token,
                    MaxDegreeOfParallelism = effectiveOnnx ? Math.Clamp(Environment.ProcessorCount / 2, 1, 4) : Math.Clamp(Environment.ProcessorCount, 1, 6)
                };

                var gate = new object();
                Parallel.ForEach(pending, parallelOptions, photo =>
                {
                    parallelOptions.CancellationToken.ThrowIfCancellationRequested();

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_visionRunToken == token && !cts.IsCancellationRequested)
                        {
                            VisionCurrentFile = photo.FileName;
                            OnPropertyChanged(nameof(StatusText));
                        }
                    });

                    try
                    {
                        var decoded = _visionDecoder.Decode(photo.FullPath, 640, parallelOptions.CancellationToken);
                        if (decoded is not null)
                        {
                            var analysis = _visionAnalyzer.Analyze(decoded, effectiveOnnx, parallelOptions.CancellationToken);
                            var ticks = new DateTimeOffset(DateTime.SpecifyKind(photo.LastWriteTimeUtc, DateTimeKind.Utc)).UtcTicks;
                            var entry = new VisionCacheEntry(ticks, photo.FileSize, analysis.UsedOnnx, analysis.Metrics, analysis.Technical);

                            lock (gate)
                            {
                                _visionMetrics[photo.FileName] = analysis.Metrics;
                                _visionTechnical[photo.FileName] = analysis.Technical;
                                updatedCache[photo.FileName] = entry;
                                if (analysis.UsedOnnx)
                                {
                                    effectiveOnnx = true;
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        AppDiagnostics.Warning(modeLabel, $"Bild übersprungen: {photo.FileName}", exception: ex);
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_visionRunToken == token && !cts.IsCancellationRequested)
                        {
                            VisionProcessed++;
                            OnPropertyChanged(nameof(StatusText));
                        }
                    });
                });

                VisionCacheStore.Save(folderPath, updatedCache);
            }, cts.Token);

            if (_visionRunToken == token && !cts.IsCancellationRequested)
            {
                var anyOnnx = updatedCache.Values.Any(v => v.UsedOnnx);
                UsedOnnxInLastRun = effectiveOnnx && anyOnnx;
                RecomputeVisionScores();
                IsVisionRunning = false;
                AppDiagnostics.Info(modeLabel, $"Analyse abgeschlossen ({VisionProcessed}/{VisionTotal}).");
                RebuildVisibleItems(preferredFileName: ActivePhoto?.FileName);
            }
        }
        catch (OperationCanceledException)
        {
            if (_visionRunToken == token)
            {
                IsVisionRunning = false;
                AppDiagnostics.Info(modeLabel, "Analyse abgebrochen.");
            }
        }
        catch (Exception ex)
        {
            if (_visionRunToken == token)
            {
                IsVisionRunning = false;
                NotifyError(modeLabel, ex.Message, ex);
            }
        }
    }

    private void RecomputeVisionScores()
    {
        _visionScores.Clear();
        if (_visionMetrics.Count == 0)
        {
            return;
        }

        foreach (var (name, score) in PercentileRanker.ComputeScores(_visionMetrics))
        {
            _visionScores[name] = score;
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
        var showScore = (IsOnlineAiMode || UseLocalVision) && SortByRank && !manualSeq;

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
        var showScore = (IsOnlineAiMode || UseLocalVision) && SortByRank && !manualSeq;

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
        if (tile.IsProtected || (!IsOnlineAiMode && !UseLocalVision))
        {
            tile.ShowSoftBadge = false;
            tile.ShowExposureBadge = false;
            tile.TechnicalTooltip = string.Empty;
            tile.Score = null;
            tile.ShowScore = false;
            return;
        }

        if (UseLocalVision && _visionTechnical.TryGetValue(tile.Photo.FileName, out var tech))
        {
            tile.ShowSoftBadge = tech.IsSoft;
            tile.ShowExposureBadge = tech.Exposure != ExposureStatus.Ok;
            tile.TechnicalTooltip = BuildTechnicalTooltip(tech);
        }
        else
        {
            tile.ShowSoftBadge = false;
            tile.ShowExposureBadge = false;
            tile.TechnicalTooltip = string.Empty;
        }

        tile.Score = GetScoreForPhoto(tile.Photo.FileName);
        tile.ShowScore = showScore && tile.Score.HasValue;
    }

    private static string BuildTechnicalTooltip(TechnicalMetrics tech)
    {
        var parts = new List<string>(2);
        if (tech.IsSoft)
        {
            parts.Add($"Unschärfe erkannt (Schärfe {tech.SharpnessScore:0} %)");
        }

        if (tech.Exposure != ExposureStatus.Ok)
        {
            parts.Add(tech.Exposure switch
            {
                ExposureStatus.Underexposed => "Unterbelichtet",
                ExposureStatus.Overexposed => "Überbelichtet / ausgefressene Lichter",
                ExposureStatus.HighContrastClipping => "Hoher Kontrast (Lichter/Schatten beschnitten)",
                _ => string.Empty
            });
        }

        return string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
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
        OnPropertyChanged(nameof(ActiveAiVerdictText));
        OnPropertyChanged(nameof(HasActiveAiVerdict));
        OnPropertyChanged(nameof(ShowZoomHintInDetail));

        if (!string.IsNullOrEmpty(CurrentFolderPath) &&
            FindSidebarFolder(CurrentFolderPath) is { } sidebarItem)
        {
            sidebarItem.PhotoCount = VisibleCount;
            sidebarItem.PickCount = PickCount;
        }

        if (IsComparingWithBest && !CanCompareWithBest)
        {
            IsComparingWithBest = false;
        }
    }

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
            OpenFolders = [.. _preferences.OpenFolders],
            IsSidebarOpen = _preferences.IsSidebarOpen,
            TileWidth = _preferences.TileWidth,
            ThemeMode = _preferences.ThemeMode,
            UseDynamicWindowsColors = _preferences.UseDynamicWindowsColors,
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

    private void RestoreSidebarFoldersFromPreferences()
    {
        foreach (var path in _preferences.OpenFolders)
        {
            if (Directory.Exists(path))
            {
                EnsureSidebarFolder(path);
            }
        }

        if (!string.IsNullOrWhiteSpace(_preferences.LastImageFolder) && Directory.Exists(_preferences.LastImageFolder))
        {
            EnsureSidebarFolder(_preferences.LastImageFolder);
        }

        SyncOpenFoldersPreference();
    }

    private SidebarFolderItem? FindSidebarFolder(string fullPath)
    {
        var normalized = AppPreferences.NormalizeFolderPath(fullPath);
        return SidebarFolders.FirstOrDefault(
            f => string.Equals(f.FullPath, normalized, StringComparison.OrdinalIgnoreCase));
    }

    private SidebarFolderItem EnsureSidebarFolder(string fullPath, bool activate = false)
    {
        var normalized = AppPreferences.NormalizeFolderPath(fullPath);
        var existing = FindSidebarFolder(normalized);
        if (existing is null)
        {
            existing = new SidebarFolderItem(normalized);
            SidebarFolders.Add(existing);
            OnPropertyChanged(nameof(HasSidebarFolders));
        }

        if (activate)
        {
            foreach (var entry in SidebarFolders)
            {
                entry.IsActive = ReferenceEquals(entry, existing);
            }
        }

        return existing;
    }

    private void SyncOpenFoldersPreference()
    {
        _preferences.OpenFolders = SidebarFolders.Select(f => f.FullPath).ToList();
    }

    private async Task CheckForUpdatesFromCommandAsync()
    {
        await Updater.CheckForUpdatesManualAsync();
        if (!Updater.HasAvailableUpdate)
        {
            OpenSettings();
        }
    }

    public DiagnosticSystemSnapshot CaptureDiagnosticsSnapshot()
    {
        string? aiModel = null;
        var hasApiKey = false;
        try
        {
            var settings = _aiSettingsStore.Load();
            var activeProvider = IsOnlineAiMode ? ActiveAiProvider : settings.PreferredLlmProvider;
            aiModel = UseLocalVision
                ? (UsedOnnxInLastRun ? "Lokal ONNX (YuNet/YOLO/U2Net/NIMA)" : "Lokale Geometrie")
                : $"{activeProvider.DisplayName()} · {settings.GetModel(activeProvider)}";
            hasApiKey = !string.IsNullOrWhiteSpace(_secretStore.ReadKey(AiProvider.Gemini));
        }
        catch
        {
            // Snapshot capture must never fail on corrupted settings/secret reads.
        }

        return new DiagnosticSystemSnapshot(
            AppVersion: AppVersionProvider.GetCurrentVersion().ToString(),
            OsDescription: RuntimeInformation.OSDescription,
            RuntimeVersion: RuntimeInformation.FrameworkDescription,
            ProcessArchitecture: RuntimeInformation.ProcessArchitecture.ToString(),
            SoftwareRender: App.LaunchOptions.SoftwareRender,
            OpenTabsCount: SidebarFolders.Count,
            ActiveFolder: CurrentFolderPath,
            LoadedPhotoCount: Items.Count,
            AiModel: aiModel,
            HasGeminiApiKey: hasApiKey,
            LogFilePath: AppDiagnostics.Default.LogFilePath);
    }

    private void NotifyError(string category, string message, Exception? ex = null)
    {
        AppDiagnostics.Error(category, message, exception: ex);
        RequestShowError?.Invoke(message);
    }

    private void OnDiagnosticEntryAdded(DiagnosticEntry entry)
    {
        if (entry.Level == DiagnosticLevel.Info)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            UpdateDiagnosticCounts();
        }
        else
        {
            Dispatcher.UIThread.Post(UpdateDiagnosticCounts);
        }
    }

    private void OnDiagnosticsCleared()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            UpdateDiagnosticCounts();
        }
        else
        {
            Dispatcher.UIThread.Post(UpdateDiagnosticCounts);
        }
    }

    private void UpdateDiagnosticCounts()
    {
        if (_disposed)
        {
            return;
        }

        DiagnosticErrorCount = AppDiagnostics.Default.ErrorCount;
        DiagnosticWarningCount = AppDiagnostics.Default.WarningCount;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        AppDiagnostics.Default.EntryAdded -= OnDiagnosticEntryAdded;
        AppDiagnostics.Default.Cleared -= OnDiagnosticsCleared;
        StopAnalysis();
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _savePrefsCts?.Cancel();
        _savePrefsCts?.Dispose();
        _photoReviewService.Dispose();
        _visionAnalyzer.Dispose();
        Updater.Dispose();
    }
}
