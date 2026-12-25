using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.Lyrics;

namespace WindowsAssistiveTouch.UI.Modals;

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
    private readonly Border _artBox = new();
    private readonly TextBlock _artistTb = new();
    private readonly TextBlock _titleTb = new();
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

    public LyricsPiPWindow(SettingsService settingsService, Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: true)
    {
        Width = 500;
        MinHeight = 150;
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
    }

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        ApplyVisualTheme();
    }

    private void BuildLayout()
    {
        _root.CornerRadius = new CornerRadius(16);
        _root.BorderThickness = new Thickness(1);
        _root.Padding = new Thickness(16);
        _root.Cursor = Cursors.SizeAll;
        _root.MouseLeftButtonDown += (_, e) => BeginWindowDrag(e);

        var mainGrid = new Grid();
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 76 });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });

        var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        _artBox.Width = 56;
        _artBox.Height = 56;
        _artBox.CornerRadius = new CornerRadius(12);
        _artBox.ClipToBounds = true;
        leftStack.Children.Add(_artBox);

        _artistTb.FontSize = 9.5;
        _artistTb.TextTrimming = TextTrimming.CharacterEllipsis;
        _artistTb.HorizontalAlignment = HorizontalAlignment.Center;
        _artistTb.Margin = new Thickness(0, 3, 0, 0);
        leftStack.Children.Add(_artistTb);
        Grid.SetColumn(leftStack, 0);
        topGrid.Children.Add(leftStack);

        var lyricStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _titleTb.FontSize = 11.5;
        _titleTb.FontWeight = FontWeights.SemiBold;
        _titleTb.TextTrimming = TextTrimming.CharacterEllipsis;
        lyricStack.Children.Add(_titleTb);

        var linesStack = new StackPanel { RenderTransform = _lyricSlide };
        _prevLyricTb.FontSize = 12.5;
        _prevLyricTb.FontWeight = FontWeights.Medium;
        _prevLyricTb.TextWrapping = TextWrapping.Wrap;
        _prevLyricTb.LineHeight = 16;

        _activeLyricTb.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI Variable Text, Segoe UI");
        _activeLyricTb.FontSize = 15;
        _activeLyricTb.FontWeight = FontWeights.Normal;
        _activeLyricTb.TextWrapping = TextWrapping.Wrap;
        _activeLyricTb.LineHeight = 19.5;
        _activeLyricTb.Margin = new Thickness(0, 1, 0, 1);

        _nextLyricTb.FontSize = 12.5;
        _nextLyricTb.FontWeight = FontWeights.Medium;
        _nextLyricTb.TextWrapping = TextWrapping.Wrap;
        _nextLyricTb.LineHeight = 16;

        linesStack.Children.Add(_prevLyricTb);
        linesStack.Children.Add(_activeLyricTb);
        linesStack.Children.Add(_nextLyricTb);

        var linesClip = new Border
        {
            ClipToBounds = true,
            Child = linesStack
        };
        lyricStack.Children.Add(linesClip);
        Grid.SetColumn(lyricStack, 2);
        topGrid.Children.Add(lyricStack);

        _rightStack.HorizontalAlignment = HorizontalAlignment.Right;
        _rightStack.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_rightStack, 3);
        topGrid.Children.Add(_rightStack);

        Grid.SetRow(topGrid, 0);
        mainGrid.Children.Add(topGrid);

        // Clickable progress bar
        _progTrack.Height = 10;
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
        Grid.SetRow(_progTrack, 1);
        mainGrid.Children.Add(_progTrack);

        // Footer: Elapsed | Prev / Play / Next | Duration
        var footGrid = new Grid();
        _elapsedTb.FontSize = 11;
        _elapsedTb.VerticalAlignment = VerticalAlignment.Center;
        _elapsedTb.HorizontalAlignment = HorizontalAlignment.Left;
        footGrid.Children.Add(_elapsedTb);

        _controlsPanel.Orientation = Orientation.Horizontal;
        _controlsPanel.HorizontalAlignment = HorizontalAlignment.Center;
        _controlsPanel.VerticalAlignment = VerticalAlignment.Center;
        footGrid.Children.Add(_controlsPanel);

        _durationTb.FontSize = 11;
        _durationTb.VerticalAlignment = VerticalAlignment.Center;
        _durationTb.HorizontalAlignment = HorizontalAlignment.Right;
        footGrid.Children.Add(_durationTb);

        Grid.SetRow(footGrid, 2);
        mainGrid.Children.Add(footGrid);

        _root.Child = mainGrid;
        Content = WrapWithGlassBackdrop(_root);
    }

    private void ApplyVisualTheme()
    {
        bool isLight = EffectiveIsLight;
        _root.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _root.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);

        _artBox.Background = ModalChromeBuilder.SurfaceRow(isLight);
        _artistTb.Foreground = ModalChromeBuilder.TextSecondary(isLight);
        _titleTb.Foreground = ModalChromeBuilder.TextSecondary(isLight);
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
        _rightStack.Children.Add(ModalChromeBuilder.CreateCircleIconButton(Theme.LucideIcons.CloseX, 12, 12, HandleCloseClick, isLight));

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
        _shuffleBtn = MakeIconBtn(Theme.LucideIcons.Shuffle, 13, false, false, () => _ = _media.ToggleShuffleAsync(), isLight, out _);
        _controlsPanel.Children.Add(_shuffleBtn);
        _controlsPanel.Children.Add(MakeIconBtn(Theme.LucideIcons.SkipBack, 13, true, false, () => _ = _media.PreviousAsync(), isLight, out _));
        _controlsPanel.Children.Add(MakeIconBtn(Theme.LucideIcons.Play, 12, true, true, () => _ = _media.TogglePlayPauseAsync(), isLight, out _playIconPath));
        _controlsPanel.Children.Add(MakeIconBtn(Theme.LucideIcons.SkipForward, 13, true, false, () => _ = _media.NextAsync(), isLight, out _));
        _repeatBtn = MakeIconBtn(Theme.LucideIcons.Repeat, 13, false, false, () => _ = _media.CycleRepeatAsync(), isLight, out _);
        _controlsPanel.Children.Add(_repeatBtn);

        UpdateLiveUi();
    }

    private static Border MakeIconBtn(
        string geometry, double size, bool filled, bool isPrimary,
        Action onClick, bool isLight, out Path iconPath)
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
            Child = vb
        };
        btn.MouseEnter += (_, _) => btn.Background = hoverBg;
        btn.MouseLeave += (_, _) => btn.Background = idleBg;
        btn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        btn.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        return btn;
    }

    private void UpdateLiveUi()
    {
        bool isLight = EffectiveIsLight;
        var st = _media.GetLiveState();

        if (!st.HasSession)
        {
            if (_artBox.Child is not Viewbox) _artBox.Child = CreateWaveformIcon(isLight);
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
        if (!ReferenceEquals(art, _lastRenderedArt) || _artBox.Child is null)
        {
            _lastRenderedArt = art;
            _artBox.Child = art is not null
                ? new Image { Source = art, Stretch = Stretch.UniformToFill }
                : CreateWaveformIcon(isLight);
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
        Theme.LucideIcons.Create(Theme.LucideIcons.AudioLines, 22, ModalChromeBuilder.TextPrimary(isLight), 2.0);

    private static string FormatTime(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return $"{(int)ts.TotalMinutes}:{ts.Seconds:00}";
    }
}
