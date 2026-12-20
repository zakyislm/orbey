using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using WindowsAssistiveTouch.Core.Settings;
using WindowsAssistiveTouch.Features.DropShelf;

namespace WindowsAssistiveTouch.UI.Modals;

public sealed class DropShelfModalWindow : GlassModalWindow
{
    private readonly DropShelfService _shelf;
    private readonly Border _shell = new();
    private readonly Border _headerHost = new();
    private readonly ScrollViewer _scroll = new();
    private readonly StackPanel _body = new();
    private readonly Border _footerHost = new();

    private Point _dragStart;
    private bool _isDragPrimed;

    public static bool IsInternalDragOut { get; private set; }
    public bool AutoOpenedByDrag { get; set; }
    public bool DroppedDuringAutoOpen { get; set; }

    public DropShelfModalWindow(SettingsService settingsService, DropShelfService shelf, Action onBackToPopup)
        : base(settingsService, onBackToPopup, noActivate: false)
    {
        _shelf = shelf;
        _shelf.ItemsChanged += () => Dispatcher.BeginInvoke(() => { if (IsVisible) Rebuild(); });

        Width = 360;
        Height = 380;
        SizeToContent = SizeToContent.Manual;
        AllowDrop = true;

        _shell.CornerRadius = new CornerRadius(16);
        _shell.BorderThickness = new Thickness(1);
        _shell.ClipToBounds = true;

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _headerHost.Padding = new Thickness(16, 16, 16, 0);
        Grid.SetRow(_headerHost, 0);
        layout.Children.Add(_headerHost);

        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.Focusable = false;
        _scroll.FocusVisualStyle = null;
        _scroll.Padding = new Thickness(16, 0, 4, 8);
        _scroll.Content = _body;
        Grid.SetRow(_scroll, 1);
        layout.Children.Add(_scroll);

        _footerHost.Padding = new Thickness(16, 6, 16, 14);
        Grid.SetRow(_footerHost, 2);
        layout.Children.Add(_footerHost);

        _shell.Child = layout;
        Content = WrapWithGlassBackdrop(_shell);

        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                DroppedDuringAutoOpen = true;
                int added = _shelf.AddFiles(files);
                if (added > 0)
                {
                    GlassToastWindow.ShowIfEnabled(SettingsService.Current, SettingsService.Current.DropShelf.Notification,
                        "Added to Drops", $"{added} file(s) staged");
                }
            }
            e.Handled = true;
        };

        Rebuild();
    }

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

        _headerHost.Child = ModalChromeBuilder.BuildHeader("Drops", HandleBackClick, HandleCloseClick, BeginWindowDrag, isLight);

        _body.Children.Clear();
        var items = _shelf.Items;

        if (items.Count == 0)
        {
            var dropZone = new Border
            {
                Height = 190,
                CornerRadius = new CornerRadius(12),
                Background = ModalChromeBuilder.SurfaceRow(isLight),
                BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "Drop files or folders here",
                            Foreground = ModalChromeBuilder.TextPrimary(isLight),
                            FontSize = 12.5,
                            FontWeight = FontWeights.SemiBold,
                            HorizontalAlignment = HorizontalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = $"Up to {SettingsService.Current.DropShelf.MaxHeldFiles} files · max {SettingsService.Current.DropShelf.MaxFileSizeMb} MB each",
                            Foreground = ModalChromeBuilder.TextMuted(isLight),
                            FontSize = 10.5,
                            Margin = new Thickness(0, 4, 0, 0),
                            HorizontalAlignment = HorizontalAlignment.Center
                        }
                    }
                }
            };
            _body.Children.Add(dropZone);
        }
        else
        {
            var idle = ModalChromeBuilder.SurfaceRow(isLight);
            var hover = ModalChromeBuilder.SurfaceHover(isLight);

            foreach (var item in items)
            {
                var card = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = idle,
                    BorderBrush = ModalChromeBuilder.GlassCardRim(isLight),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 8),
                    Cursor = Cursors.Hand
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = item.FileName,
                    Foreground = ModalChromeBuilder.TextPrimary(isLight),
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                info.Children.Add(new TextBlock
                {
                    Text = $"{item.SizeLabel} · Drag out to any app",
                    Foreground = ModalChromeBuilder.TextMuted(isLight),
                    FontSize = 9.5,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                Grid.SetColumn(info, 0);
                grid.Children.Add(info);

                var delBtn = ModalChromeBuilder.CreateCircleIconButton(Theme.LucideIcons.CloseX, 11, 11, () => _shelf.Remove(item.Id), isLight);
                Grid.SetColumn(delBtn, 1);
                grid.Children.Add(delBtn);

                card.Child = grid;
                card.MouseEnter += (_, _) => card.Background = hover;
                card.MouseLeave += (_, _) => card.Background = idle;

                var capturedItem = item;
                bool ExistsOnDisk() => capturedItem.IsDirectory
                    ? Directory.Exists(capturedItem.StagedPath)
                    : File.Exists(capturedItem.StagedPath);

                card.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount == 2 && ExistsOnDisk())
                    {
                        try { Process.Start(new ProcessStartInfo(capturedItem.StagedPath) { UseShellExecute = true }); } catch { }
                        return;
                    }
                    _dragStart = e.GetPosition(card);
                    _isDragPrimed = true;
                };
                card.MouseMove += (_, e) =>
                {
                    if (!_isDragPrimed || e.LeftButton != MouseButtonState.Pressed) return;
                    if ((e.GetPosition(card) - _dragStart).Length > 6 && ExistsOnDisk())
                    {
                        _isDragPrimed = false;
                        IsInternalDragOut = true;
                        try
                        {
                            var data = new DataObject(DataFormats.FileDrop, new[] { capturedItem.StagedPath });
                            DragDrop.DoDragDrop(card, data, DragDropEffects.Copy);
                        }
                        finally
                        {
                            IsInternalDragOut = false;
                        }
                    }
                };
                card.MouseLeftButtonUp += (_, _) => _isDragPrimed = false;

                _body.Children.Add(card);
            }
        }

        // Footer: Add files + Clear all
        var foot = new Grid();
        var addBtn = ModalChromeBuilder.CreatePillButton("Add files", false, () =>
        {
            var dlg = new OpenFileDialog { Multiselect = true };
            if (dlg.ShowDialog() == true)
            {
                _shelf.AddFiles(dlg.FileNames);
            }
        }, isLight);
        addBtn.HorizontalAlignment = HorizontalAlignment.Left;
        foot.Children.Add(addBtn);

        if (items.Count > 0)
        {
            var clearBtn = ModalChromeBuilder.CreatePillButton("Clear", false, () => _shelf.Clear(), isLight);
            clearBtn.HorizontalAlignment = HorizontalAlignment.Right;
            foot.Children.Add(clearBtn);
        }
        _footerHost.Child = foot;
    }
}
