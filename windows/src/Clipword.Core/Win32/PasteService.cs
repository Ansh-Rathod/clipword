using Microsoft.Win32;

namespace Clipword.Core.Win32;

/// <summary>
/// Port of <c>PasteService</c>: remembers the window that was in front before
/// the palette opened, brings it back, then sends Ctrl+V with <c>SendInput</c>.
/// In test mode nothing is injected; pastes are only counted.
/// </summary>
public sealed unsafe class PasteService : IPasteService
{
    private readonly bool _simulate;
    private readonly Action<TimeSpan, Action> _delay;
    private nint _savedWindow;

    public PasteService(bool simulate, Action<TimeSpan, Action> delay)
    {
        _simulate = simulate;
        _delay = delay;
    }

    public string? TargetAppId { get; private set; }
    public int SimulatedPastes { get; private set; }

    /// <summary>True for ~300 ms after our own Ctrl+V, so the paste-stack hook ignores it.</summary>
    public bool IsPasting { get; private set; }

    /// <summary>Call just before the palette shows.</summary>
    public void SaveForeground(nint ownWindow)
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == 0 || hwnd == ownWindow) return;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Native.GetCurrentProcessId()) return;
        _savedWindow = hwnd;
        TargetAppId = Native.ProcessPath(pid);
        Log.Debug("paste.target", "paste target window saved", ("targetApp", LogMeta.App(TargetAppId)), ("hwnd", hwnd));
    }

    public void Paste()
    {
        if (_simulate)
        {
            SimulatedPastes++;
            Log.Debug("paste", "paste simulated in test mode", ("simulatedPastes", SimulatedPastes));
            return;
        }
        var target = _savedWindow;
        Log.Debug("paste", "paste requested", ("hasTarget", target != 0), ("targetApp", LogMeta.App(TargetAppId)));
        // Give the palette a moment to hide, then restore focus and paste.
        _delay(TimeSpan.FromMilliseconds(50), () =>
        {
            if (target != 0 && Native.IsWindow(target)) Activate(target);
            _delay(TimeSpan.FromMilliseconds(30), SendCtrlV);
        });
    }

    /// <summary>Windows only lets the foreground process move focus; attaching input queues works around that.</summary>
    public static void Activate(nint target)
    {
        var foregroundThread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        var targetThread = Native.GetWindowThreadProcessId(target, out _);
        var current = Native.GetCurrentThreadId();
        Native.AttachThreadInput(current, foregroundThread, true);
        Native.AttachThreadInput(current, targetThread, true);
        var foreground = Native.SetForegroundWindow(target);
        var top = Native.BringWindowToTop(target);
        Native.AttachThreadInput(current, foregroundThread, false);
        Native.AttachThreadInput(current, targetThread, false);
        if (!foreground || !top) Log.Warning("paste.target", "paste target window could not be fully activated", ("foreground", foreground), ("top", top), ("hwnd", target));
    }

    private void SendCtrlV()
    {
        IsPasting = true;
        var inputs = stackalloc Native.INPUT[12];
        var count = 0;
        void Key(ushort vk, bool up)
        {
            inputs[count].type = Native.INPUT_KEYBOARD;
            inputs[count].u.ki.wVk = vk;
            inputs[count].u.ki.dwFlags = up ? Native.KEYEVENTF_KEYUP : 0;
            count++;
        }
        // Release modifiers the user may still hold (Shift+Enter, Ctrl+Enter), or the
        // target would see Ctrl+Shift+V / Alt+V.
        foreach (var vk in new ushort[] { Native.VK_LSHIFT, Native.VK_RSHIFT, Native.VK_LMENU, Native.VK_RMENU, Native.VK_LWIN, Native.VK_RWIN })
        {
            if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0) Key(vk, up: true);
        }
        Key(Native.VK_CONTROL, false);
        Key(Native.VK_V, false);
        Key(Native.VK_V, true);
        Key(Native.VK_CONTROL, true);
        var sent = Native.SendInput((uint)count, inputs, sizeof(Native.INPUT));
        if (sent != count) Log.Error("paste", "Ctrl+V input was not fully sent", ("expected", count), ("sent", sent), ("win32Error", System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
        else Log.Debug("paste", "Ctrl+V input sent", ("inputCount", count));
        _delay(TimeSpan.FromMilliseconds(300), () => IsPasting = false);
    }
}

/// <summary>
/// The paste stack: while clips are stacked, each Ctrl+V the user presses in
/// another app is preceded by putting the next stacked clip on the clipboard.
/// A low-level keyboard hook is installed only while the stack is non-empty.
/// </summary>
public static unsafe class PasteStackHook
{
    private static nint _hook;
    private static Func<bool>? _onCtrlV;

    public static bool Installed => _hook != 0;

    /// <summary><paramref name="onCtrlV"/> runs on the UI thread before the key reaches the app; it puts the next clip on the clipboard.</summary>
    public static void Install(Func<bool> onCtrlV)
    {
        _onCtrlV = onCtrlV;
        if (_hook == 0) _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, &Proc, Native.GetModuleHandle(null), 0);
        if (_hook == 0) Log.Error("paste.stack", "paste-stack keyboard hook could not be installed", ("win32Error", System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
        else Log.Debug("paste.stack", "paste-stack keyboard hook installed");
    }

    public static void Uninstall()
    {
        if (_hook != 0 && !Native.UnhookWindowsHookEx(_hook))
            Log.Warning("paste.stack", "paste-stack keyboard hook could not be uninstalled cleanly", ("win32Error", System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
        var wasInstalled = _hook != 0;
        _hook = 0;
        _onCtrlV = null;
        if (wasInstalled) Log.Debug("paste.stack", "paste-stack keyboard hook uninstalled");
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static nint Proc(int code, nint wParam, nint lParam)
    {
        try
        {
            if (code >= 0 && (wParam == Native.WM_KEYDOWN || wParam == Native.WM_SYSKEYDOWN))
            {
                var info = (Native.KBDLLHOOKSTRUCT*)lParam;
                var injected = (info->flags & Native.LLKHF_INJECTED) != 0;
                var ctrl = (Native.GetAsyncKeyState(Native.VK_CONTROL) & 0x8000) != 0;
                var alt = (Native.GetAsyncKeyState(Native.VK_MENU) & 0x8000) != 0;
                if (!injected && info->vkCode == Native.VK_V && ctrl && !alt) _onCtrlV?.Invoke();
            }
        }
        catch (Exception ex)
        {
            Log.Error("paste stack hook", ex);
        }
        return Native.CallNextHookEx(_hook, code, wParam, lParam);
    }
}

/// <summary>Launch at login: the HKCU Run value the Flutter build used.</summary>
public static class LaunchAtLogin
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Clipword";

    public static void SetEnabled(bool enabled)
    {
        if (AppEnvironment.TestMode) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true) ?? Registry.CurrentUser.CreateSubKey(KeyPath);
            if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Error("startup.login", "launch-at-login setting could not be changed", ex, ("enabled", enabled));
        }
    }

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
                return key?.GetValue(ValueName) is string;
            }
            catch (Exception ex)
            {
                Log.Warning("startup.login", "launch-at-login state could not be read", ("errorType", ex.GetType().Name), ("hresult", ex.HResult));
                return false;
            }
        }
    }
}
