using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Blitzbild.App.ViewModels;

namespace Blitzbild.App.Views;

public partial class UpdateDialogWindow : Window
{
    public UpdateDialogWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    public UpdateDialogWindow(UpdateViewModel updater) : this()
    {
        DataContext = updater;
    }

    private UpdateViewModel? Updater => DataContext as UpdateViewModel;

    private void Later_Click(object? sender, RoutedEventArgs e)
    {
        Updater?.RemindLater();
        Close();
    }

    private void Skip_Click(object? sender, RoutedEventArgs e)
    {
        Updater?.SkipThisVersion();
        Close();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Updater is { IsDownloading: false })
        {
            e.Handled = true;
            Close();
        }
    }
}
