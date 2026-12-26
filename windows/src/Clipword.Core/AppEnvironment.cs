namespace Clipword.Core;

/// <summary>
/// Where Clipword keeps its data, and the test-mode switches (the Windows
/// counterpart of the Mac app's <c>AppEnvironment.swift</c>).
///
/// <list type="bullet">
/// <item><c>CLIPWORD_TEST_MODE=1</c>: no global hotkey, no clipboard monitor,
/// no injected keystrokes (pastes are counted instead), a private in-memory
/// clipboard, and a separate single-instance lock.</item>
/// <item><c>CLIPWORD_DATA_DIR=&lt;dir&gt;</c>: store, prefs.json and caches live
/// there instead of <c>%LOCALAPPDATA%\Clipword</c>.</item>
/// <item><c>CLIPWORD_E2E=&lt;script&gt;</c>: run the end-to-end driver (test mode only).</item>
/// </list>
/// </summary>
public static class AppEnvironment
{
    public static bool TestMode =>
        Environment.GetEnvironmentVariable("CLIPWORD_TEST_MODE") == "1";

    public static string DataDirectory
    {
        get
        {
            var overrideDir = Environment.GetEnvironmentVariable("CLIPWORD_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(overrideDir)) return Path.GetFullPath(overrideDir);
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clipword");
        }
    }

    public static bool HasDataDirectoryOverride => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLIPWORD_DATA_DIR"));
    public static string StorePath => Path.Combine(DataDirectory, "Storage.sqlite");
    public static string PrefsPath => Path.Combine(DataDirectory, "prefs.json");
    public static string LinkPreviewDirectory => Path.Combine(DataDirectory, "LinkPreviews");

    public static string? E2EScript => TestMode ? Environment.GetEnvironmentVariable("CLIPWORD_E2E") : null;

    /// <summary>Name of the single-instance mutex. Test runs never collide with the installed app.</summary>
    public static string InstanceName
    {
        get
        {
            if (!TestMode) return "Clipword.SingleInstance";
            // string.GetHashCode is randomized per process; FNV-1a is stable.
            uint hash = 2166136261;
            foreach (var c in DataDirectory.ToLowerInvariant()) hash = (hash ^ c) * 16777619;
            return $"Clipword.Test.{hash:x8}";
        }
    }
}
