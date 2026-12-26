using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PeekieViewer.Previewers;

internal sealed class ImagePreviewer : IPreviewController
{
    private const int MaxFitWidth = 1440;
    private const int MaxFitHeight = 1000;
    private const int MaxZoomDimension = 2880;
    private const int MaxCacheEntries = 4;
    private const long AsyncDecodeThresholdBytes = 3L * 1024 * 1024;
    private const long MaxPreloadBytes = 10L * 1024 * 1024;
    private const long MaxDisplayBytes = 85L * 1024 * 1024;

    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, CachedImage> PreloadCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> CacheOrder = new();

    private sealed record CachedImage(BitmapImage Bitmap, int OriginalWidth, int OriginalHeight, long FileSize, bool IsFitOnly);

    private readonly Grid _root;
    private readonly ScrollViewer _scrollViewer;
    private readonly Image _image;
    private readonly TextBlock _loadingText;
    private readonly string _path;
    private readonly long _fileSize;
    private readonly string _extLabel;
    private readonly Action<string>? _onMetadataChanged;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _zoomCts;
    private int _origWidth;
    private int _origHeight;
    private bool _isFitOnly;
    private bool _highResRequested;

    private bool _isFitMode = true;
    private double _zoomScale = 1.0;
    private bool _isPanning;
    private Point _panStartMouse;
    private double _panStartH;
    private double _panStartV;
    private bool _disposed;

    public UIElement View => _root;
    public string MetadataBadge { get; private set; } = string.Empty;
    public string ExtraHint => "Ctrl+Wheel / +/- zoom  ·  Drag to pan  ·  Double-click 1:1";
    public bool HandlesUpDownScroll => !_isFitMode;

    public ImagePreviewer(string path, IReadOnlyList<string> siblingPaths, int currentIndex, Action<string>? onMetadataChanged = null)
    {
        _path = path;
        _onMetadataChanged = onMetadataChanged;
        var fi = new FileInfo(path);
        _fileSize = fi.Length;
        _extLabel = fi.Extension.TrimStart('.').ToUpperInvariant();
        if (string.IsNullOrEmpty(_extLabel)) _extLabel = "IMG";

        _root = new Grid();
        _loadingText = new TextBlock
        {
            Text = "Loading image...",
            Foreground = new SolidColorBrush(Color.FromRgb(196, 208, 227)),
            FontSize = 13.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        if (fi.Length > MaxDisplayBytes)
        {
            MetadataBadge = $"{_extLabel} · {PreviewHelpers.FormatBytes(fi.Length)}";
            _image = new Image();
            _scrollViewer = new ScrollViewer
            {
                Content = new TextBlock
                {
                    Text = $"Image is too large for instant inline preview ({PreviewHelpers.FormatBytes(fi.Length)}).\nPress Enter to open in default viewer.",
                    Foreground = new SolidColorBrush(Color.FromRgb(210, 220, 235)),
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                }
            };
            _root.Children.Add(_scrollViewer);
            return;
        }

        _image = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.Linear);

        _scrollViewer = new ScrollViewer
        {
            Content = _image,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Brushes.Transparent,
            Padding = new Thickness(18, 12, 18, 50),
            PanningMode = PanningMode.Both,
        };

        _scrollViewer.SizeChanged += (_, _) => UpdateImageLayout();
        _scrollViewer.PreviewMouseWheel += ScrollViewer_PreviewMouseWheel;
        _scrollViewer.MouseLeftButtonDown += ScrollViewer_MouseLeftButtonDown;
        _scrollViewer.MouseMove += ScrollViewer_MouseMove;
        _scrollViewer.MouseLeftButtonUp += ScrollViewer_MouseLeftButtonUp;

        _root.Children.Add(_scrollViewer);
        _root.Children.Add(_loadingText);

        if (TryGetCached(path, fi.Length, out CachedImage? cached) && cached != null)
        {
            ApplyLoadedImage(cached);
            PreloadAdjacentAsync(siblingPaths, currentIndex);
        }
        else if (fi.Length <= AsyncDecodeThresholdBytes)
        {
            CachedImage loaded = LoadOrGetCached(path, fi.Length);
            ApplyLoadedImage(loaded);
            PreloadAdjacentAsync(siblingPaths, currentIndex);
        }
        else
        {
            MetadataBadge = $"{_extLabel} · {PreviewHelpers.FormatBytes(fi.Length)}";
            _loadingText.Visibility = Visibility.Visible;
            var cts = new CancellationTokenSource();
            _loadCts = cts;
            long expectedSize = fi.Length;

            Task.Run(() =>
            {
                try
                {
                    if (cts.IsCancellationRequested) return;
                    CachedImage loaded = LoadOrGetCached(path, expectedSize);
                    if (cts.IsCancellationRequested) return;

                    _ = _root.Dispatcher.InvokeAsync(() =>
                    {
                        if (_disposed || cts.IsCancellationRequested) return;
                        _loadingText.Visibility = Visibility.Collapsed;
                        ApplyLoadedImage(loaded);
                        _onMetadataChanged?.Invoke(MetadataBadge);
                        PreloadAdjacentAsync(siblingPaths, currentIndex);
                    });
                }
                catch (Exception ex)
                {
                    if (cts.IsCancellationRequested) return;
                    _ = _root.Dispatcher.InvokeAsync(() =>
                    {
                        if (_disposed || cts.IsCancellationRequested) return;
                        _loadingText.Text = $"Could not load image ({ex.Message}).\nPress Enter to open in default viewer.";
                        _loadingText.Visibility = Visibility.Visible;
                    });
                }
            }, cts.Token);
        }
    }

    private void ApplyLoadedImage(CachedImage loaded)
    {
        _origWidth = loaded.OriginalWidth;
        _origHeight = loaded.OriginalHeight;
        _isFitOnly = loaded.IsFitOnly;
        _image.Source = loaded.Bitmap;
        MetadataBadge = $"{_extLabel} · {PreviewHelpers.FormatBytes(loaded.FileSize)} · {_origWidth}×{_origHeight}";
        UpdateImageLayout();
    }

    public void HandleZoom(int delta)
    {
        if (_origWidth <= 0 || _origHeight <= 0) return;

        if (delta == 0)
        {
            _isFitMode = true;
            _zoomScale = 1.0;
            UpdateImageLayout();
            return;
        }

        if (_isFitMode)
        {
            _zoomScale = GetFitScale();
            _isFitMode = false;
        }

        _zoomScale = delta > 0
            ? Math.Min(8.0, _zoomScale * 1.2)
            : Math.Max(0.1, _zoomScale / 1.2);

        UpdateImageLayout();
    }

    public bool HandleKey(Key key, ModifierKeys modifiers) => false;

    private double GetFitScale()
    {
        double vw = Math.Max(100, _scrollViewer.ViewportWidth - 36);
        double vh = Math.Max(100, _scrollViewer.ViewportHeight - 62);
        double fit = Math.Min(vw / _origWidth, vh / _origHeight);
        return Math.Min(1.0, fit);
    }

    private void UpdateImageLayout()
    {
        if (_disposed || _origWidth <= 0 || _origHeight <= 0) return;

        if (_isFitMode)
        {
            _scrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _image.Width = double.NaN;
            _image.Height = double.NaN;
            _image.MaxWidth = _origWidth;
            _image.MaxHeight = _origHeight;
            _image.Cursor = Cursors.Arrow;
        }
        else
        {
            if (_isFitOnly && !_highResRequested)
            {
                _highResRequested = true;
                RequestHighResUpgradeAsync();
            }

            _scrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _image.MaxWidth = double.PositiveInfinity;
            _image.MaxHeight = double.PositiveInfinity;
            _image.Width = Math.Max(1, _origWidth * _zoomScale);
            _image.Height = Math.Max(1, _origHeight * _zoomScale);
            _image.Cursor = Cursors.SizeAll;
        }
    }

    private void RequestHighResUpgradeAsync()
    {
        _zoomCts?.Cancel();
        _zoomCts?.Dispose();
        var cts = new CancellationTokenSource();
        _zoomCts = cts;

        Task.Run(() =>
        {
            try
            {
                if (cts.IsCancellationRequested) return;
                CachedImage hiRes = DecodeImageFromFile(_path, _fileSize, MaxZoomDimension, MaxZoomDimension);
                if (cts.IsCancellationRequested) return;

                _ = _root.Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed || cts.IsCancellationRequested) return;
                    _image.Source = hiRes.Bitmap;
                    _isFitOnly = hiRes.IsFitOnly;
                });
            }
            catch
            {
                // Keep fit-resolution bitmap cleanly if high-res reload fails.
            }
        }, cts.Token);
    }

    private void ScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            HandleZoom(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        }
    }

    private void ScrollViewer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && _origWidth > 0)
        {
            if (_isFitMode)
            {
                _isFitMode = false;
                _zoomScale = 1.0;
            }
            else
            {
                _isFitMode = true;
                _zoomScale = 1.0;
            }
            UpdateImageLayout();
            e.Handled = true;
            return;
        }

        if (!_isFitMode)
        {
            _isPanning = true;
            _panStartMouse = e.GetPosition(_scrollViewer);
            _panStartH = _scrollViewer.HorizontalOffset;
            _panStartV = _scrollViewer.VerticalOffset;
            _scrollViewer.CaptureMouse();
            e.Handled = true;
        }
    }

    private void ScrollViewer_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;
        Point current = e.GetPosition(_scrollViewer);
        _scrollViewer.ScrollToHorizontalOffset(_panStartH - (current.X - _panStartMouse.X));
        _scrollViewer.ScrollToVerticalOffset(_panStartV - (current.Y - _panStartMouse.Y));
    }

    private void ScrollViewer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        _scrollViewer.ReleaseMouseCapture();
        e.Handled = true;
    }

    private static bool TryGetCached(string path, long fileLength, out CachedImage? hit)
    {
        lock (CacheLock)
        {
            if (PreloadCache.TryGetValue(path, out var entry) && entry.FileSize == fileLength)
            {
                CacheOrder.Remove(path);
                CacheOrder.AddLast(path);
                hit = entry;
                return true;
            }
        }
        hit = null;
        return false;
    }

    private static void PutCacheEntry(string path, CachedImage entry)
    {
        lock (CacheLock)
        {
            if (PreloadCache.ContainsKey(path))
            {
                CacheOrder.Remove(path);
            }
            else
            {
                while (PreloadCache.Count >= MaxCacheEntries && CacheOrder.First != null)
                {
                    string oldest = CacheOrder.First.Value;
                    CacheOrder.RemoveFirst();
                    PreloadCache.Remove(oldest);
                }
            }

            PreloadCache[path] = entry;
            CacheOrder.AddLast(path);
        }
    }

    private static CachedImage LoadOrGetCached(string path, long fileLength)
    {
        if (TryGetCached(path, fileLength, out CachedImage? hit) && hit != null)
        {
            return hit;
        }

        CachedImage loaded = DecodeImageFromFile(path, fileLength, MaxFitWidth, MaxFitHeight);
        PutCacheEntry(path, loaded);
        return loaded;
    }

    private static CachedImage DecodeImageFromFile(string path, long fileLength, int maxWidth, int maxHeight)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        int origW = decoder.Frames.Count > 0 ? decoder.Frames[0].PixelWidth : 0;
        int origH = decoder.Frames.Count > 0 ? decoder.Frames[0].PixelHeight : 0;

        fs.Position = 0;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;

        double scaleW = origW > maxWidth ? (double)maxWidth / origW : 1.0;
        double scaleH = origH > maxHeight ? (double)maxHeight / origH : 1.0;
        bool downscaled = scaleW < 1.0 || scaleH < 1.0;
        if (downscaled)
        {
            if (scaleW <= scaleH) bmp.DecodePixelWidth = maxWidth;
            else bmp.DecodePixelHeight = maxHeight;
        }

        bmp.StreamSource = fs;
        bmp.EndInit();
        bmp.Freeze();

        return new CachedImage(bmp, origW, origH, fileLength, downscaled);
    }

    public static void PreloadAdjacentAsync(IReadOnlyList<string> siblingPaths, int currentIndex)
    {
        if (currentIndex < 0 || siblingPaths.Count <= 1) return;

        var targets = new List<string>(3);
        if (currentIndex - 1 >= 0) targets.Add(siblingPaths[currentIndex - 1]);
        if (currentIndex + 1 < siblingPaths.Count) targets.Add(siblingPaths[currentIndex + 1]);
        if (currentIndex + 2 < siblingPaths.Count) targets.Add(siblingPaths[currentIndex + 2]);

        string currentPath = siblingPaths[currentIndex];
        Task.Run(() =>
        {
            var keep = new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase) { currentPath };
            lock (CacheLock)
            {
                foreach (string key in PreloadCache.Keys.ToList())
                {
                    if (!keep.Contains(key))
                    {
                        PreloadCache.Remove(key);
                        CacheOrder.Remove(key);
                    }
                }
            }

            foreach (string target in targets)
            {
                try
                {
                    if (!File.Exists(target)) continue;
                    var fi = new FileInfo(target);
                    if (fi.Length == 0 || fi.Length > MaxPreloadBytes) continue;
                    if (!PreviewHelpers.IsImageExtensionOrMagic(target)) continue;

                    lock (CacheLock)
                    {
                        if (PreloadCache.ContainsKey(target)) continue;
                    }

                    CachedImage decoded = DecodeImageFromFile(target, fi.Length, MaxFitWidth, MaxFitHeight);
                    PutCacheEntry(target, decoded);
                }
                catch
                {
                    // Ignore preload errors cleanly.
                }
            }
        });
    }

    private static readonly byte[] DummyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
    private static readonly byte[] DummyJpg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/wAALCAABAAEBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAACf/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AVN//2Q==");

    public static void WarmUpCodecsAsync()
    {
        Task.Run(() =>
        {
            foreach (byte[] data in new[] { DummyPng, DummyJpg })
            {
                try
                {
                    using var ms = new MemoryStream(data, writable: false);
                    var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    _ = dec.Frames.Count;
                    ms.Position = 0;
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                }
                catch
                {
                    // Best-effort codec warm-up.
                }
            }
        });
    }

    public static void ClearCache()
    {
        lock (CacheLock)
        {
            PreloadCache.Clear();
            CacheOrder.Clear();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _zoomCts?.Cancel();
        _zoomCts?.Dispose();
        _zoomCts = null;
        _image.Source = null;
    }
}
