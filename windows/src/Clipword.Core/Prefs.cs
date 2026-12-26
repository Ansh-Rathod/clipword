using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clipword.Core;

public enum SearchMode { Exact, Fuzzy, Regex, Mixed }
public enum PopupPosition { Cursor, MenuBar, Center, LastPosition }
public enum PinPosition { Top, Bottom }
public enum SortOrder { LastCopied, FirstCopied, CopyCount }
public enum HistoryRetention { Day, Week, Month, ThreeMonths, SixMonths, Year, Unlimited }
public enum WindowBackdrop { Mica, Acrylic }

public static class PrefLabels
{
    public static string Label(this PopupPosition p) => p switch
    {
        PopupPosition.Cursor => "At cursor",
        PopupPosition.MenuBar => "Top of screen",
        PopupPosition.Center => "Screen center",
        _ => "Last position",
    };

    public static string Label(this SortOrder s) => s switch
    {
        SortOrder.LastCopied => "Last copied",
        SortOrder.FirstCopied => "First copied",
        _ => "Copy count",
    };

    public static string Label(this HistoryRetention r) => r switch
    {
        HistoryRetention.Day => "A Day",
        HistoryRetention.Week => "A Week",
        HistoryRetention.Month => "A Month",
        HistoryRetention.ThreeMonths => "3 Months",
        HistoryRetention.SixMonths => "6 Months",
        HistoryRetention.Year => "A Year",
        _ => "Unlimited",
    };

    public static string Label(this SearchMode m) => m.ToString();

    /// <summary>Unpinned items older than this are pruned; null keeps everything.</summary>
    public static DateTime? CutoffDate(this HistoryRetention r, DateTime now) => r switch
    {
        HistoryRetention.Day => now.AddDays(-1),
        HistoryRetention.Week => now.AddDays(-7),
        HistoryRetention.Month => now.AddMonths(-1),
        HistoryRetention.ThreeMonths => now.AddMonths(-3),
        HistoryRetention.SixMonths => now.AddMonths(-6),
        HistoryRetention.Year => now.AddYears(-1),
        _ => null,
    };

    public static readonly int[] HistorySizePresets = [0, 100, 200, 500, 1000];
    public static string HistorySizeLabel(int value) => value <= 0 ? "Unlimited" : value.ToString();
}

/// <summary>
/// <c>prefs.json</c>: a flat JSON object shared with the earlier Flutter
/// Windows build. Unknown keys are read and written back untouched. Every
/// setter saves the file and raises <see cref="Changed"/> with the key.
/// </summary>
public sealed class Prefs
{
    public static readonly string[] DefaultIgnoredApps = ["1password.exe", "keepass.exe", "keepassxc.exe", "bitwarden.exe"];

    /// <summary>Formats Windows apps set to say "don't record this" (password managers, the system clipboard history opt-outs).</summary>
    public static readonly string[] DefaultIgnoredFormats =
        ["ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard"];

    private readonly string? _path;
    private readonly JsonObject _root;
    private readonly object _gate = new();

    public event Action<string>? Changed;

    /// <summary>Kept in memory only: skip the next clipboard change (our own unformatted writes).</summary>
    public bool IgnoreNextEvent { get; set; }

    private Prefs(string? path, JsonObject root)
    {
        _path = path;
        _root = root;
    }

    /// <summary>In-memory preferences (unit tests).</summary>
    public static Prefs InMemory() => new(null, new JsonObject());

    /// <summary>Opens prefs.json as it is. A file that doesn't parse is left in place and read as empty (it is only replaced when a setting changes, after a backup copy).</summary>
    public static Prefs Load(string path)
    {
        JsonObject root = new();
        var corrupt = false;
        try
        {
            if (File.Exists(path))
            {
                var node = JsonNode.Parse(File.ReadAllText(path));
                if (node is JsonObject obj) root = obj;
                else corrupt = true;
            }
        }
        catch (Exception ex)
        {
            corrupt = true;
            Log.Warning("prefs.load", "prefs file could not be parsed; defaults were used", ("errorType", ex.GetType().Name));
        }
        if (corrupt)
        {
            var backup = path + $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}";
            try
            {
                File.Copy(path, backup, overwrite: false);
                Log.Warning("prefs.load", "unreadable prefs file backed up", ("backupCreated", true));
            }
            catch (Exception ex)
            {
                Log.Error("prefs.load", "unreadable prefs file could not be backed up", ex);
            }
        }
        var prefs = new Prefs(path, root);
        prefs.SeedDefaultsOnce();
        return prefs;
    }

    private void SeedDefaultsOnce()
    {
        if (GetBool("didSetDefaultIgnoredApps", false)) return;
        lock (_gate)
        {
            if (!_root.ContainsKey("ignoredApps"))
                _root["ignoredApps"] = ToArray(DefaultIgnoredApps);
            _root["didSetDefaultIgnoredApps"] = true;
            Log.Debug("prefs.load", "default ignored apps seeded", ("count", DefaultIgnoredApps.Length));
        }
        Save();
    }

    // MARK: Typed settings

    public bool LaunchAtLogin { get => GetBool("launchAtLogin", false); set => Set("launchAtLogin", value); }
    public bool PasteAutomatically { get => GetBool("pasteAutomatically", true); set => Set("pasteAutomatically", value); }
    public bool PasteWithoutFormatting { get => GetBool("pasteWithoutFormatting", false); set => Set("pasteWithoutFormatting", value); }
    public SearchMode SearchMode { get => GetEnum("searchMode", SearchMode.Mixed); set => SetEnum("searchMode", value); }
    public PopupPosition PopupPosition { get => GetEnum("popupPosition", PopupPosition.Center); set => SetEnum("popupPosition", value); }
    public string PopupLastFrame { get => GetString("popupLastFrame", ""); set => Set("popupLastFrame", value); }
    public IReadOnlyList<string> CollapsedFolderIDs { get => GetList("collapsedFolderIDs", []); set => SetList("collapsedFolderIDs", value); }
    public PinPosition PinPosition { get => GetEnum("pinPosition", PinPosition.Top); set => SetEnum("pinPosition", value); }
    public bool SaveText { get => GetBool("saveText", true); set => Set("saveText", value); }
    public bool SaveImages { get => GetBool("saveImages", true); set => Set("saveImages", value); }
    public bool SaveFiles { get => GetBool("saveFiles", true); set => Set("saveFiles", value); }
    public bool LoadLinkPreviews { get => GetBool("loadLinkPreviews", true); set => Set("loadLinkPreviews", value); }
    /// <summary>0 = unlimited.</summary>
    public int HistorySize { get => GetInt("historySize", 0); set => Set("historySize", value); }
    public HistoryRetention HistoryRetention { get => GetEnum("historyRetention", HistoryRetention.Unlimited); set => SetEnum("historyRetention", value); }
    public SortOrder SortOrder { get => GetEnum("sortOrder", SortOrder.LastCopied); set => SetEnum("sortOrder", value); }
    public IReadOnlyList<string> IgnoredApps { get => GetList("ignoredApps", DefaultIgnoredApps); set => SetList("ignoredApps", value); }
    public bool AllowedAppsOnly { get => GetBool("allowedAppsOnly", false); set => Set("allowedAppsOnly", value); }
    public IReadOnlyList<string> IgnoredPasteboardTypes { get => GetList("ignoredPasteboardTypes", DefaultIgnoredFormats); set => SetList("ignoredPasteboardTypes", value); }
    public IReadOnlyList<string> IgnoredRegexPatterns { get => GetList("ignoredRegexPatterns", []); set => SetList("ignoredRegexPatterns", value); }
    public bool IgnoreEvents { get => GetBool("ignoreEvents", false); set => Set("ignoreEvents", value); }
    public bool ClearOnQuit { get => GetBool("clearOnQuit", false); set => Set("clearOnQuit", value); }
    public bool ClearSystemClipboard { get => GetBool("clearSystemClipboard", false); set => Set("clearSystemClipboard", value); }
    public string OpenShortcut { get => GetString("openShortcut", "Ctrl+Alt+Shift+V"); set => Set("openShortcut", value); }
    public WindowBackdrop WindowBackdrop { get => GetEnum("windowBackdrop", WindowBackdrop.Mica); set => SetEnum("windowBackdrop", value); }
    /// <summary>0 = see-through backdrop, 1 = solid.</summary>
    public double PaletteOpacity { get => Math.Clamp(GetDouble("paletteOpacity", 0.6), 0, 1); set => Set("paletteOpacity", Math.Clamp(value, 0, 1)); }

    // MARK: Raw access

    public bool GetBool(string key, bool fallback)
    {
        lock (_gate)
        {
            return _root[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        }
    }

    public int GetInt(string key, int fallback)
    {
        lock (_gate)
        {
            if (_root[key] is not JsonValue v) return fallback;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<double>(out var d)) return (int)d;
            return fallback;
        }
    }

    public double GetDouble(string key, double fallback)
    {
        lock (_gate)
        {
            if (_root[key] is not JsonValue v) return fallback;
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<int>(out var i)) return i;
            return fallback;
        }
    }

    public string GetString(string key, string fallback)
    {
        lock (_gate)
        {
            return _root[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;
        }
    }

    public IReadOnlyList<string> GetList(string key, IReadOnlyList<string> fallback)
    {
        lock (_gate)
        {
            if (_root[key] is not JsonArray array) return fallback;
            var list = new List<string>(array.Count);
            foreach (var node in array)
                if (node is JsonValue v && v.TryGetValue<string>(out var s)) list.Add(s);
            return list;
        }
    }

    private T GetEnum<T>(string key, T fallback) where T : struct, Enum
    {
        var raw = GetString(key, "");
        foreach (var value in Enum.GetValues<T>())
            if (string.Equals(RawName(value), raw, StringComparison.Ordinal)) return value;
        return fallback;
    }

    /// <summary>Enum cases are stored camelCase (the Swift/Dart raw values).</summary>
    public static string RawName<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    private void SetEnum<T>(string key, T value) where T : struct, Enum => Set(key, RawName(value));

    public void Set(string key, bool value) => SetNode(key, JsonValue.Create(value));
    public void Set(string key, int value) => SetNode(key, JsonValue.Create(value));
    public void Set(string key, double value) => SetNode(key, JsonValue.Create(value));
    public void Set(string key, string value) => SetNode(key, JsonValue.Create(value));
    public void SetList(string key, IEnumerable<string> values) => SetNode(key, ToArray(values));

    private static JsonArray ToArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var v in values) array.Add((JsonNode?)JsonValue.Create(v));
        return array;
    }

    private void SetNode(string key, JsonNode? node)
    {
        lock (_gate)
        {
            var old = _root[key]?.ToJsonString();
            if (old == node?.ToJsonString()) return;
            _root[key] = node;
        }
        Save();
        Changed?.Invoke(key);
    }

    private void Save()
    {
        if (_path is null) return;
        byte[] json;
        lock (_gate)
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
                _root.WriteTo(writer);
            json = buffer.ToArray();
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllBytes(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            // A locked or read-only file must never crash the app.
            Log.Error("prefs.save", "prefs file could not be saved", ex);
        }
    }
}
