using System.Runtime.InteropServices;
using Clipword.Core.Win32;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace Clipword;

/// <summary>
/// Keeps DWM from showing a WinUI window while its content is not presentable.
/// Before XAML's first committed frame the client surface is empty; while closing,
/// XAML is torn down before the native frame disappears. Cloaking hides the window
/// only visually: Win32 still treats it as visible and XAML keeps rendering into it.
/// </summary>
internal sealed class WindowCloak
{
    private const uint DWMWA_CLOAK = 13;
    private static readonly TimeSpan FallbackDelay = TimeSpan.FromMilliseconds(500);

    private readonly Window _window;
    private readonly nint _hwnd;
    private readonly DispatcherQueueTimer _fallback;
    private bool _waiting;
    private bool _cloaked;
    private int _generation;
    private int _fallbackGeneration;

    public WindowCloak(Window window)
    {
        _window = window;
        _hwnd = WindowNative.GetWindowHandle(window);
        _fallback = window.DispatcherQueue.CreateTimer();
        _fallback.Interval = FallbackDelay;
        _fallback.IsRepeating = false;
        _fallback.Tick += (_, _) => Finish(_fallbackGeneration);
        window.Closed += (_, _) =>
        {
            _generation++;
            StopWaiting();
            _fallback.Stop();
        };
    }

    /// <summary>Cloaks the window before XAML tears its content down.</summary>
    public void PrepareForClose()
    {
        _generation++;
        StopWaiting();
        _fallback.Stop();
        SetCloaked(true);
    }

    /// <summary>Cloaks a hidden window until its first visible frame is committed. No-op when already shown.</summary>
    public void PrepareForShow()
    {
        if (Native.IsWindowVisible(_hwnd)) return;
        _generation++;
        _fallbackGeneration = _generation;
        SetCloaked(true);
        if (!_waiting)
        {
            _waiting = true;
            CompositionTarget.Rendered += OnRendered;
        }
        _fallback.Stop();
        _fallback.Start();
    }

    private void OnRendered(object? sender, RenderedEventArgs e)
    {
        if (!_waiting || !Native.IsWindowVisible(_hwnd)) return;
        if (_window.Content is FrameworkElement { IsLoaded: false }) return;

        var generation = _generation;
        StopWaiting();
        _ = FinishAfterCommit(generation);
    }

    private async Task FinishAfterCommit(int generation)
    {
        try
        {
            // Rendered means XAML has produced the frame; the commit wait keeps DWM from
            // being uncloaked while that frame is still only on its way to the compositor.
            await _window.Compositor.RequestCommitAsync();
        }
        catch (COMException) { }
        catch (ObjectDisposedException) { }
        Finish(generation);
    }

    private void Finish(int generation)
    {
        if (generation != _generation || !_cloaked) return;
        StopWaiting();
        _fallback.Stop();
        SetCloaked(false);
    }

    private void StopWaiting()
    {
        if (!_waiting) return;
        _waiting = false;
        CompositionTarget.Rendered -= OnRendered;
    }

    private unsafe void SetCloaked(bool cloaked)
    {
        if (_cloaked == cloaked) return;
        var value = cloaked ? 1 : 0;
        Native.DwmSetWindowAttribute(_hwnd, DWMWA_CLOAK, &value, sizeof(int));
        _cloaked = cloaked;
    }
}
