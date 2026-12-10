using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Blitzbild.Ai;
using FluentIcons.Common;

namespace Blitzbild.App.Views;

public enum AiReviewScope
{
    Single,
    Selection,
    Folder
}

public partial class AiReviewConfirmWindow : Window
{
    private readonly int _singleCount;
    private readonly int _selectionCount;
    private readonly int _folderCount;
    private AiReviewScope _scope;

    public AiReviewConfirmWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    public AiReviewConfirmWindow(
        AiProvider provider,
        string model,
        int singleCount,
        int selectionCount,
        int folderCount,
        AiReviewScope initialScope) : this()
    {
        _singleCount = singleCount;
        _selectionCount = selectionCount;
        _folderCount = folderCount;
        _scope = initialScope;

        ProviderIcon.Symbol = provider switch
        {
            AiProvider.Ollama => Symbol.Desktop,
            AiProvider.LmStudio => Symbol.Server,
            _ => Symbol.Cloud
        };

        TitleText.Text = provider.IsLocal()
            ? $"Mit lokalem {provider.DisplayName()} bewerten"
            : "Mit Google Gemini bewerten";
        ModelText.Text = model;
        PrivacyHintText.Text = provider.IsLocal()
            ? $"Freigegebene Vorschauen werden ausschließlich lokal an deinen {provider.DisplayName()}-Server auf deinem PC gesendet – kostenlos, offline und ohne Limits."
            : "Freigegebene Vorschauen werden zur Bildbewertung an Google Gemini gesendet. Es gelten die Bedingungen deines Google-API-Schlüssels.";

        UpdateScopeUi();
        Opened += (_, _) => StartButton.Focus();
    }

    private void Scope_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<AiReviewScope>(tag, out var scope))
        {
            _scope = scope;
            UpdateScopeUi();
        }
    }

    private void UpdateScopeUi()
    {
        SetActive(BtnSingle, _scope == AiReviewScope.Single);
        SetActive(BtnSelection, _scope == AiReviewScope.Selection);
        SetActive(BtnFolder, _scope == AiReviewScope.Folder);

        var count = _scope switch
        {
            AiReviewScope.Single => _singleCount,
            AiReviewScope.Selection => _selectionCount,
            AiReviewScope.Folder => _folderCount,
            _ => 0
        };

        CountText.Text = $"Freigegebene Bilder: {count}";
        StartButton.IsEnabled = count > 0;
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

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);

    private void Start_Click(object? sender, RoutedEventArgs e)
    {
        if (StartButton.IsEnabled)
        {
            Close(_scope);
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(null);
        }
        else if (e.Key == Key.Enter && StartButton.IsEnabled)
        {
            e.Handled = true;
            Close(_scope);
        }
    }
}
