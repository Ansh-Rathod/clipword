using System.Diagnostics;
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
        Log.Start();
        var processStarted = Stopwatch.GetTimestamp();
        Background = args.Contains("--background");
        Log.Debug("app.startup", "process starting",
            ("testMode", AppEnvironment.TestMode), ("background", Background), ("argumentCount", args.Length),
            ("dataDirectoryOverride", AppEnvironment.HasDataDirectoryOverride), ("version", typeof(Program).Assembly.GetName().Version?.ToString() ?? "unknown"));

        if (Array.IndexOf(args, "--seed") is var i and >= 0)
        {
            // Stress-test data only ever goes into a scratch data directory.
            if (Environment.GetEnvironmentVariable("CLIPWORD_DATA_DIR") is not { Length: > 0 })
            {
                Log.Warning("app.seed", "seed requested without a scratch data directory");
                return 2;
            }
            var count = i + 1 < args.Length && int.TryParse(args[i + 1], out var n) ? n : 2000;
            var seedStarted = Stopwatch.GetTimestamp();
            Log.Info("app.seed", "seeding scratch store", ("count", count), ("databaseBytesBefore", File.Exists(AppEnvironment.StorePath) ? new FileInfo(AppEnvironment.StorePath).Length : 0));
            try
            {
                TestData.Seed(AppEnvironment.StorePath, count);
                Log.Info("app.seed", "seed completed", ("count", count), ("durationMs", Stopwatch.GetElapsedTime(seedStarted).TotalMilliseconds));
            }
            catch (Exception ex) { Log.Error("app.seed", "seeding scratch store failed", ex, ("count", count)); return 3; }
            if (args.Contains("--exit"))
            {
                Log.Debug("app.startup", "seed-only process exiting", ("durationMs", Stopwatch.GetElapsedTime(processStarted).TotalMilliseconds));
                Log.Flush();
                return 0;
            }
        }

        _instanceLock = new Mutex(true, AppEnvironment.InstanceName, out var created);
        if (!created)
        {
            // Already running: ask it to show the palette.
            var signaled = MessageWindow.SignalExisting(MessageClass);
            Log.Info("app.startup", "second instance exited", ("signaledExisting", signaled));
            Log.Flush();
            return 0;
        }

        Log.Debug("app.startup", "starting WinUI application");
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(p =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = new App();
            });
        }
        catch (Exception ex)
        {
            Log.Fatal("crash.startup", "fatal exception escaped the application message loop", ex, ("durationMs", Stopwatch.GetElapsedTime(processStarted).TotalMilliseconds));
            return 1;
        }
        Log.Info("app.shutdown", "application message loop exited", ("durationMs", Stopwatch.GetElapsedTime(processStarted).TotalMilliseconds));
        GC.KeepAlive(_instanceLock);
        Log.Flush();
        return 0;
    }
}
