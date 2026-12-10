using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Blitzbild.Ai;
using Blitzbild.Core.Books;
using Blitzbild.Core.Files;

namespace Blitzbild.App.Views;

public sealed record VariantTileItem(
    PhotoItem Photo,
    string NumberLabel,
    string DisplayName,
    bool IsWinner)
{
    private static readonly IBrush WinnerBrush = new SolidColorBrush(Color.FromRgb(255, 207, 31));
    private static readonly IBrush DefaultBrush = new SolidColorBrush(Color.FromRgb(58, 58, 58));

    public IBrush BorderBrush => IsWinner ? WinnerBrush : DefaultBrush;
    public Thickness BorderThickness => IsWinner ? new Thickness(3) : new Thickness(1);
}

public sealed record VariantComparisonResult(PhotoItem? AcceptedFavorite, string UpdatedGoal);

public partial class VariantComparisonWindow : Window
{
    private readonly BookDefinition _book;
    private readonly IReadOnlyList<PhotoItem> _photos = [];
    private readonly AiSettingsStore _settingsStore = new();
    private readonly ISecretStore _secretStore = new DpapiSecretStore();
    private readonly BookComparisonService _comparisonService = new();

    private BookVerdict? _verdict;
    private PhotoItem? _winnerPhoto;
    private AiProvider _selectedProvider = AiProvider.Gemini;
    private CancellationTokenSource? _taskCts;

    public VariantComparisonWindow()
    {
        InitializeComponent();
        _book = new BookDefinition("original", "", "");
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Closed += (_, _) =>
        {
            _taskCts?.Cancel();
            _taskCts?.Dispose();
            _comparisonService.Dispose();
        };
    }

    public VariantComparisonWindow(
        BookDefinition book,
        IReadOnlyList<PhotoItem> photos,
        AiSettingsStore settingsStore,
        ISecretStore secretStore,
        AiProvider initialProvider = AiProvider.Gemini) : this()
    {
        _ = initialProvider;
        _book = book;
        _photos = photos;
        _settingsStore = settingsStore;
        _secretStore = secretStore;

        BookNameText.Text = book.Name;
        GoalBox.Text = book.Goal;
        _selectedProvider = initialProvider;
        RenderVariants(null);
        ApplyProviderSelectionUi();
        UpdateActionButtons();
    }

    private void ApplyProviderSelectionUi()
    {
        SetActive(BtnCompareGemini, _selectedProvider == AiProvider.Gemini);
        SetActive(BtnCompareOllama, _selectedProvider == AiProvider.Ollama);
        SetActive(BtnCompareLmStudio, _selectedProvider == AiProvider.LmStudio);

        var settings = _settingsStore.Load();
        var model = settings.GetModel(_selectedProvider);
        var scopeLabel = _selectedProvider.IsLocal()
            ? $"lokalem {_selectedProvider.DisplayName()}"
            : "Google Gemini";
        ProviderHintText.Text = $"{model} · Buchziel und markierte Vorschauen werden mit {scopeLabel} verglichen";
        StartButton.Content = $"Mit {_selectedProvider.DisplayName()} vergleichen";
    }

    private void ProviderTab_Click(object? sender, RoutedEventArgs e)
    {
        if (_taskCts is not null)
        {
            return;
        }

        if (sender is Button { Tag: string tag } && Enum.TryParse<AiProvider>(tag, out var provider))
        {
            _selectedProvider = provider;
            ErrorText.IsVisible = false;
            ApplyProviderSelectionUi();
        }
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

    private void RenderVariants(BookVerdict? verdict)
    {
        IReadOnlyList<PhotoItem> ordered = verdict is null
            ? _photos
            : verdict.Ranking.Select(r => _photos[r - 1]).ToList();

        var tiles = new List<VariantTileItem>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var photo = ordered[i];
            var origIndex = 0;
            for (var j = 0; j < _photos.Count; j++)
            {
                if (ReferenceEquals(_photos[j], photo) || string.Equals(_photos[j].FullPath, photo.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    origIndex = j;
                    break;
                }
            }

            tiles.Add(new VariantTileItem(
                photo,
                $"{origIndex + 1:D2}",
                photo.DisplayName,
                IsWinner: verdict is not null && i == 0));
        }

        VariantsItems.ItemsSource = tiles;
        _winnerPhoto = verdict is not null && ordered.Count > 0 ? ordered[0] : null;

        if (verdict is not null && _winnerPhoto is not null)
        {
            FavoriteTitleText.Text = $"Favorit · {_winnerPhoto.DisplayName}";
            ReasonText.Text = verdict.Reason;
            VerdictPanel.IsVisible = true;
        }
        else
        {
            VerdictPanel.IsVisible = false;
        }
    }

    private void GoalBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_taskCts is null)
        {
            _verdict = null;
            RenderVariants(null);
            UpdateActionButtons();
        }
    }

    private void UpdateActionButtons()
    {
        var running = _taskCts is not null;
        var hasGoal = !string.IsNullOrWhiteSpace(GoalBox.Text);

        GoalBox.IsEnabled = !running;
        StartButton.IsVisible = !running && _verdict is null;
        StartButton.IsEnabled = !running && hasGoal && _photos.Count >= 2;
        AcceptButton.IsVisible = !running && _verdict is not null && _winnerPhoto is not null;
    }

    private async void Start_Click(object? sender, RoutedEventArgs e)
    {
        var goal = GoalBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(goal) || _photos.Count < 2 || _taskCts is not null)
        {
            return;
        }

        var settings = _settingsStore.Load();
        var model = settings.GetModel(_selectedProvider);
        var baseUrl = settings.GetBaseUrl(_selectedProvider);
        var apiKey = _selectedProvider.RequiresApiKey() ? _secretStore.ReadKey(_selectedProvider) : null;

        ErrorText.IsVisible = false;
        _verdict = null;
        ProgressLabel.Text = $"{_selectedProvider.DisplayName()} vergleicht {_photos.Count} Varianten fürs Buch …";
        ProgressPanel.IsVisible = true;

        var cts = new CancellationTokenSource();
        _taskCts = cts;
        UpdateActionButtons();

        try
        {
            var answer = await _comparisonService.CompareAsync(
                _photos,
                goal,
                _selectedProvider,
                model,
                baseUrl,
                apiKey,
                cts.Token,
                fallback =>
                {
                    try
                    {
                        var updated = _settingsStore.Load();
                        updated.SetModel(_selectedProvider, fallback);
                        _settingsStore.Save(updated);
                    }
                    catch
                    {
                        // Ignore settings persistence errors on fallback.
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        ProviderHintText.Text = $"{fallback} · Buchziel und markierte Vorschauen werden mit {_selectedProvider.DisplayName()} verglichen";
                    });
                });

            if (!cts.IsCancellationRequested)
            {
                _verdict = answer;
                RenderVariants(answer);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled cleanly.
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                ErrorText.Text = ex.Message;
                ErrorText.IsVisible = true;
            }
        }
        finally
        {
            ProgressPanel.IsVisible = false;
            if (ReferenceEquals(_taskCts, cts))
            {
                _taskCts = null;
            }
            cts.Dispose();
            UpdateActionButtons();
        }
    }

    private void Accept_Click(object? sender, RoutedEventArgs e)
    {
        var goal = GoalBox.Text?.Trim() ?? _book.Goal;
        Close(new VariantComparisonResult(_winnerPhoto, goal));
    }

    private void Close_Click(object? sender, RoutedEventArgs e)
    {
        _taskCts?.Cancel();
        var goal = GoalBox.Text?.Trim() ?? _book.Goal;
        Close(new VariantComparisonResult(null, goal));
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close_Click(sender, e);
        }
    }
}
