using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Clipword.Core;
using Clipword.Core.Win32;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;
using ActivityEvent = Clipword.Core.ActivityEvent;
using WindowActivatedEventArgs = Microsoft.UI.Xaml.WindowActivatedEventArgs;

namespace Clipword;

/// <summary>
/// The palette: a fixed 720×520 always-on-top Fluent panel (Mica or Acrylic)
/// with the search row, the virtualized list, the detail pane and the footer.
/// Implements <see cref="IPaletteView"/>; all behaviour lives in <see cref="PaletteController"/>.
/// </summary>
public sealed partial class PaletteWindow : Window, IPaletteView
{
    public const int PanelWidth = 720, PanelHeight = 520;
    private const double RowHeight = 30, ListPadTop = 6;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x80;

    private readonly PaletteController _controller;
    private readonly Prefs _prefs;
    private readonly UiDispatcher _ui;
    private readonly WindowCloak _cloak;
    public nint Hwnd { get; }

    private ScrollViewer? _listScroll;
    private string? _recentlyActed;
    private int _highlightedRow = -1;
    private IDisposable? _toastTimer;
    private Action<string>? _sheetConfirm;
    private bool _sheetIsEdit;
    private bool _suppressTextChanged;
    private bool _visible;

    public event Action? HideRequested;
    public event Action? Moved;
    /// <summary>A key went through the palette (E2E timing).</summary>
    public event Action<double>? KeyHandled;

    public bool IsShowing => _visible;
    public PaletteController Controller => _controller;

    public PaletteWindow(PaletteController controller, Prefs prefs, UiDispatcher ui)
    {
        _controller = controller;
        _prefs = prefs;
        _ui = ui;
        InitializeComponent();
        Hwnd = WindowNative.GetWindowHandle(this);
        _cloak = new WindowCloak(this);
        Closed += (_, _) => _cloak.PrepareForClose();
        ConfigureWindow();
        ApplyBackdrop();

        Root.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown), true);
        PaletteRow.Clicked += OnRowClicked;
        PaletteRow.RowContextRequested += OnRowContext;
        List.Loaded += (_, _) => _listScroll ??= FindScrollViewer(List);
        SearchBox.PointerPressed += (_, _) => _controller.SetSearchActive();
        Activated += OnActivated;
        AppWindow.Closing += (_, e) => { e.Cancel = true; HideRequested?.Invoke(); };
        AppWindow.Changed += (_, e) => { if (e.DidPositionChange && _visible) Moved?.Invoke(); };

        _controller.Attach(this);
    }

    // MARK: Window setup

    private void ConfigureWindow()
    {
        AppWindow.IsShownInSwitchers = false;
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(true, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Clipword.ico"));

        // Tool windows stay out of the taskbar and Alt+Tab, and show on whichever virtual desktop is current.
        var ex = Native.GetWindowLongPtr(Hwnd, GWL_EXSTYLE);
        Native.SetWindowLongPtr(Hwnd, GWL_EXSTYLE, (nint)((long)ex | WS_EX_TOOLWINDOW));
        unsafe
        {
            int round = 2; // DWMWCP_ROUND
            Native.DwmSetWindowAttribute(Hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, &round, sizeof(int));
        }
        ApplySize();
    }

    public double Scale => Native.GetDpiForWindow(Hwnd) / 96.0;

    /// <summary>The panel is a fixed size; nothing it shows may resize it.</summary>
    public void ApplySize() => AppWindow.Resize(new SizeInt32((int)Math.Round(PanelWidth * Scale), (int)Math.Round(PanelHeight * Scale)));

    public void ApplyBackdrop()
    {
        SystemBackdrop = _prefs.WindowBackdrop == WindowBackdrop.Acrylic
            ? new DesktopAcrylicBackdrop()
            : new MicaBackdrop { Kind = MicaKind.BaseAlt };
        Backdrop.Opacity = _prefs.PaletteOpacity;
    }

    public void ApplyOpacity() => Backdrop.Opacity = _prefs.PaletteOpacity;

    // MARK: Show / hide

    public void ShowAt(PointInt32 position)
    {
        _cloak.PrepareForShow();
        ApplySize();
        AppWindow.Move(position);
        _controller.PaletteWillShow();
        _visible = true;
        AppWindow.Show(true);
        Activate();
        Native.SetForegroundWindow(Hwnd);
        FocusSearch(false);
    }

    public void HidePanel()
    {
        if (!_visible) return;
        _visible = false;
        AppWindow.Hide();
        _controller.PaletteDidHide();
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated || !_visible) return;
        // Hide on focus loss (click outside), unless focus moved to one of our own popups.
        _ui.Delay(TimeSpan.FromMilliseconds(60), () =>
        {
            if (!_visible) return;
            var fg = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(fg, out var pid);
            if (fg == Hwnd || pid == Native.GetCurrentProcessId() && AnyPopupOpen()) return;
            HideRequested?.Invoke();
        });
    }

    private bool AnyPopupOpen() => VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Count > 0;

    private void OnFooterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, Footer)) return;
        // Drag the panel by the empty footer area.
        Native.ReleaseCapture();
        Native.SendMessage(Hwnd, Native.WM_NCLBUTTONDOWN, Native.HTCAPTION, 0);
    }

    // MARK: Keyboard

    private static Mods CurrentMods()
    {
        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        var mods = Mods.None;
        if (Down(VirtualKey.Control)) mods |= Mods.Ctrl;
        if (Down(VirtualKey.Menu)) mods |= Mods.Alt;
        if (Down(VirtualKey.Shift)) mods |= Mods.Shift;
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) mods |= Mods.Win;
        return mods;
    }

    public static Key MapKey(VirtualKey key) => key switch
    {
        VirtualKey.Down => Key.Down,
        VirtualKey.Up => Key.Up,
        VirtualKey.PageDown => Key.PageDown,
        VirtualKey.PageUp => Key.PageUp,
        VirtualKey.Home => Key.Home,
        VirtualKey.End => Key.End,
        VirtualKey.Enter => Key.Enter,
        VirtualKey.Escape => Key.Escape,
        VirtualKey.Back => Key.Back,
        VirtualKey.Delete => Key.Delete,
        VirtualKey.Tab => Key.Tab,
        VirtualKey.A => Key.A,
        VirtualKey.B => Key.B,
        VirtualKey.C => Key.C,
        VirtualKey.E => Key.E,
        VirtualKey.K => Key.K,
        VirtualKey.P => Key.P,
        VirtualKey.Q => Key.Q,
        VirtualKey.V => Key.V,
        VirtualKey.W => Key.W,
        VirtualKey.X => Key.X,
        VirtualKey.Z => Key.Z,
        (VirtualKey)191 => Key.Slash,  // VK_OEM_2
        (VirtualKey)111 => Key.Slash,  // numpad /
        (VirtualKey)188 => Key.Comma,  // VK_OEM_COMMA
        _ => Key.Other,
    };

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var started = Stopwatch.GetTimestamp();
        var mods = CurrentMods();
        if (SheetOpen && HandleSheetKey(e.Key, mods))
        {
            e.Handled = true;
            return;
        }
        if (_controller.HandleKeyDown(MapKey(e.Key), (int)e.Key, mods)) e.Handled = true;
        KeyHandled?.Invoke(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>Drives a key through the palette exactly as a real key press would (E2E driver; no injected input).</summary>
    public bool SimulateKey(VirtualKey key, Mods mods)
    {
        if (SheetOpen && HandleSheetKey(key, mods)) return true;
        return _controller.HandleKeyDown(MapKey(key), (int)key, mods);
    }

    // MARK: List

    public void ReloadList()
    {
        _highlightedRow = _controller.Model.SelectedEntryIndex ?? -1;
        List.ItemsSource = null;
        List.ItemsSource = _controller.Model.Entries;
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        args.Handled = true;
        if (args.InRecycleQueue) return;
        if (args.ItemContainer.ContentTemplateRoot is not PaletteRow row) return;
        var index = args.ItemIndex;
        var entries = _controller.Model.Entries;
        if (index < 0 || index >= entries.Count) return;
        var entry = entries[index];
        row.Index = index;
        row.Configure(entry, HighlightFor(index), entry.Clip is { } clip && clip.Id == _recentlyActed);
    }

    private RowHighlight HighlightFor(int row)
    {
        if (row != _controller.Model.SelectedEntryIndex) return RowHighlight.None;
        return _controller.Model.ListFocused ? RowHighlight.Emphasized : RowHighlight.Idle;
    }

    private PaletteRow? RowAt(int index) =>
        index < 0 ? null : (List.ContainerFromIndex(index) as ListViewItem)?.ContentTemplateRoot as PaletteRow;

    /// <summary>Re-styles only the previously and newly selected rows.</summary>
    public void RefreshHighlight()
    {
        var newRow = _controller.Model.SelectedEntryIndex ?? -1;
        RowAt(_highlightedRow)?.SetHighlight(HighlightFor(_highlightedRow));
        _highlightedRow = newRow;
        RowAt(newRow)?.SetHighlight(HighlightFor(newRow));
    }

    private void ReconfigureVisibleRows()
    {
        if (List.ItemsPanelRoot is not ItemsStackPanel panel) return;
        var entries = _controller.Model.Entries;
        for (var i = Math.Max(0, panel.FirstCacheIndex); i <= panel.LastCacheIndex && i < entries.Count; i++)
        {
            if (RowAt(i) is { } row)
                row.Configure(entries[i], HighlightFor(i), entries[i].Clip is { } c && c.Id == _recentlyActed);
        }
    }

    public void SetRecentlyActed(string? itemId)
    {
        if (_recentlyActed == itemId) return;
        _recentlyActed = itemId;
        ReconfigureVisibleRows();
    }

    private ScrollViewer? Scroller => _listScroll ??= FindScrollViewer(List);

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }

    private static double RowTop(int row) => ListPadTop + row * RowHeight;

    public bool IsRowFullyVisible(int row)
    {
        if (Scroller is not { } sv || row < 0) return true;
        var top = RowTop(row);
        var offset = sv.VerticalOffset;
        var height = sv.ViewportHeight > 0 ? sv.ViewportHeight : List.ActualHeight;
        return top >= offset - 0.5 && top + RowHeight <= offset + height + 0.5;
    }

    /// <summary>Scrolls the minimum distance to show the row; moving up onto the first row under a header also shows the header; the first row scrolls fully to the top.</summary>
    public void Reveal(int row, bool movingUp)
    {
        if (Scroller is not { } sv || row < 0) return;
        var model = _controller.Model;
        if (model.SelectableRows.Count > 0 && model.SelectableRows[0] == row)
        {
            ScrollTo(0);
            return;
        }
        var top = RowTop(row);
        var bottom = top + RowHeight;
        if (movingUp && row > 0 && model.Entries[row - 1].Kind == EntryKind.Section) top -= RowHeight;
        var offset = sv.VerticalOffset;
        var height = sv.ViewportHeight > 0 ? sv.ViewportHeight : List.ActualHeight;
        if (top < offset) ScrollTo(top);
        else if (bottom > offset + height) ScrollTo(bottom - height);
    }

    private void ScrollTo(double y)
    {
        if (Scroller is not { } sv) return;
        sv.ChangeView(null, Math.Max(0, y), null, disableAnimation: true);
        // Make the new offset (and realized rows) current now, so the next key press sees it.
        sv.UpdateLayout();
    }

    public void ScrollToTop() => ScrollTo(0);

    public void ScrollToEnd()
    {
        var count = _controller.Model.Entries.Count;
        ScrollTo(RowTop(count) + ListPadTop);
    }

    public double ScrollOffset
    {
        get => Scroller?.VerticalOffset ?? 0;
        set => ScrollTo(value);
    }

    private void OnRowClicked(PaletteRow row, bool doubleClick)
    {
        if (row.XamlRoot != Root.XamlRoot) return;
        _controller.ClickRow(row.Index, doubleClick);
        FocusSearch(false);
    }

    private void OnRowContext(PaletteRow row, FrameworkElement anchor, Windows.Foundation.Point point)
    {
        if (row.XamlRoot != Root.XamlRoot || SheetOpen) return;
        _controller.ClickRow(row.Index, false);
        if (_controller.Model.SelectedEntry is { } entry)
            PaletteMenus.ForEntry(entry, _controller, this)?.ShowAt(anchor, new FlyoutShowOptions { Position = point });
    }

    // MARK: Search box

    public string SearchText
    {
        get => SearchBox.Text;
        set
        {
            if (SearchBox.Text == value) return;
            _suppressTextChanged = true;
            SearchBox.Text = value;
            _suppressTextChanged = false;
        }
    }

    public bool SearchHasFocus => SearchBox.FocusState != FocusState.Unfocused;

    public bool SearchHasSelectedText => SearchBox.SelectionLength > 0;

    public void FocusSearch(bool selectAll)
    {
        if (SheetOpen) return;
        if (SearchBox.FocusState == FocusState.Unfocused) SearchBox.Focus(FocusState.Programmatic);
        if (selectAll) SearchBox.SelectAll();
        else SearchBox.Select(SearchBox.Text.Length, 0);
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextChanged) return;
        _controller.SearchTextChanged(SearchBox.Text);
    }

    // MARK: Chrome

    public void RefreshChrome(ChromeState state)
    {
        BackButton.Visibility = state.Bookmarks ? Visibility.Visible : Visibility.Collapsed;
        SearchIcon.Visibility = state.Bookmarks ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.PlaceholderText = state.Placeholder;
        FilterTitle.Text = state.FilterTitle;
        FilterGlyph.Glyph = state.FilterGlyph;
        FilterChip.Style = state.FilterEmphasized ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
        FilterChip.CornerRadius = new CornerRadius(16);

        EmptyView.Visibility = state.Empty ? Visibility.Visible : Visibility.Collapsed;
        List.Visibility = state.Empty ? Visibility.Collapsed : Visibility.Visible;
        MidLine.Visibility = List.Visibility;
        Detail.Visibility = List.Visibility;
        EmptyTitle.Text = state.EmptyTitle;
        EmptyGlyph.Glyph = state.EmptyGlyph;

        LeftSegments.Children.Clear();
        LeftSegments.Children.Add(Segment(state.SourceTitle, ["Ctrl", "B"], _controller.ToggleSource));
        RightSegments.Children.Clear();
        if (state.Primary is { } primary) RightSegments.Children.Add(Segment(primary, ["↵"], () => _controller.ActivatePrimary()));
        if (state.Secondary is { } secondary) RightSegments.Children.Add(Segment(secondary, ["Ctrl", "↵"], () => _controller.ActivatePrimary(secondary: true)));
        if (state.ShowActions) RightSegments.Children.Add(Segment("Actions", ["Ctrl", "K"], _controller.ShowActionsMenu));
        RightPill.Visibility = RightSegments.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A footer segment: title plus keycaps, clickable.</summary>
    private static Button Segment(string title, string[] keys, Action handler)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        foreach (var key in keys) panel.Children.Add(Keycap(key));
        var button = new Button
        {
            Content = panel,
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Padding = new Thickness(10, 3, 8, 3),
            CornerRadius = new CornerRadius(12),
            IsTabStop = false,
            AllowFocusOnInteraction = false,
        };
        button.Click += (_, _) => handler();
        return button;
    }

    public static Border Keycap(string key) => new()
    {
        Style = (Style)Application.Current.Resources["KeycapBorder"],
        Child = new TextBlock { Text = key, Style = (Style)Application.Current.Resources["KeycapText"] },
    };

    private void OnBackClicked(object sender, RoutedEventArgs e) => _controller.SetSource(PaletteSource.History);

    private void OnSettingsClicked(object sender, RoutedEventArgs e) => _controller.OnShowSettings?.Invoke();

    private void OnFilterClicked(object sender, RoutedEventArgs e) => ShowFilterMenu();

    public void ShowFilterMenu() =>
        PaletteMenus.Filter(_controller, this).ShowAt(FilterChip, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });

    public FrameworkElement FilterAnchor => FilterChip;

    public void ShowActionsMenu(PaletteEntry entry, int row)
    {
        if (PaletteMenus.ForEntry(entry, _controller, this) is not { } menu) return;
        var offset = Scroller?.VerticalOffset ?? 0;
        var y = RowTop(row) - offset + RowHeight + 2;
        menu.ShowAt(List, new FlyoutShowOptions { Position = new Windows.Foundation.Point(24, y) });
    }

    // MARK: Toast

    public void ShowToast(ActionKind kind)
    {
        ToastText.Text = kind.Label();
        (ToastGlyph.Glyph, ToastGlyph.Foreground) = kind switch
        {
            ActionKind.Copied or ActionKind.Pasted => ("", Brush("SystemFillColorSuccessBrush")),
            ActionKind.Bookmarked => ("", Brush("AccentTextFillColorPrimaryBrush")),
            ActionKind.Pinned => ("", Brush("SystemFillColorCautionBrush")),
            ActionKind.Unpinned => ("", Brush("TextFillColorSecondaryBrush")),
            _ => ("", Brush("TextFillColorSecondaryBrush")),
        };
        Toast.OpacityTransition ??= new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        Toast.Opacity = 1;
        _toastTimer?.Dispose();
        _toastTimer = _ui.Delay(TimeSpan.FromMilliseconds(1400), () => Toast.Opacity = 0);
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    // MARK: Detail

    public void ShowDetailPlaceholder(string glyph, string title)
    {
        DetailPlaceholderGlyph.Glyph = glyph;
        DetailPlaceholderTitle.Text = title;
        DetailPlaceholder.Visibility = Visibility.Visible;
        TextScroll.Visibility = ImageScroll.Visibility = LinkScroll.Visibility = Visibility.Collapsed;
        InfoStack.Children.Clear();
        SetInfoVisible(false);
    }

    private void SetInfoVisible(bool visible)
    {
        foreach (var child in Detail.Children)
        {
            if (child == DetailPlaceholder) continue;
            ((UIElement)child).Opacity = visible ? 1 : 0;
        }
    }

    /// <summary>Cheap state while the selection is still moving: the row text and its type, nothing decoded.</summary>
    public void ShowDetailPending(string title, string previewText, Category category)
    {
        DetailPlaceholder.Visibility = Visibility.Collapsed;
        SetInfoVisible(true);
        ShowText(previewText.Length == 0 ? title : previewText);
        InfoStack.Children.Clear();
        InfoStack.Children.Add(Header("Information"));
        InfoStack.Children.Add(InfoRow("Content type", category.Label()));
    }

    private const int MaxPreviewCharacters = 10_000;

    private void ShowText(string text)
    {
        TextScroll.Visibility = Visibility.Visible;
        ImageScroll.Visibility = LinkScroll.Visibility = Visibility.Collapsed;
        var display = text.Length > MaxPreviewCharacters ? text[..MaxPreviewCharacters] + "\n\n…" : text;
        if (TextPreview.Text != display)
        {
            TextPreview.Text = display;
            TextScroll.ChangeView(null, 0, null, true);
        }
    }

    public void ShowDetail(DetailContent content, int generation)
    {
        DetailPlaceholder.Visibility = Visibility.Collapsed;
        SetInfoVisible(true);
        ShowText(content.Text);
        InfoStack.Children.Clear();
        InfoStack.Children.Add(Header("Information"));
        InfoStack.Children.Add(AppRow("Source", content.AppId, content.AppName));
        InfoStack.Children.Add(InfoRow("Content type", content.Category.Label()));
        if (content.LinkUrl is { } url) InfoStack.Children.Add(LinkRow("Address", url));
        if (content.FolderName is { } folder) InfoStack.Children.Add(InfoRow("Folder", folder));
        InfoStack.Children.Add(InfoRow("Characters", content.CharCount.ToString("N0", CultureInfo.CurrentCulture)));
        InfoStack.Children.Add(InfoRow("Words", content.WordCount.ToString("N0", CultureInfo.CurrentCulture)));
        if (content.CopyCount is { } copies) InfoStack.Children.Add(InfoRow("Copies", copies.ToString("N0", CultureInfo.CurrentCulture)));
        if (content.PasteCount is { } pastes) InfoStack.Children.Add(InfoRow("Pastes", pastes.ToString("N0", CultureInfo.CurrentCulture)));
        if (content.BookmarkedAt is { } at) InfoStack.Children.Add(InfoRow("Bookmarked", at.ToString("g", CultureInfo.CurrentCulture)));
        if (content.Events.Count > 0)
        {
            var header = Header("Activity");
            header.Margin = new Thickness(0, 14, 0, 6);
            InfoStack.Children.Add(header);
            foreach (var e in content.Events.Take(50)) InfoStack.Children.Add(ActivityRow(e));
        }

        if (content.LoadImage is { } load)
        {
            _ = ShowImageAsync(load, generation, content.ImageKey);
        }
        else if (content.LinkUrl is { } link && _prefs.LoadLinkPreviews)
        {
            _ = ShowLinkPreviewAsync(link, content.Text, generation);
        }
    }

    private async Task ShowImageAsync(Func<byte[]?> load, int generation, string? cacheKey)
    {
        try
        {
            var width = PreviewDecodeWidth();
            var key = cacheKey is null ? null : $"{cacheKey}:{width}";
            SoftwareBitmapSource? bitmap = key is null ? null : CachedImage(key);
            if (bitmap is null)
            {
                // The blob load itself stays on the UI thread (the store is not thread-safe),
                // but the cache above means it usually never happens at all.
                if (load() is not { } data) return;
                bitmap = await Decode(data, width);
                if (bitmap is not null && key is not null) CacheImage(key, bitmap);
            }
            if (bitmap is null || !_controller.IsCurrentDetail(generation)) return;
            ImagePreview.Source = bitmap;
            TextScroll.Visibility = LinkScroll.Visibility = Visibility.Collapsed;
            ImageScroll.Visibility = Visibility.Visible;
            ImageScroll.ChangeView(null, 0, null, true);
        }
        catch (Exception ex)
        {
            Log.Debug("palette.preview", "image preview load failed", ("errorType", ex.GetType().Name), ("hresult", ex.HResult));
        }
    }

    // Decoded-preview cache: decoding a multi-MB screenshot is the expensive part, so
    // re-selecting a clip (or scrolling back and forth) must not decode again. Small
    // FIFO eviction; entries are display-sized, roughly a megabyte each.
    private static readonly Dictionary<string, SoftwareBitmapSource> ImageCache = new();
    private static readonly Queue<string> ImageCacheOrder = new();
    private const int ImageCacheSize = 24;

    private static SoftwareBitmapSource? CachedImage(string key)
    {
        lock (ImageCache) return ImageCache.GetValueOrDefault(key);
    }

    private static void CacheImage(string key, SoftwareBitmapSource bitmap)
    {
        lock (ImageCache)
        {
            if (ImageCache.ContainsKey(key)) return;
            ImageCache[key] = bitmap;
            ImageCacheOrder.Enqueue(key);
            while (ImageCacheOrder.Count > ImageCacheSize)
            {
                var evicted = ImageCacheOrder.Dequeue();
                ImageCache.Remove(evicted);
            }
        }
    }

    /// <summary>Decode width for the detail pane: the pane's pixel width at the current DPI, never upscaled.</summary>
    private int PreviewDecodeWidth()
    {
        var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        var logical = Detail.ActualWidth - 28;
        if (logical < 100) logical = 380;
        return Math.Max(100, (int)(logical * scale));
    }

    /// <summary>
    /// Decodes entirely off the UI thread and scaled down at decode time (the Files app's
    /// SoftwareBitmap pipeline): BitmapImage.SetSourceAsync contends on the UI thread under
    /// load, and decoding a full-size screenshot just to show it 400 px wide is the cost
    /// this avoids. Only the final GPU upload happens here.
    /// </summary>
    private static async Task<SoftwareBitmapSource?> Decode(byte[] data, int maxPixelWidth)
    {
        var software = await Task.Run(async () =>
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(data.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var transform = new BitmapTransform();
            if (decoder.PixelWidth > maxPixelWidth)
            {
                transform.ScaledWidth = (uint)maxPixelWidth;
                transform.ScaledHeight = Math.Max(1, decoder.PixelHeight * (uint)maxPixelWidth / decoder.PixelWidth);
            }
            return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        });
        var source = new SoftwareBitmapSource();
        await source.SetBitmapAsync(software);
        software.Dispose();
        return source;
    }

    private Uri? _currentLink;

    private async Task ShowLinkPreviewAsync(Uri url, string fallbackTitle, int generation)
    {
        try
        {
            var preview = await LinkPreviewService.Fetch(url);
            if (preview is null || !_controller.IsCurrentDetail(generation)) return;
            _currentLink = url;
            LinkTitle.Text = preview.Title ?? fallbackTitle;
            LinkDetail.Text = preview.Description ?? "";
            LinkDetail.Visibility = preview.Description is null ? Visibility.Collapsed : Visibility.Visible;
            LinkUrl.Content = url.ToString();
            var linkWidth = PreviewDecodeWidth();
            SoftwareBitmapSource? linkBitmap = null;
            if (preview.Image is { } image)
            {
                var key = $"link:{url}:{linkWidth}";
                linkBitmap = CachedImage(key);
                if (linkBitmap is null && (linkBitmap = await Decode(image, linkWidth)) is not null) CacheImage(key, linkBitmap);
            }
            LinkImage.Source = linkBitmap;
            LinkImageFrame.Visibility = LinkImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
            if (!_controller.IsCurrentDetail(generation)) return;
            TextScroll.Visibility = ImageScroll.Visibility = Visibility.Collapsed;
            LinkScroll.Visibility = Visibility.Visible;
            LinkScroll.ChangeView(null, 0, null, true);
        }
        catch (Exception ex)
        {
            Log.Debug("palette.preview", "link preview display failed", ("errorType", ex.GetType().Name), ("hresult", ex.HResult));
        }
    }

    private void OnLinkTapped(object sender, TappedRoutedEventArgs e) => OpenUrl(_currentLink);

    private void OnLinkUrlClicked(object sender, RoutedEventArgs e) => OpenUrl(_currentLink);

    private void OpenUrl(Uri? url)
    {
        if (url is null) return;
        HideRequested?.Invoke();
        try { Process.Start(new ProcessStartInfo(url.ToString()) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warning("palette.link", "link could not be opened in the browser", ("errorType", ex.GetType().Name), ("hresult", ex.HResult)); }
    }

    private static TextBlock Header(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["InfoHeader"] };

    private static StackPanel RowPanel(string label)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.Resources["InfoLabel"] });
        return panel;
    }

    private static StackPanel InfoRow(string label, string value)
    {
        var panel = RowPanel(label);
        panel.Children.Add(new TextBlock { Text = value, Style = (Style)Application.Current.Resources["InfoValue"], MaxWidth = 280 });
        return panel;
    }

    private static StackPanel AppRow(string label, string? appId, string name)
    {
        var panel = RowPanel(label);
        if (AppIcons.Get(appId) is { } icon) panel.Children.Add(new Image { Source = icon, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
        else panel.Children.Add(new FontIcon { Glyph = "", FontSize = 13, FontFamily = (FontFamily)Application.Current.Resources["IconFont"] });
        panel.Children.Add(new TextBlock { Text = name, Style = (Style)Application.Current.Resources["InfoValue"], MaxWidth = 250 });
        return panel;
    }

    private StackPanel LinkRow(string label, Uri url)
    {
        var panel = RowPanel(label);
        var link = new HyperlinkButton { Content = new TextBlock { Text = url.ToString(), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 270, FontSize = 12.5 }, Padding = new Thickness(0), IsTabStop = false };
        link.Click += (_, _) => OpenUrl(url);
        panel.Children.Add(link);
        return panel;
    }

    private static StackPanel ActivityRow(ActivityEvent e)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new FontIcon
        {
            Glyph = e.Kind == EventKind.Pasted ? "" : "",
            FontSize = 11,
            FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
            Foreground = Brush("TextFillColorSecondaryBrush"),
        });
        panel.Children.Add(new TextBlock { Text = e.Kind == EventKind.Pasted ? "Pasted" : "Copied", FontSize = 12.5, Width = 50 });
        if (AppIcons.Get(e.AppId) is { } icon) panel.Children.Add(new Image { Source = icon, Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = ActivityDate(e.Date), FontSize = 12, Foreground = Brush("TextFillColorSecondaryBrush") });
        return panel;
    }

    public static string ActivityDate(DateTime date)
    {
        var culture = CultureInfo.CurrentCulture;
        var today = DateTime.Today;
        var time = date.ToString("t", culture);
        if (date.Date == today) return "Today, " + time;
        if (date.Date == today.AddDays(-1)) return "Yesterday, " + time;
        return date.ToString("d MMM yyyy", culture) + ", " + time;
    }

    // MARK: Sheets

    public bool SheetOpen => SheetHost.Visibility == Visibility.Visible;

    public void PresentEditSheet(string text, Action<string> onSave)
    {
        _sheetIsEdit = true;
        SheetTitle.Text = "Edit Content";
        SheetConfirm.Content = "Save";
        ToolTipService.SetToolTip(SheetConfirm, "Save (Enter) · New line (Shift+Enter)");
        SheetCard.Width = 480;
        SheetField.AcceptsReturn = true;
        SheetField.TextWrapping = TextWrapping.Wrap;
        SheetField.Height = 220;
        SheetField.FontFamily = (FontFamily)Application.Current.Resources["MonoFont"];
        SheetField.FontSize = 12.5;
        SheetField.PlaceholderText = "";
        ScrollViewer.SetVerticalScrollBarVisibility(SheetField, ScrollBarVisibility.Auto);
        Present(text, onSave);
    }

    public void PresentFolderSheet(bool rename, string name, Action<string> onConfirm)
    {
        _sheetIsEdit = false;
        SheetTitle.Text = rename ? "Rename Folder" : "New Folder";
        SheetConfirm.Content = rename ? "Rename" : "Create";
        ToolTipService.SetToolTip(SheetConfirm, $"{SheetConfirm.Content} (Enter)");
        SheetCard.Width = 360;
        SheetField.AcceptsReturn = false;
        SheetField.TextWrapping = TextWrapping.NoWrap;
        SheetField.Height = double.NaN;
        SheetField.FontFamily = FontFamily.XamlAutoFontFamily;
        SheetField.FontSize = 14;
        SheetField.PlaceholderText = "Folder name";
        Present(name, onConfirm);
    }

    private void Present(string text, Action<string> onConfirm)
    {
        _sheetConfirm = onConfirm;
        SheetField.Text = text;
        SheetHost.Visibility = Visibility.Visible;
        SheetField.Focus(FocusState.Programmatic);
        SheetField.SelectAll();
    }

    public void DismissSheet()
    {
        if (!SheetOpen) return;
        SheetHost.Visibility = Visibility.Collapsed;
        _sheetConfirm = null;
        FocusSearch(false);
    }

    private void ConfirmSheet()
    {
        var confirm = _sheetConfirm;
        var value = SheetField.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        DismissSheet();
        confirm?.Invoke(value);
    }

    /// <summary>Esc cancels; Enter / Ctrl+Enter confirms; Shift+Enter inserts a new line in the editor.</summary>
    private bool HandleSheetKey(VirtualKey key, Mods mods)
    {
        mods &= Mods.Ctrl | Mods.Alt | Mods.Shift;
        switch (key)
        {
            case VirtualKey.Escape:
                DismissSheet();
                return true;
            case VirtualKey.Enter when mods is Mods.None or Mods.Ctrl:
                ConfirmSheet();
                return true;
            case VirtualKey.Enter when mods == Mods.Shift && _sheetIsEdit:
                var at = SheetField.SelectionStart;
                SheetField.Text = SheetField.Text.Remove(at, SheetField.SelectionLength).Insert(at, "\r");
                SheetField.Select(at + 1, 0);
                return true;
            default:
                return false;
        }
    }

    private void OnSheetDimTapped(object sender, TappedRoutedEventArgs e) => DismissSheet();
    private void OnSheetCancel(object sender, RoutedEventArgs e) => DismissSheet();
    private void OnSheetConfirm(object sender, RoutedEventArgs e) => ConfirmSheet();

    // MARK: E2E helpers

    /// <summary>How many row containers exist (proves virtualization in tests).</summary>
    public int RealizedRowCount => List.ItemsPanelRoot?.Children.Count ?? -1;

    public bool IsSelectedRowVisible =>
        _controller.Model.SelectedEntryIndex is not { } row || IsRowFullyVisible(row);

    public SizeInt32 WindowSize => AppWindow.Size;

    public string DetailText => TextPreview.Text;

    public FrameworkElement RootElement => Root;

    public int InfoRowCount => InfoStack.Children.Count;

    /// <summary>Types into the search box the way a user would (E2E).</summary>
    public void TypeSearch(string text) => SearchBox.Text = text;
}
