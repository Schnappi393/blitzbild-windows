using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FluentIcons.Common;

namespace Blitzbild.App.Views;

public partial class ConfirmDialogWindow : Window
{
    public ConfirmDialogWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) => ConfirmButton.Focus();
    }

    public static async Task<bool> ConfirmDeleteAsync(Window owner, string fileName)
    {
        var dialog = new ConfirmDialogWindow
        {
            Title = "In den Papierkorb verschieben"
        };
        dialog.DialogIcon.Symbol = Symbol.Delete;
        dialog.TitleText.Text = "Bild in den Papierkorb verschieben?";
        dialog.MessageText.Text = $"„{fileName}“ wird in den System-Papierkorb verschoben.";
        dialog.HintText.Text = "Hinweis: Mit der Taste H kannst du Bilder stattdessen rein nicht-destruktiv ausblenden.";
        dialog.CancelButton.IsVisible = true;
        dialog.ConfirmButton.Content = "In den Papierkorb";

        return await dialog.ShowDialog<bool>(owner);
    }

    public static async Task ShowErrorAsync(Window owner, string message)
    {
        var dialog = new ConfirmDialogWindow
        {
            Title = "Blitzbild"
        };
        dialog.DialogIcon.Symbol = Symbol.ImageOff;
        dialog.TitleText.Text = "Hinweis";
        dialog.MessageText.Text = message;
        dialog.HintText.IsVisible = false;
        dialog.CancelButton.IsVisible = false;
        dialog.ConfirmButton.Content = "OK";

        await dialog.ShowDialog<bool>(owner);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void Confirm_Click(object? sender, RoutedEventArgs e) => Close(true);

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(false);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Close(true);
        }
    }
}
