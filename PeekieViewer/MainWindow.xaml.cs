using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PeekieViewer.Previewers;

namespace PeekieViewer;

public partial class MainWindow : Window
{
    private static readonly TimeSpan IdleShutdownTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan StandbyTrimDelay = TimeSpan.FromSeconds(30);

    private IntPtr _explorerHwnd;
    private readonly CancellationTokenSource _pipeCts = new();
    private readonly EventWaitHandle _visibleEvent = new(false, EventResetMode.ManualReset, App.ViewerVisibleEventName);
    private readonly DispatcherTimer _idleExitTimer;
    private readonly DispatcherTimer _standbyTrimTimer;

    private IPreviewController? _activePreview;
    private string? _currentPath;
    private List<string> _siblings = new();
    private int _currentIndex = -1;
    private string? _siblingsParent;
    private int _siblingsGeneration;
    private bool _isHidden;
    private bool _startedStandby;
    private DispatcherTimer? _toastTimer;

    public MainWindow(string? initialPath, IntPtr explorerHwnd, bool standby = false)
    {
        _explorerHwnd = explorerHwnd;
        _startedStandby = standby;
        InitializeComponent();

        if (standby)
        {
            ShowActivated = false;
            Topmost = false;
            Left = -32000;
            Top = -32000;
        }

        _standbyTrimTimer = new DispatcherTimer { Interval = StandbyTrimDelay };
        _standbyTrimTimer.Tick += (_, _) =>
        {
            _standbyTrimTimer.Stop();
            if (_isHidden)
            {
                ImagePreviewer.ClearCache();
                _siblings.Clear();
                _siblingsParent = null;
                _currentIndex = -1;
                GC.Collect(2, GCCollectionMode.Forced, false);
                GC.WaitForPendingFinalizers();
                DwmHelper.TrimWorkingSet();
            }
        };

        _idleExitTimer = new DispatcherTimer { Interval = IdleShutdownTimeout };
        _idleExitTimer.Tick += (_, _) =>
        {
            _idleExitTimer.Stop();
            if (_isHidden)
            {
                Close();
            }
        };

        SourceInitialized += MainWindow_SourceInitialized;
        ContentRendered += MainWindow_ContentRendered;
        Loaded += (_, _) =>
        {
            if (_startedStandby) return;

            _isHidden = false;
            _visibleEvent.Set();
            PlayOpenAnimation();
            Activate();
            Focus();
        };
        Closing += MainWindow_Closing;

        StartPipeServer();

        if (!standby && !string.IsNullOrWhiteSpace(initialPath))
        {
            ShowPath(initialPath);
        }
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        DwmHelper.ApplyMacGlass(hwnd);
        if (_startedStandby)
        {
            DwmHelper.SetCloaked(hwnd, true);
        }
        else
        {
            PositionOnMonitor(_explorerHwnd);
        }
    }

    private void MainWindow_ContentRendered(object? sender, EventArgs e)
    {
        if (!_startedStandby) return;

        _startedStandby = false;
        _isHidden = true;
        _visibleEvent.Reset();
        Hide();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        DwmHelper.SetCloaked(hwnd, false);
        Topmost = true;
        _idleExitTimer.Stop();
        _idleExitTimer.Start();
        ImagePreviewer.WarmUpCodecsAsync();
    }

    private void PositionOnMonitor(IntPtr explorerHwnd)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        Rect work = DwmHelper.GetWorkAreaDip(explorerHwnd, hwnd);
        double w = Math.Min(980, work.Width * 0.80);
        double h = Math.Min(680, work.Height * 0.82);
        Width = Math.Max(MinWidth, w);
        Height = Math.Max(MinHeight, h);
        Left = work.Left + (work.Width - Width) / 2.0;
        Top = work.Top + (work.Height - Height) / 2.0;
    }

    private void PlayOpenAnimation()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(50);
        var fade = new DoubleAnimation(0.88, 1.0, duration) { EasingFunction = ease };
        var scaleX = new DoubleAnimation(0.985, 1.0, duration) { EasingFunction = ease };
        var scaleY = new DoubleAnimation(0.985, 1.0, duration) { EasingFunction = ease };

        Timeline.SetDesiredFrameRate(fade, 60);
        Timeline.SetDesiredFrameRate(scaleX, 60);
        Timeline.SetDesiredFrameRate(scaleY, 60);

        RootFrame.BeginAnimation(OpacityProperty, fade);
        RootScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, scaleX);
        RootScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, scaleY);
    }

    private void HideToStandby()
    {
        if (_isHidden) return;
        _isHidden = true;
        _visibleEvent.Reset();
        _toastTimer?.Stop();

        RootFrame.BeginAnimation(OpacityProperty, null);
        RootScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, null);
        RootScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
        RootFrame.Opacity = 1.0;
        RootScale.ScaleX = 1.0;
        RootScale.ScaleY = 1.0;

        Hide();
        DisposeActivePreview(reclaimHeavy: false);
        _currentPath = null;
        _siblingsGeneration++;

        _standbyTrimTimer.Stop();
        _standbyTrimTimer.Start();
        _idleExitTimer.Stop();
        _idleExitTimer.Start();
    }

    private void ShowFromPipe(string target, IntPtr explorerHwnd)
    {
        _idleExitTimer.Stop();
        _standbyTrimTimer.Stop();

        bool wasHidden = _isHidden || _startedStandby;
        _startedStandby = false;
        _isHidden = false;

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            DwmHelper.SetCloaked(hwnd, false);
        }
        Topmost = true;

        if (wasHidden)
        {
            if (explorerHwnd != IntPtr.Zero)
            {
                _explorerHwnd = explorerHwnd;
            }
            PositionOnMonitor(_explorerHwnd);
        }

        ShowPath(target);
        _visibleEvent.Set();

        if (wasHidden)
        {
            Show();
            PlayOpenAnimation();
            Activate();
            Focus();
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _idleExitTimer.Stop();
        _standbyTrimTimer.Stop();
        _toastTimer?.Stop();
        _visibleEvent.Reset();
        _visibleEvent.Dispose();
        _pipeCts.Cancel();
        DisposeActivePreview(reclaimHeavy: false);
        ImagePreviewer.ClearCache();
    }

    private void DisposeActivePreview(bool reclaimHeavy)
    {
        bool wasPdf = _activePreview is PdfPreviewer;
        PreviewHost.Content = null;
        _activePreview?.Dispose();
        _activePreview = null;

        if (reclaimHeavy && wasPdf)
        {
            GC.Collect(1, GCCollectionMode.Optimized);
        }
    }

    public void ShowPath(string path)
    {
        string normalized = path.Trim();
        if (string.IsNullOrEmpty(normalized)) return;

        if (!File.Exists(normalized) && !Directory.Exists(normalized))
        {
            _currentPath = null;
            _siblingsParent = null;
            _siblingsGeneration++;
            TitleText.Text = Path.GetFileName(normalized);
            MetaText.Text = "Missing";
            MetaBadge.Visibility = Visibility.Visible;
            DisposeActivePreview(reclaimHeavy: true);
            return;
        }

        _currentPath = normalized;
        TitleText.Text = Path.GetFileName(normalized);
        if (string.IsNullOrEmpty(TitleText.Text)) TitleText.Text = normalized;

        string? parent = Path.GetDirectoryName(normalized);
        bool needAsyncSiblings = false;
        if (!string.IsNullOrEmpty(parent) && string.Equals(parent, _siblingsParent, StringComparison.OrdinalIgnoreCase))
        {
            _currentIndex = _siblings.FindIndex(p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase));
            if (_currentIndex < 0)
            {
                needAsyncSiblings = true;
            }
        }
        else
        {
            _siblings = new List<string> { normalized };
            _currentIndex = 0;
            _siblingsParent = null;
            needAsyncSiblings = !string.IsNullOrEmpty(parent);
        }

        DisposeActivePreview(reclaimHeavy: true);

        try
        {
            string ext = Path.GetExtension(normalized).ToLowerInvariant();
            if (!Directory.Exists(normalized))
            {
                if (PreviewHelpers.IsImageExtensionOrMagic(normalized))
                {
                    _activePreview = new ImagePreviewer(normalized, _siblings, _currentIndex, _ => UpdateMetaAndStatus());
                }
                else if (ext == ".pdf")
                {
                    _activePreview = new PdfPreviewer(normalized, _ => UpdateMetaAndStatus());
                }
                else if (PreviewHelpers.IsVideoExtension(ext))
                {
                    _activePreview = new MediaPreviewer(normalized, isAudio: false);
                }
                else if (PreviewHelpers.IsAudioExtension(ext))
                {
                    _activePreview = new MediaPreviewer(normalized, isAudio: true);
                }
                else
                {
                    _activePreview = new DocumentPreviewer(normalized);
                }
            }
            else
            {
                _activePreview = new DocumentPreviewer(normalized);
            }

            PreviewHost.Content = _activePreview.View;
            UpdateMetaAndStatus();

            if (needAsyncSiblings && !string.IsNullOrEmpty(parent))
            {
                RefreshSiblingsAsync(parent, normalized, ++_siblingsGeneration);
            }
        }
        catch (Exception ex)
        {
            MetaText.Text = "Error";
            MetaBadge.Visibility = Visibility.Visible;
            StatusHintText.Text = $"Preview error: {ex.Message}";
        }
    }

    private void RefreshSiblingsAsync(string parent, string currentPath, int generation)
    {
        Task.Run(() =>
        {
            var list = new List<string>();
            try
            {
                foreach (var info in new DirectoryInfo(parent).EnumerateFileSystemInfos())
                {
                    if (_pipeCts.IsCancellationRequested) return;
                    if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    list.Add(info.FullName);
                }
                list.Sort(DwmHelper.StrCmpLogicalW);
            }
            catch
            {
                list = new List<string> { currentPath };
            }

            _ = Dispatcher.InvokeAsync(() =>
            {
                if (generation != _siblingsGeneration || _isHidden || _currentPath == null) return;

                _siblings = list;
                _siblingsParent = parent;
                _currentIndex = _siblings.FindIndex(p => string.Equals(p, _currentPath, StringComparison.OrdinalIgnoreCase));
                if (_currentIndex < 0)
                {
                    _siblings.Add(_currentPath);
                    _siblings.Sort(DwmHelper.StrCmpLogicalW);
                    _currentIndex = _siblings.FindIndex(p => string.Equals(p, _currentPath, StringComparison.OrdinalIgnoreCase));
                }

                UpdateMetaAndStatus();
                if (_activePreview is ImagePreviewer)
                {
                    ImagePreviewer.PreloadAdjacentAsync(_siblings, _currentIndex);
                }
            });
        }, _pipeCts.Token);
    }

    private void UpdateMetaAndStatus()
    {
        if (_activePreview == null) return;

        if (!string.IsNullOrWhiteSpace(_activePreview.MetadataBadge))
        {
            MetaText.Text = _activePreview.MetadataBadge;
            MetaBadge.Visibility = Visibility.Visible;
        }
        else
        {
            MetaBadge.Visibility = Visibility.Collapsed;
        }

        string posText = _currentIndex >= 0 && _siblings.Count > 0
            ? $"← / →  {_currentIndex + 1} of {_siblings.Count}"
            : string.Empty;

        var parts = new List<string>();
        if (!string.IsNullOrEmpty(posText)) parts.Add(posText);
        if (!string.IsNullOrWhiteSpace(_activePreview.ExtraHint)) parts.Add(_activePreview.ExtraHint);
        parts.Add("Space / Esc close");
        parts.Add("Enter open");
        StatusHintText.Text = string.Join("  ·  ", parts);
    }

    private void StepSibling(int delta)
    {
        if (_siblings.Count <= 1 || _currentIndex < 0) return;
        int next = (_currentIndex + delta + _siblings.Count) % _siblings.Count;
        ShowPath(_siblings[next]);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        ModifierKeys mods = Keyboard.Modifiers;

        if (e.Key is Key.Space or Key.Escape)
        {
            e.Handled = true;
            HideToStandby();
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OpenCurrentInDefaultApp();
            return;
        }

        if (e.Key == Key.C && (mods & ModifierKeys.Control) != 0)
        {
            if (!(_activePreview is DocumentPreviewer && Keyboard.FocusedElement is System.Windows.Controls.TextBox tb && tb.SelectionLength > 0))
            {
                CopyCurrentPath();
                e.Handled = true;
                return;
            }
        }

        if (_activePreview != null && _activePreview.HandleKey(e.Key, mods))
        {
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Left or Key.Right)
        {
            StepSibling(e.Key == Key.Right ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Up or Key.Down && (_activePreview == null || !_activePreview.HandlesUpDownScroll))
        {
            StepSibling(e.Key == Key.Down ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.OemPlus or Key.Add)
        {
            _activePreview?.HandleZoom(1);
            e.Handled = true;
            return;
        }
        if (e.Key is Key.OemMinus or Key.Subtract)
        {
            _activePreview?.HandleZoom(-1);
            e.Handled = true;
            return;
        }
        if (e.Key is Key.D0 or Key.NumPad0)
        {
            _activePreview?.HandleZoom(0);
            e.Handled = true;
        }
    }

    private void CopyCurrentPath()
    {
        if (string.IsNullOrWhiteSpace(_currentPath)) return;
        try
        {
            Clipboard.SetText(_currentPath);
            StatusHintText.Text = "Copied path to clipboard";
            _toastTimer?.Stop();
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer?.Stop();
                UpdateMetaAndStatus();
            };
            _toastTimer.Start();
        }
        catch
        {
            // Ignore clipboard lock errors.
        }
    }

    private void OpenCurrentInDefaultApp()
    {
        if (string.IsNullOrWhiteSpace(_currentPath)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_currentPath) { UseShellExecute = true });
            HideToStandby();
        }
        catch
        {
            // Ignore shell launch error.
        }
    }

    private void CopyPathBtn_Click(object sender, RoutedEventArgs e) => CopyCurrentPath();
    private void OpenDefaultBtn_Click(object sender, RoutedEventArgs e) => OpenCurrentInDefaultApp();
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => HideToStandby();

    internal static (IntPtr ExplorerHwnd, string Path) ParseShowPayload(string payload)
    {
        int sep = payload.IndexOf('|');
        if (sep > 0 && long.TryParse(payload.AsSpan(0, sep), out long hwndVal))
        {
            return (new IntPtr(hwndVal), payload.Substring(sep + 1));
        }
        return (IntPtr.Zero, payload);
    }

    private void StartPipeServer()
    {
        Task.Run(async () =>
        {
            while (!_pipeCts.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        App.PipeName,
                        PipeDirection.In,
                        4,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(_pipeCts.Token);
                    using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                    string? line;
                    while ((line = await reader.ReadLineAsync(_pipeCts.Token)) != null)
                    {
                        if (line.Equals("CLOSE", StringComparison.Ordinal) || line.Equals("HIDE", StringComparison.Ordinal))
                        {
                            await Dispatcher.InvokeAsync(HideToStandby);
                        }
                        else if (line.Equals("QUIT", StringComparison.Ordinal))
                        {
                            await Dispatcher.InvokeAsync(Close);
                        }
                        else if (line.StartsWith("SHOW|", StringComparison.Ordinal))
                        {
                            var (hwnd, target) = ParseShowPayload(line.Substring(5));
                            await Dispatcher.InvokeAsync(() => ShowFromPipe(target, hwnd));
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try { await Task.Delay(50, _pipeCts.Token); } catch { break; }
                }
            }
        }, _pipeCts.Token);
    }
}
