using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PeekieViewer.Previewers;

internal sealed class MediaPreviewer : IPreviewController
{
    private readonly Grid _root;
    private readonly MediaElement _media;
    private readonly DispatcherTimer _timer;
    private readonly Button _playPauseBtn;
    private readonly Button _muteBtn;
    private readonly Slider _seekSlider;
    private readonly Slider _volumeSlider;
    private readonly TextBlock _timeText;
    private readonly TextBlock? _audioSubText;

    private bool _isPlaying = true;
    private bool _isMuted;
    private bool _isSeeking;
    private bool _disposed;

    public UIElement View => _root;
    public string MetadataBadge { get; }
    public string ExtraHint => "K play/pause  ·  M mute  ·  Space / Esc close";
    public bool HandlesUpDownScroll => false;

    public MediaPreviewer(string path, bool isAudio)
    {
        var fi = new FileInfo(path);
        string ext = fi.Extension.TrimStart('.').ToUpperInvariant();
        MetadataBadge = $"{ext} · {PreviewHelpers.FormatBytes(fi.Length)}";

        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _media = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Stop,
            Stretch = Stretch.Uniform,
            Volume = 0.85,
            ScrubbingEnabled = true,
            Visibility = isAudio ? Visibility.Collapsed : Visibility.Visible,
            Margin = new Thickness(16, 12, 16, 8),
        };
        _media.MediaOpened += Media_MediaOpened;
        _media.MediaEnded += Media_MediaEnded;
        _media.MediaFailed += Media_MediaFailed;
        _media.MouseLeftButtonUp += (_, _) => TogglePlayPause();

        if (isAudio)
        {
            var audioCard = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(32, 28, 32, 28),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 380,
                MaxWidth = 560,
            };
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = "♪",
                FontSize = 48,
                Foreground = new SolidColorBrush(Color.FromRgb(102, 174, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12),
            });
            stack.Children.Add(new TextBlock
            {
                Text = fi.Name,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(242, 246, 252)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = 480,
            });
            _audioSubText = new TextBlock
            {
                Text = $"{ext} Audio · {PreviewHelpers.FormatBytes(fi.Length)}",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(180, 194, 214)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0),
            };
            stack.Children.Add(_audioSubText);
            audioCard.Child = stack;

            var stage = new Grid();
            stage.Children.Add(_media);
            stage.Children.Add(audioCard);
            Grid.SetRow(stage, 0);
            _root.Children.Add(stage);
        }
        else
        {
            Grid.SetRow(_media, 0);
            _root.Children.Add(_media);
        }

        var btnStyle = Application.Current.TryFindResource("GlassButtonStyle") as Style;

        var transport = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(196, 18, 21, 29)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(24, 4, 24, 48),
        };
        var tGrid = new Grid();
        tGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });

        _playPauseBtn = new Button { Content = "⏸", Style = btnStyle, Width = 36, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 0) };
        _playPauseBtn.Click += (_, _) => TogglePlayPause();
        Grid.SetColumn(_playPauseBtn, 0);

        _seekSlider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            VerticalAlignment = VerticalAlignment.Center,
            IsMoveToPointEnabled = true,
            Focusable = false,
            Margin = new Thickness(0, 0, 10, 0),
        };
        _seekSlider.PreviewMouseLeftButtonDown += (_, _) => _isSeeking = true;
        _seekSlider.PreviewMouseLeftButtonUp += (_, _) =>
        {
            _isSeeking = false;
            if (_media.NaturalDuration.HasTimeSpan)
            {
                _media.Position = TimeSpan.FromSeconds(_seekSlider.Value);
            }
        };
        _seekSlider.ValueChanged += (_, e) =>
        {
            if (_isSeeking && _media.NaturalDuration.HasTimeSpan)
            {
                _media.Position = TimeSpan.FromSeconds(e.NewValue);
            }
        };
        Grid.SetColumn(_seekSlider, 1);

        _timeText = new TextBlock
        {
            Text = "00:00 / 00:00",
            Foreground = new SolidColorBrush(Color.FromRgb(204, 215, 232)),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        Grid.SetColumn(_timeText, 2);

        _muteBtn = new Button { Content = "🔊", Style = btnStyle, Width = 34, Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 0) };
        _muteBtn.Click += (_, _) => ToggleMute();
        Grid.SetColumn(_muteBtn, 3);

        _volumeSlider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0.85,
            VerticalAlignment = VerticalAlignment.Center,
            IsMoveToPointEnabled = true,
            Focusable = false,
        };
        _volumeSlider.ValueChanged += (_, e) =>
        {
            _media.Volume = e.NewValue;
            if (_isMuted && e.NewValue > 0)
            {
                _isMuted = false;
                _media.IsMuted = false;
                _muteBtn.Content = "🔊";
            }
        };
        Grid.SetColumn(_volumeSlider, 4);

        tGrid.Children.Add(_playPauseBtn);
        tGrid.Children.Add(_seekSlider);
        tGrid.Children.Add(_timeText);
        tGrid.Children.Add(_muteBtn);
        tGrid.Children.Add(_volumeSlider);
        transport.Child = tGrid;
        Grid.SetRow(transport, 1);
        _root.Children.Add(transport);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += Timer_Tick;

        _media.Source = new Uri(path);
        _media.Play();
        _timer.Start();
    }

    private void Media_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        if (_media.NaturalDuration.HasTimeSpan)
        {
            double total = _media.NaturalDuration.TimeSpan.TotalSeconds;
            _seekSlider.Maximum = Math.Max(0.1, total);
            UpdateTimeText();
        }
    }

    private void Media_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        _media.Position = TimeSpan.Zero;
        _media.Play();
        _isPlaying = true;
        _playPauseBtn.Content = "⏸";
    }

    private void Media_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        if (_disposed) return;
        _timer.Stop();
        _isPlaying = false;
        _playPauseBtn.IsEnabled = false;
        _timeText.Text = "Playback failed";
        if (_audioSubText != null)
        {
            _audioSubText.Text = "Codec unsupported by built-in Windows media player. Press Enter to open externally.";
        }
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (_disposed || _isSeeking) return;
        if (_media.NaturalDuration.HasTimeSpan)
        {
            _seekSlider.Value = _media.Position.TotalSeconds;
            UpdateTimeText();
        }
    }

    private void UpdateTimeText()
    {
        TimeSpan pos = _media.Position;
        TimeSpan total = _media.NaturalDuration.HasTimeSpan ? _media.NaturalDuration.TimeSpan : TimeSpan.Zero;
        _timeText.Text = $"{FormatSpan(pos)} / {FormatSpan(total)}";
    }

    private static string FormatSpan(TimeSpan ts) =>
        ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"mm\:ss");

    private void TogglePlayPause()
    {
        if (_disposed) return;
        if (_isPlaying)
        {
            _media.Pause();
            _timer.Stop();
            _isPlaying = false;
            _playPauseBtn.Content = "▶";
        }
        else
        {
            _media.Play();
            _timer.Start();
            _isPlaying = true;
            _playPauseBtn.Content = "⏸";
        }
    }

    private void ToggleMute()
    {
        if (_disposed) return;
        _isMuted = !_isMuted;
        _media.IsMuted = _isMuted;
        _muteBtn.Content = _isMuted ? "🔇" : "🔊";
    }

    public void HandleZoom(int delta) { }

    public bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (key == Key.K)
        {
            TogglePlayPause();
            return true;
        }
        if (key == Key.M)
        {
            ToggleMute();
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= Timer_Tick;
        _media.MediaOpened -= Media_MediaOpened;
        _media.MediaEnded -= Media_MediaEnded;
        _media.MediaFailed -= Media_MediaFailed;
        try
        {
            _media.Stop();
            _media.Source = null;
            _media.Close();
        }
        catch
        {
            // Best effort media teardown.
        }
    }
}
