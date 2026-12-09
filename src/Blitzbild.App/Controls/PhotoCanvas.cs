using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Blitzbild.App.Services;
using Blitzbild.Core.Diagnostics;
using Blitzbild.Core.Files;
using Blitzbild.Core.Geometry;
using Blitzbild.Imaging;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace Blitzbild.App.Controls;

public sealed class PhotoCanvas : Panel
{
    private sealed class PhotoSurface : Control
    {
        public WriteableBitmap? Bitmap { get; set; }
        public int RotationTurns { get; set; }
        public GuideMode Guide { get; set; }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (Bitmap is null || w <= 0 || h <= 0)
            {
                return;
            }

            var turns = ((RotationTurns % 4) + 4) % 4;
            var sideways = (turns & 1) != 0;
            var unrotW = sideways ? h : w;
            var unrotH = sideways ? w : h;

            var matrix =
                Matrix.CreateTranslation(-unrotW / 2.0, -unrotH / 2.0) *
                Matrix.CreateRotation(turns * Math.PI / 2.0) *
                Matrix.CreateTranslation(w / 2.0, h / 2.0);

            using (context.PushTransform(matrix))
            {
                context.DrawImage(Bitmap, new Rect(0, 0, unrotW, unrotH));
            }

            GuideRenderer.DrawGuides(context, Guide, w, h);
        }
    }

    public static readonly StyledProperty<PhotoItem?> PhotoProperty =
        AvaloniaProperty.Register<PhotoCanvas, PhotoItem?>(nameof(Photo));

    public static readonly StyledProperty<int> MaxPixelsProperty =
        AvaloniaProperty.Register<PhotoCanvas, int>(nameof(MaxPixels), 800);

    public static readonly StyledProperty<GuideMode> GuideModeProperty =
        AvaloniaProperty.Register<PhotoCanvas, GuideMode>(nameof(GuideMode), GuideMode.Off);

    public static readonly StyledProperty<int> RotationTurnsProperty =
        AvaloniaProperty.Register<PhotoCanvas, int>(nameof(RotationTurns), 0);

    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<PhotoCanvas, double>(nameof(Zoom), 1.0);

    public static readonly StyledProperty<ImageLoadPriority> PriorityProperty =
        AvaloniaProperty.Register<PhotoCanvas, ImageLoadPriority>(nameof(Priority), ImageLoadPriority.GridVisible);

    private readonly ScrollViewer _scrollViewer;
    private readonly Grid _viewportHost;
    private readonly PhotoSurface _surface;
    private readonly SymbolIcon _failedIcon;

    private CancellationTokenSource? _loadCts;
    private BitmapLease? _activeLease;
    private long _loadVersion;
    private bool _isAttached;

    static PhotoCanvas()
    {
        AffectsMeasure<PhotoCanvas>(PhotoProperty, RotationTurnsProperty, ZoomProperty);
        AffectsArrange<PhotoCanvas>(PhotoProperty, RotationTurnsProperty, ZoomProperty);
    }

    public PhotoCanvas()
    {
        Background = Brushes.Black;
        ClipToBounds = true;

        _surface = new PhotoSurface();
        _viewportHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _viewportHost.Children.Add(_surface);

        _scrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _viewportHost
        };

        _failedIcon = new SymbolIcon
        {
            Symbol = Symbol.ImageOff,
            FontSize = 26,
            Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false
        };

        Children.Add(_scrollViewer);
        Children.Add(_failedIcon);
    }

    public PhotoItem? Photo
    {
        get => GetValue(PhotoProperty);
        set => SetValue(PhotoProperty, value);
    }

    public int MaxPixels
    {
        get => GetValue(MaxPixelsProperty);
        set => SetValue(MaxPixelsProperty, value);
    }

    public GuideMode GuideMode
    {
        get => GetValue(GuideModeProperty);
        set => SetValue(GuideModeProperty, value);
    }

    public int RotationTurns
    {
        get => GetValue(RotationTurnsProperty);
        set => SetValue(RotationTurnsProperty, value);
    }

    public double Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    public ImageLoadPriority Priority
    {
        get => GetValue(PriorityProperty);
        set => SetValue(PriorityProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        ReloadImage();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        CancelActiveLoad();
        ReleaseLease();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == PhotoProperty || change.Property == MaxPixelsProperty)
        {
            if (_isAttached)
            {
                ReloadImage();
            }
        }
        else if (change.Property == GuideModeProperty)
        {
            _surface.Guide = GuideMode;
            _surface.InvalidateVisual();
        }
        else if (change.Property == RotationTurnsProperty)
        {
            _surface.RotationTurns = RotationTurns;
            UpdateSurfaceLayout(Bounds.Size);
            _surface.InvalidateVisual();
        }
        else if (change.Property == ZoomProperty)
        {
            var zoomActive = Zoom > 1.001;
            _scrollViewer.HorizontalScrollBarVisibility = zoomActive ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            _scrollViewer.VerticalScrollBarVisibility = zoomActive ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            if (!zoomActive)
            {
                _scrollViewer.Offset = Vector.Zero;
            }
            UpdateSurfaceLayout(Bounds.Size);
            _surface.InvalidateMeasure();
            _surface.InvalidateVisual();
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        UpdateSurfaceLayout(finalSize);
        return base.ArrangeOverride(finalSize);
    }

    private void UpdateSurfaceLayout(Size viewportSize)
    {
        var bmp = _surface.Bitmap;
        if (bmp is null || viewportSize.Width <= 0 || viewportSize.Height <= 0)
        {
            _surface.Width = 0;
            _surface.Height = 0;
            return;
        }

        var turns = ((RotationTurns % 4) + 4) % 4;
        var sideways = (turns & 1) != 0;
        double orientedW = sideways ? bmp.PixelSize.Height : bmp.PixelSize.Width;
        double orientedH = sideways ? bmp.PixelSize.Width : bmp.PixelSize.Height;

        if (orientedW <= 0 || orientedH <= 0)
        {
            return;
        }

        var zoom = Math.Max(1.0, Zoom);
        var fitScale = Math.Min(viewportSize.Width / orientedW, viewportSize.Height / orientedH);
        var scale = fitScale * zoom;

        var displayW = Math.Max(1.0, orientedW * scale);
        var displayH = Math.Max(1.0, orientedH * scale);

        _surface.Width = displayW;
        _surface.Height = displayH;
        _viewportHost.MinWidth = viewportSize.Width;
        _viewportHost.MinHeight = viewportSize.Height;
    }

    private void ReloadImage()
    {
        CancelActiveLoad();

        var photo = Photo;
        var maxPixels = MaxPixels;
        if (photo is null || maxPixels <= 0)
        {
            ReleaseLease();
            _failedIcon.IsVisible = false;
            return;
        }

        var service = App.BitmapService;
        var targetKey = AvaloniaBitmapService.CreateKey(photo, maxPixels);
        var cached = service.TryGetCached(targetKey);
        if (cached is not null)
        {
            ApplyLease(cached);
            _failedIcon.IsVisible = false;
            return;
        }

        // Progressive display: show cached 800 px thumbnail immediately when entering detail/zoom.
        if (maxPixels > 800)
        {
            var thumbKey = AvaloniaBitmapService.CreateKey(photo, 800);
            var thumbLease = service.TryGetCached(thumbKey);
            if (thumbLease is not null)
            {
                ApplyLease(thumbLease);
            }
            else
            {
                ReleaseLease();
            }
        }
        else
        {
            ReleaseLease();
        }

        _failedIcon.IsVisible = false;

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var version = ++_loadVersion;
        var priority = Priority;

        _ = LoadAsync(photo, targetKey, priority, version, cts.Token);
    }

    private async Task LoadAsync(
        PhotoItem requestedPhoto,
        ImageCacheKey key,
        ImageLoadPriority priority,
        long version,
        CancellationToken ct)
    {
        BitmapLease? loaded = null;
        try
        {
            loaded = await App.BitmapService.GetOrLoadAsync(key, priority, ct);
        }
        catch (OperationCanceledException)
        {
            loaded?.Dispose();
            return;
        }
        catch (Exception ex)
        {
            AppDiagnostics.Warning(
                "Bildlader",
                $"Bild konnte nicht geladen werden: {requestedPhoto.FileName}",
                requestedPhoto.FullPath,
                ex);
            loaded?.Dispose();
            loaded = null;
        }

        if (ct.IsCancellationRequested || !_isAttached || version != _loadVersion || !ReferenceEquals(Photo, requestedPhoto))
        {
            loaded?.Dispose();
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyResult(loaded, version, requestedPhoto);
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(() => ApplyResult(loaded, version, requestedPhoto));
        }
    }

    private void ApplyResult(BitmapLease? loaded, long version, PhotoItem requestedPhoto)
    {
        if (!_isAttached || version != _loadVersion || !ReferenceEquals(Photo, requestedPhoto))
        {
            loaded?.Dispose();
            return;
        }

        if (loaded is not null)
        {
            ApplyLease(loaded);
            _failedIcon.IsVisible = false;
        }
        else if (_activeLease is null)
        {
            _failedIcon.IsVisible = true;
        }
    }

    private void ApplyLease(BitmapLease newLease)
    {
        var old = _activeLease;
        _activeLease = newLease;
        _surface.Bitmap = newLease.Bitmap;
        _surface.RotationTurns = RotationTurns;
        _surface.Guide = GuideMode;
        UpdateSurfaceLayout(Bounds.Size);
        _surface.InvalidateVisual();
        old?.Dispose();
    }

    private void ReleaseLease()
    {
        var old = _activeLease;
        _activeLease = null;
        _surface.Bitmap = null;
        _surface.Width = 0;
        _surface.Height = 0;
        _surface.InvalidateVisual();
        old?.Dispose();
    }

    private void CancelActiveLoad()
    {
        _loadVersion++;
        var cts = _loadCts;
        _loadCts = null;
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }
}
