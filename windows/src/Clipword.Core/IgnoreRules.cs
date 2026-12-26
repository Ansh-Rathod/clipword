using System.Text.RegularExpressions;

namespace Clipword.Core;

/// <summary>Port of <c>IgnoreRules</c>: which clipboard changes are not recorded.</summary>
public static class IgnoreRules
{
    public const string MarkerFormat = "clipword.marker";
    private static readonly HashSet<string> ReportedRegexProblems = new(StringComparer.Ordinal);

    private static void ReportRegexProblem(string problem, string pattern, Exception ex)
    {
        lock (ReportedRegexProblems)
        {
            if (!ReportedRegexProblems.Add(problem + "\0" + pattern)) return;
        }
        // The pattern itself may be private; its length and the failure type are enough to diagnose it.
        Log.Warning("ignore.regex", "ignored-regex rule could not be evaluated", ("problem", problem), ("patternChars", pattern.Length), ("errorType", ex.GetType().Name));
    }

    /// <param name="formats">Clipboard format names present.</param>
    /// <param name="sourceApp">Exe path of the app that copied, or null.</param>
    public static bool ShouldIgnore(Prefs prefs, IReadOnlyList<string> formats, string? sourceApp, string? plainText, bool hasMarker)
    {
        if (prefs.IgnoreEvents) return true;
        if (prefs.IgnoreNextEvent)
        {
            prefs.IgnoreNextEvent = false;
            return true;
        }
        if (hasMarker) return true;

        var ignored = new HashSet<string>(Prefs.DefaultIgnoredFormats, StringComparer.OrdinalIgnoreCase);
        ignored.UnionWith(prefs.IgnoredPasteboardTypes);
        foreach (var f in formats)
            if (ignored.Contains(f)) return true;

        if (sourceApp is not null)
        {
            var apps = prefs.IgnoredApps;
            var listed = IsListed(apps, sourceApp);
            if (prefs.AllowedAppsOnly)
            {
                if (apps.Count > 0 && !listed) return true;
            }
            else if (listed)
            {
                return true;
            }
        }

        if (plainText is not null)
        {
            foreach (var pattern in prefs.IgnoredRegexPatterns)
            {
                if (string.IsNullOrEmpty(pattern)) continue;
                try
                {
                    if (Regex.IsMatch(plainText, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100))) return true;
                }
                catch (ArgumentException ex) { ReportRegexProblem("invalidPattern", pattern, ex); }
                catch (RegexMatchTimeoutException ex) { ReportRegexProblem("matchTimeout", pattern, ex); }
            }
        }
        return false;
    }

    public static bool ShouldSave(Prefs prefs, Snapshot snapshot) => snapshot.ContentType switch
    {
        ContentType.Image => prefs.SaveImages,
        ContentType.File => prefs.SaveFiles,
        _ => prefs.SaveText,
    };

    /// <summary>An entry matches by full path or by exe name ("chrome.exe").</summary>
    public static bool IsListed(IReadOnlyList<string> apps, string path)
    {
        var name = ExeName(path);
        foreach (var app in apps)
        {
            if (string.Equals(app, path, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(ExeName(app), name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static string ExeName(string path)
    {
        var norm = path.Replace('/', '\\');
        var idx = norm.LastIndexOf('\\');
        return (idx >= 0 ? norm[(idx + 1)..] : norm).ToLowerInvariant();
    }
}
