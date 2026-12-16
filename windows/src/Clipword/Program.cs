using Clipword.Core;
using Clipword.Core.Win32;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Clipword;

public static class Program
{
    /// <summary>Message-window class: test runs use their own, so they never signal the installed app.</summary>
    public static string MessageClass => AppEnvironment.InstanceName + ".Msg";

    /// <summary>Started by Windows at sign-in (launch at login): stay in the tray.</summary>
    public static bool Background { get; private set; }

    private static Mutex? _instanceLock;

    [STAThread]
    private static int Main(string[] args)
    {
        Background = args.Contains("--background");

        if (Array.IndexOf(args, "--seed") is var i and >= 0)
        {
            // Stress-test data only ever goes into a scratch data directory.
            if (Environment.GetEnvironmentVariable("CLIPWORD_DATA_DIR") is not { Length: > 0 })
                return 2;
            var count = i + 1 < args.Length && int.TryParse(args[i + 1], out var n) ? n : 2000;
            try { TestData.Seed(AppEnvironment.StorePath, count); }
            catch (Exception ex) { Log.Error("seed", ex); return 3; }
            if (args.Contains("--exit")) return 0;
        }

        _instanceLock = new Mutex(true, AppEnvironment.InstanceName, out var created);
        if (!created)
        {
            // Already running: ask it to show the palette.
            MessageWindow.SignalExisting(MessageClass);
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        GC.KeepAlive(_instanceLock);
        return 0;
    }
}
