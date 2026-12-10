using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Blitzbild.Core.Diagnostics;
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

        DescriptionText.Text = missing.Count > 0
            ? $"Für die vollständige lokale Bildanalyse (Motive, Ästhetik, Schärfe & Belichtung) werden {missing.Count} offene ONNX-Modelle (~{approxMb:0.0} MB) einmalig nach {modelManager.ModelsDirectory} geladen."
            : $"Alle lokalen ONNX-Modelle sind bereits in {modelManager.ModelsDirectory} installiert.";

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
            AppDiagnostics.Info("Lokale KI (ONNX)", "Lade fehlende ONNX-Modelle herunter …");
            await _modelManager.DownloadMissingModelsAsync(progress, cts.Token);
            AppDiagnostics.Info("Lokale KI (ONNX)", "Alle ONNX-Modelle heruntergeladen und per SHA-256 geprüft.");
            Close(ModelSetupChoice.UseOnnx);
        }
        catch (OperationCanceledException)
        {
            AppDiagnostics.Info("Lokale KI (ONNX)", "Download der ONNX-Modelle abgebrochen.");
        }
        catch (Exception ex)
        {
            AppDiagnostics.Warning("Lokale KI (ONNX)", $"Download der ONNX-Modelle fehlgeschlagen: {ex.Message}", exception: ex);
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
