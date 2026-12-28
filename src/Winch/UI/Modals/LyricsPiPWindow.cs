using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Winch.Core.Settings;
using Winch.Core.Win32;
using Winch.Features.Lyrics;

namespace Winch.UI.Modals;

public sealed class LyricsPiPWindow : GlassModalWindow
{
    private readonly MediaSessionService _media = new();
    private readonly LrclibClient _lrclib = new();
    private readonly DispatcherTimer _tickTimer;

    private ParsedLyrics? _lyrics;
    private BitmapImage? _fallbackArt;
    private BitmapImage? _lastRenderedArt;
    private int _lastRenderedLyricIdx = int.MinValue;
    private string _lyricsTrackKey = string.Empty;
    private CancellationTokenSource? _fetchCts;

    private readonly Border _root = new();
    private readonly Border _grabberHost = new();
    private readonly Border _artBox = new();
    private readonly Grid _artClipHost = new();
    private readonly TextBlock _artistTb = new();
    private readonly TextBlock _titleTb = new();
    private readonly Border _lyricDivider = new();
    private readonly TranslateTransform _lyricSlide = new();
    private readonly TextBlock _prevLyricTb = new();
    private readonly TextBlock _activeLyricTb = new();
    private readonly TextBlock _nextLyricTb = new();
    private readonly List<(Run Run, double Start, double End)> _activeWordRuns = [];
    private TimeSpan _activeLineStart;
    private double _activeLineDuration = 4.0;
    private SolidColorBrush _sungBrush = new(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
    private SolidColorBrush _unsungBrush = new(Color.FromArgb(0x6E, 0xFF, 0xFF, 0xFF));
    private readonly Grid _progTrack = new();
    private readonly Border _progFill = new();
    private readonly TextBlock _elapsedTb = new();
    private readonly TextBlock _durationTb = new();
    private Path? _playIconPath;
    private Border? _shuffleBtn;
    private Border? _repeatBtn;
    private readonly StackPanel _controlsPanel = new();
    private readonly StackPanel _rightStack = new();

    // Dynamic layout refs driven live by Settings -> Lyrics toggles
    private Border? _linesClip;
    private Grid? _footGrid;

    public LyricsPiPWindow(SettingsService settingsService, Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: true, cornerRadius: 24)
    {
        Width = 500;
        MinHeight = 64;
        SizeToContent = SizeToContent.Height;

        BuildLayout();
        ApplyVisualTheme();

        _media.TrackChanged += (artist, title, dur) => _ = LoadLyricsAsync(artist, title, dur);

        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _tickTimer.Tick += (_, _) => UpdateLiveUi();

        IsVisibleChanged += async (_, _) =>
        {
            if (IsVisible)
            {
                await _media.InitializeAsync();
                UpdateLiveUi();
                _tickTimer.Start();
            }
            else
            {
                _tickTimer.Stop();
            }
        };

        PreviewKeyDown += OnPreviewKeyDown;
    }

    protected override bool CanNavigateBack => false;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || SettingsService.Current.Lyrics.LockPositionClickThrough) return;
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        bool onProgress = _progTrack.IsKeyboardFocused;
        bool onControl = _controlsPanel.IsKeyboardFocusWithin || _rightStack.IsKeyboardFocusWithin;

        if (e.Key == Key.Space && !onControl)
        {
            _ = _media.TogglePlayPauseAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Left && !onProgress)
        {
            _ = _media.PreviousAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Right && !onProgress)
        {
            _ = _media.NextAsync();
            e.Handled = true;
        }
    }

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        ApplyVisualTheme();
    }

    private void BuildLayout()
    {
        _root.CornerRadius = new CornerRadius(24);
        _root.BorderThickness = new Thickness(1);
        _root.Padding = new Thickness(16, 8, 16, 14);
        _root.Cursor = Cursors.SizeAll;
        _root.MouseLeftButtonDown += (_, e) =>
        {
            if (!SettingsService.Current.Lyrics.LockPositionClickThrough)
            {
                BeginWindowDrag(e);
            }
        };

        var mainGrid = new Grid();
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: grabber
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Now Playing header
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: hairline divider
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 3: full-width lyrics
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: progress slider
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 5: playback footer

        Grid.SetRow(_grabberHost, 0);
        mainGrid.Children.Add(_grabberHost);

        // Row 1: Dedicated Now Playing Header -> (Circular Art) [Title / Artist] [Close]
        var headerGrid = new Grid { MinHeight = 32 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _artClipHost.Width = 36;
        _artClipHost.Height = 36;
        _artClipHost.Clip = new RectangleGeometry(new Rect(0, 0, 36, 36), 9, 9);

        _artBox.Width = 38;
        _artBox.Height = 38;
        _artBox.CornerRadius = new CornerRadius(10);
        _artBox.BorderThickness = new Thickness(1);
        _artBox.Margin = new Thickness(0, 0, 11, 0);
        _artBox.VerticalAlignment = VerticalAlignment.Center;
        _artBox.Child = _artClipHost;
        Grid.SetColumn(_artBox, 0);
        headerGrid.Children.Add(_artBox);

        var metaStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        _titleTb.FontSize = 12.5;
        _titleTb.FontWeight = FontWeights.SemiBold;
        _titleTb.TextTrimming = TextTrimming.CharacterEllipsis;
        metaStack.Children.Add(_titleTb);

        _artistTb.FontSize = 11;
        _artistTb.FontWeight = FontWeights.Normal;
        _artistTb.TextTrimming = TextTrimming.CharacterEllipsis;
        _artistTb.Margin = new Thickness(0, 1, 0, 0);
        metaStack.Children.Add(_artistTb);
        Grid.SetColumn(metaStack, 1);
        headerGrid.Children.Add(metaStack);

        _rightStack.HorizontalAlignment = HorizontalAlignment.Right;
        _rightStack.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_rightStack, 2);
        headerGrid.Children.Add(_rightStack);

        Grid.SetRow(headerGrid, 1);
        mainGrid.Children.Add(headerGrid);

        // Row 2: Subtle hairline separating header from lyrics stream
        _lyricDivider.Height = 1;
        _lyricDivider.Margin = new Thickness(0, 10, 0, 9);
        Grid.SetRow(_lyricDivider, 2);
        mainGrid.Children.Add(_lyricDivider);

        // Row 3: Full-width Lyrics Zone
        var linesStack = new StackPanel
        {
            RenderTransform = _lyricSlide,
            VerticalAlignment = VerticalAlignment.Center
        };
        _prevLyricTb.FontSize = 12;
        _prevLyricTb.FontWeight = FontWeights.Medium;
        _prevLyricTb.TextWrapping = TextWrapping.NoWrap;
        _prevLyricTb.TextTrimming = TextTrimming.CharacterEllipsis;
        _prevLyricTb.LineHeight = 17;

        _activeLyricTb.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI Variable Text, Segoe UI");
        _activeLyricTb.FontSize = 15.5;
        _activeLyricTb.FontWeight = FontWeights.Normal;
        _activeLyricTb.TextWrapping = TextWrapping.Wrap;
        _activeLyricTb.LineHeight = 21;
        _activeLyricTb.Margin = new Thickness(0, 3, 0, 3);

        _nextLyricTb.FontSize = 12;
        _nextLyricTb.FontWeight = FontWeights.Medium;
        _nextLyricTb.TextWrapping = TextWrapping.NoWrap;
        _nextLyricTb.TextTrimming = TextTrimming.CharacterEllipsis;
        _nextLyricTb.LineHeight = 17;

        linesStack.Children.Add(_prevLyricTb);
        linesStack.Children.Add(_activeLyricTb);
        linesStack.Children.Add(_nextLyricTb);

        _linesClip = new Border
        {
            ClipToBounds = true,
            MinHeight = 60,
            Padding = new Thickness(0, 0, 0, 2),
            Child = linesStack
        };
        Grid.SetRow(_linesClip, 3);
        mainGrid.Children.Add(_linesClip);

        // Row 4: Clickable progress bar
        _progTrack.Height = 14;
        _progTrack.Margin = new Thickness(0, 10, 0, 2);
        _progTrack.Background = Brushes.Transparent;
        _progTrack.Cursor = Cursors.Hand;
        _progTrack.VerticalAlignment = VerticalAlignment.Center;
        _progTrack.MouseLeftButtonDown += (_, e) => e.Handled = true;
        _progTrack.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var st = _media.GetLiveState();
            if (!st.HasSession || st.Duration <= TimeSpan.Zero || _progTrack.ActualWidth <= 1) return;
            double ratio = Math.Clamp(e.GetPosition(_progTrack).X / _progTrack.ActualWidth, 0, 1);
            _ = _media.SeekAsync(TimeSpan.FromSeconds(st.Duration.TotalSeconds * ratio));
        };
        _progTrack.KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key is not (Key.Left or Key.Right)) return;
            var st = _media.GetLiveState();
            if (!st.HasSession || st.Duration <= TimeSpan.Zero) return;
            double deltaSec = e.Key == Key.Right ? 5.0 : -5.0;
            double nextSec = Math.Clamp(st.Position.TotalSeconds + deltaSec, 0, st.Duration.TotalSeconds);
            _ = _media.SeekAsync(TimeSpan.FromSeconds(nextSec));
            e.Handled = true;
        };
        Grid.SetRow(_progTrack, 4);
        mainGrid.Children.Add(_progTrack);

        // Row 5: Footer: Elapsed | Prev / Play / Next | Duration
        _footGrid = new Grid { Height = 28, Margin = new Thickness(0, 2, 0, 0) };
        _elapsedTb.FontSize = 11;
        _elapsedTb.VerticalAlignment = VerticalAlignment.Center;
        _elapsedTb.HorizontalAlignment = HorizontalAlignment.Left;
        _footGrid.Children.Add(_elapsedTb);

        _controlsPanel.Orientation = Orientation.Horizontal;
        _controlsPanel.HorizontalAlignment = HorizontalAlignment.Center;
        _controlsPanel.VerticalAlignment = VerticalAlignment.Center;
        _footGrid.Children.Add(_controlsPanel);

        _durationTb.FontSize = 11;
        _durationTb.VerticalAlignment = VerticalAlignment.Center;
        _durationTb.HorizontalAlignment = HorizontalAlignment.Right;
        _footGrid.Children.Add(_durationTb);

        Grid.SetRow(_footGrid, 5);
        mainGrid.Children.Add(_footGrid);

        _root.Child = mainGrid;
        Content = WrapWithGlassBackdrop(_root);
        EnableUserResize(ModalResizeAxes.Both, minWidth: 300, minHeight: 84);
    }

    private void ApplyVisualTheme()
    {
        bool isLight = EffectiveIsLight;
        _root.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _root.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);
        _grabberHost.Child = ModalChromeBuilder.CreateTopGrabber(isLight);

        _artBox.Background = ModalChromeBuilder.SurfaceRow(isLight);
        _artBox.BorderBrush = ModalChromeBuilder.GlassCardRim(isLight);
        if (_lastRenderedArt is null) _artClipHost.Children.Clear();
        _titleTb.Foreground = ModalChromeBuilder.TextPrimary(isLight);
        _artistTb.Foreground = ModalChromeBuilder.TextSecondary(isLight);
        _lyricDivider.Background = new SolidColorBrush(isLight
            ? Color.FromArgb(0x1C, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        _prevLyricTb.Foreground = ModalChromeBuilder.TextMuted(isLight);
        _sungBrush = ModalChromeBuilder.TextPrimary(isLight);
        _unsungBrush = new SolidColorBrush(isLight
            ? Color.FromArgb(0x6E, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x6E, 0xFF, 0xFF, 0xFF));
        _activeLyricTb.Foreground = _sungBrush;
        _nextLyricTb.Foreground = ModalChromeBuilder.TextMuted(isLight);
        _elapsedTb.Foreground = ModalChromeBuilder.TextMuted(isLight);
        _durationTb.Foreground = ModalChromeBuilder.TextMuted(isLight);

        _rightStack.Children.Clear();
        _rightStack.Children.Add(ModalChromeBuilder.CreateCircleIconButton(Theme.LucideIcons.CloseX, 12, 12, HandleCloseClick, isLight, tooltip: "Close"));

        Theme.KeyboardNavHelper.AttachFocusRing(_progTrack, isLight, cornerRadius: 4, outset: 1.0, accessibleName: "Track progress");

        _progTrack.Children.Clear();
        _progTrack.Children.Add(new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = ModalChromeBuilder.SliderTrack(isLight),
            VerticalAlignment = VerticalAlignment.Center
        });
        _progFill.Height = 3;
        _progFill.CornerRadius = new CornerRadius(1.5);
        _progFill.Background = ModalChromeBuilder.AccentFill(isLight);
        _progFill.HorizontalAlignment = HorizontalAlignment.Left;
        _progFill.VerticalAlignment = VerticalAlignment.Center;
        _progTrack.Children.Add(_progFill);

        _controlsPanel.Children.Clear();
        _shuffleBtn = MakeIconBtn(Theme.LucideIcons.Shuffle, 13, false, false, () => _ = _media.ToggleShuffleAsync(), isLight, "Shuffle", out _);
        _controlsPanel.Children.Add(_shuffleBtn);
        _controlsPanel.Children.Add(MakeIconBtn(Theme.LucideIcons.SkipBack, 13, true, false, () => _ = _media.PreviousAsync(), isLight, "Previous track", out _));
        _controlsPanel.Children.Add(MakeIconBtn(Theme.LucideIcons.Play, 12, true, true, () => _ = _media.TogglePlayPauseAsync(), isLight, "Play or pause", out _playIconPath));
        _controlsPanel.Children.Add(MakeIconBtn(Theme.LucideIcons.SkipForward, 13, true, false, () => _ = _media.NextAsync(), isLight, "Next track", out _));
        _repeatBtn = MakeIconBtn(Theme.LucideIcons.Repeat, 13, false, false, () => _ = _media.CycleRepeatAsync(), isLight, "Repeat", out _);
        _controlsPanel.Children.Add(_repeatBtn);

        ApplyLyricsDisplaySettings();
        UpdateLiveUi();
    }

    private void ApplyLyricsDisplaySettings()
    {
        var cfg = SettingsService.Current.Lyrics;

        _artBox.Visibility = cfg.DisplayIcons ? Visibility.Visible : Visibility.Collapsed;
        _artistTb.Visibility = cfg.DisplayArtist ? Visibility.Visible : Visibility.Collapsed;

        _lyricDivider.Visibility = cfg.DisplayLyrics ? Visibility.Visible : Visibility.Collapsed;
        if (_linesClip is not null)
        {
            _linesClip.Visibility = cfg.DisplayLyrics ? Visibility.Visible : Visibility.Collapsed;
        }

        _progTrack.Visibility = cfg.DisplaySlider ? Visibility.Visible : Visibility.Collapsed;
        _progTrack.Margin = new Thickness(0, cfg.DisplayLyrics ? 10 : 12, 0, 2);

        _elapsedTb.Visibility = cfg.DisplayAudioLength ? Visibility.Visible : Visibility.Collapsed;
        _durationTb.Visibility = cfg.DisplayAudioLength ? Visibility.Visible : Visibility.Collapsed;
        _controlsPanel.Visibility = cfg.DisplayPlaybackControls ? Visibility.Visible : Visibility.Collapsed;

        bool showFooter = cfg.DisplayAudioLength || cfg.DisplayPlaybackControls;
        if (_footGrid is not null)
        {
            _footGrid.Visibility = showFooter ? Visibility.Visible : Visibility.Collapsed;
            _footGrid.Margin = new Thickness(0, cfg.DisplaySlider ? 2 : 10, 0, 0);
        }

        double minH = 72;
        if (cfg.DisplayLyrics) minH += 82;
        if (cfg.DisplaySlider) minH += 24;
        if (showFooter) minH += 30;
        MinHeight = minH;
        if (SizeToContent == SizeToContent.Manual && Height < minH) Height = minH;

        _root.Cursor = cfg.LockPositionClickThrough ? Cursors.Arrow : Cursors.SizeAll;
        _grabberHost.Visibility = cfg.LockPositionClickThrough ? Visibility.Collapsed : Visibility.Visible;
        if (ResizeOverlay is not null)
        {
            ResizeOverlay.Visibility = cfg.LockPositionClickThrough ? Visibility.Collapsed : Visibility.Visible;
        }
        LiquidGlassHelper.SetClickThrough(this, cfg.LockPositionClickThrough);

        if (IsVisible)
        {
            _ = Dispatcher.BeginInvoke(() => _ = GlassBackdrop.RefreshBehindVisibleWindowAsync());
        }
    }

    private void SetArtContent(UIElement content)
    {
        _artClipHost.Children.Clear();
        _artClipHost.Children.Add(content);
    }

    private static Border MakeIconBtn(
        string geometry, double size, bool filled, bool isPrimary,
        Action onClick, bool isLight, string accessibleName, out Path iconPath)
    {
        var fg = isPrimary ? ModalChromeBuilder.AccentText(isLight) : ModalChromeBuilder.TextPrimary(isLight);
        var vb = Theme.LucideIcons.Create(geometry, size, fg, filled ? 1.5 : 2.0, filled);
        iconPath = (Path)((Canvas)vb.Child).Children[0];

        var idleBg = isPrimary ? ModalChromeBuilder.AccentFill(isLight) : Brushes.Transparent;
        var hoverBg = isPrimary ? ModalChromeBuilder.AccentFill(isLight) : ModalChromeBuilder.SurfaceHover(isLight);

        var btn = new Border
        {
            Width = isPrimary ? 26 : 24,
            Height = isPrimary ? 26 : 24,
            CornerRadius = new CornerRadius(isPrimary ? 13 : 12),
            Margin = new Thickness(isPrimary ? 5 : 2, 0, isPrimary ? 5 : 2, 0),
            Background = idleBg,
            Cursor = Cursors.Hand,
            ToolTip = accessibleName,
            Child = vb
        };
        btn.MouseEnter += (_, _) => btn.Background = hoverBg;
        btn.MouseLeave += (_, _) => btn.Background = idleBg;
        btn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        btn.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        Theme.KeyboardNavHelper.MakeInteractive(btn, onClick, isLight, accessibleName: accessibleName, cornerRadius: isPrimary ? 13 : 12);
        return btn;
    }

    private void UpdateLiveUi()
    {
        bool isLight = EffectiveIsLight;
        var st = _media.GetLiveState();

        if (!st.HasSession)
        {
            if (_artClipHost.Children.Count == 0 || _artClipHost.Children[0] is not Viewbox)
            {
                SetArtContent(CreateWaveformIcon(isLight));
            }
            _lastRenderedArt = null;
            _lastRenderedLyricIdx = int.MinValue;
            _artistTb.Text = "No Media";
            _titleTb.Text = "No media playing";
            _prevLyricTb.Text = string.Empty;
            SetActiveLinePlain("Play audio to sync lyrics");
            _nextLyricTb.Text = string.Empty;
            _elapsedTb.Text = "0:00";
            _durationTb.Text = "0:00";
            if (_playIconPath is not null) _playIconPath.Data = Geometry.Parse(Theme.LucideIcons.Play);
            _progFill.Width = 0;
            return;
        }

        string key = $"{st.Artist}|{st.Title}";
        if (key != _lyricsTrackKey)
        {
            _lyricsTrackKey = key;
            _lastRenderedLyricIdx = int.MinValue;
            _ = LoadLyricsAsync(st.Artist, st.Title, st.Duration.TotalSeconds);
        }

        var art = st.AlbumArt ?? _fallbackArt;
        if (!ReferenceEquals(art, _lastRenderedArt) || _artClipHost.Children.Count == 0)
        {
            _lastRenderedArt = art;
            if (art is not null)
            {
                var img = new Image { Source = art, Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                SetArtContent(img);
            }
            else
            {
                SetArtContent(CreateWaveformIcon(isLight));
            }
        }

        _artistTb.Text = string.IsNullOrWhiteSpace(st.Artist) ? "Unknown" : st.Artist;
        _titleTb.Text = st.Title;
        if (_playIconPath is not null)
        {
            _playIconPath.Data = Geometry.Parse(st.IsPlaying ? Theme.LucideIcons.Pause : Theme.LucideIcons.Play);
        }
        if (_shuffleBtn is not null)
        {
            _shuffleBtn.IsHitTestVisible = st.CanShuffle;
            _shuffleBtn.Cursor = st.CanShuffle ? Cursors.Hand : Cursors.Arrow;
            _shuffleBtn.Opacity = !st.CanShuffle ? 0.25 : (st.IsShuffleActive ? 1.0 : 0.65);
        }
        if (_repeatBtn is not null)
        {
            _repeatBtn.IsHitTestVisible = st.CanRepeat;
            _repeatBtn.Cursor = st.CanRepeat ? Cursors.Hand : Cursors.Arrow;
            _repeatBtn.Opacity = !st.CanRepeat ? 0.25 : (st.IsRepeatActive ? 1.0 : 0.65);
        }
        _elapsedTb.Text = FormatTime(st.Position);
        _durationTb.Text = FormatTime(st.Duration);

        if (st.Duration > TimeSpan.Zero && _progTrack.ActualWidth > 0)
        {
            double ratio = Math.Clamp(st.Position.TotalSeconds / st.Duration.TotalSeconds, 0, 1);
            _progFill.Width = _progTrack.ActualWidth * ratio;
        }

        if (_lyrics is null || _lyrics.Lines.Count == 0)
        {
            if (_lastRenderedLyricIdx != -99)
            {
                _lastRenderedLyricIdx = -99;
                _prevLyricTb.Text = string.Empty;
                SetActiveLinePlain("No synced lyrics found");
                _nextLyricTb.Text = string.Empty;
            }
        }
        else if (_lyrics.IsSynced)
        {
            int idx = LrcParser.FindActiveIndex(_lyrics.Lines, st.Position);
            if (idx != _lastRenderedLyricIdx)
            {
                bool shouldAnimate = _lastRenderedLyricIdx >= 0 && idx > _lastRenderedLyricIdx;
                _lastRenderedLyricIdx = idx;

                _prevLyricTb.Text = idx > 0 ? _lyrics.Lines[idx - 1].Text : string.Empty;
                if (idx >= 0)
                {
                    TimeSpan? nextTime = idx + 1 < _lyrics.Lines.Count ? _lyrics.Lines[idx + 1].Time : null;
                    BuildActiveWordRuns(_lyrics.Lines[idx].Text, _lyrics.Lines[idx].Time, nextTime);
                }
                else
                {
                    SetActiveLinePlain(string.Empty);
                }
                _nextLyricTb.Text = idx + 1 < _lyrics.Lines.Count ? _lyrics.Lines[idx + 1].Text : string.Empty;

                if (shouldAnimate)
                {
                    AnimateLyricAdvance();
                }
            }

            if (idx >= 0 && _activeWordRuns.Count > 0)
            {
                UpdateActiveWordProgress(st.Position, isLight);
            }
        }
        else if (_lastRenderedLyricIdx != -50)
        {
            _lastRenderedLyricIdx = -50;
            _prevLyricTb.Text = _lyrics.Lines.Count > 0 ? _lyrics.Lines[0].Text : string.Empty;
            SetActiveLinePlain(_lyrics.Lines.Count > 1 ? _lyrics.Lines[1].Text : string.Empty);
            _nextLyricTb.Text = _lyrics.Lines.Count > 2 ? _lyrics.Lines[2].Text : string.Empty;
        }
    }

    private void SetActiveLinePlain(string text)
    {
        _activeWordRuns.Clear();
        _activeLyricTb.Inlines.Clear();
        _activeLyricTb.FontWeight = FontWeights.Bold;
        _activeLyricTb.Foreground = _sungBrush;
        _activeLyricTb.Text = text;
    }

    private void BuildActiveWordRuns(string text, TimeSpan lineStart, TimeSpan? nextLineStart)
    {
        _activeWordRuns.Clear();
        _activeLyricTb.Inlines.Clear();
        _activeLyricTb.FontWeight = FontWeights.Normal;
        _activeLineStart = lineStart;
        _activeLineDuration = nextLineStart.HasValue
            ? Math.Clamp((nextLineStart.Value - lineStart).TotalSeconds, 0.8, 7.5)
            : 4.0;

        if (string.IsNullOrWhiteSpace(text))
        {
            _activeLyricTb.Text = string.Empty;
            return;
        }

        string[] rawWords = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (rawWords.Length == 0)
        {
            _activeLyricTb.Text = text;
            return;
        }

        // For no-space scripts (Japanese, Chinese, Thai, etc.), tokenize per character so sweep stays silky smooth
        bool charMode = rawWords.Length <= 2 && text.Length >= 6 && text.Any(c => c > 0x2E7F || (c >= 0x0E00 && c <= 0x0E7F));
        string[] tokens = charMode
            ? text.Select(c => c.ToString()).ToArray()
            : rawWords;

        var weights = new double[tokens.Length];
        double totalWeight = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            string w = tokens[i];
            double pause = (w.EndsWith(',') || w.EndsWith('.') || w.EndsWith(';') || w.EndsWith('?') || w.EndsWith('!') || w.EndsWith('、') || w.EndsWith('。'))
                ? 2.2 : (charMode ? 0.3 : 0.7);
            weights[i] = Math.Max(1.0, w.Length) + pause;
            totalWeight += weights[i];
        }

        double cursor = 0;
        const double vocalSpan = 0.90;
        for (int i = 0; i < tokens.Length; i++)
        {
            double start = (cursor / totalWeight) * vocalSpan;
            cursor += weights[i];
            double end = (cursor / totalWeight) * vocalSpan;

            string token = (!charMode && i + 1 < tokens.Length) ? tokens[i] + " " : tokens[i];
            var run = new Run(token)
            {
                FontWeight = FontWeights.Normal,
                Foreground = _unsungBrush
            };
            _activeLyricTb.Inlines.Add(run);
            _activeWordRuns.Add((run, start, end));
        }
    }

    private void UpdateActiveWordProgress(TimeSpan position, bool isLight)
    {
        double progress = Math.Clamp((position - _activeLineStart).TotalSeconds / _activeLineDuration, 0.0, 1.0);
        Color ink = isLight ? Color.FromRgb(0x11, 0x11, 0x16) : Color.FromRgb(0xFF, 0xFF, 0xFF);
        Color sungColor = Color.FromArgb(0xF5, ink.R, ink.G, ink.B);
        Color unsungColor = Color.FromArgb(0x62, ink.R, ink.G, ink.B);

        foreach (var (run, start, end) in _activeWordRuns)
        {
            double span = Math.Max(0.02, end - start);
            // Soft leading overlap so each word gently warms up before its peak
            double leadStart = start - (span * 0.25);
            double tailEnd = end + (span * 0.15);

            if (progress >= tailEnd)
            {
                run.FontWeight = FontWeights.ExtraBold;
                run.Foreground = _sungBrush;
            }
            else if (progress <= leadStart)
            {
                run.FontWeight = FontWeights.Normal;
                run.Foreground = _unsungBrush;
            }
            else
            {
                double rawT = Math.Clamp((progress - leadStart) / (tailEnd - leadStart), 0.0, 1.0);
                // Smoothstep easing for liquid weight & glow transition
                double smoothT = rawT * rawT * (3.0 - 2.0 * rawT);

                run.FontWeight = smoothT switch
                {
                    < 0.22 => FontWeights.Normal,
                    < 0.44 => FontWeights.Medium,
                    < 0.66 => FontWeights.SemiBold,
                    < 0.86 => FontWeights.Bold,
                    _ => FontWeights.ExtraBold
                };

                // Feathered left-to-right gradient sweep across the active word
                double edge = Math.Clamp((progress - start) / span, 0.0, 1.0);
                double stop1 = Math.Clamp(edge - 0.28, 0.0, 1.0);
                double stop2 = Math.Clamp(edge + 0.28, 0.0, 1.0);
                byte tailAlpha = (byte)Math.Round(0x62 + (0xF5 - 0x62) * smoothT * 0.65);

                var sweep = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0.5),
                    EndPoint = new Point(1, 0.5),
                    GradientStops =
                    [
                        new GradientStop(sungColor, stop1),
                        new GradientStop(Color.FromArgb(tailAlpha, ink.R, ink.G, ink.B), stop2),
                        new GradientStop(unsungColor, 1.0)
                    ]
                };
                run.Foreground = sweep;
            }
        }
    }

    private void AnimateLyricAdvance()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var slideAnim = new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
        var fadeAnim = new DoubleAnimation(0.45, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
        _lyricSlide.BeginAnimation(TranslateTransform.YProperty, slideAnim);
        _activeLyricTb.BeginAnimation(OpacityProperty, fadeAnim);
    }

    private async Task LoadLyricsAsync(string artist, string title, double durationSec)
    {
        _fetchCts?.Cancel();
        _fetchCts = new CancellationTokenSource();
        var ct = _fetchCts.Token;

        _lyrics = null;
        _fallbackArt = null;

        var lyricsTask = _lrclib.GetLyricsAsync(artist, title, durationSec, ct);
        var artTask = _lrclib.FetchAlbumArtFallbackAsync(artist, title, ct);
        await Task.WhenAll(lyricsTask, artTask);

        if (!ct.IsCancellationRequested)
        {
            _lyrics = lyricsTask.Result;
            _fallbackArt = artTask.Result;
            if (_lyrics is not null && _lyrics.DurationSeconds > 1)
            {
                _media.SetFallbackDuration(_lyrics.DurationSeconds);
            }
            _ = Dispatcher.BeginInvoke(UpdateLiveUi);
        }
    }

    private static Viewbox CreateWaveformIcon(bool isLight) =>
        Theme.LucideIcons.Create(Theme.LucideIcons.AudioLines, 16, ModalChromeBuilder.TextPrimary(isLight), 2.0);

    private static string FormatTime(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return $"{(int)ts.TotalMinutes}:{ts.Seconds:00}";
    }
}
