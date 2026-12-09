using Blitzbild.Core.Files;
using Blitzbild.Core.Geometry;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Blitzbild.App.ViewModels;

public sealed partial class PhotoTileViewModel : ObservableObject
{
    public PhotoTileViewModel(PhotoItem photo, int index)
    {
        Photo = photo;
        Index = index;
    }

    public PhotoItem Photo { get; }
    public int Index { get; }
    public string DisplayName => Photo.DisplayName;

    [ObservableProperty]
    private bool _isCursor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PickBadgeOpacity))]
    private bool _isHovered;

    [ObservableProperty]
    private int _effectiveRotationTurns;

    [ObservableProperty]
    private GuideMode _guide = GuideMode.Off;

    [ObservableProperty]
    private bool _showHoverShortcutHint = true;

    [ObservableProperty]
    private bool _showPickNextHint = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PickBadgeOpacity))]
    [NotifyPropertyChangedFor(nameof(PickToggleMenuText))]
    [NotifyPropertyChangedFor(nameof(ShowUnpickedBorder))]
    private bool _isPicked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BestShotMenuText))]
    private bool _isBestShot;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProtectMenuText))]
    [NotifyPropertyChangedFor(nameof(CanMarkVariant))]
    private bool _isProtected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPickNumber))]
    private string _pickNumberText = string.Empty;

    [ObservableProperty]
    private bool _isDropTarget;

    [ObservableProperty]
    private bool _isManualSequence;

    [ObservableProperty]
    private bool _canMoveEarlier;

    [ObservableProperty]
    private bool _canMoveLater;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVisibleScore))]
    [NotifyPropertyChangedFor(nameof(ScoreText))]
    private int? _score;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVisibleScore))]
    private bool _showScore;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTechnicalWarning))]
    private bool _showSoftBadge;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTechnicalWarning))]
    private bool _showExposureBadge;

    [ObservableProperty]
    private string _technicalTooltip = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VariantMenuText))]
    private bool _isVariantMarked;

    public bool CanMarkVariant => !IsProtected;
    public string VariantMenuText => IsVariantMarked ? "Vergleichsmarke lösen · M" : "Für Vergleich markieren · M";

    public bool HasPickNumber => !string.IsNullOrEmpty(PickNumberText);
    public bool HasVisibleScore => ShowScore && Score.HasValue;
    public string ScoreText => Score.HasValue ? Score.Value.ToString() : string.Empty;
    public bool HasTechnicalWarning => ShowSoftBadge || ShowExposureBadge;
    public double PickBadgeOpacity => (IsPicked || IsHovered) ? 1.0 : 0.22;
    public bool ShowUnpickedBorder => IsPicked && !IsCursor;
    public string PickToggleMenuText => IsPicked ? "Entfernen · X" : "Auswählen · X";
    public string BestShotMenuText => IsBestShot ? "Best Shot aufheben · B" : "Als Best Shot markieren · B";
    public string ProtectMenuText => IsProtected ? "KI-Sperre aufheben · L" : "Dieses Bild für KI sperren · L";
}
