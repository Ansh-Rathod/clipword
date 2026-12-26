using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Clipword.Core;
using Clipword.Core.Win32;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;

namespace Clipword;

/// <summary>
/// Test-mode only (CLIPWORD_TEST_MODE=1, CLIPWORD_E2E=&lt;results file&gt;): drives
/// the real palette through its keyboard paths on a seeded scratch store, and
/// records key latency, whether the selected row stays on screen, window size,
/// virtualization and memory. Keys go straight to the palette; nothing is
/// injected into the system, and the screenshot is the palette's own content.
/// </summary>
internal sealed class E2EDriver(AppHost host, string resultsPath)
{
    private readonly StringBuilder _log = new();
    private int _failures;

    public void Run() => _ = RunAsync();

    private async Task RunAsync()
    {
        try
        {
            await Scenario();
        }
        catch (Exception ex)
        {
            Fail("exception: " + ex);
        }
        _log.AppendLine(_failures == 0 ? "RESULT PASS" : $"RESULT FAIL ({_failures})");
        File.WriteAllText(resultsPath, _log.ToString());
        host.Quit();
    }

    private void Line(string text) => _log.AppendLine(text);

    private void Check(bool ok, string what)
    {
        if (!ok) Fail(what);
    }

    private void Fail(string what)
    {
        _failures++;
        Line("FAIL " + what);
    }

    private static Task Frame() => Task.Delay(16);

    private async Task Scenario()
    {
        var palette = host.Palette;
        var model = host.Controller.Model;
        var startedShow = Stopwatch.GetTimestamp();
        host.ShowPalette();
        palette.RootElement.UpdateLayout();
        Line($"show_ms {Stopwatch.GetElapsedTime(startedShow).TotalMilliseconds:F1}");
        await Task.Delay(800);
        Line($"working_set_open_mb {WorkingSetMb():F1}");
        var size = palette.WindowSize;
        Line($"items {host.Store.Items.Count} entries {model.Entries.Count} bookmarks {host.Store.Bookmarks.Count}");

        // Arrow down through 600 rows at key-repeat speed.
        await Keys("down", VirtualKey.Down, Mods.None, 600);
        await Keys("up", VirtualKey.Up, Mods.None, 200);
        await Keys("pagedown", VirtualKey.PageDown, Mods.None, 40);
        await Keys("pageup", VirtualKey.PageUp, Mods.None, 10);
        await Keys("end", VirtualKey.End, Mods.None, 1);
        Check(model.SelectedPosition == model.SelectableRows.Count - 1, "End selects the last item");
        await Keys("up_from_end", VirtualKey.Up, Mods.None, 50);
        await Keys("home", VirtualKey.Home, Mods.None, 1);
        Check(model.SelectedPosition == 0, "Home selects the first item");

        // The full detail (text, info rows, activity) loads once the selection settles.
        await Keys("down_settle", VirtualKey.Down, Mods.None, 3);
        await Task.Delay(400);
        Line($"detail_info_rows {palette.InfoRowCount} detail_chars {palette.DetailText.Length}");
        Check(palette.InfoRowCount > 2, "detail info loads after the selection settles");
        Check(palette.DetailText.Length > 0, "detail text shows");

        // Heavy-detail cost: force the full detail render inline on each step and measure
        // the layout pass - this is the hitch a user feels when a scroll rest lands on a
        // heavy clip (huge text or a big screenshot).
        var settle = new List<double>();
        for (var i = 0; i < 40; i++)
        {
            palette.SimulateKey(VirtualKey.Down, Mods.None);
            host.Controller.FlushDetail();
            var t = Stopwatch.GetTimestamp();
            palette.RootElement.UpdateLayout();
            settle.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            await Frame();
        }
        settle.Sort();
        Line(string.Create(CultureInfo.InvariantCulture,
            $"settle_layout x40: avg {settle.Average():F2}ms p95 {settle[(int)Math.Min(settle.Count - 1, Math.Round(settle.Count * 0.95))]:F2}ms max {settle[^1]:F2}ms detail_chars {palette.DetailText.Length}"));

        var realized = palette.RealizedRowCount;
        Line($"realized_rows {realized} of {model.Entries.Count}");
        Check(realized is > 0 and < 200, "list is virtualized");

        // Search: type a word letter by letter, then wait for results.
        foreach (var query in new[] { "l", "lo", "lor", "lore", "lorem" })
        {
            var started = Stopwatch.GetTimestamp();
            var done = new TaskCompletionSource();
            void Finished() => done.TrySetResult();
            host.Controller.SearchFinished += Finished;
            palette.TypeSearch(query);
            await Task.WhenAny(done.Task, Task.Delay(5000));
            host.Controller.SearchFinished -= Finished;
            Check(done.Task.IsCompleted, $"search '{query}' finished");
            Line($"search '{query}' {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms -> {host.Store.DisplayedItems.Count} items");
        }
        await Keys("down_in_search", VirtualKey.Down, Mods.None, 100);
        foreach (var query in new[] { "https", "zzzz-no-match", "" })
        {
            var started = Stopwatch.GetTimestamp();
            var done = new TaskCompletionSource();
            void Finished() => done.TrySetResult();
            host.Controller.SearchFinished += Finished;
            palette.TypeSearch(query);
            await Task.WhenAny(done.Task, Task.Delay(5000));
            host.Controller.SearchFinished -= Finished;
            Line($"search '{query}' {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms -> {host.Store.DisplayedItems.Count} items");
        }
        await Task.Delay(100);

        // Bookmarks and back.
        await Keys("ctrl+b", VirtualKey.B, Mods.Ctrl, 1);
        Check(model.Source == PaletteSource.Bookmarks, "Ctrl+B shows bookmarks");
        await Keys("down_bookmarks", VirtualKey.Down, Mods.None, 60);
        await Keys("ctrl+b", VirtualKey.B, Mods.Ctrl, 1);
        Check(model.Source == PaletteSource.History, "Ctrl+B goes back to history");

        // Pin and unpin the selected item (Alt+P twice) on the scratch store.
        await Keys("down", VirtualKey.Down, Mods.None, 5);
        await Keys("alt+p", VirtualKey.P, Mods.Alt, 2);

        Check(palette.WindowSize == size, "window size never changes");
        await Task.Delay(300);
        Line($"working_set_after_navigation_mb {WorkingSetMb():F1}");
        await Screenshot(Path.ChangeExtension(resultsPath, ".png"));
        await Keys("escape", VirtualKey.Escape, Mods.None, 1);
        Check(!palette.IsShowing, "Esc hides the palette");
        await Task.Delay(3500);
        using var process = Process.GetCurrentProcess();
        Line($"working_set_hidden_mb {WorkingSetMb():F1}");
        Line($"private_mb {process.PrivateMemorySize64 / 1048576.0:F1}");
        Line($"managed_heap_mb {GC.GetTotalMemory(false) / 1048576.0:F1}");

        // Reopening after the trim pages the app back in: that must still feel instant.
        var reopen = Stopwatch.GetTimestamp();
        host.ShowPalette();
        palette.RootElement.UpdateLayout();
        var reopenMs = Stopwatch.GetElapsedTime(reopen).TotalMilliseconds;
        Line($"reopen_after_trim_ms {reopenMs:F1}");
        Check(reopenMs < 150, "reopening after trim is fast");
        await Task.Delay(300);
        await Keys("down_after_reopen", VirtualKey.Down, Mods.None, 30);
        Line($"working_set_reopened_mb {WorkingSetMb():F1}");
        host.HidePalette();

        // Settings: every page builds and renders (catches XAML / trimming problems in the AOT build).
        host.ShowSettings(SettingsSection.General);
        Check(host.Settings is not null, "settings window opens");
        var settings = host.Settings!;
        var pos = settings.AppWindow.Position;
        var windowSize = settings.AppWindow.Size;
        var center = new Native.POINT { X = pos.X + windowSize.Width / 2, Y = pos.Y + windowSize.Height / 2 };
        var monitor = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(Native.MonitorFromPoint(center, 2), ref monitor);
        var work = monitor.rcWork;
        var expectedX = work.Left + Math.Max(0, (work.Right - work.Left - windowSize.Width) / 2);
        var expectedY = work.Top + Math.Max(0, (work.Bottom - work.Top - windowSize.Height) / 2);
        Line($"settings_position {pos.X},{pos.Y} expected {expectedX},{expectedY}");
        Check(pos.X == expectedX && pos.Y == expectedY, "settings window is centered in its monitor work area");
        foreach (var section in Enum.GetValues<SettingsSection>())
        {
            host.Settings!.Select(section);
            await Task.Delay(400);
            await Screenshot(host.Settings.RootElement, Path.ChangeExtension(resultsPath, $".settings-{section}.png".ToLowerInvariant()));
        }
        Line($"working_set_settings_mb {WorkingSetMb():F1}");
        host.Settings!.Close();
        await Task.Delay(3000);
        Line($"working_set_after_settings_closed_mb {WorkingSetMb():F1}");
    }

    private static double WorkingSetMb()
    {
        using var process = Process.GetCurrentProcess();
        return process.WorkingSet64 / 1048576.0;
    }

    /// <summary>Navigation keys must fit in one frame; one-off actions that rebuild the list get 100 ms.</summary>
    private async Task Keys(string name, VirtualKey key, Mods mods, int count)
    {
        var budget = key is VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.Home or VirtualKey.End ? 16 : 100;
        var palette = host.Palette;
        var times = new List<double>(count);
        var hidden = 0;
        for (var i = 0; i < count; i++)
        {
            var started = Stopwatch.GetTimestamp();
            palette.SimulateKey(key, mods);
            // Include the layout pass the key causes: that is what a user waits for.
            palette.RootElement.UpdateLayout();
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (palette.IsShowing && !palette.IsSelectedRowVisible) hidden++;
            await Frame();
        }
        times.Sort();
        var p95 = times[(int)Math.Min(times.Count - 1, Math.Round(times.Count * 0.95))];
        Line(string.Create(CultureInfo.InvariantCulture,
            $"key {name} x{count}: avg {times.Average():F2}ms p95 {p95:F2}ms max {times[^1]:F2}ms offscreen {hidden}"));
        Check(hidden == 0, $"{name}: selected row stays on screen");
        Check(p95 < budget, $"{name}: p95 under {budget}ms");
    }

    private Task Screenshot(string path) => Screenshot(host.Palette.RootElement, path);

    private async Task Screenshot(Microsoft.UI.Xaml.UIElement element, string path)
    {
        // Only the app's own window content, never the screen.
        var target = new RenderTargetBitmap();
        await target.RenderAsync(element);
        var pixels = (await target.GetPixelsAsync()).ToArray();
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)target.PixelWidth, (uint)target.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        await File.WriteAllBytesAsync(path, bytes);
        Line("screenshot " + path);
    }
}
