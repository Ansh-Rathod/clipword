using Clipword.Core;
using Clipword.Core.Win32;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace Clipword;

public enum SettingsSection { General, Storage, Ignore, Advanced }

/// <summary>Port of the Mac settings window: General, Storage, Ignore and Advanced panes, as Windows 11 Settings-style cards.</summary>
public sealed partial class SettingsWindow : Window
{
    private readonly Prefs _prefs;
    private readonly HistoryStore _store;
    private readonly Func<Hotkey?, bool> _registerHotkey;
    private readonly WindowCloak _cloak;
    private SettingsSection _section;
    private IgnoreTab _ignoreTab = IgnoreTab.Apps;
    private Action<VirtualKey, Mods>? _recording;

    private enum IgnoreTab { Apps, Types, Regex }

    public SettingsWindow(Prefs prefs, HistoryStore store, Func<Hotkey?, bool> registerHotkey)
    {
        _prefs = prefs;
        _store = store;
        _registerHotkey = registerHotkey;
        InitializeComponent();
        _cloak = new WindowCloak(this);
        AppWindow.Closing += (_, _) => _cloak.PrepareForClose();
        Closed += (_, _) => _cloak.PrepareForClose();
        SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Clipword.ico"));
        var scale = Native.GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96.0;
        var width = (int)(760 * scale);
        var height = (int)(620 * scale);
        AppWindow.Resize(new SizeInt32(width, height));
        CenterOnCursorMonitor(width, height);
        Content.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown), true);
        Nav.SelectedItem = Nav.MenuItems[0];
    }

    private void CenterOnCursorMonitor(int width, int height)
    {
        Native.GetCursorPos(out var cursor);
        const uint MONITOR_DEFAULTTONEAREST = 2;
        var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(Native.MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST), ref info);
        var work = info.rcWork;
        var x = work.Left + (work.Right - work.Left - width) / 2;
        var y = work.Top + (work.Bottom - work.Top - height) / 2;
        AppWindow.Move(new PointInt32(
            Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width)),
            Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height))));
    }

    public void Show(SettingsSection? section)
    {
        if (section is { } s) Select(s);
        _cloak.PrepareForShow();
        Activate();
        Native.SetForegroundWindow(WindowNative.GetWindowHandle(this));
        // Open with no control focused, so a stray key can't change a setting.
        Nav.Focus(FocusState.Programmatic);
    }

    public FrameworkElement RootElement => (FrameworkElement)Content;

    public void Select(SettingsSection section) => Nav.SelectedItem = Nav.MenuItems[(int)section];

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item)
        {
            _section = Enum.Parse<SettingsSection>((string)item.Tag, ignoreCase: true);
            Render();
        }
    }

    private void Render(bool scrollToTop = true)
    {
        StopRecording();
        Page.Children.Clear();
        var title = new TextBlock { Text = _section.ToString(), Style = (Style)Application.Current.Resources["TitleTextBlockStyle"], Margin = new Thickness(0, 12, 0, 4) };
        Page.Children.Add(title);
        switch (_section)
        {
            case SettingsSection.General: General(); break;
            case SettingsSection.Storage: Storage(); break;
            case SettingsSection.Ignore: Ignore(); break;
            default: Advanced(); break;
        }
        if (scrollToTop) PageScroll.ChangeView(null, 0, null, true);
    }

    // MARK: Building blocks

    private void Section(string text) => Page.Children.Add(new TextBlock { Text = text, Style = (Style)Application.Current.Resources["SettingsSection"] });

    private (Grid card, TextBlock? description) Card(string header, string? description, FrameworkElement? control, string? glyph = null)
    {
        var grid = new Grid { Style = (Style)Application.Current.Resources["SettingsCard"], ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (glyph is not null) grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        text.Children.Add(new TextBlock { Text = header, TextWrapping = TextWrapping.Wrap });
        TextBlock? desc = null;
        if (description is not null)
        {
            desc = new TextBlock { Text = description, Style = (Style)Application.Current.Resources["SettingsDescription"] };
            text.Children.Add(desc);
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (control is not null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 2);
            grid.Children.Add(control);
        }
        Page.Children.Add(grid);
        return (grid, desc);
    }

    private void Toggle(string header, string? description, Func<bool> get, Action<bool> set, string? glyph = null)
    {
        var toggle = new ToggleSwitch { IsOn = get(), OnContent = "On", OffContent = "Off", MinWidth = 0, IsTabStop = true };
        toggle.Toggled += (_, _) => set(toggle.IsOn);
        AutomationName(toggle, header);
        Card(header, description, toggle, glyph);
    }

    private TextBlock? Choice<T>(string header, string? description, IReadOnlyList<T> values, Func<T, string> label, Func<T> get, Action<T> set, string? glyph = null)
    {
        var combo = new ComboBox { MinWidth = 180 };
        foreach (var value in values) combo.Items.Add(label(value));
        combo.SelectedIndex = Math.Max(0, values.ToList().IndexOf(get()));
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) set(values[combo.SelectedIndex]); };
        AutomationName(combo, header);
        var (_, desc) = Card(header, description, combo, glyph);
        return desc;
    }

    private static void AutomationName(DependencyObject element, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    // MARK: General

    private void General()
    {
        Section("Startup");
        Toggle("Launch at login", "Start Clipword in the tray when you sign in", () => _prefs.LaunchAtLogin, v => _prefs.LaunchAtLogin = v, "");

        Section("Window");
        Choice("Open at", "Where the palette appears", Enum.GetValues<PopupPosition>(), p => p.Label(), () => _prefs.PopupPosition, v => _prefs.PopupPosition = v, "");
        Choice("Material", "Mica tints with your wallpaper; Acrylic is see-through glass", Enum.GetValues<WindowBackdrop>(), b => b.ToString(), () => _prefs.WindowBackdrop, v => _prefs.WindowBackdrop = v, "");
        var slider = new Slider { Minimum = 0, Maximum = 1, StepFrequency = 0.05, Value = _prefs.PaletteOpacity, Width = 180, IsThumbToolTipEnabled = false };
        slider.ValueChanged += (_, e) => _prefs.PaletteOpacity = e.NewValue;
        AutomationName(slider, "Background opacity");
        var opacity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        opacity.Children.Add(new FontIcon { Glyph = "", FontSize = 14 });
        opacity.Children.Add(slider);
        opacity.Children.Add(new FontIcon { Glyph = "", FontSize = 14 });
        Card("Background opacity", "Lower is more see-through", opacity, "");

        Section("Shortcuts");
        Card("Open Clipword", "Click the field, then press a new shortcut", ShortcutRecorder(), "");
        var reference = new StackPanel { Spacing = 0 };
        void BuildShortcuts()
        {
            reference.Children.Clear();
            var paste = _prefs.PasteAutomatically;
            (string, string[])[] rows =
            [
                ("Search clips and bookmarks", ["Type"]),
                ("Move through the list", ["↑", "↓"]),
                (paste ? "Paste selected item" : "Copy selected item", ["↵"]),
                (paste ? "Copy selected item" : "Paste selected item", ["Ctrl", "↵"]),
                ("Paste or copy without formatting", ["Shift", "↵"]),
                ("Toggle bookmarks / recent", ["Ctrl", "B"]),
                ("Item actions menu", ["Ctrl", "K"]),
                ("Copy selected item", ["Ctrl", "C"]),
                ("Edit selected item", ["Ctrl", "E"]),
                ("Add to paste stack", ["Ctrl", "Shift", "V"]),
                ("Bookmark selected item", ["Alt", "B"]),
                ("Pin selected item", ["Alt", "P"]),
                ("Delete selected item", ["Ctrl", "Backspace"]),
                ("Focus search", ["Ctrl", "/"]),
                ("Jump to first / last item", ["Home", "End"]),
                ("Page up / down", ["PgUp", "PgDn"]),
                ("Settings", ["Ctrl", ","]),
                ("Clear search, filter, then hide", ["Esc"]),
            ];
            foreach (var (label, keys) in rows)
            {
                var row = new Grid { Padding = new Thickness(0, 6, 0, 6) };
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                var caps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
                foreach (var key in keys) caps.Children.Add(PaletteWindow.Keycap(key));
                row.Children.Add(caps);
                reference.Children.Add(row);
            }
        }
        BuildShortcuts();
        var expander = new Expander
        {
            Header = "Keyboard shortcuts in the palette",
            Content = reference,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = true,
            Margin = new Thickness(0, 0, 0, 3),
        };
        Page.Children.Add(expander);

        Section("Search");
        Choice("Search mode", "Mixed tries exact, then regex, then fuzzy", Enum.GetValues<SearchMode>(), m => m.Label(), () => _prefs.SearchMode, v => _prefs.SearchMode = v, "");

        Section("Paste");
        TextBlock? returnKeyDescription = null;
        returnKeyDescription = Choice("Return key",
            _prefs.PasteAutomatically ? "Ctrl+Return copies instead" : "Ctrl+Return pastes instead",
            [true, false], v => v ? "Paste where you were working" : "Copy to clipboard",
            () => _prefs.PasteAutomatically, v =>
            {
                _prefs.PasteAutomatically = v;
                if (returnKeyDescription is not null)
                    returnKeyDescription.Text = v ? "Ctrl+Return copies instead" : "Ctrl+Return pastes instead";
                BuildShortcuts();
            }, "");
        Toggle("Paste without formatting by default", null, () => _prefs.PasteWithoutFormatting, v => _prefs.PasteWithoutFormatting = v, "");
    }

    private FrameworkElement ShortcutRecorder()
    {
        var caps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var status = new TextBlock { Style = (Style)Application.Current.Resources["SettingsDescription"], HorizontalAlignment = HorizontalAlignment.Right };
        var button = new Button { Content = caps, MinWidth = 160, MinHeight = 32 };
        AutomationName(button, "Open Clipword shortcut");
        void ShowCurrent()
        {
            caps.Children.Clear();
            if (Hotkey.Parse(_prefs.OpenShortcut) is { } hotkey)
                foreach (var part in hotkey.Parts()) caps.Children.Add(PaletteWindow.Keycap(part));
            else
                caps.Children.Add(new TextBlock { Text = "None" });
        }
        ShowCurrent();
        button.Click += (_, _) =>
        {
            caps.Children.Clear();
            caps.Children.Add(new TextBlock { Text = "Press a shortcut…" });
            status.Text = "Esc cancels · Backspace clears";
            _recording = (key, mods) =>
            {
                if (key == VirtualKey.Escape) { StopRecording(); ShowCurrent(); status.Text = ""; return; }
                if (key == VirtualKey.Back && mods == Mods.None)
                {
                    StopRecording();
                    _prefs.OpenShortcut = "";
                    _registerHotkey(null);
                    ShowCurrent();
                    status.Text = "No shortcut";
                    return;
                }
                if (key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows
                    or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.LeftShift or VirtualKey.RightShift or VirtualKey.LeftMenu or VirtualKey.RightMenu)
                    return;
                if (mods == Mods.None || mods == Mods.Shift) { status.Text = "Include Ctrl, Alt or Win"; return; }
                var hotkey = new Hotkey(mods, (int)key);
                StopRecording();
                var previous = _prefs.OpenShortcut;
                if (_registerHotkey(hotkey))
                {
                    _prefs.OpenShortcut = hotkey.ToString();
                    status.Text = "";
                }
                else
                {
                    _registerHotkey(Hotkey.Parse(previous));
                    status.Text = $"{hotkey} is used by another app";
                }
                ShowCurrent();
            };
        };
        var panel = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(button);
        panel.Children.Add(status);
        return panel;
    }

    private void StopRecording() => _recording = null;

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var mods = Mods.None;
        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        if (Down(VirtualKey.Control)) mods |= Mods.Ctrl;
        if (Down(VirtualKey.Menu)) mods |= Mods.Alt;
        if (Down(VirtualKey.Shift)) mods |= Mods.Shift;
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) mods |= Mods.Win;
        if (_recording is { } record)
        {
            e.Handled = true;
            record(e.Key, mods);
            return;
        }
        if (e.Key == VirtualKey.W && mods == Mods.Ctrl || e.Key == VirtualKey.Escape && mods == Mods.None)
        {
            e.Handled = true;
            Close();
        }
    }

    // MARK: Storage

    private void Storage()
    {
        Section("Content types");
        Toggle("Save text", null, () => _prefs.SaveText, v => _prefs.SaveText = v, "");
        Toggle("Save images", null, () => _prefs.SaveImages, v => _prefs.SaveImages = v, "");
        Toggle("Save files", null, () => _prefs.SaveFiles, v => _prefs.SaveFiles = v, "");

        Section("Link previews");
        Toggle("Load link previews", "Fetch the page title and image when you view a copied link", () => _prefs.LoadLinkPreviews, v => _prefs.LoadLinkPreviews = v, "");
        var size = new TextBlock { Text = LinkPreviewService.FormatBytes(LinkPreviewService.CacheBytes()), Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] };
        Card("Preview cache", null, size, "");
        var clear = new Button { Content = "Clear" };
        clear.Click += (_, _) => { LinkPreviewService.ClearCache(); size.Text = LinkPreviewService.FormatBytes(LinkPreviewService.CacheBytes()); };
        Card("Clear preview cache", null, clear, "");

        Section("History");
        Choice("History size", "Pinned items are always kept", PrefLabels.HistorySizePresets, PrefLabels.HistorySizeLabel, () => _prefs.HistorySize, v => _prefs.HistorySize = v, "");
        Choice("Keep history for", null, Enum.GetValues<HistoryRetention>(), r => r.Label(), () => _prefs.HistoryRetention, v => _prefs.HistoryRetention = v, "");
        Choice("Sort by", null, Enum.GetValues<SortOrder>(), s => s.Label(), () => _prefs.SortOrder, v => _prefs.SortOrder = v, "");
        Card("Database size", $"{_store.Items.Count:N0} clips · {_store.Bookmarks.Count:N0} bookmarks",
            new TextBlock { Text = LinkPreviewService.FormatBytes(_store.DatabaseBytes), Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] }, "");
    }

    // MARK: Ignore

    private void Ignore()
    {
        var bar = new SelectorBar { Margin = new Thickness(0, 8, 0, 8) };
        foreach (var tab in Enum.GetValues<IgnoreTab>()) bar.Items.Add(new SelectorBarItem { Text = tab.ToString(), Tag = tab, IsSelected = tab == _ignoreTab });
        bar.SelectionChanged += (s, _) =>
        {
            if (s.SelectedItem?.Tag is IgnoreTab t && t != _ignoreTab)
            {
                _ignoreTab = t;
                Render();
            }
        };
        Page.Children.Add(bar);

        if (_ignoreTab == IgnoreTab.Apps)
        {
            Toggle("Allow listed apps only", "Only save copies from the apps below instead of ignoring them",
                () => _prefs.AllowedAppsOnly, v => _prefs.AllowedAppsOnly = v, "");
        }

        var (values, empty, placeholder) = _ignoreTab switch
        {
            IgnoreTab.Apps => (_prefs.IgnoredApps, "No ignored apps", "App exe name, e.g. 1password.exe"),
            IgnoreTab.Types => (_prefs.IgnoredPasteboardTypes, "No ignored clipboard formats", "Clipboard format, e.g. ExcludeClipboardContentFromMonitorProcessing"),
            _ => (_prefs.IgnoredRegexPatterns, "No ignored regex patterns", "Regular expression"),
        };
        void Save(IEnumerable<string> list)
        {
            var distinct = list.Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            switch (_ignoreTab)
            {
                case IgnoreTab.Apps: _prefs.IgnoredApps = distinct; break;
                case IgnoreTab.Types: _prefs.IgnoredPasteboardTypes = distinct; break;
                default: _prefs.IgnoredRegexPatterns = distinct; break;
            }
            Render(scrollToTop: false);
        }

        var list = new StackPanel { Spacing = 0 };
        if (values.Count == 0)
        {
            Card(empty, null, null);
        }
        foreach (var value in values)
        {
            var remove = new Button { Content = "Remove" };
            var v = value;
            remove.Click += (_, _) => Save(values.Where(x => x != v));
            if (_ignoreTab == IgnoreTab.Apps)
            {
                var name = File.Exists(value) ? AppNames.Name(value) : value;
                var (card, _) = Card(name, File.Exists(value) ? value : null, remove);
                if (AppIcons.Get(value) is { } icon) card.Children.Add(new Image { Source = icon, Width = 20, Height = 20 });
                else card.Children.Add(new FontIcon { Glyph = "", FontSize = 18 });
            }
            else
            {
                Card(value, null, remove, _ignoreTab == IgnoreTab.Types ? "" : "");
            }
        }

        var input = new TextBox { PlaceholderText = placeholder, MinWidth = 300 };
        var add = new Button { Content = "Add", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        void Add()
        {
            var text = input.Text.Trim();
            if (text.Length == 0) return;
            Save(values.Append(_ignoreTab == IgnoreTab.Apps ? text.ToLowerInvariant() : text));
        }
        add.Click += (_, _) => Add();
        input.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; Add(); } };
        var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(input);
        Grid.SetColumn(add, 1);
        row.Children.Add(add);
        if (_ignoreTab == IgnoreTab.Apps)
        {
            var choose = new Button { Content = "Choose App…" };
            choose.Click += async (_, _) =>
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder, ViewMode = PickerViewMode.List };
                picker.FileTypeFilter.Add(".exe");
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
                if (await picker.PickSingleFileAsync() is { } file) Save(values.Append(Native.NormalizePath(file.Path)));
            };
            Grid.SetColumn(choose, 2);
            row.Children.Add(choose);
        }
        Page.Children.Add(row);
    }

    // MARK: Advanced

    private void Advanced()
    {
        Section("Clipboard");
        Toggle("Clear history on quit", "Deletes every clip (bookmarks stay) when Clipword quits", () => _prefs.ClearOnQuit, v => _prefs.ClearOnQuit = v, "");
        Toggle("Clear system clipboard on quit", "Empties the clipboard when Clipword quits", () => _prefs.ClearSystemClipboard, v => _prefs.ClearSystemClipboard = v, "");

        Section("Data");
        var open = new Button { Content = "Open folder" };
        open.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppEnvironment.DataDirectory) { UseShellExecute = true }); }
            catch (Exception ex) { Core.Log.Warning("settings.data", "data folder could not be opened", ("errorType", ex.GetType().Name), ("hresult", ex.HResult)); }
        };
        Card("Data folder", AppEnvironment.DataDirectory, open, "");
    }
}
