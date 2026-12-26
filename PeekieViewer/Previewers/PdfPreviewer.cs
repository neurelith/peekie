using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace PeekieViewer.Previewers;

internal sealed class PdfPreviewer : IPreviewController
{
    private const int MaxCachePages = 2;

    private readonly Grid _root;
    private readonly ScrollViewer _scrollViewer;
    private readonly Image _pageImage;
    private readonly TextBlock _pageLabel;
    private readonly TextBlock _zoomLabel;
    private readonly Button _prevBtn;
    private readonly Button _nextBtn;
    private readonly TextBlock _statusOverlay;
    private readonly Action<string>? _onMetadataChanged;

    private readonly Dictionary<int, BitmapImage> _pageCache = new();
    private readonly LinkedList<int> _lruOrder = new();

    private FileStream? _backingFileStream;
    private IRandomAccessStream? _backingRas;
    private PdfDocument? _pdfDoc;
    private int _currentPage;
    private double _zoom = 1.0;
    private CancellationTokenSource? _renderCts;
    private bool _disposed;

    public UIElement View => _root;
    public string MetadataBadge { get; private set; }
    public string ExtraHint => "PgUp / PgDn pages  ·  Ctrl+Wheel / +/- zoom";
    public bool HandlesUpDownScroll => true;

    public PdfPreviewer(string path, Action<string>? onMetadataChanged = null)
    {
        _onMetadataChanged = onMetadataChanged;
        var fi = new FileInfo(path);
        MetadataBadge = $"PDF · {PreviewHelpers.FormatBytes(fi.Length)}";

        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var toolbar = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 6, 12, 6),
        };
        var barPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var btnStyle = Application.Current.TryFindResource("GlassButtonStyle") as Style;

        _prevBtn = new Button { Content = "◀ Prev", Style = btnStyle, Margin = new Thickness(0, 0, 8, 0) };
        _prevBtn.Click += (_, _) => GoToPage(_currentPage - 1);

        _pageLabel = new TextBlock
        {
            Text = "Loading PDF...",
            Foreground = new SolidColorBrush(Color.FromRgb(230, 237, 248)),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0),
        };

        _nextBtn = new Button { Content = "Next ▶", Style = btnStyle, Margin = new Thickness(8, 0, 18, 0) };
        _nextBtn.Click += (_, _) => GoToPage(_currentPage + 1);

        var zoomOutBtn = new Button { Content = "−", Style = btnStyle, Width = 28, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0) };
        zoomOutBtn.Click += (_, _) => HandleZoom(-1);

        _zoomLabel = new TextBlock
        {
            Text = "100%",
            Foreground = new SolidColorBrush(Color.FromRgb(196, 208, 227)),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0),
        };

        var zoomInBtn = new Button { Content = "+", Style = btnStyle, Width = 28, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0) };
        zoomInBtn.Click += (_, _) => HandleZoom(1);

        var zoomResetBtn = new Button { Content = "Fit", Style = btnStyle };
        zoomResetBtn.Click += (_, _) => HandleZoom(0);

        barPanel.Children.Add(_prevBtn);
        barPanel.Children.Add(_pageLabel);
        barPanel.Children.Add(_nextBtn);
        barPanel.Children.Add(zoomOutBtn);
        barPanel.Children.Add(_zoomLabel);
        barPanel.Children.Add(zoomInBtn);
        barPanel.Children.Add(zoomResetBtn);
        toolbar.Child = barPanel;
        Grid.SetRow(toolbar, 0);

        _pageImage = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 12, 16, 54),
        };
        RenderOptions.SetBitmapScalingMode(_pageImage, BitmapScalingMode.HighQuality);

        _scrollViewer = new ScrollViewer
        {
            Content = _pageImage,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
        };
        _scrollViewer.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                HandleZoom(e.Delta > 0 ? 1 : -1);
                e.Handled = true;
            }
        };
        _scrollViewer.SizeChanged += (_, _) => UpdatePageWidth();

        _statusOverlay = new TextBlock
        {
            Text = "Loading PDF...",
            Foreground = new SolidColorBrush(Color.FromRgb(196, 208, 227)),
            FontSize = 13.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };

        var bodyGrid = new Grid();
        bodyGrid.Children.Add(_scrollViewer);
        bodyGrid.Children.Add(_statusOverlay);
        Grid.SetRow(bodyGrid, 1);

        _root.Children.Add(toolbar);
        _root.Children.Add(bodyGrid);

        _ = LoadDocumentAsync(path, fi.Length);
    }

    private async Task LoadDocumentAsync(string path, long fileLength)
    {
        try
        {
            _backingFileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            _backingRas = _backingFileStream.AsRandomAccessStream();
            _pdfDoc = await PdfDocument.LoadFromStreamAsync(_backingRas);

            if (_disposed) return;

            MetadataBadge = $"PDF · {_pdfDoc.PageCount} {(_pdfDoc.PageCount == 1 ? "page" : "pages")} · {PreviewHelpers.FormatBytes(fileLength)}";
            _onMetadataChanged?.Invoke(MetadataBadge);
            _statusOverlay.Visibility = Visibility.Collapsed;
            GoToPage(0);
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            _prevBtn.IsEnabled = false;
            _nextBtn.IsEnabled = false;
            _pageLabel.Text = "Unavailable";
            _statusOverlay.Text = $"Could not render PDF inline ({ex.Message}).\nPress Enter to open in default PDF viewer.";
            _statusOverlay.Visibility = Visibility.Visible;
        }
    }

    private void GoToPage(int pageIndex)
    {
        if (_disposed || _pdfDoc == null || _pdfDoc.PageCount == 0) return;

        int clamped = Math.Clamp(pageIndex, 0, (int)_pdfDoc.PageCount - 1);
        _currentPage = clamped;
        _prevBtn.IsEnabled = clamped > 0;
        _nextBtn.IsEnabled = clamped < (int)_pdfDoc.PageCount - 1;
        _pageLabel.Text = $"Page {clamped + 1} / {_pdfDoc.PageCount}";
        _scrollViewer.ScrollToTop();

        _ = RenderPageAsync(clamped);
    }

    private async Task RenderPageAsync(int pageIndex)
    {
        if (_disposed || _pdfDoc == null) return;

        if (_pageCache.TryGetValue(pageIndex, out var cached))
        {
            _pageImage.Source = cached;
            UpdatePageWidth();
            return;
        }

        _renderCts?.Cancel();
        _renderCts?.Dispose();
        var cts = new CancellationTokenSource();
        _renderCts = cts;

        try
        {
            using PdfPage page = _pdfDoc.GetPage((uint)pageIndex);
            double aspect = page.Size.Width > 0 ? page.Size.Height / page.Size.Width : 1.414;
            uint destWidth = (uint)Math.Clamp(Math.Round(Math.Max(720, _scrollViewer.ViewportWidth) * 1.25 * _zoom), 800, 1800);
            uint destHeight = (uint)Math.Max(100, Math.Round(destWidth * aspect));

            using var ras = new InMemoryRandomAccessStream();
            var options = new PdfPageRenderOptions
            {
                DestinationWidth = destWidth,
                DestinationHeight = destHeight,
                BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255),
            };
            await page.RenderToStreamAsync(ras, options);
            if (_disposed || cts.IsCancellationRequested) return;

            ras.Seek(0);
            using var netStream = ras.AsStreamForRead();
            using var ms = new MemoryStream();
            await netStream.CopyToAsync(ms, cts.Token);
            if (_disposed || cts.IsCancellationRequested) return;

            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            if (_disposed || cts.IsCancellationRequested) return;

            CachePage(pageIndex, bmp);
            if (_currentPage == pageIndex)
            {
                _pageImage.Source = bmp;
                UpdatePageWidth();
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore superseded render.
        }
        catch
        {
            // Ignore single-page render error.
        }
    }

    private void CachePage(int pageIndex, BitmapImage bmp)
    {
        if (_pageCache.ContainsKey(pageIndex))
        {
            _lruOrder.Remove(pageIndex);
            _lruOrder.AddLast(pageIndex);
            return;
        }

        while (_lruOrder.Count >= MaxCachePages && _lruOrder.First != null)
        {
            int oldest = _lruOrder.First.Value;
            _lruOrder.RemoveFirst();
            _pageCache.Remove(oldest);
        }

        _pageCache[pageIndex] = bmp;
        _lruOrder.AddLast(pageIndex);
    }

    public void HandleZoom(int delta)
    {
        if (delta == 0) _zoom = 1.0;
        else if (delta > 0) _zoom = Math.Min(3.0, _zoom + 0.15);
        else _zoom = Math.Max(0.4, _zoom - 0.15);

        _zoomLabel.Text = $"{Math.Round(_zoom * 100)}%";
        UpdatePageWidth();
    }

    private void UpdatePageWidth()
    {
        if (_disposed) return;
        double baseWidth = Math.Max(320, _scrollViewer.ViewportWidth - 56);
        _pageImage.Width = Math.Max(220, baseWidth * _zoom);
    }

    public bool HandleKey(Key key, ModifierKeys modifiers)
    {
        switch (key)
        {
            case Key.PageDown:
                GoToPage(_currentPage + 1);
                return true;
            case Key.PageUp:
                GoToPage(_currentPage - 1);
                return true;
            case Key.Home when (modifiers & ModifierKeys.Control) != 0:
                GoToPage(0);
                return true;
            case Key.End when (modifiers & ModifierKeys.Control) != 0 && _pdfDoc != null:
                GoToPage((int)_pdfDoc.PageCount - 1);
                return true;
            default:
                return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _pageImage.Source = null;
        _pageCache.Clear();
        _lruOrder.Clear();
        _pdfDoc = null;
        _backingRas?.Dispose();
        _backingFileStream?.Dispose();
    }
}
