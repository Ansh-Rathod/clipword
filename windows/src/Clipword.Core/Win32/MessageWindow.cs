using System.Runtime.InteropServices;

namespace Clipword.Core.Win32;

/// <summary>
/// A hidden message-only window on the UI thread that receives the clipboard
/// listener, the global hotkey, the tray icon's mouse events and the "show
/// yourself" message a second launch sends. One per process.
/// </summary>
public sealed unsafe class MessageWindow : IDisposable
{
    public const string ClassName = "Clipword.MessageWindow";
    private const int HotkeyId = 1;
    private const uint TrayCallback = Native.WM_APP + 1;
    private const uint TrayId = 1;
    public const uint ShowMessage = Native.WM_APP + 2;
    private const int MenuSettings = 1, MenuQuit = 2;

    private static MessageWindow? _instance;
    private readonly uint _taskbarCreated;
    private nint _trayIcon;
    private bool _trayAdded;
    private bool _listening;

    public nint Handle { get; }

    public event Action? ClipboardChanged;
    public event Action? HotkeyPressed;
    public event Action? TrayClicked;
    public event Action? SettingsRequested;
    public event Action? QuitRequested;
    public event Action? ShowRequested;

    public MessageWindow(string className = ClassName)
    {
        if (_instance is not null) throw new InvalidOperationException("One message window per process.");
        _instance = this;
        var instance = Native.GetModuleHandle(null);
        fixed (char* name = className)
        {
            var cls = new Native.WNDCLASSEXW
            {
                cbSize = (uint)sizeof(Native.WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = instance,
                lpszClassName = name,
            };
            Native.RegisterClassEx(&cls);
        }
        Handle = Native.CreateWindowEx(0, className, "Clipword", 0, 0, 0, 0, 0, Native.HWND_MESSAGE, 0, instance, 0);
        _taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        if (Handle == 0) Log.Error("messagewindow", "message-only window could not be created", ("className", className));
        else Log.Debug("messagewindow", "message-only window created", ("className", className));
    }

    /// <summary>Asks an already running Clipword (same class name) to show its palette.</summary>
    public static bool SignalExisting(string className = ClassName)
    {
        var hwnd = Native.FindWindowEx(Native.HWND_MESSAGE, 0, className, null);
        if (hwnd == 0) return false;
        Native.PostMessage(hwnd, ShowMessage, 0, 0);
        return true;
    }

    public void StartClipboardListener()
    {
        if (_listening) return;
        _listening = Native.AddClipboardFormatListener(Handle);
        if (_listening) Log.Info("messagewindow.clipboard", "clipboard listener started");
        else Log.Warning("messagewindow.clipboard", "clipboard listener could not be started");
    }

    public void StopClipboardListener()
    {
        if (_listening && !Native.RemoveClipboardFormatListener(Handle))
            Log.Warning("messagewindow.clipboard", "clipboard listener could not be removed cleanly");
        _listening = false;
        Log.Debug("messagewindow.clipboard", "clipboard listener stopped");
    }

    /// <summary>Registers the open-Clipword hotkey. Returns false when another app already owns that combination.</summary>
    public bool RegisterHotkey(Hotkey? hotkey)
    {
        Native.UnregisterHotKey(Handle, HotkeyId);
        if (hotkey is not { } key) return true;
        uint mods = Native.MOD_NOREPEAT;
        if (key.Mods.HasFlag(Mods.Ctrl)) mods |= Native.MOD_CONTROL;
        if (key.Mods.HasFlag(Mods.Alt)) mods |= Native.MOD_ALT;
        if (key.Mods.HasFlag(Mods.Shift)) mods |= Native.MOD_SHIFT;
        if (key.Mods.HasFlag(Mods.Win)) mods |= Native.MOD_WIN;
        var registered = Native.RegisterHotKey(Handle, HotkeyId, mods, (uint)key.VirtualKey);
        Log.Debug("messagewindow.hotkey", registered ? "global hotkey registered" : "global hotkey registration failed", ("shortcut", key.ToString()), ("virtualKey", key.VirtualKey), ("mods", key.Mods.ToString()));
        return registered;
    }

    public void UnregisterHotkey() => Native.UnregisterHotKey(Handle, HotkeyId);

    // MARK: Tray

    public void ShowTrayIcon(string iconPath, string tooltip)
    {
        if (_trayIcon == 0)
        {
            const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;
            _trayIcon = Native.LoadImage(0, iconPath, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
            if (_trayIcon == 0) Log.Warning("messagewindow.tray", "tray icon image could not be loaded");
            _tooltip = tooltip;
        }
        AddTray();
    }

    private string _tooltip = "Clipword";

    private void AddTray()
    {
        const uint NIM_ADD = 0, NIM_SETVERSION = 4, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_SHOWTIP = 0x80;
        var data = TrayData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.uCallbackMessage = TrayCallback;
        data.hIcon = _trayIcon;
        var tip = _tooltip.AsSpan(0, Math.Min(_tooltip.Length, 127));
        tip.CopyTo(new Span<char>(data.szTip, 128));
        _trayAdded = Native.Shell_NotifyIcon(NIM_ADD, &data);
        data.uVersion = 4; // NOTIFYICON_VERSION_4
        Native.Shell_NotifyIcon(NIM_SETVERSION, &data);
        if (!_trayAdded) Log.Warning("messagewindow.tray", "tray icon could not be added");
    }

    private Native.NOTIFYICONDATAW TrayData() => new()
    {
        cbSize = (uint)sizeof(Native.NOTIFYICONDATAW),
        hWnd = Handle,
        uID = TrayId,
    };

    public void RemoveTrayIcon()
    {
        if (!_trayAdded) return;
        var data = TrayData();
        Native.Shell_NotifyIcon(2 /* NIM_DELETE */, &data);
        _trayAdded = false;
    }

    private void ShowTrayMenu()
    {
        var menu = Native.CreatePopupMenu();
        Native.AppendMenu(menu, 0, MenuSettings, "Settings…");
        Native.AppendMenu(menu, 0x800 /* MF_SEPARATOR */, 0, null);
        Native.AppendMenu(menu, 0, MenuQuit, "Quit Clipword");
        Native.GetCursorPos(out var pt);
        // The owner must be foreground or the menu won't close on an outside click.
        Native.SetForegroundWindow(Handle);
        const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20;
        var command = Native.TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.X, pt.Y, Handle, 0);
        Native.DestroyMenu(menu);
        if (command == MenuSettings) SettingsRequested?.Invoke();
        else if (command == MenuQuit) QuitRequested?.Invoke();
    }

    // MARK: Messages

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        var self = _instance;
        if (self is null || self.Handle != 0 && hwnd != self.Handle) return Native.DefWindowProc(hwnd, msg, wParam, lParam);
        try
        {
            switch (msg)
            {
                case Native.WM_CLIPBOARDUPDATE:
                    Log.Debug("messagewindow.clipboard", "clipboard update message received");
                    self.ClipboardChanged?.Invoke();
                    return 0;
                case Native.WM_HOTKEY when wParam == HotkeyId:
                    Log.Debug("messagewindow.hotkey", "global hotkey pressed");
                    self.HotkeyPressed?.Invoke();
                    return 0;
                case TrayCallback:
                    switch ((int)(lParam & 0xFFFF))
                    {
                        case Native.WM_LBUTTONUP: self.TrayClicked?.Invoke(); break;
                        case Native.WM_RBUTTONUP or Native.WM_CONTEXTMENU: self.ShowTrayMenu(); break;
                    }
                    return 0;
                case ShowMessage:
                    Log.Info("messagewindow.instance", "show request received from another instance");
                    self.ShowRequested?.Invoke();
                    return 0;
            }
            if (msg == self._taskbarCreated && self._trayIcon != 0)
            {
                // Explorer restarted: the tray icon must be added again.
                Log.Warning("messagewindow.tray", "Explorer restarted; re-adding tray icon");
                self.AddTray();
                return 0;
            }
        }
        catch (Exception ex)
        {
            Log.Error("message window", ex);
        }
        return Native.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        Log.Debug("messagewindow", "message-only window disposing");
        StopClipboardListener();
        UnregisterHotkey();
        RemoveTrayIcon();
        if (_trayIcon != 0) Native.DestroyIcon(_trayIcon);
        Native.DestroyWindow(Handle);
        _instance = null;
    }
}
