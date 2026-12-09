using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Blitzbild.Core.Books;

namespace Blitzbild.App.Views;

public sealed record BookEditorResult(string Id, string Name, string Goal, bool SwitchOnly);

public partial class BookEditorWindow : Window
{
    private sealed record BookComboItem(string? BookId, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly IReadOnlyList<BookDefinition> _books = [];
    private readonly string _activeBookId = FolderState.DefaultBookId;
    private string _editingId = FolderState.DefaultBookId;
    private bool _suppressSelectionChanged;

    public BookEditorWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    public BookEditorWindow(IReadOnlyList<BookDefinition> books, string activeBookId) : this()
    {
        _books = books;
        _activeBookId = activeBookId;

        var items = new List<BookComboItem>(_books.Count + 1);
        foreach (var book in _books)
        {
            items.Add(new BookComboItem(book.Id, book.Name));
        }
        items.Add(new BookComboItem(null, "+ Neues Buch"));

        _suppressSelectionChanged = true;
        BookSelector.ItemsSource = items;
        var activeIdx = _books.ToList().FindIndex(b => string.Equals(b.Id, activeBookId, StringComparison.Ordinal));
        BookSelector.SelectedIndex = activeIdx >= 0 ? activeIdx : 0;
        _suppressSelectionChanged = false;

        LoadBook(activeIdx >= 0 ? _books[activeIdx] : _books.FirstOrDefault());
        Opened += (_, _) => TitleBox.Focus();
    }

    private void LoadBook(BookDefinition? book)
    {
        _editingId = book?.Id ?? Guid.NewGuid().ToString("D");
        TitleBox.Text = book?.Name ?? string.Empty;
        GoalBox.Text = book?.Goal ?? string.Empty;
        UpdateButtonStates();
    }

    private void BookSelector_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionChanged || BookSelector.SelectedItem is not BookComboItem item)
        {
            return;
        }

        if (item.BookId is null)
        {
            LoadBook(null);
            TitleBox.Focus();
        }
        else
        {
            var match = _books.FirstOrDefault(b => string.Equals(b.Id, item.BookId, StringComparison.Ordinal));
            LoadBook(match);
        }
    }

    private void Input_TextChanged(object? sender, TextChangedEventArgs e) => UpdateButtonStates();

    private void UpdateButtonStates()
    {
        var title = TitleBox.Text?.Trim() ?? string.Empty;
        var goal = GoalBox.Text?.Trim() ?? string.Empty;
        SaveButton.IsEnabled = !string.IsNullOrEmpty(title);

        var existing = _books.FirstOrDefault(b => string.Equals(b.Id, _editingId, StringComparison.Ordinal));
        var isDifferentExistingBook = existing is not null && !string.Equals(existing.Id, _activeBookId, StringComparison.Ordinal);
        var unchanged = existing is not null &&
                        string.Equals(existing.Name, title, StringComparison.Ordinal) &&
                        string.Equals(existing.Goal, goal, StringComparison.Ordinal);

        SwitchButton.IsVisible = isDifferentExistingBook && unchanged;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);

    private void Switch_Click(object? sender, RoutedEventArgs e)
    {
        var existing = _books.FirstOrDefault(b => string.Equals(b.Id, _editingId, StringComparison.Ordinal));
        if (existing is not null)
        {
            Close(new BookEditorResult(existing.Id, existing.Name, existing.Goal, SwitchOnly: true));
        }
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text?.Trim() ?? string.Empty;
        var goal = GoalBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(title))
        {
            return;
        }

        Close(new BookEditorResult(_editingId, title, goal, SwitchOnly: false));
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(null);
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            Save_Click(sender, e);
        }
    }
}
