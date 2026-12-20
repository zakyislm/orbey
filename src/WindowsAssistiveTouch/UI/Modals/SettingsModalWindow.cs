using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;
using WindowsAssistiveTouch.Core.Features;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.Voice;

namespace WindowsAssistiveTouch.UI.Modals;

public sealed class SettingsModalWindow : GlassModalWindow
{
    private readonly FeatureRegistry _registry;
    private readonly Action _onSettingsChanged;
    private readonly Action _onExitApp;

    private readonly Border _shell = new();
    private readonly Border _sideBorder = new();
    private readonly StackPanel _sidebar = new();
    private readonly Border _headerHost = new();
    private readonly ScrollViewer _rightScroll = new();
    private readonly StackPanel _contentHost = new();
    private string _activeSection = "Appearance";
    private bool _renderedIsLight;
    private bool _voskEnDownloading;
    private int _voskEnProgressPct;

    private static readonly string[] Sections =
    [
        "Appearance", "Screenshot", "Clipboard", "Performance",
        "Drops", "Voice-to-Text", "Screen Record", "Zoom In-Out",
        "Lyrics Modal", "System"
    ];

    public SettingsModalWindow(
        SettingsService settingsService,
        FeatureRegistry registry,
        Action onBackToPopup,
        Action onSettingsChanged,
        Action onExitApp)
        : base(settingsService, onBackToPopup, noActivate: false)
    {
        _registry = registry;
        _onSettingsChanged = onSettingsChanged;
        _onExitApp = onExitApp;

        Width = 680;
        Height = 480;
        SizeToContent = SizeToContent.Manual;

        _shell.CornerRadius = new CornerRadius(16);
        _shell.BorderThickness = new Thickness(1);
        _shell.ClipToBounds = true;
        _shell.HorizontalAlignment = HorizontalAlignment.Stretch;
        _shell.VerticalAlignment = VerticalAlignment.Stretch;

        var rootGrid = new Grid();
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _sideBorder.Padding = new Thickness(12, 18, 12, 12);
        _sideBorder.BorderThickness = new Thickness(0, 0, 1, 0);
        _sideBorder.Child = _sidebar;
        Grid.SetColumn(_sideBorder, 0);
        rootGrid.Children.Add(_sideBorder);

        var rightGrid = new Grid();
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _headerHost.Padding = new Thickness(18, 18, 18, 0);
        Grid.SetRow(_headerHost, 0);
        rightGrid.Children.Add(_headerHost);

        _rightScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _rightScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _rightScroll.Focusable = false;
        _rightScroll.FocusVisualStyle = null;
        _rightScroll.Padding = new Thickness(18, 0, 6, 18);
        _rightScroll.Content = _contentHost;
        Grid.SetRow(_rightScroll, 1);
        rightGrid.Children.Add(_rightScroll);

        Grid.SetColumn(rightGrid, 1);
        rootGrid.Children.Add(rightGrid);

        _shell.Child = rootGrid;
        Content = WrapWithGlassBackdrop(_shell);

        Rebuild();
    }

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        Rebuild();
    }

    private bool IsLight => EffectiveIsLight;

    private void Rebuild()
    {
        bool isLight = IsLight;
        _renderedIsLight = isLight;
        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);
        _sideBorder.Background = new SolidColorBrush(isLight
            ? Color.FromArgb(0x0B, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF));
        _sideBorder.BorderBrush = new SolidColorBrush(isLight
            ? Color.FromArgb(0x1F, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));

        BuildSidebar(isLight);
        BuildSectionContent(isLight);
    }

    private void BuildSidebar(bool isLight)
    {
        _sidebar.Children.Clear();
        _sidebar.Children.Add(new Border
        {
            Height = 24,
            Margin = new Thickness(8, 0, 0, 12),
            Child = new TextBlock
            {
                Text = "Settings",
                Foreground = ModalChromeBuilder.TextPrimary(isLight),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            }
        });

        foreach (var sec in Sections)
        {
            bool isAct = sec == _activeSection;
            var item = new Border
            {
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 1, 0, 1),
                Background = isAct ? ModalChromeBuilder.SurfaceHover(isLight) : Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = sec,
                    Foreground = isAct ? ModalChromeBuilder.TextPrimary(isLight) : ModalChromeBuilder.TextSecondary(isLight),
                    FontSize = 11.5,
                    FontWeight = isAct ? FontWeights.SemiBold : FontWeights.Medium,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            item.MouseLeftButtonUp += (_, _) =>
            {
                if (_activeSection == sec) return;
                _activeSection = sec;
                _rightScroll.ScrollToTop();
                Rebuild();
                Theme.MotionHelper.PlayContentFadeSlide(_contentHost);
            };
            _sidebar.Children.Add(item);
        }
    }

    private void BuildSectionContent(bool isLight)
    {
        _headerHost.Child = ModalChromeBuilder.BuildHeader(
            _activeSection, HandleBackClick, HandleCloseClick, BeginWindowDrag, isLight);

        _contentHost.Children.Clear();
        var s = SettingsService.Current;

        switch (_activeSection)
        {
            case "Appearance":
                bool isSolid = string.Equals(s.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);
                _contentHost.Children.Add(BuildSurfaceRow(s, isLight));

                if (!isSolid)
                {
                    AddContinuousSliderRow(
                        "Glass", "Clear", "Blur", s.GlassBlur, 0.0, 1.0,
                        onDrag: v =>
                        {
                            s.GlassBlur = v;
                            GlassBackdrop.SetBlur(v);
                        },
                        onCommit: v =>
                        {
                            s.GlassBlur = v;
                            SaveAndNotify();
                        },
                        isLight);
                }
                else
                {
                    AddColorPickerRow("Color", s.SolidColorHex, hex =>
                    {
                        s.SolidColorHex = hex;
                        SaveAndNotify();
                        ApplyGlassTheme();
                    }, isLight);
                }

                AddAppearanceBottomRows(s, isSolid, isLight);
                break;

            case "Screenshot":
                AddEnableAndNotif(FeatureId.Screenshot, s.Screenshot.Enabled, s.Screenshot.Notification,
                    v => s.Screenshot.Enabled = v, v => s.Screenshot.Notification = v, isLight);
                AddSegmentedRow("Default mode", ["Full", "Snap", "Mark", "Page", "Ask"], s.Screenshot.DefaultType, v => { s.Screenshot.DefaultType = v; SaveAndNotify(); }, isLight);
                AddActionRow("Save folder", s.Screenshot.SaveLocation, "Browse", false, () =>
                {
                    var picked = PickFolder(s.Screenshot.SaveLocation);
                    if (picked is not null) { s.Screenshot.SaveLocation = picked; SaveAndNotify(); BuildSectionContent(IsLight); }
                }, isLight);
                break;

            case "Clipboard":
                AddEnableAndNotif(FeatureId.Clipboard, s.Clipboard.Enabled, s.Clipboard.Notification,
                    v => s.Clipboard.Enabled = v, v => s.Clipboard.Notification = v, isLight);
                AddSteppedSliderRow("History limit", $"{s.Clipboard.HistoryLimit} items", [5, 10, 15, 20], ["5", "10", "15", "20"], s.Clipboard.HistoryLimit, v => { s.Clipboard.HistoryLimit = (int)v; SaveAndNotify(); }, isLight);
                AddToggleRow("Confirm before paste", null, s.Clipboard.SafePasteConfirmation, v => { s.Clipboard.SafePasteConfirmation = v; SaveAndNotify(); }, isLight);
                AddSteppedSliderRow("Max file size", $"{s.Clipboard.MaxFileSizeMb} MB", [1, 5, 10, 25], ["1 MB", "5 MB", "10 MB", "25 MB"], s.Clipboard.MaxFileSizeMb, v => { s.Clipboard.MaxFileSizeMb = (int)v; SaveAndNotify(); }, isLight);
                AddToggleRow("Keep after shutdown", null, s.Clipboard.KeepAfterShutdown, v => { s.Clipboard.KeepAfterShutdown = v; SaveAndNotify(); }, isLight);
                AddActionRow("Clipboard history", null, "Clear", false, () => { }, isLight);
                break;

            case "Performance":
                AddEnableAndNotif(FeatureId.Performance, s.Performance.Enabled, s.Performance.Notification,
                    v => s.Performance.Enabled = v, v => s.Performance.Notification = v, isLight);
                AddSegmentedRow("Refresh rate", ["1s", "2s", "5s"], $"{s.Performance.RefreshIntervalSec}s", v => { s.Performance.RefreshIntervalSec = int.Parse(v.TrimEnd('s')); SaveAndNotify(); }, isLight);
                AddSegmentedRow("Speed unit", ["Mbps", "MB/s"], s.Performance.InternetSpeedUnit, v => { s.Performance.InternetSpeedUnit = v; SaveAndNotify(); }, isLight);
                AddToggleRow($"Auto ping ({s.Performance.PingHost})", null, s.Performance.AutoPing, v => { s.Performance.AutoPing = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Processor (CPU)", null, s.Performance.ShowProcessor, v => { s.Performance.ShowProcessor = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Memory (RAM)", null, s.Performance.ShowMemory, v => { s.Performance.ShowMemory = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Graphics (GPU)", null, s.Performance.ShowGraphics, v => { s.Performance.ShowGraphics = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Disk", null, s.Performance.ShowDisk, v => { s.Performance.ShowDisk = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Internet", null, s.Performance.ShowInternet, v => { s.Performance.ShowInternet = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Top applications", null, s.Performance.ShowTopApplication, v => { s.Performance.ShowTopApplication = v; SaveAndNotify(); }, isLight);
                break;

            case "Drops":
                AddEnableAndNotif(FeatureId.DropShelf, s.DropShelf.Enabled, s.DropShelf.Notification,
                    v => s.DropShelf.Enabled = v, v => s.DropShelf.Notification = v, isLight);
                AddToggleRow("Drag Detector", "Auto-open when dragging files or folders", s.DropShelf.DragDetector, v => { s.DropShelf.DragDetector = v; SaveAndNotify(); }, isLight);
                AddSegmentedRow("File types", ["All Files", "Custom"], s.DropShelf.AllowedFileTypes, v => { s.DropShelf.AllowedFileTypes = v; SaveAndNotify(); }, isLight);
                AddSteppedSliderRow("Max file size", $"{s.DropShelf.MaxFileSizeMb} MB", [1, 5, 10], ["1 MB", "5 MB", "10 MB"], s.DropShelf.MaxFileSizeMb, v => { s.DropShelf.MaxFileSizeMb = (int)v; SaveAndNotify(); }, isLight);
                AddSteppedSliderRow("Max files", $"{s.DropShelf.MaxHeldFiles} files", [1, 3, 5, 8], ["1", "3", "5", "8"], s.DropShelf.MaxHeldFiles, v => { s.DropShelf.MaxHeldFiles = (int)v; SaveAndNotify(); }, isLight);
                AddToggleRow("Keep after shutdown", null, s.DropShelf.KeepAfterShutdown, v => { s.DropShelf.KeepAfterShutdown = v; SaveAndNotify(); }, isLight);
                AddActionRow("Staged files", null, "Clear", false, () => { }, isLight);
                break;

            case "Voice-to-Text":
                AddEnableAndNotif(FeatureId.VoiceToText, s.VoiceToText.Enabled, s.VoiceToText.Notification,
                    v => s.VoiceToText.Enabled = v, v => s.VoiceToText.Notification = v, isLight);
                AddSegmentedRow("Language", ["Indonesia", "English"], s.VoiceToText.Language, v => { s.VoiceToText.Language = v; SaveAndNotify(); }, isLight);
                AddActionRow("Microphone", s.VoiceToText.MicrophoneDevice, "Switch", false, () =>
                {
                    var mics = new List<string> { "Default Microphone" };
                    mics.AddRange(WhisperVoiceService.GetMicrophones());
                    int curIdx = mics.FindIndex(m => m == s.VoiceToText.MicrophoneDevice);
                    s.VoiceToText.MicrophoneDevice = mics[(curIdx + 1) % mics.Count];
                    SaveAndNotify();
                    BuildSectionContent(IsLight);
                }, isLight);

                bool modelInstalled = WhisperVoiceService.IsModelInstalled();
                string modelDesc = _voskEnDownloading
                    ? $"Downloading… {_voskEnProgressPct}%"
                    : WhisperVoiceService.GetInstalledSizeLabel();
                string modelBtn = _voskEnDownloading ? $"{_voskEnProgressPct}%" : (modelInstalled ? "Delete" : "Download");
                AddActionRow(
                    "Whisper Tiny Model",
                    modelDesc,
                    modelBtn,
                    !modelInstalled && !_voskEnDownloading,
                    () =>
                    {
                        if (_voskEnDownloading) return;
                        if (modelInstalled)
                        {
                            WhisperVoiceService.DeleteModel();
                            BuildSectionContent(IsLight);
                        }
                        else
                        {
                            _ = DownloadVoskEnglishInSettingsAsync();
                        }
                    },
                    isLight);
                break;

            case "Screen Record":
                AddEnableAndNotif(FeatureId.ScreenRecord, s.ScreenRecord.Enabled, s.ScreenRecord.Notification,
                    v => s.ScreenRecord.Enabled = v, v => s.ScreenRecord.Notification = v, isLight);
                AddActionRow("Save folder", s.ScreenRecord.SaveLocation, "Browse", false, () =>
                {
                    var picked = PickFolder(s.ScreenRecord.SaveLocation);
                    if (picked is not null) { s.ScreenRecord.SaveLocation = picked; SaveAndNotify(); BuildSectionContent(IsLight); }
                }, isLight);
                AddSegmentedRow("FPS", ["Device Default", "30", "60"], s.ScreenRecord.FpsMode, v => { s.ScreenRecord.FpsMode = v; SaveAndNotify(); }, isLight);
                AddSegmentedRow("Quality", ["Low", "Medium", "High"], s.ScreenRecord.CompressionQuality, v => { s.ScreenRecord.CompressionQuality = v; SaveAndNotify(); }, isLight);
                AddToggleRow("System audio", null, s.ScreenRecord.RecordSystemAudio, v => { s.ScreenRecord.RecordSystemAudio = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Microphone audio", null, s.ScreenRecord.RecordMicrophone, v => { s.ScreenRecord.RecordMicrophone = v; SaveAndNotify(); }, isLight);
                break;

            case "Zoom In-Out":
                AddEnableAndNotif(FeatureId.Zoom, s.Zoom.Enabled, s.Zoom.Notification,
                    v => s.Zoom.Enabled = v, v => s.Zoom.Notification = v, isLight);
                break;

            case "Lyrics Modal":
                AddEnableAndNotif(FeatureId.Lyrics, s.Lyrics.Enabled, s.Lyrics.Notification,
                    v => s.Lyrics.Enabled = v, v => s.Lyrics.Notification = v, isLight);
                AddSegmentedRow("Volume target", ["System", "Active App"], s.Lyrics.VolumeSliderMode, v => { s.Lyrics.VolumeSliderMode = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Lyrics text", null, s.Lyrics.DisplayLyrics, v => { s.Lyrics.DisplayLyrics = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Album art", null, s.Lyrics.DisplayIcons, v => { s.Lyrics.DisplayIcons = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Audio length", null, s.Lyrics.DisplayAudioLength, v => { s.Lyrics.DisplayAudioLength = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Progress & volume slider", null, s.Lyrics.DisplaySlider, v => { s.Lyrics.DisplaySlider = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Artist name", null, s.Lyrics.DisplayArtist, v => { s.Lyrics.DisplayArtist = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Playback controls", null, s.Lyrics.DisplayPlaybackControls, v => { s.Lyrics.DisplayPlaybackControls = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Lock position", null, s.Lyrics.LockPositionClickThrough, v => { s.Lyrics.LockPositionClickThrough = v; SaveAndNotify(); }, isLight);
                AddActionRow("Lyrics cache", null, "Clear", false, () => { }, isLight);
                break;

            case "System":
                AddToggleRow("AssistiveTouch", null, s.EnableAssistiveTouch, v => { s.EnableAssistiveTouch = v; SaveAndNotify(); }, isLight);
                AddToggleRow("All notifications", "Overrides per-feature notification toggles", s.MasterNotifications, v => { s.MasterNotifications = v; SaveAndNotify(); }, isLight);
                AddToggleRow("Start with Windows", "Task Scheduler (elevated)", s.AutoStart, v => { s.AutoStart = v; SaveAndNotify(); }, isLight);
                AddActionRow("Administrator", "Active", "OK", false, () => { }, isLight);
                AddActionRow("Version", "0.1.0", "Check update", false, () => { }, isLight);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                var resetBtn = ModalChromeBuilder.CreatePillButton("Reset defaults", false, () =>
                {
                    SettingsService.ResetToDefault();
                    _onSettingsChanged();
                    ApplyGlassTheme();
                }, isLight);
                resetBtn.Margin = new Thickness(0, 0, 8, 0);
                actions.Children.Add(resetBtn);
                actions.Children.Add(ModalChromeBuilder.CreatePillButton("Exit", true, _onExitApp, isLight));
                _contentHost.Children.Add(actions);
                break;
        }
    }

    private static string? PickFolder(string initialDir)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = initialDir };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private void AddEnableAndNotif(
        FeatureId id, bool enabled, bool notif,
        Action<bool> setEnabled, Action<bool> setNotif, bool isLight)
    {
        AddToggleRow("Enable", null, enabled, v =>
        {
            setEnabled(v);
            _registry.SetEnabled(id, v);
            SaveAndNotify();
        }, isLight);
        AddToggleRow("Notifications", null, notif, v =>
        {
            setNotif(v);
            SaveAndNotify();
        }, isLight);
    }

    private void AddToggleRow(string title, string? desc, bool value, Action<bool> onChanged, bool isLight)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = title, Foreground = ModalChromeBuilder.TextPrimary(isLight), FontSize = 11.5, FontWeight = FontWeights.Medium });
        if (!string.IsNullOrWhiteSpace(desc))
        {
            labels.Children.Add(new TextBlock { Text = desc, Foreground = ModalChromeBuilder.TextMuted(isLight), FontSize = 10, Margin = new Thickness(0, 2, 0, 0) });
        }
        Grid.SetColumn(labels, 0);
        grid.Children.Add(labels);

        bool currentVal = value;
        var knobSlide = new TranslateTransform(currentVal ? 16 : 0, 0);
        var knob = new Ellipse
        {
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = knobSlide,
            Fill = currentVal ? ModalChromeBuilder.AccentText(isLight) : ModalChromeBuilder.TextPrimary(isLight)
        };

        var sw = new Border
        {
            Width = 36,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(2),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Background = currentVal
                ? ModalChromeBuilder.AccentFill(isLight)
                : ModalChromeBuilder.SurfaceHover(isLight),
            Child = knob
        };
        sw.MouseLeftButtonUp += (_, _) =>
        {
            currentVal = !currentVal;
            sw.Background = currentVal
                ? ModalChromeBuilder.AccentFill(isLight)
                : ModalChromeBuilder.SurfaceHover(isLight);
            knob.Fill = currentVal
                ? ModalChromeBuilder.AccentText(isLight)
                : ModalChromeBuilder.TextPrimary(isLight);

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var slideAnim = new DoubleAnimation(currentVal ? 16 : 0, TimeSpan.FromMilliseconds(155)) { EasingFunction = ease };
            bool committed = currentVal;
            slideAnim.Completed += (_, _) => onChanged(committed);
            knobSlide.BeginAnimation(TranslateTransform.XProperty, slideAnim);
        };
        Grid.SetColumn(sw, 1);
        grid.Children.Add(sw);

        row.Child = grid;
        _contentHost.Children.Add(row);
    }

    private Border BuildSurfaceRow(AppSettings s, bool isLight)
    {
        bool isSolid = string.Equals(s.SurfaceStyle, "Solid", StringComparison.OrdinalIgnoreCase);
        return CreateSegmentedRow("Surface", ["Liquid Glass", "Solid"], isSolid ? "Solid" : "Liquid Glass", val =>
        {
            s.SurfaceStyle = val == "Solid" ? "Solid" : "Glass";
            SaveAndNotify();
            ApplyGlassTheme();
        }, isLight);
    }

    private void AddAppearanceBottomRows(AppSettings s, bool isSolid, bool isLight)
    {
        if (isSolid)
        {
            AddContinuousSliderRow(
                "Opacity", "20%", "100%", s.SolidOpacity, 0.20, 1.0,
                onDrag: v =>
                {
                    s.SolidOpacity = v;
                    _shell.Background = ModalChromeBuilder.ResolveShellSurface(s, IsLight);
                },
                onCommit: v =>
                {
                    s.SolidOpacity = v;
                    SaveAndNotify();
                },
                isLight);
        }

        AddSteppedSliderRow("Idle opacity", $"{(int)Math.Round(s.IdleOpacity * 100)}%", [30, 50, 70, 85, 100], ["30%", "50%", "70%", "85%", "100%"], Math.Round(s.IdleOpacity * 100), v =>
        {
            s.IdleOpacity = v / 100.0;
            SaveAndNotify();
        }, isLight);
        AddToggleRow("Snap to edge", null, s.SnapToEdge, v => { s.SnapToEdge = v; SaveAndNotify(); }, isLight);
    }

    private void ApplyLiveContrastDuringColorDrag(bool isLight, Border colorRow, Action<bool> updateColorRowBrushes)
    {
        _renderedIsLight = isLight;
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);
        _sideBorder.Background = new SolidColorBrush(isLight
            ? Color.FromArgb(0x0B, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF));
        _sideBorder.BorderBrush = new SolidColorBrush(isLight
            ? Color.FromArgb(0x1F, 0x11, 0x11, 0x16)
            : Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
        Resources["ScrollThumbBrush"] = ModalChromeBuilder.ScrollThumb(isLight);
        Resources["ScrollThumbHoverBrush"] = ModalChromeBuilder.ScrollThumbHover(isLight);

        BuildSidebar(isLight);
        _headerHost.Child = ModalChromeBuilder.BuildHeader(
            _activeSection, HandleBackClick, HandleCloseClick, BeginWindowDrag, isLight);
        updateColorRowBrushes(isLight);

        int colorIdx = _contentHost.Children.IndexOf(colorRow);
        if (colorIdx >= 0)
        {
            for (int i = _contentHost.Children.Count - 1; i >= 0; i--)
            {
                if (i != colorIdx) _contentHost.Children.RemoveAt(i);
            }

            var s = SettingsService.Current;
            _contentHost.Children.Insert(0, BuildSurfaceRow(s, isLight));
            AddAppearanceBottomRows(s, isSolid: true, isLight);
        }
    }

    private void AddSegmentedRow(string title, string[] options, string active, Action<string> onSelect, bool isLight)
    {
        _contentHost.Children.Add(CreateSegmentedRow(title, options, active, onSelect, isLight));
    }

    private Border CreateSegmentedRow(string title, string[] options, string active, Action<string> onSelect, bool isLight)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center
        });

        var seg = ModalChromeBuilder.CreateSegmentedControl(options, active, opt =>
        {
            onSelect(opt);
            BuildSectionContent(IsLight);
        }, isLight);
        Grid.SetColumn(seg, 1);
        grid.Children.Add(seg);
        row.Child = grid;
        return row;
    }

    private void AddColorPickerRow(string title, string currentHex, Action<string> onSelectHex, bool isLight)
    {
        string[] swatches = ["#18181D", "#1E2430", "#131B2E", "#14241E", "#2B151E", "#F4F5F8", "#EFEAE2", "#DCE8F8"];
        var startColor = ThemeHelper.ParseHexColor(currentHex);
        var (hue, sat, val) = ThemeHelper.RgbToHsv(startColor);

        var row = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 10),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var stack = new StackPanel();
        var top = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        var titleTb = new TextBlock
        {
            Text = title,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };
        top.Children.Add(titleTb);

        var rightTop = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        var previewDot = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(startColor),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        rightTop.Children.Add(previewDot);

        var hexBox = new TextBox
        {
            Text = currentHex.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            CaretBrush = ModalChromeBuilder.TextPrimary(isLight),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        var hexWrap = new Border
        {
            Width = 78,
            Height = 24,
            CornerRadius = new CornerRadius(7),
            Background = ModalChromeBuilder.SurfaceHover(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 0, 4, 0),
            Child = hexBox
        };
        rightTop.Children.Add(hexWrap);
        top.Children.Add(rightTop);
        stack.Children.Add(top);

        // 2D Saturation / Brightness selector canvas
        var svBase = new Border { Background = new SolidColorBrush(ThemeHelper.HsvToRgb(hue, 1, 1)) };
        var svWhiteGrad = new Border
        {
            Background = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), new Point(0, 0.5), new Point(1, 0.5))
        };
        var svBlackGrad = new Border
        {
            Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, new Point(0.5, 0), new Point(0.5, 1))
        };
        var svReticle = new Ellipse
        {
            Width = 14,
            Height = 14,
            Stroke = ThemeHelper.IsLightColor(startColor)
                ? new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x16))
                : Brushes.White,
            StrokeThickness = 2,
            Fill = new SolidColorBrush(startColor),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        };

        var svGrid = new Grid { Height = 104, Cursor = Cursors.Cross };
        svGrid.Children.Add(svBase);
        svGrid.Children.Add(svWhiteGrad);
        svGrid.Children.Add(svBlackGrad);
        svGrid.Children.Add(svReticle);

        var svClip = new Border
        {
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 8),
            Child = svGrid
        };
        svClip.SizeChanged += (_, _) =>
        {
            if (svClip.ActualWidth > 0 && svClip.ActualHeight > 0)
            {
                svClip.Clip = new RectangleGeometry(new Rect(0, 0, svClip.ActualWidth, svClip.ActualHeight), 8, 8);
            }
        };

        // Horizontal Hue spectrum bar
        var hueGradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            [
                new GradientStop(Color.FromRgb(255, 0, 0), 0.00),
                new GradientStop(Color.FromRgb(255, 255, 0), 0.167),
                new GradientStop(Color.FromRgb(0, 255, 0), 0.333),
                new GradientStop(Color.FromRgb(0, 255, 255), 0.500),
                new GradientStop(Color.FromRgb(0, 0, 255), 0.667),
                new GradientStop(Color.FromRgb(255, 0, 255), 0.833),
                new GradientStop(Color.FromRgb(255, 0, 0), 1.00)
            ]
        };

        var hueThumb = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = Brushes.White,
            Stroke = new SolidColorBrush(Color.FromArgb(0x66, 0x00, 0x00, 0x00)),
            StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        var hueGrid = new Grid { Height = 16, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 10) };
        hueGrid.Children.Add(new Border
        {
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Background = hueGradient,
            VerticalAlignment = VerticalAlignment.Center
        });
        hueGrid.Children.Add(hueThumb);

        var swatchBorders = new List<(Border Swatch, string Hex)>();
        bool updatingHex = false;

        void UpdateColorRowBrushes(bool light)
        {
            row.Background = ModalChromeBuilder.SurfaceRow(light);
            row.BorderBrush = ModalChromeBuilder.GlassCardRim(light);
            titleTb.Foreground = ModalChromeBuilder.TextPrimary(light);
            previewDot.BorderBrush = ModalChromeBuilder.GlassCardRim(light);
            hexBox.Foreground = ModalChromeBuilder.TextPrimary(light);
            hexBox.CaretBrush = ModalChromeBuilder.TextPrimary(light);
            hexWrap.Background = ModalChromeBuilder.SurfaceHover(light);
            hexWrap.BorderBrush = ModalChromeBuilder.GlassCardRim(light);
            svClip.BorderBrush = ModalChromeBuilder.GlassCardRim(light);

            string activeHex = SettingsService.Current.SolidColorHex;
            foreach (var (swBorder, swHex) in swatchBorders)
            {
                bool isSel = string.Equals(swHex, activeHex, StringComparison.OrdinalIgnoreCase);
                swBorder.BorderBrush = isSel ? ModalChromeBuilder.AccentFill(light) : ModalChromeBuilder.GlassCardRim(light);
                swBorder.BorderThickness = new Thickness(isSel ? 2 : 1);
            }
        }

        void SyncVisuals(bool liveApply, bool syncHexBox = true)
        {
            var picked = ThemeHelper.HsvToRgb(hue, sat, val);
            string hex = ThemeHelper.ToHex(picked);

            svBase.Background = new SolidColorBrush(ThemeHelper.HsvToRgb(hue, 1, 1));
            svReticle.Fill = new SolidColorBrush(picked);
            svReticle.Stroke = ThemeHelper.IsLightColor(picked)
                ? new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x16))
                : Brushes.White;
            previewDot.Background = new SolidColorBrush(picked);

            if (syncHexBox)
            {
                updatingHex = true;
                hexBox.Text = hex;
                updatingHex = false;
            }

            if (svGrid.ActualWidth > 14 && svGrid.ActualHeight > 14)
            {
                double rx = Math.Clamp(sat * svGrid.ActualWidth - 7, 0, svGrid.ActualWidth - 14);
                double ry = Math.Clamp((1 - val) * svGrid.ActualHeight - 7, 0, svGrid.ActualHeight - 14);
                svReticle.Margin = new Thickness(rx, ry, 0, 0);
            }

            if (hueGrid.ActualWidth > 14)
            {
                double hx = Math.Clamp((hue / 360.0) * (hueGrid.ActualWidth - 14), 0, hueGrid.ActualWidth - 14);
                hueThumb.Margin = new Thickness(hx, 0, 0, 0);
            }

            if (liveApply)
            {
                var s = SettingsService.Current;
                s.SolidColorHex = hex;
                bool nowIsLight = ThemeHelper.IsLightColor(picked);
                _shell.Background = ModalChromeBuilder.ResolveShellSurface(s, nowIsLight);
                if (nowIsLight != _renderedIsLight)
                {
                    ApplyLiveContrastDuringColorDrag(nowIsLight, row, UpdateColorRowBrushes);
                }
            }
        }

        svGrid.SizeChanged += (_, _) => SyncVisuals(false);
        hueGrid.SizeChanged += (_, _) => SyncVisuals(false);

        bool svDragging = false;
        void ApplySv(MouseEventArgs e)
        {
            if (svGrid.ActualWidth <= 1 || svGrid.ActualHeight <= 1) return;
            var p = e.GetPosition(svGrid);
            sat = Math.Clamp(p.X / svGrid.ActualWidth, 0, 1);
            val = Math.Clamp(1.0 - (p.Y / svGrid.ActualHeight), 0, 1);
            SyncVisuals(true);
        }
        svGrid.MouseLeftButtonDown += (_, e) => { svDragging = true; svGrid.CaptureMouse(); ApplySv(e); e.Handled = true; };
        svGrid.MouseMove += (_, e) => { if (svDragging) ApplySv(e); };
        svGrid.MouseLeftButtonUp += (_, e) =>
        {
            if (!svDragging) return;
            svDragging = false;
            svGrid.ReleaseMouseCapture();
            onSelectHex(ThemeHelper.ToHex(ThemeHelper.HsvToRgb(hue, sat, val)));
            e.Handled = true;
        };

        bool hueDragging = false;
        void ApplyHue(MouseEventArgs e)
        {
            if (hueGrid.ActualWidth <= 14) return;
            double x = e.GetPosition(hueGrid).X - 7;
            hue = Math.Clamp(x / (hueGrid.ActualWidth - 14), 0, 1) * 360.0;
            SyncVisuals(true);
        }
        hueGrid.MouseLeftButtonDown += (_, e) => { hueDragging = true; hueGrid.CaptureMouse(); ApplyHue(e); e.Handled = true; };
        hueGrid.MouseMove += (_, e) => { if (hueDragging) ApplyHue(e); };
        hueGrid.MouseLeftButtonUp += (_, e) =>
        {
            if (!hueDragging) return;
            hueDragging = false;
            hueGrid.ReleaseMouseCapture();
            onSelectHex(ThemeHelper.ToHex(ThemeHelper.HsvToRgb(hue, sat, val)));
            e.Handled = true;
        };

        hexBox.TextChanged += (_, _) =>
        {
            if (updatingHex) return;
            string raw = hexBox.Text.Trim();
            if (!raw.StartsWith('#')) raw = "#" + raw;
            if (raw.Length == 7)
            {
                try
                {
                    if (ColorConverter.ConvertFromString(raw) is Color parsed)
                    {
                        (hue, sat, val) = ThemeHelper.RgbToHsv(parsed);
                        SyncVisuals(liveApply: true, syncHexBox: false);
                    }
                }
                catch { }
            }
        };
        hexBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                string raw = hexBox.Text.Trim();
                if (!raw.StartsWith('#')) raw = "#" + raw;
                if (raw.Length == 7) onSelectHex(raw.ToUpperInvariant());
                e.Handled = true;
            }
        };
        hexBox.LostFocus += (_, _) =>
        {
            string raw = hexBox.Text.Trim();
            if (!raw.StartsWith('#')) raw = "#" + raw;
            if (raw.Length == 7 && !string.Equals(raw, currentHex, StringComparison.OrdinalIgnoreCase))
            {
                onSelectHex(raw.ToUpperInvariant());
            }
        };

        stack.Children.Add(svClip);
        stack.Children.Add(hueGrid);

        // Quick preset swatches
        var swatchPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var hex in swatches)
        {
            bool isSel = string.Equals(hex, currentHex, StringComparison.OrdinalIgnoreCase);
            var col = ThemeHelper.ParseHexColor(hex);
            var swatch = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(col),
                BorderBrush = isSel ? ModalChromeBuilder.AccentFill(isLight) : ModalChromeBuilder.GlassCardRim(isLight),
                BorderThickness = new Thickness(isSel ? 2 : 1),
                Cursor = Cursors.Hand
            };
            string picked = hex;
            swatch.MouseLeftButtonUp += (_, _) => onSelectHex(picked);
            swatchBorders.Add((swatch, hex));
            swatchPanel.Children.Add(swatch);
        }
        stack.Children.Add(swatchPanel);

        row.Child = stack;
        _contentHost.Children.Add(row);
    }

    private void AddContinuousSliderRow(
        string title, string leftLabel, string rightLabel, double current, double min, double max,
        Action<double> onDrag, Action<double> onCommit, bool isLight)
    {
        double value = Math.Clamp(current, min, max);
        double ToNorm(double v) => max > min ? Math.Clamp((v - min) / (max - min), 0.0, 1.0) : 0.0;
        double FromNorm(double n) => min + Math.Clamp(n, 0.0, 1.0) * (max - min);

        var row = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var stack = new StackPanel();
        var valueTb = new TextBlock
        {
            Text = $"{(int)Math.Round(value * 100)}%",
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var top = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = ModalChromeBuilder.TextPrimary(isLight),
            FontSize = 11.5,
            FontWeight = FontWeights.Medium
        });
        top.Children.Add(valueTb);
        stack.Children.Add(top);

        var trackArea = new Grid
        {
            Height = 20,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Margin = new Thickness(2, 0, 2, 4)
        };

        var trackBg = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = ModalChromeBuilder.SliderTrack(isLight),
            VerticalAlignment = VerticalAlignment.Center
        };

        var trackFill = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = ModalChromeBuilder.AccentFill(isLight),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };

        var thumb = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = ModalChromeBuilder.AccentFill(isLight),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };

        void UpdateVisual(double v)
        {
            double w = trackArea.ActualWidth;
            if (w <= 14) return;
            double usable = w - 14;
            double x = usable * ToNorm(v);
            thumb.Margin = new Thickness(x, 0, 0, 0);
            trackFill.Width = Math.Max(4, x + 7);
            valueTb.Text = $"{(int)Math.Round(v * 100)}%";
        }

        trackArea.SizeChanged += (_, _) => UpdateVisual(value);

        bool dragging = false;
        void ApplyPointer(MouseEventArgs e)
        {
            double w = trackArea.ActualWidth;
            if (w <= 14) return;
            double x = e.GetPosition(trackArea).X - 7;
            double norm = Math.Clamp(x / (w - 14), 0.0, 1.0);
            value = FromNorm(norm);
            UpdateVisual(value);
            onDrag(value);
        }

        trackArea.MouseLeftButtonDown += (_, e) =>
        {
            dragging = true;
            trackArea.CaptureMouse();
            ApplyPointer(e);
            e.Handled = true;
        };
        trackArea.MouseMove += (_, e) =>
        {
            if (!dragging) return;
            ApplyPointer(e);
        };
        trackArea.MouseLeftButtonUp += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            trackArea.ReleaseMouseCapture();
            onCommit(value);
            e.Handled = true;
        };

        trackArea.Children.Add(trackBg);
        trackArea.Children.Add(trackFill);
        trackArea.Children.Add(thumb);
        stack.Children.Add(trackArea);

        var lblGrid = new Grid();
        lblGrid.Children.Add(new TextBlock
        {
            Text = leftLabel,
            FontSize = 9.5,
            Foreground = ModalChromeBuilder.TextSecondary(isLight),
            HorizontalAlignment = HorizontalAlignment.Left
        });
        lblGrid.Children.Add(new TextBlock
        {
            Text = rightLabel,
            FontSize = 9.5,
            Foreground = ModalChromeBuilder.TextSecondary(isLight),
            HorizontalAlignment = HorizontalAlignment.Right
        });
        stack.Children.Add(lblGrid);

        row.Child = stack;
        _contentHost.Children.Add(row);
    }

    private void AddSteppedSliderRow(string title, string valueText, double[] stops, string[] labels, double current, Action<double> onSelect, bool isLight)
    {
        int activeIdx = 0;
        double minDiff = double.MaxValue;
        for (int i = 0; i < stops.Length; i++)
        {
            double diff = Math.Abs(stops[i] - current);
            if (diff < minDiff) { minDiff = diff; activeIdx = i; }
        }

        var row = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var stack = new StackPanel();
        var top = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(new TextBlock { Text = title, Foreground = ModalChromeBuilder.TextPrimary(isLight), FontSize = 11.5, FontWeight = FontWeights.Medium });
        top.Children.Add(new TextBlock { Text = valueText, Foreground = ModalChromeBuilder.TextPrimary(isLight), FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right });
        stack.Children.Add(top);

        var trackGrid = new Grid { Height = 18, Margin = new Thickness(4, 0, 4, 4) };
        trackGrid.Children.Add(new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = ModalChromeBuilder.SliderTrack(isLight),
            VerticalAlignment = VerticalAlignment.Center
        });

        var dotsGrid = new Grid();
        for (int i = 0; i < stops.Length; i++)
        {
            dotsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int idx = i;
            bool isSel = idx == activeIdx;
            var hAlign = idx == 0 ? HorizontalAlignment.Left
                       : idx == stops.Length - 1 ? HorizontalAlignment.Right
                       : HorizontalAlignment.Center;

            var hit = new Border
            {
                Width = 22,
                Height = 18,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                HorizontalAlignment = hAlign,
                Child = new Ellipse
                {
                    Width = isSel ? 14 : 6,
                    Height = isSel ? 14 : 6,
                    Fill = idx <= activeIdx ? ModalChromeBuilder.AccentFill(isLight) : ModalChromeBuilder.TextMuted(isLight),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            hit.MouseLeftButtonUp += (_, _) =>
            {
                onSelect(stops[idx]);
                BuildSectionContent(IsLight);
            };
            Grid.SetColumn(hit, idx);
            dotsGrid.Children.Add(hit);
        }
        trackGrid.Children.Add(dotsGrid);
        stack.Children.Add(trackGrid);

        var lblGrid = new Grid();
        for (int i = 0; i < labels.Length; i++)
        {
            lblGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var hAlign = i == 0 ? HorizontalAlignment.Left
                       : i == labels.Length - 1 ? HorizontalAlignment.Right
                       : HorizontalAlignment.Center;
            var tb = new TextBlock
            {
                Text = labels[i],
                FontSize = 9.5,
                FontWeight = i == activeIdx ? FontWeights.SemiBold : FontWeights.Regular,
                Foreground = i == activeIdx ? ModalChromeBuilder.TextPrimary(isLight) : ModalChromeBuilder.TextMuted(isLight),
                HorizontalAlignment = hAlign
            };
            Grid.SetColumn(tb, i);
            lblGrid.Children.Add(tb);
        }
        stack.Children.Add(lblGrid);

        row.Child = stack;
        _contentHost.Children.Add(row);
    }

    private void AddActionRow(string title, string? desc, string btnText, bool isPrimary, Action onClick, bool isLight)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = ModalChromeBuilder.SurfaceRow(isLight),
            BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = title, Foreground = ModalChromeBuilder.TextPrimary(isLight), FontSize = 11.5, FontWeight = FontWeights.Medium });
        if (!string.IsNullOrWhiteSpace(desc))
        {
            labels.Children.Add(new TextBlock { Text = desc, Foreground = ModalChromeBuilder.TextMuted(isLight), FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 12, 0) });
        }
        Grid.SetColumn(labels, 0);
        grid.Children.Add(labels);

        var btn = ModalChromeBuilder.CreatePillButton(btnText, isPrimary, onClick, isLight);
        btn.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(btn, 1);
        grid.Children.Add(btn);

        row.Child = grid;
        _contentHost.Children.Add(row);
    }

    private async Task DownloadVoskEnglishInSettingsAsync()
    {
        _voskEnDownloading = true;
        _voskEnProgressPct = 0;
        BuildSectionContent(IsLight);
        try
        {
            var progress = new Progress<double>(p =>
            {
                int pct = (int)Math.Round(p * 100);
                if (pct != _voskEnProgressPct && (pct % 5 == 0 || pct == 100))
                {
                    _voskEnProgressPct = pct;
                    if (_activeSection == "Voice-to-Text") BuildSectionContent(IsLight);
                }
            });
            await WhisperVoiceService.DownloadModelAsync(progress);
        }
        catch { }
        finally
        {
            _voskEnDownloading = false;
            if (_activeSection == "Voice-to-Text") BuildSectionContent(IsLight);
        }
    }

    private void SaveAndNotify()
    {
        SettingsService.Save();
        _onSettingsChanged();
    }
}
