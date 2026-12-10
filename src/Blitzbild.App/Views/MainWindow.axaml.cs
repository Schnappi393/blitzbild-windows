using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Blitzbild.Ai;
using Blitzbild.App.Services;
using Blitzbild.App.ViewModels;
using Blitzbild.Core.Books;
using Blitzbild.Core.Commands;
using Blitzbild.Core.Files;
using Blitzbild.Vision;

namespace Blitzbild.App.Views;

public partial class MainWindow : Window
{
    private const double HoverMovementThresholdPx = 3.0;
    private const double DragStartThresholdPx = 8.0;
    private const string DragPhotoFormat = "Blitzbild.PhotoPath";

    private bool _hoverSuppressed;
    private Point? _suppressedPointerPos;

    private PhotoTileViewModel? _dragCandidateTile;
    private Point _dragStartPos;
    private bool _dragInProgress;
    private PhotoTileViewModel? _currentDropTarget;
    private bool _modalOpen;
    private DiagnosticsWindow? _diagnosticsWindow;

    public MainWindow()
    {
        InitializeComponent();

        ConfigureWindowSurface();
        ActualThemeVariantChanged += (_, _) => ApplySurfaceBrush();
        DynamicThemeService.PaletteChanged += ApplySurfaceBrush;
        Closed += (_, _) =>
        {
            DynamicThemeService.PaletteChanged -= ApplySurfaceBrush;
            _diagnosticsWindow?.Close();
            _diagnosticsWindow = null;
        };
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        CurrentDetailPane.AddHandler(PointerWheelChangedEvent, OnZoomPointerWheelChanged, RoutingStrategies.Tunnel);
        GridScrollViewer.AddHandler(PointerWheelChangedEvent, OnZoomPointerWheelChanged, RoutingStrategies.Tunnel);

        PhotoRepeater.AddHandler(DragDrop.DragOverEvent, Tile_DragOver);
        PhotoRepeater.AddHandler(DragDrop.DragLeaveEvent, Tile_DragLeave);
        PhotoRepeater.AddHandler(DragDrop.DropEvent, Tile_Drop);
        FolderSidebar.AddHandler(DragDrop.DragOverEvent, Sidebar_DragOver);
        FolderSidebar.AddHandler(DragDrop.DropEvent, Sidebar_Drop);

        Opened += OnWindowOpened;
        DataContextChanged += OnDataContextChanged;

        GridScrollViewer.PropertyChanged += OnGridScrollViewerPropertyChanged;
        GridScrollViewer.ScrollChanged += OnGridScrollChanged;
        DetailSplitGrid.PropertyChanged += OnDetailSplitGridPropertyChanged;
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private void ConfigureWindowSurface()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) && !App.LaunchOptions.SoftwareRender)
        {
            TransparencyLevelHint = [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None];
            PropertyChanged += (_, e) =>
            {
                if (e.Property == ActualTransparencyLevelProperty)
                {
                    ApplySurfaceBrush();
                }
            };
        }

        ApplySurfaceBrush();
    }

    private void ApplySurfaceBrush()
    {
        var micaActive = ActualTransparencyLevel == WindowTransparencyLevel.Mica;
        var key = micaActive ? "AppMicaSurfaceBrush" : "AppSurfaceBrush";
        if (Application.Current?.TryFindResource(key, ActualThemeVariant, out var res) == true && res is IBrush brush)
        {
            Background = brush;
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        vm.RequestOpenFolder += async () => await PickFolderAsync();
        vm.CursorPinnedByKeyboard += OnCursorPinnedByKeyboard;
        vm.RequestOpenBookEditor += async (books, activeId) => await OpenBookEditorAsync(books, activeId);
        vm.RequestOpenCommandPalette += async () => await OpenCommandPaletteAsync();
        vm.RequestOpenSettings += async provider => await OpenSettingsAsync(provider);
        vm.RequestOpenDiagnostics += OpenDiagnosticsWindow;
        vm.RequestConfirmDelete += async photo => await ConfirmAndDeleteAsync(photo);
        vm.RequestShowError += async message => await ShowErrorAsync(message);
        vm.RequestOpenSystemFolder += OpenSystemFolder;
        vm.PromptAiReviewAsync = ShowAiReviewConfirmAsync;
        vm.PromptVariantComparisonAsync = ShowVariantComparisonAsync;
        vm.PromptModelSetupAsync = ShowModelSetupAsync;
        vm.Updater.RequestOpenUrl += OpenExternalUrl;
        vm.Updater.RequestOpenUpdateDialog += () => _ = OpenUpdateDialogAsync();
        vm.Updater.RequestShutdownForUpdate += ShutdownForUpdate;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainWindowViewModel.IsComparingWithBest) or nameof(MainWindowViewModel.BestShotPhoto))
            {
                UpdateDetailSplitLayout();
            }
        };
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        UpdateGridViewportMetrics();
        UpdateDetailSplitLayout();

        var startupFolder = vm.GetInitialStartupFolder();
        if (!string.IsNullOrEmpty(startupFolder))
        {
            await vm.OpenFolderAsync(startupFolder);
        }

        _ = RunStartupUpdateCheckAsync(vm);
    }

    private static async Task RunStartupUpdateCheckAsync(MainWindowViewModel vm)
    {
        try
        {
            await Task.Delay(800);
            await vm.Updater.CheckForUpdatesOnStartupAsync();
        }
        catch
        {
            // Never surface startup update check errors.
        }
    }

    private async Task PickFolderAsync()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        IStorageFolder? suggestedStart = null;
        if (!string.IsNullOrEmpty(vm.CurrentFolderPath) && Directory.Exists(vm.CurrentFolderPath))
        {
            suggestedStart = await StorageProvider.TryGetFolderFromPathAsync(vm.CurrentFolderPath);
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Bildordner öffnen (Mehrfachauswahl möglich)",
            AllowMultiple = true,
            SuggestedStartLocation = suggestedStart
        });

        var paths = folders
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (paths.Count > 0)
        {
            await vm.OpenFoldersAsync(paths);
            Focus();
        }
    }

    private async Task OpenBookEditorAsync(IReadOnlyList<BookDefinition> books, string activeBookId)
    {
        if (_modalOpen || ViewModel is not { } vm)
        {
            return;
        }

        _modalOpen = true;
        try
        {
            var dialog = new BookEditorWindow(books, activeBookId);
            var result = await dialog.ShowDialog<BookEditorResult?>(this);
            if (result is not null)
            {
                vm.SaveOrSwitchBook(result.Id, result.Name, result.Goal, result.SwitchOnly);
            }
        }
        finally
        {
            _modalOpen = false;
            Focus();
        }
    }

    private async Task OpenCommandPaletteAsync()
    {
        if (_modalOpen || ViewModel is not { } vm)
        {
            return;
        }

        _modalOpen = true;
        try
        {
            var dialog = new CommandPaletteWindow(vm.IsCommandEnabled);
            var chosen = await dialog.ShowDialog<SheetCommandId?>(this);
            if (chosen is { } cmd)
            {
                vm.ExecuteCommand(cmd);
            }
        }
        finally
        {
            _modalOpen = false;
            Focus();
        }
    }

    private async Task ConfirmAndDeleteAsync(PhotoItem photo)
    {
        if (_modalOpen || ViewModel is not { } vm)
        {
            return;
        }

        _modalOpen = true;
        try
        {
            var confirmed = await ConfirmDialogWindow.ConfirmDeleteAsync(this, photo.FileName);
            if (confirmed)
            {
                await vm.DeletePhotoToRecycleBinAsync(photo);
            }
        }
        finally
        {
            _modalOpen = false;
            Focus();
        }
    }

    private async Task ShowErrorAsync(string message)
    {
        if (_modalOpen)
        {
            return;
        }

        _modalOpen = true;
        try
        {
            await ConfirmDialogWindow.ShowErrorAsync(this, message);
        }
        finally
        {
            _modalOpen = false;
            Focus();
        }
    }

    private async Task OpenSettingsAsync(AiProvider initialProvider)
    {
        if (_modalOpen || ViewModel is not { } vm)
        {
            return;
        }

        _modalOpen = true;
        try
        {
            var dialog = new ProviderSettingsWindow(
                vm.AiSettingsStore,
                vm.SecretStore,
                initialProvider,
                vm.ThemeMode,
                vm.SetThemeMode,
                vm.UseDynamicWindowsColors,
                vm.SetDynamicWindowsColors,
                vm.Updater,
                OpenDiagnosticsWindow,
                vm.OnnxModelManager);
            await dialog.ShowDialog(this);
        }
        finally
        {
            _modalOpen = false;
            Focus();
        }
    }

    private async Task<AiReviewScope?> ShowAiReviewConfirmAsync(
        AiProvider provider,
        string model,
        int singleCount,
        int selectionCount,
        int folderCount,
        AiReviewScope defaultScope)
    {
        if (_modalOpen)
        {
            return null;
        }

        _modalOpen = true;
        try
        {
            var dialog = new AiReviewConfirmWindow(provider, model, singleCount, selectionCount, folderCount, defaultScope);
            return await dialog.ShowDialog<AiReviewScope?>(this);
        }
        finally
        {
            _modalOpen = false;
            Focus();
        }
    }

    private async Task<ModelSetupChoice> ShowModelSetupAsync(OnnxModelManager modelManager)
    {
        if (_modalOpen)
        {
            return ModelSetupChoice.Cancel;
        }

        _modalOpen = true;
        try
        {
            var dialog = new ModelDownloadDialogWindow(modelManager);
            return await dialog.ShowDialog<ModelSetupChoice>(this);
        }
        finally
        {
            _modalOpen = false;
            Focus();
        }
    }

    private async Task<VariantComparisonResult?> ShowVariantComparisonAsync(
        BookDefinition book,
        IReadOnlyList<PhotoItem> photos,
        AiProvider initialProvider)
    {
        if (_modalOpen || ViewModel is not { } vm)
        {
            return null;
        }

        _modalOpen = true;
        try
        {
            var dialog = new VariantComparisonWindow(book, photos, vm.AiSettingsStore, vm.SecretStore, initialProvider);
            return await dialog.ShowDialog<VariantComparisonResult?>(this);
        }
        finally
        {
            _modalOpen = false;
            Focus();
        }
    }

    private static void OpenSystemFolder(string folderPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo(folderPath) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell launch errors if environment lacks a file manager.
        }
    }

    private void OpenDiagnosticsWindow()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (_diagnosticsWindow is { IsVisible: true })
        {
            _diagnosticsWindow.RefreshSnapshotAndEntries();
            _diagnosticsWindow.Activate();
            return;
        }

        var win = new DiagnosticsWindow(vm.CaptureDiagnosticsSnapshot);
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_diagnosticsWindow, win))
            {
                _diagnosticsWindow = null;
            }
        };
        _diagnosticsWindow = win;
        win.Show();
        win.Activate();
    }

    private async Task OpenUpdateDialogAsync()
    {
        if (_modalOpen || ViewModel is not { } vm)
        {
            return;
        }

        _modalOpen = true;
        try
        {
            var dialog = new UpdateDialogWindow(vm.Updater);
            await dialog.ShowDialog(this);
        }
        finally
        {
            _modalOpen = false;
            Focus();
        }
    }

    private static void OpenExternalUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch errors.
        }
    }

    private void ShutdownForUpdate()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown(0);
            return;
        }

        Close();
    }

    private void OnDetailSplitGridPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == BoundsProperty)
        {
            UpdateDetailSplitLayout();
        }
    }

    private void UpdateDetailSplitLayout()
    {
        var split = ViewModel is { IsComparingWithBest: true, BestShotPhoto: not null };
        BestShotPane.IsVisible = split;

        if (!split)
        {
            DetailSplitGrid.ColumnDefinitions = new ColumnDefinitions("*");
            DetailSplitGrid.RowDefinitions = new RowDefinitions("*");
            Grid.SetColumn(CurrentDetailPane, 0);
            Grid.SetRow(CurrentDetailPane, 0);
            return;
        }

        var sideBySide = DetailSplitGrid.Bounds.Width > 680;
        if (sideBySide)
        {
            DetailSplitGrid.ColumnDefinitions = new ColumnDefinitions("*,2,*");
            DetailSplitGrid.RowDefinitions = new RowDefinitions("*");
            Grid.SetColumn(BestShotPane, 0);
            Grid.SetRow(BestShotPane, 0);
            Grid.SetColumn(CurrentDetailPane, 2);
            Grid.SetRow(CurrentDetailPane, 0);
        }
        else
        {
            DetailSplitGrid.ColumnDefinitions = new ColumnDefinitions("*");
            DetailSplitGrid.RowDefinitions = new RowDefinitions("*,2,*");
            Grid.SetColumn(BestShotPane, 0);
            Grid.SetRow(BestShotPane, 0);
            Grid.SetColumn(CurrentDetailPane, 0);
            Grid.SetRow(CurrentDetailPane, 2);
        }
    }

    private void OnGridScrollViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.ViewportProperty || e.Property == BoundsProperty)
        {
            UpdateGridViewportMetrics();
        }
    }

    private void OnGridScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        PreloadVisibleGridRows();
    }

    private void UpdateGridViewportMetrics()
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var width = GridScrollViewer.Viewport.Width > 0
            ? GridScrollViewer.Viewport.Width
            : GridScrollViewer.Bounds.Width;
        if (width > 0)
        {
            vm.GridViewportWidth = width;
            PreloadVisibleGridRows();
        }
    }

    private void PreloadVisibleGridRows()
    {
        if (ViewModel is not { } vm || vm.Items.Count == 0 || vm.IsDetailOpen)
        {
            return;
        }

        var rowHeight = vm.TileTotalHeight + 16.0;
        if (rowHeight <= 0)
        {
            return;
        }

        var cols = vm.Columns;
        var offsetY = Math.Max(0, GridScrollViewer.Offset.Y - 16.0);
        var viewportH = GridScrollViewer.Viewport.Height > 0 ? GridScrollViewer.Viewport.Height : 700.0;

        var firstRow = Math.Max(0, (int)Math.Floor(offsetY / rowHeight) - 1);
        var lastRow = (int)Math.Ceiling((offsetY + viewportH) / rowHeight) + 1;

        var startIndex = firstRow * cols;
        var count = (lastRow - firstRow + 1) * cols;

        if (startIndex >= vm.Items.Count)
        {
            return;
        }

        var photos = new PhotoItem[vm.Items.Count];
        for (var i = 0; i < vm.Items.Count; i++)
        {
            photos[i] = vm.Items[i].Photo;
        }

        App.BitmapService.PreloadGridRange(photos, startIndex, count, 800);
    }

    private void OnCursorPinnedByKeyboard(int index)
    {
        _hoverSuppressed = true;
        _suppressedPointerPos = null;

        if (ViewModel is { } vm)
        {
            foreach (var tile in vm.Items)
            {
                if (tile.IsHovered)
                {
                    tile.IsHovered = false;
                }
            }

            if (!vm.IsDetailOpen && index >= 0)
            {
                ScrollTileIntoView(index, vm);
            }
        }
    }

    private void ScrollTileIntoView(int index, MainWindowViewModel vm)
    {
        var cols = Math.Max(1, vm.Columns);
        var row = index / cols;
        var rowHeight = vm.TileTotalHeight + 16.0;
        var itemTop = 16.0 + row * rowHeight;
        var itemBottom = itemTop + vm.TileTotalHeight;

        var currentY = GridScrollViewer.Offset.Y;
        var viewportH = GridScrollViewer.Viewport.Height;
        if (viewportH <= 0)
        {
            return;
        }

        if (itemTop < currentY + 16.0)
        {
            GridScrollViewer.Offset = new Vector(0, Math.Max(0, itemTop - 16.0));
        }
        else if (itemBottom > currentY + viewportH - 16.0)
        {
            GridScrollViewer.Offset = new Vector(0, Math.Max(0, itemBottom - viewportH + 16.0));
        }
    }

    private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_modalOpen || ViewModel is not { } vm)
        {
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (ctrl && shift && !alt && e.Key == Key.T)
        {
            vm.CycleTheme();
            e.Handled = true;
            return;
        }

        if (ctrl && shift && !alt && e.Key == Key.D)
        {
            OpenDiagnosticsWindow();
            e.Handled = true;
            return;
        }

        if (ctrl && !alt)
        {
            if (e.Key is Key.Add or Key.OemPlus || e.KeySymbol is "+" or "=")
            {
                if (vm.IsCommandEnabled(SheetCommandId.Enlarge))
                {
                    vm.ExecuteCommand(SheetCommandId.Enlarge);
                    e.Handled = true;
                }
                return;
            }

            if (e.Key is Key.Subtract or Key.OemMinus || e.KeySymbol is "-" or "_")
            {
                if (vm.IsCommandEnabled(SheetCommandId.Reduce))
                {
                    vm.ExecuteCommand(SheetCommandId.Reduce);
                    e.Handled = true;
                }
                return;
            }
        }

        if (ctrl && !alt && !shift)
        {
            if (e.Key == Key.O)
            {
                e.Handled = true;
                await PickFolderAsync();
            }
            else if (e.Key == Key.K)
            {
                e.Handled = true;
                await OpenCommandPaletteAsync();
            }
            else if (e.Key is Key.D0 or Key.NumPad0)
            {
                if (vm.IsCommandEnabled(SheetCommandId.ManualMode))
                {
                    vm.ExecuteCommand(SheetCommandId.ManualMode);
                    e.Handled = true;
                }
            }
            else if (e.Key is Key.D1 or Key.NumPad1)
            {
                if (vm.IsCommandEnabled(SheetCommandId.GeminiMode))
                {
                    vm.ExecuteCommand(SheetCommandId.GeminiMode);
                    e.Handled = true;
                }
            }
            else if (e.Key is Key.D2 or Key.NumPad2)
            {
                if (vm.IsCommandEnabled(SheetCommandId.LocalVisionMode))
                {
                    vm.ExecuteCommand(SheetCommandId.LocalVisionMode);
                    e.Handled = true;
                }
            }
            else if (e.Key is Key.D3 or Key.NumPad3)
            {
                if (vm.IsCommandEnabled(SheetCommandId.OllamaMode))
                {
                    vm.ExecuteCommand(SheetCommandId.OllamaMode);
                    e.Handled = true;
                }
            }
            else if (e.Key is Key.D4 or Key.NumPad4)
            {
                if (vm.IsCommandEnabled(SheetCommandId.LmStudioMode))
                {
                    vm.ExecuteCommand(SheetCommandId.LmStudioMode);
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.B)
            {
                vm.ToggleSidebar();
                e.Handled = true;
            }
            else if (e.Key == Key.OemComma)
            {
                e.Handled = true;
                vm.OpenSettings();
            }

            return;
        }

        if (alt)
        {
            return;
        }

        if (e.KeySymbol == "?")
        {
            e.Handled = true;
            await OpenCommandPaletteAsync();
            return;
        }

        SheetCommandId? command = e.Key switch
        {
            Key.Space => SheetCommandId.Preview,
            Key.Escape => null,
            Key.Left => SheetCommandId.Left,
            Key.Right => SheetCommandId.Right,
            Key.Up => SheetCommandId.Up,
            Key.Down => SheetCommandId.Down,
            Key.X => SheetCommandId.Pick,
            Key.P => SheetCommandId.PickNext,
            Key.B => SheetCommandId.BestShot,
            Key.H => SheetCommandId.Discard,
            Key.Z => SheetCommandId.Restore,
            Key.Delete => SheetCommandId.DeleteToTrash,
            Key.V => SheetCommandId.CompareBest,
            Key.L => SheetCommandId.Protect,
            Key.R => SheetCommandId.Rotate,
            Key.U => SheetCommandId.Invert,
            Key.D => SheetCommandId.Diagonal,
            Key.G => SheetCommandId.Golden,
            Key.D1 or Key.NumPad1 => SheetCommandId.AllPhotos,
            Key.D2 or Key.NumPad2 => SheetCommandId.PickedPhotos,
            Key.S => SheetCommandId.ToggleSelection,
            Key.N => SheetCommandId.SortByName,
            Key.K => SheetCommandId.SortByRank,
            Key.J => SheetCommandId.Book,
            Key.M => SheetCommandId.MarkVariant,
            Key.C => SheetCommandId.CompareVariants,
            Key.E => SheetCommandId.Export,
            Key.F => SheetCommandId.OpenExportFolder,
            Key.Add or Key.OemPlus => SheetCommandId.Enlarge,
            Key.Subtract or Key.OemMinus => SheetCommandId.Reduce,
            _ => null
        };

        if (e.Key == Key.Escape)
        {
            if (vm.IsDetailOpen)
            {
                vm.CloseDetail();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Home)
        {
            vm.Navigate(NavDirection.Home);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.End)
        {
            vm.Navigate(NavDirection.End);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.D0 or Key.NumPad0 && vm.IsDetailOpen)
        {
            vm.ResetZoom();
            e.Handled = true;
            return;
        }

        if (command is null)
        {
            if (e.KeySymbol is "+" or "=")
            {
                command = SheetCommandId.Enlarge;
            }
            else if (e.KeySymbol is "-")
            {
                command = SheetCommandId.Reduce;
            }
        }

        if (command is { } cmd && vm.IsCommandEnabled(cmd))
        {
            vm.ExecuteCommand(cmd);
            e.Handled = true;
        }
    }

    private async void SidebarFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: SidebarFolderItem item })
        {
            await vm.SelectSidebarFolderAsync(item);
            Focus();
        }
    }

    private async void SidebarRemove_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ViewModel is { } vm && sender is StyledElement { DataContext: SidebarFolderItem item })
        {
            await vm.RemoveSidebarFolderAsync(item);
            Focus();
        }
    }

    private void SidebarOpenExplorer_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is StyledElement { DataContext: SidebarFolderItem item })
        {
            OpenSystemFolder(item.FullPath);
        }
    }

    private static void Sidebar_DragOver(object? sender, DragEventArgs e)
    {
        var dirs = ExtractDroppedDirectories(e);
        e.DragEffects = dirs.Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        if (dirs.Count > 0)
        {
            e.Handled = true;
        }
    }

    private async void Sidebar_Drop(object? sender, DragEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var dirs = ExtractDroppedDirectories(e);
        if (dirs.Count > 0)
        {
            e.Handled = true;
            await vm.OpenFoldersAsync(dirs);
            Focus();
        }
    }

    private static IReadOnlyList<string> ExtractDroppedDirectories(DragEventArgs e)
    {
#pragma warning disable CS0618
        var items = e.Data.GetFiles();
#pragma warning restore CS0618
        if (items is null)
        {
            return [];
        }

        var dirs = new List<string>();
        foreach (var item in items)
        {
            var path = item.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                dirs.Add(path);
            }
        }
        return dirs;
    }

    private void Tile_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (ViewModel is not { } vm || vm.IsDetailOpen || _hoverSuppressed)
        {
            return;
        }

        if (sender is Control { DataContext: PhotoTileViewModel tile })
        {
            vm.SetHovered(tile.Index, true);
        }
    }

    private void Tile_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (ViewModel is not { } vm || vm.IsDetailOpen)
        {
            return;
        }

        if (_hoverSuppressed)
        {
            var pos = e.GetPosition(this);
            if (_suppressedPointerPos is null)
            {
                _suppressedPointerPos = pos;
                return;
            }

            var dx = pos.X - _suppressedPointerPos.Value.X;
            var dy = pos.Y - _suppressedPointerPos.Value.Y;
            if (double.Hypot(dx, dy) < HoverMovementThresholdPx)
            {
                return;
            }

            _hoverSuppressed = false;
            _suppressedPointerPos = null;
        }

        if (sender is Control { DataContext: PhotoTileViewModel tile } && !tile.IsHovered)
        {
            vm.SetHovered(tile.Index, true);
        }
    }

    private void Tile_PointerExited(object? sender, PointerEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (sender is Control { DataContext: PhotoTileViewModel tile })
        {
            vm.SetHovered(tile.Index, false);
        }
    }

    private void TileImage_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel is not { } vm ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            sender is not Control { DataContext: PhotoTileViewModel tile })
        {
            return;
        }

        if (!vm.IsManualSequence)
        {
            vm.Inspect(tile.Index);
            Focus();
            e.Handled = true;
            return;
        }

        _dragCandidateTile = tile;
        _dragStartPos = e.GetPosition(this);
        _dragInProgress = false;
    }

    private async void TileImage_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (ViewModel is not { } vm ||
            !vm.IsManualSequence ||
            _dragCandidateTile is null ||
            _dragInProgress ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var pos = e.GetPosition(this);
        var dist = double.Hypot(pos.X - _dragStartPos.X, pos.Y - _dragStartPos.Y);
        if (dist < DragStartThresholdPx)
        {
            return;
        }

        var tile = _dragCandidateTile;
        _dragCandidateTile = null;
        _dragInProgress = true;

        try
        {
#pragma warning disable CS0618
            var data = new DataObject();
            data.Set(DragPhotoFormat, tile.Photo.FullPath);
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
#pragma warning restore CS0618
        }
        finally
        {
            _dragInProgress = false;
            ClearDropTarget();
        }
    }

    private void TileImage_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (ViewModel is not { } vm || _dragCandidateTile is null)
        {
            return;
        }

        var tile = _dragCandidateTile;
        _dragCandidateTile = null;
        if (!_dragInProgress && vm.IsManualSequence)
        {
            vm.Inspect(tile.Index);
            Focus();
            e.Handled = true;
        }
    }

    private void Tile_DragOver(object? sender, DragEventArgs e)
    {
        if (ViewModel is not { IsManualSequence: true })
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

#pragma warning disable CS0618
        if (!e.Data.Contains(DragPhotoFormat))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
#pragma warning restore CS0618

        var targetTile = FindTileFromVisual(e.Source as Visual);
        if (targetTile is null)
        {
            e.DragEffects = DragDropEffects.None;
            ClearDropTarget();
            return;
        }

        e.DragEffects = DragDropEffects.Move;
        if (!ReferenceEquals(_currentDropTarget, targetTile))
        {
            ClearDropTarget();
            _currentDropTarget = targetTile;
            _currentDropTarget.IsDropTarget = true;
        }

        e.Handled = true;
    }

    private void Tile_DragLeave(object? sender, DragEventArgs e)
    {
        if (e.Source is Visual v && FindTileFromVisual(v) is { } left && ReferenceEquals(left, _currentDropTarget))
        {
            ClearDropTarget();
        }
    }

    private void Tile_Drop(object? sender, DragEventArgs e)
    {
        ClearDropTarget();

        if (ViewModel is not { IsManualSequence: true } vm)
        {
            return;
        }

#pragma warning disable CS0618
        if (e.Data.Get(DragPhotoFormat) is not string sourcePath)
        {
            return;
        }
#pragma warning restore CS0618

        var targetTile = FindTileFromVisual(e.Source as Visual);
        if (targetTile is not null && !string.Equals(sourcePath, targetTile.Photo.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            vm.ReorderPickInBook(sourcePath, targetTile.Photo.FullPath);
            e.Handled = true;
        }
    }

    private void ClearDropTarget()
    {
        if (_currentDropTarget is not null)
        {
            _currentDropTarget.IsDropTarget = false;
            _currentDropTarget = null;
        }
    }

    private static PhotoTileViewModel? FindTileFromVisual(Visual? visual)
    {
        var current = visual;
        while (current is not null)
        {
            if (current is StyledElement { DataContext: PhotoTileViewModel tile })
            {
                return tile;
            }
            current = current.GetVisualParent();
        }
        return null;
    }

    private void TileQuickPick_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.TogglePick(tile.Photo);
            Focus();
            e.Handled = true;
        }
    }

    private void TileCaption_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            sender is Control { DataContext: PhotoTileViewModel tile })
        {
            vm.PinCursorFromPointer(tile.Index);
            Focus();
            e.Handled = true;
        }
    }

    private void ContextInspect_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.Inspect(tile.Index);
            Focus();
        }
    }

    private void ContextMarkVariant_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.ToggleVariantMark(tile.Photo);
            Focus();
        }
    }

    private void ContextPick_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.TogglePick(tile.Photo);
            Focus();
        }
    }

    private void ContextBestShot_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.ToggleBestShot(tile.Photo);
            Focus();
        }
    }

    private void ContextProtect_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.ToggleProtection(tile.Photo);
            Focus();
        }
    }

    private void ContextRotate_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.RotatePhoto(tile.Photo);
            Focus();
        }
    }

    private void ContextMoveEarlier_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.MovePickInBook(tile.Photo, -1);
            Focus();
        }
    }

    private void ContextMoveLater_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.MovePickInBook(tile.Photo, 1);
            Focus();
        }
    }

    private void ContextDiscard_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.DiscardPhoto(tile.Photo);
            Focus();
        }
    }

    private void ContextDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && sender is StyledElement { DataContext: PhotoTileViewModel tile })
        {
            vm.PinCursorFromPointer(tile.Index);
            vm.RequestDeleteActive();
        }
    }

    private void DetailCanvas_DoubleTapped(object? sender, TappedEventArgs e)
    {
        ViewModel?.ResetZoom();
    }

    private void OnZoomPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_modalOpen || ViewModel is not { } vm)
        {
            return;
        }

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || Math.Abs(e.Delta.Y) <= 0.001)
        {
            return;
        }

        var isDetailWheel = ReferenceEquals(sender, CurrentDetailPane) && vm.IsDetailOpen;
        var isGridWheel = ReferenceEquals(sender, GridScrollViewer) && !vm.IsDetailOpen && vm.HasFolder;
        if (isDetailWheel || isGridWheel)
        {
            vm.AdjustScale(e.Delta.Y > 0 ? 1 : -1);
            e.Handled = true;
        }
    }
}
