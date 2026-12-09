using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Blitzbild.Vision;

namespace Blitzbild.App.Views;

public enum ModelSetupChoice
{
    Cancel,
    GeometryOnly,
    UseOnnx
}

public partial class ModelDownloadDialogWindow : Window
{
    private readonly OnnxModelManager? _modelManager;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;

    public ModelDownloadDialogWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    public ModelDownloadDialogWindow(OnnxModelManager modelManager) : this()
    {
        _modelManager = modelManager;
        var missing = modelManager.GetMissingModels();
        var approxMb = Math.Round(missing.Sum(m => m.ApproximateBytes) / (1024.0 * 1024.0), 1);

        DescriptionText.Text =
            $"Für den vollständigen lokalen Ersatz von Apple Vision (Motive + Ästhetik) werden {missing.Count} offene ONNX-Modelle (~{approxMb:0.0} MB) einmalig nach {modelManager.ModelsDirectory} geladen.";

        Opened += (_, _) => DownloadButton.Focus();
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        Close(ModelSetupChoice.Cancel);
    }

    private void GeometryOnly_Click(object? sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        Close(ModelSetupChoice.GeometryOnly);
    }

    private async void Download_Click(object? sender, RoutedEventArgs e)
    {
        if (_isDownloading || _modelManager is null)
        {
            return;
        }

        _isDownloading = true;
        ErrorText.IsVisible = false;
        ProgressPanel.IsVisible = true;
        DownloadButton.IsEnabled = false;
        GeometryOnlyButton.IsEnabled = true;

        var cts = new CancellationTokenSource();
        _downloadCts = cts;

        var progress = new Progress<ModelDownloadProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                ProgressLabel.Text = $"Lade {p.ModelName} ({p.CurrentModelIndex} von {p.TotalModels}) …";
                if (p.TotalBytes is > 0)
                {
                    var pct = Math.Clamp(100.0 * p.BytesReceived / p.TotalBytes.Value, 0, 100);
                    DownloadProgressBar.IsIndeterminate = false;
                    DownloadProgressBar.Value = pct;
                    ProgressDetailLabel.Text =
                        $"{p.BytesReceived / (1024.0 * 1024.0):0.0} / {p.TotalBytes.Value / (1024.0 * 1024.0):0.0} MB";
                }
                else
                {
                    DownloadProgressBar.IsIndeterminate = true;
                    ProgressDetailLabel.Text = $"{p.BytesReceived / (1024.0 * 1024.0):0.0} MB";
                }
            });
        });

        try
        {
            await _modelManager.DownloadMissingModelsAsync(progress, cts.Token);
            Close(ModelSetupChoice.UseOnnx);
        }
        catch (OperationCanceledException)
        {
            // Dialog closed or cancelled.
        }
        catch (Exception ex)
        {
            _isDownloading = false;
            DownloadButton.IsEnabled = true;
            ProgressPanel.IsVisible = false;
            ErrorText.Text = $"Download fehlgeschlagen: {ex.Message} Du kannst stattdessen „Nur Geometrie (offline)“ nutzen.";
            ErrorText.IsVisible = true;
        }
        finally
        {
            cts.Dispose();
            if (ReferenceEquals(_downloadCts, cts))
            {
                _downloadCts = null;
            }
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancel_Click(sender, e);
        }
        else if (e.Key == Key.Enter && !_isDownloading)
        {
            e.Handled = true;
            Download_Click(sender, e);
        }
    }
}
