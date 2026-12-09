using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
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

    private AiProvider _provider = AiProvider.LmStudio;
    private BookVerdict? _verdict;
    private PhotoItem? _winnerPhoto;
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
        AiProvider initialProvider) : this()
    {
        _book = book;
        _photos = photos;
        _settingsStore = settingsStore;
        _secretStore = secretStore;
        _provider = initialProvider;

        BookNameText.Text = book.Name;
        GoalBox.Text = book.Goal;
        RenderVariants(null);
        SelectProvider(_provider);
        UpdateActionButtons();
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

    private void Provider_Click(object? sender, RoutedEventArgs e)
    {
        if (_taskCts is not null)
        {
            return;
        }

        if (sender is Button { Tag: string tag } && Enum.TryParse<AiProvider>(tag, out var provider))
        {
            SelectProvider(provider);
        }
    }

    private void SelectProvider(AiProvider provider)
    {
        _provider = provider;
        _verdict = null;
        ErrorText.IsVisible = false;
        RenderVariants(null);

        SetActive(BtnLmStudio, provider == AiProvider.LmStudio);
        SetActive(BtnOllama, provider == AiProvider.Ollama);
        SetActive(BtnOpenAi, provider == AiProvider.OpenAi);
        SetActive(BtnClaude, provider == AiProvider.Claude);

        var settings = _settingsStore.Load();
        var model = settings.GetModel(provider);
        ProviderHintText.Text = provider.IsLocal()
            ? $"{model} · Auswertung lokal über {provider.DisplayName()}"
            : $"{model} · Buchziel und markierte Vorschauen werden an {provider.DisplayName()} gesendet";

        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        var running = _taskCts is not null;
        var hasGoal = !string.IsNullOrWhiteSpace(GoalBox.Text);

        GoalBox.IsEnabled = !running;
        BtnLmStudio.IsEnabled = !running;
        BtnOllama.IsEnabled = !running;
        BtnOpenAi.IsEnabled = !running;
        BtnClaude.IsEnabled = !running;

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
        var model = settings.GetModel(_provider);
        var baseUrl = settings.GetBaseUrl(_provider);
        var apiKey = _provider.RequiresApiKey() ? _secretStore.ReadKey(_provider) : null;

        ErrorText.IsVisible = false;
        _verdict = null;
        ProgressLabel.Text = $"Vergleicht {_photos.Count} Varianten fürs Buch …";
        ProgressPanel.IsVisible = true;

        var cts = new CancellationTokenSource();
        _taskCts = cts;
        UpdateActionButtons();

        try
        {
            var answer = await _comparisonService.CompareAsync(
                _photos,
                goal,
                _provider,
                model,
                baseUrl,
                apiKey,
                cts.Token);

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
            Close_Click(sender, e);
        }
    }
}
