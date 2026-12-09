using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Blitzbild.Core.Commands;

namespace Blitzbild.App.Views;

public sealed record CommandPaletteItem(
    SheetCommandId Id,
    string Title,
    string KeyDisplay,
    bool IsEnabled)
{
    public double RowOpacity => IsEnabled ? 1.0 : 0.42;
}

public partial class CommandPaletteWindow : Window
{
    private readonly Func<SheetCommandId, bool> _isEnabled;
    private List<CommandPaletteItem> _items = [];

    public CommandPaletteWindow() : this(_ => true)
    {
    }

    public CommandPaletteWindow(Func<SheetCommandId, bool> isEnabled)
    {
        _isEnabled = isEnabled;
        InitializeComponent();

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        RefreshMatches(string.Empty);
        Opened += (_, _) => SearchBox.Focus();
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e) =>
        RefreshMatches(SearchBox.Text);

    private void RefreshMatches(string? query)
    {
        var matches = SheetCommandCatalog.Filter(query, _isEnabled);
        _items = matches
            .Select(m => new CommandPaletteItem(m.Command.Id, m.Command.Title, m.Command.KeyDisplay, m.IsEnabled))
            .ToList();

        CommandList.ItemsSource = _items;
        EmptyLabel.IsVisible = _items.Count == 0;

        var firstEnabled = _items.FindIndex(i => i.IsEnabled);
        CommandList.SelectedIndex = firstEnabled >= 0 ? firstEnabled : (_items.Count > 0 ? 0 : -1);
    }

    private void MoveSelection(int delta)
    {
        if (_items.Count == 0)
        {
            return;
        }

        var enabledCount = _items.Count(i => i.IsEnabled);
        if (enabledCount == 0)
        {
            return;
        }

        var current = Math.Clamp(CommandList.SelectedIndex, 0, enabledCount - 1);
        var next = Math.Clamp(current + delta, 0, enabledCount - 1);
        CommandList.SelectedIndex = next;
        CommandList.ScrollIntoView(next);
    }

    private void AcceptSelected()
    {
        if (CommandList.SelectedItem is CommandPaletteItem item && item.IsEnabled)
        {
            Close(item.Id);
        }
    }

    private void CommandList_DoubleTapped(object? sender, TappedEventArgs e) => AcceptSelected();

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                Close(null);
                break;
            case Key.Down:
                e.Handled = true;
                MoveSelection(1);
                break;
            case Key.Up:
                e.Handled = true;
                MoveSelection(-1);
                break;
            case Key.Enter:
                e.Handled = true;
                AcceptSelected();
                break;
        }
    }
}
