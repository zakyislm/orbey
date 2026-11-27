using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Core.Win32;
using WindowsAssistiveTouch.Features.Clipboard;

namespace WindowsAssistiveTouch.UI.Modals;

public sealed class ClipboardModalWindow : GlassModalWindow
{
    private static readonly string[] Tabs = ["History", "Emoji", "ASCII", "Unicode"];

    private readonly ClipboardHistoryService _historyService;
    private readonly Border _shell = new();
    private readonly Border _headerHost = new();
    private readonly Border _tabsHost = new();
    private readonly ScrollViewer _scroll = new();
    private readonly StackPanel _body = new();

    private string _activeTab = "History";
    private string? _pendingConfirmId;
    private IntPtr _previousExternalHwnd;

    public ClipboardModalWindow(
        SettingsService settingsService,
        ClipboardHistoryService historyService,
        Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: false)
    {
        _historyService = historyService;
        _historyService.HistoryChanged += () => Dispatcher.BeginInvoke(() => { if (IsVisible) Rebuild(); });

        Width = 380;
        Height = 420;
        SizeToContent = SizeToContent.Manual;

        _shell.CornerRadius = new CornerRadius(16);
        _shell.BorderThickness = new Thickness(1);
        _shell.ClipToBounds = true;

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _headerHost.Padding = new Thickness(16, 16, 16, 0);
        Grid.SetRow(_headerHost, 0);
        layout.Children.Add(_headerHost);

        _tabsHost.Padding = new Thickness(16, 0, 16, 12);
        Grid.SetRow(_tabsHost, 1);
        layout.Children.Add(_tabsHost);

        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.Focusable = false;
        _scroll.FocusVisualStyle = null;
        _scroll.Padding = new Thickness(16, 0, 4, 16);
        _scroll.Content = _body;
        Grid.SetRow(_scroll, 2);
        layout.Children.Add(_scroll);

        _shell.Child = layout;
        Content = WrapWithGlassBackdrop(_shell);

        Rebuild();
    }

    public void CaptureTargetWindow(IntPtr hwnd) => _previousExternalHwnd = hwnd;

    public override void ApplyGlassTheme()
    {
        base.ApplyGlassTheme();
        Rebuild();
    }

    private void Rebuild()
    {
        bool isLight = EffectiveIsLight;
        _shell.Background = ModalChromeBuilder.ResolveShellSurface(SettingsService.Current, isLight);
        _shell.BorderBrush = ModalChromeBuilder.GlassRimBrush(isLight);

        _headerHost.Child = ModalChromeBuilder.BuildHeader("Clipboard", HandleBackClick, HandleCloseClick, BeginWindowDrag, isLight);

        var seg = ModalChromeBuilder.CreateSegmentedControl(Tabs, _activeTab, picked =>
        {
            _activeTab = picked;
            _pendingConfirmId = null;
            _scroll.ScrollToTop();
            Rebuild();
        }, isLight);
        seg.HorizontalAlignment = HorizontalAlignment.Left;
        _tabsHost.Child = seg;

        _body.Children.Clear();
        switch (_activeTab)
        {
            case "History": BuildHistoryTab(isLight); break;
            case "Emoji": BuildGridTab(SymbolCatalog.Emojis, 44, 44, 18, isLight); break;
            case "ASCII": BuildGridTab(SymbolCatalog.Ascii, double.NaN, 34, 11.5, isLight); break;
            case "Unicode": BuildGridTab(SymbolCatalog.Unicode, 40, 38, 14, isLight); break;
        }
    }

    private void BuildHistoryTab(bool isLight)
    {
        var entries = _historyService.Entries;
        if (entries.Count == 0)
        {
            _body.Children.Add(new TextBlock
            {
                Text = "Copy text or files to build history",
                Foreground = ModalChromeBuilder.TextMuted(isLight),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 48, 0, 0)
            });
            return;
        }

        bool safePaste = SettingsService.Current.Clipboard.SafePasteConfirmation;

        foreach (var entry in entries)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = ModalChromeBuilder.SurfaceRow(isLight),
                BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9, 10, 9),
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = Cursors.Hand
            };

            var stack = new StackPanel();
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            textStack.Children.Add(new TextBlock
            {
                Text = entry.Preview,
                Foreground = ModalChromeBuilder.TextPrimary(isLight),
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 34,
                TextWrapping = TextWrapping.Wrap
            });
            textStack.Children.Add(new TextBlock
            {
                Text = $"{(entry.Kind == ClipboardEntryKind.Files ? "File" : "Text")} · {entry.Timestamp:HH:mm}",
                Foreground = ModalChromeBuilder.TextMuted(isLight),
                FontSize = 9.5,
                Margin = new Thickness(0, 3, 0, 0)
            });
            Grid.SetColumn(textStack, 0);
            topGrid.Children.Add(textStack);

            var delBtn = ModalChromeBuilder.CreateCircleIconButton(Theme.LucideIcons.CloseX, 11, 11, () =>
            {
                _historyService.Remove(entry.Id);
            }, isLight);
            delBtn.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(delBtn, 1);
            topGrid.Children.Add(delBtn);

            stack.Children.Add(topGrid);

            // Inline Safe Paste confirmation bar
            if (safePaste && _pendingConfirmId == entry.Id)
            {
                var confirmRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 8, 0, 0)
                };
                var cancelBtn = ModalChromeBuilder.CreatePillButton("Cancel", false, () =>
                {
                    _pendingConfirmId = null;
                    Rebuild();
                }, isLight);
                cancelBtn.Margin = new Thickness(0, 0, 6, 0);
                var pasteBtn = ModalChromeBuilder.CreatePillButton("Paste", true, () =>
                {
                    _pendingConfirmId = null;
                    ExecutePasteEntry(entry);
                }, isLight);
                confirmRow.Children.Add(cancelBtn);
                confirmRow.Children.Add(pasteBtn);
                stack.Children.Add(confirmRow);
            }

            card.Child = stack;

            var idle = ModalChromeBuilder.SurfaceRow(isLight);
            var hover = ModalChromeBuilder.SurfaceHover(isLight);
            card.MouseEnter += (_, _) => card.Background = hover;
            card.MouseLeave += (_, _) => card.Background = idle;
            card.MouseLeftButtonUp += (_, _) =>
            {
                if (safePaste)
                {
                    _pendingConfirmId = _pendingConfirmId == entry.Id ? null : entry.Id;
                    Rebuild();
                }
                else
                {
                    ExecutePasteEntry(entry);
                }
            };

            _body.Children.Add(card);
        }
    }

    private void BuildGridTab(string[] items, double tileW, double tileH, double fontSize, bool isLight)
    {
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        var idle = ModalChromeBuilder.SurfaceRow(isLight);
        var hover = ModalChromeBuilder.SurfaceHover(isLight);

        foreach (var sym in items)
        {
            var cell = new Border
            {
                Height = tileH,
                MinWidth = double.IsNaN(tileW) ? 64 : tileW,
                CornerRadius = new CornerRadius(9),
                Padding = double.IsNaN(tileW) ? new Thickness(10, 0, 10, 0) : new Thickness(0),
                Margin = new Thickness(0, 0, 6, 6),
                Background = idle,
                BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = sym,
                    Foreground = ModalChromeBuilder.TextPrimary(isLight),
                    FontSize = fontSize,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            if (!double.IsNaN(tileW)) cell.Width = tileW;

            string picked = sym;
            cell.MouseEnter += (_, _) => cell.Background = hover;
            cell.MouseLeave += (_, _) => cell.Background = idle;
            cell.MouseLeftButtonUp += (_, _) => ExecutePasteSymbol(picked);
            wrap.Children.Add(cell);
        }

        _body.Children.Add(wrap);
    }

    private async void ExecutePasteEntry(ClipboardEntry entry)
    {
        Hide();
        await _historyService.PasteEntryAsync(entry, _previousExternalHwnd);
        GlassToastWindow.ShowIfEnabled(SettingsService.Current, SettingsService.Current.Clipboard.Notification, "Pasted from history", entry.Preview);
    }

    private async void ExecutePasteSymbol(string symbol)
    {
        Hide();
        await _historyService.PasteTextAsync(symbol, _previousExternalHwnd);
        GlassToastWindow.ShowIfEnabled(SettingsService.Current, SettingsService.Current.Clipboard.Notification, "Inserted", symbol);
    }
}
