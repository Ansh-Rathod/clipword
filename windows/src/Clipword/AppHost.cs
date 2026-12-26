using System.Diagnostics;
using System.Globalization;
using Clipword.Core;
using Clipword.Core.Win32;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Clipword;

/// <summary>
/// Port of the Mac <c>AppController</c>: owns the store, the clipboard monitor,
/// the hotkey, the tray icon and the two windows, and keeps memory low while
/// the palette is hidden.
/// </summary>
public sealed class AppHost
{
    private readonly UiDispatcher _ui = new(DispatcherQueue.GetForCurrentThread());
    private Prefs _prefs = null!;
    private HistoryStore _store = null!;
    private IClipboardService _clipboard = null!;
    private PasteService _paster = null!;
    private MessageWindow _messages = null!;
    private PaletteController _controller = null!;
    private PaletteWindow _palette = null!;
    private SettingsWindow? _settings;
    private IDisposable? _trimTimer;
    private DispatcherQueueTimer? _retentionTimer;
    private bool _quitting;

    public PaletteWindow Palette => _palette;
    public PaletteController Controller => _controller;
    public HistoryStore Store => _store;
    public PasteService Paster => _paster;
    public SettingsWindow? Settings => _settings;

    public void Start()
    {
        var started = Stopwatch.GetTimestamp();
        var test = AppEnvironment.TestMode;
        Log.Info("app.lifecycle", "application host starting", ("testMode", test), ("background", Program.Background));
        _prefs = Prefs.Load(AppEnvironment.PrefsPath);
        Log.Debug("app.lifecycle", "preferences loaded", ("testMode", test));
        // Test runs get a private clipboard and never inject keystrokes.
        _clipboard = test ? new MemoryClipboard() : new WinClipboard();
        _paster = new PasteService(simulate: test, (delay, action) => _ui.Delay(delay, action));
        if (!OpenStore()) { Application.Current.Exit(); return; }

        _controller = new PaletteController(_store, _prefs, _ui)
        {
            AppName = AppNames.Name,
            OnHide = HidePalette,
            OnShowSettings = () => ShowSettings(null),
            OnQuit = Quit,
            OnOpenShortcut = HidePalette,
            OpenShortcut = Hotkey.Parse(_prefs.OpenShortcut),
        };
        _palette = new PaletteWindow(_controller, _prefs, _ui);
        _palette.HideRequested += HidePalette;
        _palette.Moved += SavePosition;

        _messages = new MessageWindow(Program.MessageClass);
        _messages.ShowRequested += ShowPalette;
        _messages.TrayClicked += TogglePalette;
        _messages.SettingsRequested += () => ShowSettings(null);
        _messages.QuitRequested += Quit;
        _messages.HotkeyPressed += TogglePalette;
        _messages.ShowTrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Clipword.ico"), test ? "Clipword (test)" : "Clipword");

        if (!test)
        {
            _messages.ClipboardChanged += OnClipboardChanged;
            _messages.StartClipboardListener();
            if (!_messages.RegisterHotkey(Hotkey.Parse(_prefs.OpenShortcut)))
                Log.Warning("app.hotkey", "open shortcut is already registered by another app", ("shortcut", _prefs.OpenShortcut));
        }

        _store.ImageAdded += RecognizeText;
        _store.PasteStackChanged += UpdatePasteStackHook;
        _prefs.Changed += OnPrefChanged;

        _store.PruneByRetention();
        _retentionTimer = _ui.Queue.CreateTimer();
        _retentionTimer.Interval = TimeSpan.FromHours(1);
        _retentionTimer.Tick += (_, _) => _store.PruneByRetention();
        _retentionTimer.Start();

        Log.Info("app.lifecycle", "application host started",
            ("items", _store.Items.Count), ("bookmarks", _store.Bookmarks.Count), ("folders", _store.Folders.Count),
            ("testMode", test), ("durationMs", Stopwatch.GetElapsedTime(started).TotalMilliseconds));
        if (AppEnvironment.E2EScript is { Length: > 0 } results)
        {
            Log.Info("app.lifecycle", "E2E driver starting", ("resultsFile", true));
            new E2EDriver(this, results).Run();
        }
        else if (!Program.Background)
        {
            ShowPalette();
        }
        else
        {
            ScheduleTrim();
        }
    }

    /// <summary>Opens Storage.sqlite as it is. If that fails, the user decides; files are only ever moved to a backup folder.</summary>
    private bool OpenStore()
    {
        try
        {
            _store = new HistoryStore(AppEnvironment.StorePath, _prefs, _clipboard, _paster);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("app.store", "history database could not be opened", ex);
            if (AppEnvironment.TestMode)
            {
                Log.Warning("app.store", "test mode is exiting instead of repairing the store");
                return false; // test runs never prompt or touch files
            }
            const uint MB_YESNO = 0x4, MB_ICONWARNING = 0x30, IDYES = 6;
            var answer = Native.MessageBox(0,
                $"Clipword couldn't open its history database:\n{ex.Message}\n\n" +
                "Move the current database into a backup folder and start with an empty history?\n" +
                "Nothing is deleted. Choose No to quit and leave the files as they are.",
                "Clipword", MB_YESNO | MB_ICONWARNING);
            if (answer != IDYES)
            {
                Log.Warning("app.store", "user chose not to move the unreadable database aside");
                return false;
            }
            var backup = Path.Combine(AppEnvironment.DataDirectory, "Backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            Log.Warning("app.store", "moving unreadable database files into a backup folder", ("backupFolder", Path.GetFileName(backup)));
            Directory.CreateDirectory(backup);
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var file = AppEnvironment.StorePath + suffix;
                if (File.Exists(file)) File.Move(file, Path.Combine(backup, Path.GetFileName(file)));
            }
            _store = new HistoryStore(AppEnvironment.StorePath, _prefs, _clipboard, _paster);
            Log.Warning("app.store", "unreadable database moved aside; started with an empty history", ("backupFolder", Path.GetFileName(backup)));
            return true;
        }
    }

    // MARK: Clipboard

    private void OnClipboardChanged()
    {
        var started = Stopwatch.GetTimestamp();
        ClipboardCapture capture;
        try { capture = WinClipboard.Capture(); }
        catch (Exception ex) { Log.Error("clipboard.capture", "clipboard capture failed", ex); return; }

        var sourceApp = LogMeta.App(capture.SourceApp);
        var captureMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (capture.Snapshot is not { } snapshot)
        {
            Log.Debug("clipboard.capture", "clipboard change had no supported payload",
                ("formats", capture.Formats.Count), ("hasMarker", capture.HasMarker), ("sourceApp", sourceApp), ("durationMs", captureMs));
            return;
        }
        var metadata = LogMeta.Snapshot(snapshot);
        if (IgnoreRules.ShouldIgnore(_prefs, capture.Formats, capture.SourceApp, snapshot.PlainText, capture.HasMarker))
        {
            Log.Debug("clipboard.ignore", "clipboard item ignored",
                [.. metadata, ("formats", capture.Formats.Count), ("hasMarker", capture.HasMarker), ("sourceApp", sourceApp)]);
            return;
        }
        if (!IgnoreRules.ShouldSave(_prefs, snapshot))
        {
            Log.Debug("clipboard.ignore", "clipboard item type is disabled in settings", [.. metadata, ("sourceApp", sourceApp)]);
            return;
        }
        if (capture.PendingDib is { } dib)
        {
            // DIB → PNG is the slow part; do it off the UI thread.
            Log.Debug("clipboard.image", "image conversion queued", ("dibBytes", dib.Length), ("sourceApp", sourceApp));
            var conversionStarted = Stopwatch.GetTimestamp();
            _ui.Background(_ => { WinClipboard.CompleteImage(snapshot, dib); return snapshot; },
                s =>
                {
                    if (s.ImageData is null)
                    {
                        Log.Warning("clipboard.image", "image conversion produced no PNG", ("dibBytes", dib.Length), ("sourceApp", sourceApp));
                        return;
                    }
                    Log.Debug("clipboard.image", "image conversion completed",
                        ("dibBytes", dib.Length), ("pngBytes", s.ImageData.Length), ("durationMs", Stopwatch.GetElapsedTime(conversionStarted).TotalMilliseconds));
                    _store.Add(s, capture.SourceApp, capture.Formats);
                },
                CancellationToken.None);
            return;
        }
        Log.Debug("clipboard.capture", "clipboard capture accepted", [.. metadata, ("sourceApp", sourceApp), ("durationMs", captureMs)]);
        _store.Add(snapshot, capture.SourceApp, capture.Formats);
    }

    private async void RecognizeText(HistoryItem item)
    {
        try
        {
            if (_store.LoadImageData(item.Id) is not { } png)
            {
                Log.Warning("ocr", "image data was missing for OCR", ("id", item.Id));
                return;
            }
            var started = Stopwatch.GetTimestamp();
            Log.Debug("ocr", "image text recognition started", ("id", item.Id), ("imageBytes", png.Length));
            var text = await OcrService.RecognizeAsync(png);
            if (!string.IsNullOrWhiteSpace(text))
            {
                _store.SetRecognizedText(item, text);
                Log.Info("ocr", "image text recognized", ("id", item.Id), ("chars", text.Length), ("durationMs", Stopwatch.GetElapsedTime(started).TotalMilliseconds));
            }
            else
            {
                Log.Debug("ocr", "image text recognition found no text", ("id", item.Id), ("imageBytes", png.Length), ("durationMs", Stopwatch.GetElapsedTime(started).TotalMilliseconds));
            }
        }
        catch (Exception ex) { Log.Error("ocr", "image text recognition failed", ex, ("id", item.Id)); }
    }

    /// <summary>The low-level keyboard hook only exists while the paste stack has items.</summary>
    private void UpdatePasteStackHook()
    {
        if (AppEnvironment.TestMode) return;
        if (_store.PasteStack.Count == 0) { _ui.Post(() => { if (_store.PasteStack.Count == 0) PasteStackHook.Uninstall(); }); return; }
        if (PasteStackHook.Installed) return;
        PasteStackHook.Install(() =>
        {
            if (_paster.IsPasting) return false;
            // The hook runs on this thread before the key reaches the app: the next clip
            // goes on the clipboard now, so this Ctrl+V pastes it. Uninstall waits for the
            // hook to return.
            if (_store.PopPasteStack() is { } next) _store.Select(next, paste: false);
            return false;
        });
    }

    // MARK: Preferences

    private void OnPrefChanged(string key)
    {
        Log.Debug("prefs.change", "preference changed", ("key", key), ("value", PrefLogValue(key)));
        switch (key)
        {
            case "launchAtLogin":
                if (!AppEnvironment.TestMode) LaunchAtLogin.SetEnabled(_prefs.LaunchAtLogin);
                break;
            case "historySize": _store.ApplyHistorySize(); break;
            case "historyRetention": _store.PruneByRetention(); break;
            case "sortOrder" or "pinPosition": _store.Resort(); break;
            case "searchMode": _controller.ScheduleSearch(); break;
            case "pasteAutomatically": _controller.RefreshChrome(); break;
            case "paletteOpacity": _palette.ApplyOpacity(); break;
            case "windowBackdrop": _palette.ApplyBackdrop(); break;
            case "openShortcut": _controller.OpenShortcut = Hotkey.Parse(_prefs.OpenShortcut); break;
        }
    }

    private object? PrefLogValue(string key) => key switch
    {
        "launchAtLogin" => _prefs.LaunchAtLogin,
        "pasteAutomatically" => _prefs.PasteAutomatically,
        "pasteWithoutFormatting" => _prefs.PasteWithoutFormatting,
        "searchMode" => _prefs.SearchMode.ToString(),
        "popupPosition" => _prefs.PopupPosition.ToString(),
        "pinPosition" => _prefs.PinPosition.ToString(),
        "saveText" => _prefs.SaveText,
        "saveImages" => _prefs.SaveImages,
        "saveFiles" => _prefs.SaveFiles,
        "loadLinkPreviews" => _prefs.LoadLinkPreviews,
        "historySize" => _prefs.HistorySize,
        "historyRetention" => _prefs.HistoryRetention.ToString(),
        "sortOrder" => _prefs.SortOrder.ToString(),
        "allowedAppsOnly" => _prefs.AllowedAppsOnly,
        "ignoreEvents" => _prefs.IgnoreEvents,
        "clearOnQuit" => _prefs.ClearOnQuit,
        "clearSystemClipboard" => _prefs.ClearSystemClipboard,
        "openShortcut" => _prefs.OpenShortcut,
        "windowBackdrop" => _prefs.WindowBackdrop.ToString(),
        "paletteOpacity" => _prefs.PaletteOpacity,
        "ignoredApps" => _prefs.IgnoredApps.Count + " entries",
        "ignoredPasteboardTypes" => _prefs.IgnoredPasteboardTypes.Count + " entries",
        "ignoredRegexPatterns" => _prefs.IgnoredRegexPatterns.Count + " entries",
        "collapsedFolderIDs" => _prefs.CollapsedFolderIDs.Count + " entries",
        _ => "updated",
    };

    private bool RegisterHotkey(Hotkey? hotkey)
    {
        if (AppEnvironment.TestMode)
        {
            Log.Debug("app.hotkey", "test mode skipped global hotkey registration", ("shortcut", hotkey?.ToString()));
            return true; // test runs never take a global hotkey
        }
        var registered = _messages.RegisterHotkey(hotkey);
        if (!registered) Log.Warning("app.hotkey", "shortcut is already registered by another app", ("shortcut", hotkey?.ToString()));
        return registered;
    }

    // MARK: Palette

    public void TogglePalette()
    {
        Log.Debug("palette.window", "palette toggle requested", ("currentlyVisible", _palette.IsShowing));
        if (_palette.IsShowing) HidePalette();
        else ShowPalette();
    }

    public void ShowPalette()
    {
        Log.Debug("palette.window", "palette showing", ("items", _store.Items.Count), ("displayed", _store.DisplayedItems.Count));
        _trimTimer?.Dispose();
        _trimTimer = null;
        _paster.SaveForeground(_palette.Hwnd);
        _palette.ShowAt(PalettePosition());
    }

    public void HidePalette()
    {
        if (!_palette.IsShowing) return;
        Log.Debug("palette.window", "palette hiding");
        SavePosition();
        _palette.HidePanel();
        ScheduleTrim();
    }

    /// <summary>A hidden palette costs almost nothing: collect and hand the working set back after a short pause.</summary>
    private void ScheduleTrim()
    {
        _trimTimer?.Dispose();
        _trimTimer = _ui.Delay(TimeSpan.FromSeconds(2), () =>
        {
            _trimTimer = null;
            if (_palette.IsShowing || _settings is not null)
            {
                Log.Debug("memory", "working-set trim skipped because a window is visible", ("paletteVisible", _palette.IsShowing), ("settingsOpen", _settings is not null));
                return;
            }
            using var process = Process.GetCurrentProcess();
            var before = process.WorkingSet64;
            var managedBefore = GC.GetTotalMemory(false);
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            Native.TrimWorkingSet();
            process.Refresh();
            Log.Debug("memory", "working-set trim completed",
                ("beforeMb", before / 1048576.0), ("afterMb", process.WorkingSet64 / 1048576.0), ("managedBeforeMb", managedBefore / 1048576.0), ("managedAfterMb", GC.GetTotalMemory(false) / 1048576.0));
        });
    }

    private void SavePosition()
    {
        var p = _palette.AppWindow.Position;
        _prefs.PopupLastFrame = string.Create(CultureInfo.InvariantCulture, $"{p.X},{p.Y}");
    }

    private PointInt32 PalettePosition()
    {
        Native.GetCursorPos(out var cursor);
        var work = WorkArea(cursor);
        var w = (int)Math.Round(PaletteWindow.PanelWidth * _palette.Scale);
        var h = (int)Math.Round(PaletteWindow.PanelHeight * _palette.Scale);
        int x, y;
        switch (_prefs.PopupPosition)
        {
            case PopupPosition.Cursor:
                x = cursor.X - w / 2;
                y = cursor.Y - 24;
                break;
            case PopupPosition.MenuBar:
                x = work.Left + (work.Right - work.Left - w) / 2;
                y = work.Top + 12;
                break;
            case PopupPosition.LastPosition when TryParsePoint(_prefs.PopupLastFrame, out var last):
                var lastWork = WorkArea(new Native.POINT { X = last.X + w / 2, Y = last.Y + 16 });
                return Clamp(last.X, last.Y, w, h, lastWork);
            default:
                x = work.Left + (work.Right - work.Left - w) / 2;
                y = work.Top + (work.Bottom - work.Top - h) / 2;
                break;
        }
        return Clamp(x, y, w, h, work);
    }

    private static PointInt32 Clamp(int x, int y, int w, int h, Native.RECT work) => new(
        Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w)),
        Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h)));

    private static Native.RECT WorkArea(Native.POINT point)
    {
        const uint MONITOR_DEFAULTTONEAREST = 2;
        var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(Native.MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST), ref info);
        return info.rcWork;
    }

    private static bool TryParsePoint(string text, out PointInt32 point)
    {
        point = default;
        var parts = text.Split(',');
        if (parts.Length < 2
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            return false;
        point = new PointInt32((int)x, (int)y);
        return true;
    }

    // MARK: Settings

    public void ShowSettings(SettingsSection? section)
    {
        HidePalette();
        var created = _settings is null;
        if (_settings is null)
        {
            _settings = new SettingsWindow(_prefs, _store, RegisterHotkey);
            // Closed rather than kept hidden: the settings window is rarely open and costs memory.
            _settings.Closed += (_, _) =>
            {
                Log.Debug("settings.window", "settings window closed");
                _settings = null;
                ScheduleTrim();
            };
        }
        Log.Debug("settings.window", "settings window showing", ("created", created), ("section", section?.ToString() ?? "current"));
        _settings.Show(section);
    }

    // MARK: Quit

    public void Quit()
    {
        if (_quitting)
        {
            Log.Debug("app.lifecycle", "duplicate quit request ignored");
            return;
        }
        _quitting = true;
        Log.Info("app.lifecycle", "application quitting", ("clearOnQuit", _prefs.ClearOnQuit), ("clearSystemClipboard", _prefs.ClearSystemClipboard));
        try
        {
            if (_prefs.ClearOnQuit) _store.Clear(unpinnedOnly: false);
            if (_prefs.ClearSystemClipboard) _clipboard.Clear();
        }
        catch (Exception ex) { Log.Error("app.lifecycle", "quit-time cleanup failed", ex); }
        PasteStackHook.Uninstall();
        _retentionTimer?.Stop();
        _messages.StopClipboardListener();
        _messages.UnregisterHotkey();
        _messages.RemoveTrayIcon();
        _settings?.Close();
        _store.Dispose();
        Log.Info("app.lifecycle", "application shutdown complete");
        Log.Flush();
        Application.Current.Exit();
    }
}
