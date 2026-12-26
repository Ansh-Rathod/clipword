using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Clipword.Core;

/// <summary>Writes a snapshot to the system clipboard (or a private one in test mode).</summary>
public interface IClipboardService
{
    void Write(Snapshot snapshot, bool withoutFormatting);
    void Clear();
}

/// <summary>Sends the paste to the app that was in front before the palette opened (or counts it in test mode).</summary>
public interface IPasteService
{
    /// <summary>App id (exe path) that will receive a paste, for activity events.</summary>
    string? TargetAppId { get; }
    void Paste();
}

/// <summary>
/// Port of <c>HistoryStore</c>: history, bookmarks and folders in
/// <c>Storage.sqlite</c> (the schema of the Flutter Windows build, opened as
/// it is), plus the in-memory sorted and filtered lists the palette shows.
///
/// Rows are loaded without their blob columns; <c>contentData</c> and
/// <c>imageData</c> are read on demand, so memory stays small on big histories.
/// All members are called on the UI thread.
/// </summary>
public sealed class HistoryStore : IDisposable
{
    public const int MaxEventsPerItem = 200;

    private readonly SqliteConnection _db;
    private readonly Prefs _prefs;
    private readonly IClipboardService _clipboard;
    private readonly IPasteService _paster;
    private readonly Func<DateTime> _now;

    public string DatabasePath { get; }

    /// <summary>All history, sorted per <see cref="Prefs.SortOrder"/>.</summary>
    public List<HistoryItem> Items { get; private set; } = [];
    public List<BookmarkItem> Bookmarks { get; private set; } = [];
    public List<BookmarkFolder> Folders { get; private set; } = [];

    private List<HistoryItem> _filtered = [];
    /// <summary>History after the Type / App / When filters and the search.</summary>
    public IReadOnlyList<HistoryItem> DisplayedItems => _filtered;

    // Filters
    public string SearchQuery { get; set; } = "";
    public Category? ActiveCategory { get; set; }
    public string? ActiveAppId { get; set; }
    public TimeFilter TimeFilter { get; set; } = TimeFilter.Any;

    /// <summary>Bumped on every list change; the palette rebuilds when it differs from what it built.</summary>
    public int ListRevision { get; private set; }

    public event Action? ListChanged;
    public event Action<ActionEvent>? ActionPublished;
    /// <summary>Set by the palette: runs the (debounced, off-thread) text search instead of filtering inline.</summary>
    public Action? DeferredSearch { get; set; }
    /// <summary>A new image clip was stored (the app runs OCR on it).</summary>
    public event Action<HistoryItem>? ImageAdded;

    private readonly List<HistoryItem> _pasteStack = [];
    public IReadOnlyList<HistoryItem> PasteStack => _pasteStack;
    public event Action? PasteStackChanged;

    public HistoryStore(string databasePath, Prefs prefs, IClipboardService clipboard, IPasteService paster, Func<DateTime>? now = null)
    {
        var started = Stopwatch.GetTimestamp();
        Log.Debug("store.open", "opening history database", ("fileName", Path.GetFileName(databasePath)));
        SQLitePCL.Batteries_V2.Init();
        DatabasePath = databasePath;
        _prefs = prefs;
        _clipboard = clipboard;
        _paster = paster;
        _now = now ?? (() => DateTime.Now);
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
        try
        {
            _db.Open();
            Exec("PRAGMA journal_mode = WAL;");
            Exec("PRAGMA foreign_keys = ON;");
            Exec("PRAGMA synchronous = NORMAL;");
            CreateSchemaIfMissing();
            Reload();
            Log.Info("store.open", "history database ready",
                ("items", Items.Count), ("bookmarks", Bookmarks.Count), ("folders", Folders.Count),
                ("databaseBytes", DatabaseBytes), ("durationMs", Stopwatch.GetElapsedTime(started).TotalMilliseconds));
        }
        catch
        {
            // Release the file so the caller can move it aside if the user chooses to.
            _db.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Log.Debug("store.open", "closing history database", ("items", Items.Count), ("bookmarks", Bookmarks.Count));
        try { Exec("PRAGMA wal_checkpoint(TRUNCATE);"); }
        catch (Exception ex) { Log.Warning("store.open", "WAL checkpoint failed during close", ("errorType", ex.GetType().Name), ("hresult", ex.HResult)); }
        _db.Dispose();
    }

    // MARK: Schema

    /// <summary>Creates the tables of a fresh install. An existing store is left exactly as it is.</summary>
    private void CreateSchemaIfMissing()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS history (
              id TEXT PRIMARY KEY, contentData BLOB NOT NULL, plainText TEXT,
              contentType TEXT NOT NULL, category TEXT NOT NULL DEFAULT 'plainText',
              pasteboardTypes BLOB, applicationBundleId TEXT,
              firstCopiedAt REAL NOT NULL, lastCopiedAt REAL NOT NULL,
              copyCount INTEGER NOT NULL DEFAULT 1, pasteCount INTEGER NOT NULL DEFAULT 0,
              lastPastedAt REAL, isPinned INTEGER NOT NULL DEFAULT 0,
              isBookmarked INTEGER NOT NULL DEFAULT 0, wordCount INTEGER NOT NULL DEFAULT 0,
              lineCount INTEGER NOT NULL DEFAULT 0, charCount INTEGER NOT NULL DEFAULT 0,
              readingTimeSeconds INTEGER NOT NULL DEFAULT 0, imageData BLOB, title TEXT);
            CREATE TABLE IF NOT EXISTS events (
              id TEXT PRIMARY KEY, kind TEXT NOT NULL, occurredAt REAL NOT NULL,
              applicationBundleId TEXT,
              itemId TEXT NOT NULL REFERENCES history(id) ON DELETE CASCADE);
            CREATE INDEX IF NOT EXISTS events_item ON events(itemId);
            CREATE TABLE IF NOT EXISTS folders (
              id TEXT PRIMARY KEY, name TEXT NOT NULL, createdAt REAL NOT NULL,
              sortIndex INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS bookmarks (
              id TEXT PRIMARY KEY, contentData BLOB NOT NULL, plainText TEXT,
              contentType TEXT NOT NULL, category TEXT NOT NULL DEFAULT 'plainText',
              pasteboardTypes BLOB, applicationBundleId TEXT,
              bookmarkedAt REAL NOT NULL, sourceCopiedAt REAL NOT NULL,
              wordCount INTEGER NOT NULL DEFAULT 0, lineCount INTEGER NOT NULL DEFAULT 0,
              charCount INTEGER NOT NULL DEFAULT 0, readingTimeSeconds INTEGER NOT NULL DEFAULT 0,
              imageData BLOB, title TEXT,
              folderId TEXT REFERENCES folders(id) ON DELETE SET NULL);
            CREATE INDEX IF NOT EXISTS bookmarks_folder ON bookmarks(folderId);
            """);
    }

    // MARK: Helpers

    private void Exec(string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(sql, args);
        cmd.ExecuteNonQuery();
    }

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = _transaction;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    public static double ToUnix(DateTime date) => (date.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;
    public static DateTime FromUnix(double seconds) => DateTime.UnixEpoch.AddTicks((long)(seconds * TimeSpan.TicksPerSecond)).ToLocalTime();

    private static string NewId() => Guid.NewGuid().ToString();

    private static string? GetString(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static int GetInt(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : (int)r.GetInt64(i);
    private static double GetDouble(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : r.GetDouble(i);

    private static byte[]? TypesBlob(List<string>? types) =>
        types is null ? null : Encoding.UTF8.GetBytes(TypesJson(types));

    private static string TypesJson(List<string> types)
    {
        var sb = new StringBuilder("[");
        for (var i = 0; i < types.Count; i++)
        {
            if (i > 0) sb.Append(',');
            Snapshot.WriteString(sb, types[i]);
        }
        return sb.Append(']').ToString();
    }

    // MARK: Load

    public void Reload()
    {
        var items = new List<HistoryItem>();
        using (var cmd = Command("""
            SELECT id, plainText, contentType, category, applicationBundleId, firstCopiedAt, lastCopiedAt,
                   copyCount, pasteCount, lastPastedAt, isPinned, isBookmarked, wordCount, lineCount,
                   charCount, readingTimeSeconds, title FROM history
            """))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var type = ModelLabels.ParseContentType(GetString(r, 2));
                var text = GetString(r, 1);
                items.Add(new HistoryItem
                {
                    Id = r.GetString(0),
                    PlainText = text,
                    ContentType = type,
                    Category = ModelLabels.ParseCategory(GetString(r, 3)) ?? ContentClassifier.ClassifyEdited(type, text),
                    AppId = GetString(r, 4),
                    FirstCopiedAt = FromUnix(GetDouble(r, 5)),
                    LastCopiedAt = FromUnix(GetDouble(r, 6)),
                    CopyCount = GetInt(r, 7),
                    PasteCount = GetInt(r, 8),
                    LastPastedAt = r.IsDBNull(9) ? null : FromUnix(r.GetDouble(9)),
                    IsPinned = GetInt(r, 10) != 0,
                    IsBookmarked = GetInt(r, 11) != 0,
                    WordCount = GetInt(r, 12),
                    LineCount = GetInt(r, 13),
                    CharCount = GetInt(r, 14),
                    ReadingTimeSeconds = GetInt(r, 15),
                    Title = GetString(r, 16),
                });
            }
        }
        Items = items;
        SortItems();
        LoadBookmarks();
        LoadFolders();
        var legacyBookmarks = MigrateLegacyBookmarks();
        ApplyFilters();
        Log.Debug("store.open", "history lists reloaded",
            ("items", Items.Count), ("bookmarks", Bookmarks.Count), ("folders", Folders.Count), ("legacyBookmarksMigrated", legacyBookmarks));
    }

    private void LoadBookmarks()
    {
        var list = new List<BookmarkItem>();
        using var cmd = Command("""
            SELECT id, plainText, contentType, category, applicationBundleId, bookmarkedAt, sourceCopiedAt,
                   wordCount, lineCount, charCount, readingTimeSeconds, title, folderId
            FROM bookmarks ORDER BY bookmarkedAt DESC
            """);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var type = ModelLabels.ParseContentType(GetString(r, 2));
            var text = GetString(r, 1);
            list.Add(new BookmarkItem
            {
                Id = r.GetString(0),
                PlainText = text,
                ContentType = type,
                Category = ModelLabels.ParseCategory(GetString(r, 3)) ?? ContentClassifier.ClassifyEdited(type, text),
                AppId = GetString(r, 4),
                BookmarkedAt = FromUnix(GetDouble(r, 5)),
                SourceCopiedAt = FromUnix(GetDouble(r, 6)),
                WordCount = GetInt(r, 7),
                LineCount = GetInt(r, 8),
                CharCount = GetInt(r, 9),
                ReadingTimeSeconds = GetInt(r, 10),
                Title = GetString(r, 11),
                FolderId = GetString(r, 12),
            });
        }
        Bookmarks = list;
    }

    private void LoadFolders()
    {
        var list = new List<BookmarkFolder>();
        using var cmd = Command("SELECT id, name, createdAt, sortIndex FROM folders ORDER BY sortIndex, createdAt");
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new BookmarkFolder { Id = r.GetString(0), Name = r.GetString(1), CreatedAt = FromUnix(GetDouble(r, 2)), SortIndex = GetInt(r, 3) });
        }
        Folders = list;
    }

    /// <summary>History rows flagged bookmarked by older builds get their bookmark copy.</summary>
    private int MigrateLegacyBookmarks()
    {
        var migrated = 0;
        foreach (var item in Items)
        {
            if (!item.IsBookmarked) continue;
            var data = LoadContentData(item.Id);
            if (data is null || FindBookmarkId(data) is not null) continue;
            InsertBookmark(item, data, folderId: null);
            migrated++;
        }
        LoadBookmarks();
        if (migrated > 0) Log.Info("store.open", "legacy bookmark rows migrated", ("count", migrated));
        return migrated;
    }

    // MARK: Blobs and activity (on demand)

    public byte[]? LoadContentData(string historyId) => LoadBlob("history", "contentData", historyId);
    public byte[]? LoadImageData(string historyId) => LoadBlob("history", "imageData", historyId);
    public byte[]? LoadBookmarkContentData(string bookmarkId) => LoadBlob("bookmarks", "contentData", bookmarkId);
    public byte[]? LoadBookmarkImageData(string bookmarkId) => LoadBlob("bookmarks", "imageData", bookmarkId);

    private byte[]? LoadBlob(string table, string column, string id)
    {
        using var cmd = Command($"SELECT {column} FROM {table} WHERE id = $id", ("$id", id));
        return cmd.ExecuteScalar() as byte[];
    }

    public List<ActivityEvent> ActivityTimeline(string historyId)
    {
        var list = new List<ActivityEvent>();
        using var cmd = Command("SELECT kind, occurredAt, applicationBundleId FROM events WHERE itemId = $id ORDER BY occurredAt DESC LIMIT 200", ("$id", historyId));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ActivityEvent(r.GetString(0) == "pasted" ? EventKind.Pasted : EventKind.Copied, FromUnix(GetDouble(r, 1)), GetString(r, 2)));
        }
        return list;
    }

    public long DatabaseBytes
    {
        get
        {
            long bytes = 0;
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { var info = new FileInfo(DatabasePath + suffix); if (info.Exists) bytes += info.Length; }
                catch (Exception ex) { Log.Debug("store.size", "database file size could not be read", ("suffix", suffix.Length == 0 ? "main" : suffix), ("errorType", ex.GetType().Name)); }
            }
            return bytes;
        }
    }

    // MARK: Sorting & filters

    private void SortItems()
    {
        Comparison<HistoryItem> compare = _prefs.SortOrder switch
        {
            SortOrder.FirstCopied => (a, b) => b.FirstCopiedAt.CompareTo(a.FirstCopiedAt),
            SortOrder.CopyCount => (a, b) =>
            {
                var c = b.CopyCount.CompareTo(a.CopyCount);
                return c != 0 ? c : b.LastCopiedAt.CompareTo(a.LastCopiedAt);
            },
            _ => (a, b) => b.LastCopiedAt.CompareTo(a.LastCopiedAt),
        };
        // List.Sort is unstable; tie-break on id so equal dates keep a stable order.
        Items.Sort((a, b) => { var c = compare(a, b); return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id); });
    }

    private List<HistoryItem> SortedDisplayItems()
    {
        var pinned = new List<HistoryItem>();
        var unpinned = new List<HistoryItem>(Items.Count);
        foreach (var item in Items) (item.IsPinned ? pinned : unpinned).Add(item);
        if (_prefs.PinPosition == PinPosition.Bottom) { unpinned.AddRange(pinned); return unpinned; }
        pinned.AddRange(unpinned);
        return pinned;
    }

    /// <summary>Sort plus the Type / App / When filters: everything but the text search.</summary>
    public List<HistoryItem> FilteredBeforeSearch()
    {
        var result = SortedDisplayItems();
        var category = ActiveCategory;
        var app = ActiveAppId;
        var time = TimeFilter;
        if (category is null && app is null && !time.IsActive) return result;
        var now = _now();
        return result.FindAll(item =>
            (category is null || item.Category == category)
            && (app is null || (item.AppId ?? "unknown") == app)
            && (!time.IsActive || time.Contains(item.LastCopiedAt, now)));
    }

    public void CommitFilteredItems(List<HistoryItem> items)
    {
        _filtered = items;
        ListRevision++;
        Log.Debug("store.filter", "filtered history committed",
            ("shown", items.Count), ("total", Items.Count), ("revision", ListRevision), ("queryChars", SearchQuery.Length),
            ("category", ActiveCategory?.Raw()), ("appFilter", ActiveAppId is not null), ("timeFilter", TimeFilter.IsActive));
        ListChanged?.Invoke();
    }

    public void ApplyFilters()
    {
        var result = FilteredBeforeSearch();
        if (SearchQuery.Length > 0)
        {
            if (DeferredSearch is { } deferred)
            {
                // Keep only rows that still match the last search until the new one lands.
                var previous = new HashSet<string>(_filtered.Select(i => i.Id));
                CommitFilteredItems(result.FindAll(i => previous.Contains(i.Id)));
                deferred();
                return;
            }
            var texts = result.Select(i => new SearchService.Text(i.PlainText, i.Title)).ToList();
            var indices = SearchService.SearchIndices(SearchQuery, _prefs.SearchMode, texts);
            result = indices.Select(i => result[i]).ToList();
        }
        CommitFilteredItems(result);
    }

    /// <summary>Re-sorts and re-filters the in-memory list after a write, without reading the store.</summary>
    private void RefreshWithoutFetch(ICollection<string>? removing = null)
    {
        if (removing is { Count: > 0 }) Items.RemoveAll(i => removing.Contains(i.Id));
        if (_transaction is not null) return; // bulk import: one reload at the end
        SortItems();
        ApplyFilters();
    }

    /// <summary>Re-sorts after the sort or pin-position preference changed.</summary>
    public void Resort() => RefreshWithoutFetch();

    public int Count(Category category) => Items.Count(i => i.Category == category);

    public List<AppFilterOption> AvailableApps(Func<string, string> appName)
    {
        var counts = new Dictionary<string, int>();
        foreach (var item in Items)
        {
            var key = item.AppId ?? "unknown";
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        return counts.Select(kv => new AppFilterOption(kv.Key, appName(kv.Key), kv.Value))
            .OrderByDescending(o => o.Count).ThenBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Bounds the custom-range calendar to history that exists.</summary>
    public (DateTime Start, DateTime End) SelectableDateRange
    {
        get
        {
            var end = _now();
            var start = Items.Count == 0 ? end.AddMonths(-1) : Items.Min(i => i.LastCopiedAt);
            return start < end ? (start, end) : (end, end);
        }
    }

    // MARK: Capture

    /// <summary>Stores a clipboard capture: bumps a duplicate, or inserts a new clip. Returns the item, or null when nothing was saved.</summary>
    public HistoryItem? Add(Snapshot snapshot, string? appId, IReadOnlyList<string>? formats = null, bool hasColor = false)
    {
        var data = snapshot.Encode();
        var now = _now();
        if (FindDuplicate(data, snapshot) is { } existing)
        {
            existing.LastCopiedAt = now;
            existing.CopyCount++;
            Exec("UPDATE history SET lastCopiedAt = $t, copyCount = $c WHERE id = $id",
                ("$t", ToUnix(now)), ("$c", existing.CopyCount), ("$id", existing.Id));
            RecordEvent(EventKind.Copied, existing, appId);
            RefreshWithoutFetch();
            Log.Debug("store.add", "duplicate clipboard item bumped", [.. LogMeta.Clip(existing), ("copies", existing.CopyCount)]);
            return existing;
        }

        var metrics = snapshot.PlainText is { } text ? TextAnalytics.For(text) : default;
        var item = new HistoryItem
        {
            Id = NewId(),
            PlainText = snapshot.PlainText,
            Title = snapshot.PlainText is { } t ? TextAnalytics.BoundedTitle(t) : null,
            ContentType = snapshot.ContentType,
            Category = ContentClassifier.Classify(snapshot, formats ?? snapshot.PasteboardTypes, hasColor),
            AppId = appId,
            FirstCopiedAt = now,
            LastCopiedAt = now,
            CopyCount = 1,
            WordCount = metrics.WordCount,
            LineCount = metrics.LineCount,
            CharCount = metrics.CharCount,
            ReadingTimeSeconds = metrics.ReadingTimeSeconds,
        };
        Exec("""
            INSERT INTO history (id, contentData, plainText, contentType, category, pasteboardTypes, applicationBundleId,
              firstCopiedAt, lastCopiedAt, copyCount, pasteCount, lastPastedAt, isPinned, isBookmarked,
              wordCount, lineCount, charCount, readingTimeSeconds, imageData, title)
            VALUES ($id, $data, $text, $type, $cat, $types, $app, $t, $t, 1, 0, NULL, 0, 0, $w, $l, $c, $r, $img, $title)
            """,
            ("$id", item.Id), ("$data", data), ("$text", item.PlainText), ("$type", item.ContentType.Raw()),
            ("$cat", item.Category.Raw()), ("$types", TypesBlob(snapshot.PasteboardTypes)), ("$app", appId),
            ("$t", ToUnix(now)), ("$w", item.WordCount), ("$l", item.LineCount), ("$c", item.CharCount),
            ("$r", item.ReadingTimeSeconds), ("$img", snapshot.ImageData), ("$title", item.Title));
        RecordEvent(EventKind.Copied, item, appId);
        Items.Add(item);
        var removed = Prune();
        RefreshWithoutFetch(removed);
        if (item.ContentType == ContentType.Image) ImageAdded?.Invoke(item);
        Log.Info("store.add", "clipboard item stored", [.. LogMeta.Clip(item), ("pruned", removed.Count), ("formats", formats?.Count ?? snapshot.PasteboardTypes?.Count ?? 0)]);
        return item;
    }

    private HistoryItem? FindDuplicate(byte[] data, Snapshot snapshot)
    {
        // Narrow by the in-memory columns first; then compare the stored bytes in SQLite.
        // Images can't be narrowed by text (OCR rewrites it after capture).
        var type = snapshot.ContentType;
        foreach (var candidate in Items)
        {
            if (candidate.ContentType != type) continue;
            if (type != ContentType.Image && candidate.PlainText != snapshot.PlainText) continue;
            if (type != ContentType.Image)
            {
                var stored = LoadContentData(candidate.Id);
                if (stored is not null && stored.AsSpan().SequenceEqual(data)) return candidate;
            }
        }
        if (type == ContentType.Image)
        {
            using var cmd = Command("SELECT id FROM history WHERE contentType = 'image' AND length(contentData) = $len AND contentData = $data LIMIT 1",
                ("$len", data.Length), ("$data", data));
            if (cmd.ExecuteScalar() is string id) return Items.Find(i => i.Id == id);
        }
        return null;
    }

    /// <summary>OCR finished for an image clip: its text becomes the title and searchable text.</summary>
    public void SetRecognizedText(HistoryItem item, string text)
    {
        if (!Items.Contains(item) || string.IsNullOrWhiteSpace(text)) return;
        var m = TextAnalytics.For(text);
        item.Title = text;
        item.PlainText = text;
        item.WordCount = m.WordCount; item.LineCount = m.LineCount; item.CharCount = m.CharCount; item.ReadingTimeSeconds = m.ReadingTimeSeconds;
        item.InvalidateTitle();
        Exec("UPDATE history SET title = $t, plainText = $t, wordCount = $w, lineCount = $l, charCount = $c, readingTimeSeconds = $r WHERE id = $id",
            ("$t", text), ("$w", m.WordCount), ("$l", m.LineCount), ("$c", m.CharCount), ("$r", m.ReadingTimeSeconds), ("$id", item.Id));
        RefreshWithoutFetch();
        Log.Debug("store.ocr", "recognized image text stored", ("id", item.Id), ("chars", m.CharCount), ("words", m.WordCount));
    }

    // MARK: Pruning

    /// <summary>Removes unpinned items beyond the history-size cap. Returns removed ids.</summary>
    public List<string> Prune()
    {
        var limit = _prefs.HistorySize;
        if (limit <= 0) return [];
        var removable = Items.Where(i => !i.IsPinned).OrderByDescending(i => i.LastCopiedAt).Skip(limit).Select(i => i.Id).ToList();
        DeleteRows(removable);
        if (removable.Count > 0) Log.Info("store.prune", "history size cap pruned items", ("removed", removable.Count), ("limit", limit));
        return removable;
    }

    /// <summary>Removes unpinned items older than the retention period.</summary>
    public void PruneByRetention()
    {
        if (_prefs.HistoryRetention.CutoffDate(_now()) is not { } cutoff) return;
        var removable = Items.Where(i => !i.IsPinned && i.LastCopiedAt < cutoff).Select(i => i.Id).ToList();
        if (removable.Count == 0) return;
        DeleteRows(removable);
        RefreshWithoutFetch(removable);
        Log.Info("store.prune", "retention pruned items", ("removed", removable.Count), ("retention", _prefs.HistoryRetention.ToString()));
    }

    /// <summary>Applies a changed history-size preference.</summary>
    public void ApplyHistorySize()
    {
        var removed = Prune();
        if (removed.Count > 0) RefreshWithoutFetch(removed);
    }

    private void DeleteRows(List<string> ids)
    {
        if (ids.Count == 0) return;
        var own = _transaction is null;
        var tx = _transaction ?? _db.BeginTransaction();
        using (var cmd = Command("DELETE FROM history WHERE id = $id"))
        {
            cmd.Transaction = tx;
            var p = cmd.Parameters.Add("$id", SqliteType.Text);
            foreach (var id in ids) { p.Value = id; cmd.ExecuteNonQuery(); }
        }
        if (own) { tx.Commit(); tx.Dispose(); }
        _pasteStack.RemoveAll(i => ids.Contains(i.Id));
    }

    // MARK: Actions

    private void RecordEvent(EventKind kind, HistoryItem item, string? appId)
    {
        var now = _now();
        Exec("INSERT INTO events (id, kind, occurredAt, applicationBundleId, itemId) VALUES ($id, $k, $t, $app, $item)",
            ("$id", NewId()), ("$k", kind == EventKind.Pasted ? "pasted" : "copied"), ("$t", ToUnix(now)), ("$app", appId), ("$item", item.Id));
        Exec("""
            DELETE FROM events WHERE itemId = $item AND id NOT IN
              (SELECT id FROM events WHERE itemId = $item ORDER BY occurredAt DESC LIMIT $max)
            """, ("$item", item.Id), ("$max", MaxEventsPerItem));
    }

    private void Publish(ActionKind kind, string itemId) => ActionPublished?.Invoke(new ActionEvent(kind, itemId));

    /// <summary>Copies a history clip back to the clipboard, and pastes it into the previous app when asked.</summary>
    public void Select(HistoryItem item, bool paste, bool withoutFormatting = false)
    {
        if (Snapshot.Decode(LoadContentData(item.Id)) is not { } snapshot)
        {
            Log.Warning("store.action", "history item could not be decoded for selection", ("id", item.Id), ("contentType", item.ContentType.Raw()));
            return;
        }
        var strip = withoutFormatting || _prefs.PasteWithoutFormatting;
        // Unformatted writes carry no Clipword marker: skip the next monitor tick so this isn't counted twice.
        _prefs.IgnoreNextEvent = true;
        _clipboard.Write(snapshot, strip);
        var now = _now();
        item.LastCopiedAt = now;
        item.CopyCount++;
        var target = _paster.TargetAppId;
        RecordEvent(EventKind.Copied, item, target);
        if (paste)
        {
            item.PasteCount++;
            item.LastPastedAt = now;
            RecordEvent(EventKind.Pasted, item, target);
        }
        Exec("UPDATE history SET lastCopiedAt = $t, copyCount = $c, pasteCount = $p, lastPastedAt = $lp WHERE id = $id",
            ("$t", ToUnix(now)), ("$c", item.CopyCount), ("$p", item.PasteCount),
            ("$lp", item.LastPastedAt is { } lp ? ToUnix(lp) : null), ("$id", item.Id));
        if (paste)
        {
            Publish(ActionKind.Pasted, item.Id);
            _paster.Paste();
        }
        else
        {
            Publish(ActionKind.Copied, item.Id);
        }
        RefreshWithoutFetch();
        Log.Info("store.action", paste ? "history item copied and pasted" : "history item copied",
            [.. LogMeta.Clip(item), ("withoutFormatting", strip), ("paste", paste), ("targetApp", LogMeta.App(target))]);
    }

    public void SelectBookmark(BookmarkItem item, bool paste, bool withoutFormatting = false)
    {
        if (Snapshot.Decode(LoadBookmarkContentData(item.Id)) is not { } snapshot)
        {
            Log.Warning("store.action", "bookmark could not be decoded for selection", ("id", item.Id), ("contentType", item.ContentType.Raw()));
            return;
        }
        var strip = withoutFormatting || _prefs.PasteWithoutFormatting;
        _prefs.IgnoreNextEvent = true;
        _clipboard.Write(snapshot, strip);
        if (paste) _paster.Paste();
        Log.Info("store.action", paste ? "bookmark copied and pasted" : "bookmark copied",
            [.. LogMeta.Clip(item), ("withoutFormatting", strip), ("paste", paste)]);
    }

    public void UpdateContent(HistoryItem item, string content)
    {
        var data = LoadContentData(item.Id);
        if (Snapshot.Decode(data) is { } snapshot)
        {
            snapshot.PlainText = content;
            data = snapshot.Encode();
        }
        item.PlainText = content;
        item.Title = TextAnalytics.BoundedTitle(content);
        item.Category = ContentClassifier.ClassifyEdited(item.ContentType, content);
        var m = TextAnalytics.For(content);
        item.WordCount = m.WordCount; item.LineCount = m.LineCount; item.CharCount = m.CharCount; item.ReadingTimeSeconds = m.ReadingTimeSeconds;
        item.InvalidateTitle();
        Exec("""
            UPDATE history SET contentData = COALESCE($data, contentData), plainText = $text, title = $title, category = $cat,
              wordCount = $w, lineCount = $l, charCount = $c, readingTimeSeconds = $r WHERE id = $id
            """,
            ("$data", data), ("$text", content), ("$title", item.Title), ("$cat", item.Category.Raw()),
            ("$w", m.WordCount), ("$l", m.LineCount), ("$c", m.CharCount), ("$r", m.ReadingTimeSeconds), ("$id", item.Id));
        RefreshWithoutFetch();
        Log.Debug("store.action", "history item edited", [.. LogMeta.Clip(item), ("newChars", m.CharCount)]);
    }

    public void TogglePin(HistoryItem item)
    {
        item.IsPinned = !item.IsPinned;
        Exec("UPDATE history SET isPinned = $p WHERE id = $id", ("$p", item.IsPinned ? 1 : 0), ("$id", item.Id));
        Publish(item.IsPinned ? ActionKind.Pinned : ActionKind.Unpinned, item.Id);
        RefreshWithoutFetch();
        Log.Info("store.action", item.IsPinned ? "history item pinned" : "history item unpinned", LogMeta.Clip(item));
    }

    public void ToggleBookmark(HistoryItem item)
    {
        var data = LoadContentData(item.Id);
        if (data is null)
        {
            Log.Warning("store.action", "bookmark toggle missing content data", ("id", item.Id));
            return;
        }
        if (FindBookmarkId(data) is { } existing)
        {
            Exec("DELETE FROM bookmarks WHERE id = $id", ("$id", existing));
            item.IsBookmarked = false;
        }
        else
        {
            InsertBookmark(item, data, null);
            item.IsBookmarked = true;
        }
        Exec("UPDATE history SET isBookmarked = $b WHERE id = $id", ("$b", item.IsBookmarked ? 1 : 0), ("$id", item.Id));
        LoadBookmarks();
        LoadFolders();
        Publish(item.IsBookmarked ? ActionKind.Bookmarked : ActionKind.Unbookmarked, item.Id);
        RefreshWithoutFetch();
        Log.Info("store.action", item.IsBookmarked ? "history item bookmarked" : "history item bookmark removed", LogMeta.Clip(item));
    }

    /// <summary>Bookmarks the clip into a folder (null = Unfiled). An existing bookmark only changes folder.</summary>
    public void Bookmark(HistoryItem item, BookmarkFolder? folder)
    {
        var data = LoadContentData(item.Id);
        if (data is null)
        {
            Log.Warning("store.action", "bookmark insert missing content data", ("id", item.Id));
            return;
        }
        if (FindBookmarkId(data) is { } existing)
            Exec("UPDATE bookmarks SET folderId = $f WHERE id = $id", ("$f", folder?.Id), ("$id", existing));
        else
            InsertBookmark(item, data, folder?.Id);
        item.IsBookmarked = true;
        Exec("UPDATE history SET isBookmarked = 1 WHERE id = $id", ("$id", item.Id));
        LoadBookmarks();
        LoadFolders();
        Publish(ActionKind.Bookmarked, item.Id);
        RefreshWithoutFetch();
        Log.Info("store.action", "history item bookmarked into folder", [.. LogMeta.Clip(item), ("foldered", folder is not null)]);
    }

    private void InsertBookmark(HistoryItem item, byte[] data, string? folderId)
    {
        Exec("""
            INSERT INTO bookmarks (id, contentData, plainText, contentType, category, pasteboardTypes, applicationBundleId,
              bookmarkedAt, sourceCopiedAt, wordCount, lineCount, charCount, readingTimeSeconds, imageData, title, folderId)
            SELECT $bid, contentData, plainText, contentType, category, pasteboardTypes, applicationBundleId,
              $now, lastCopiedAt, wordCount, lineCount, charCount, readingTimeSeconds, imageData, title, $folder
            FROM history WHERE id = $id
            """, ("$bid", NewId()), ("$now", ToUnix(_now())), ("$folder", folderId), ("$id", item.Id));
    }

    private string? FindBookmarkId(byte[] data)
    {
        using var cmd = Command("SELECT id FROM bookmarks WHERE length(contentData) = $len AND contentData = $data LIMIT 1",
            ("$len", data.Length), ("$data", data));
        return cmd.ExecuteScalar() as string;
    }

    public BookmarkFolder? FolderForHistoryItem(HistoryItem item)
    {
        if (!item.IsBookmarked) return null;
        var data = LoadContentData(item.Id);
        if (data is null || FindBookmarkId(data) is not { } id) return null;
        var folderId = Bookmarks.Find(b => b.Id == id)?.FolderId;
        return folderId is null ? null : Folder(folderId);
    }

    public BookmarkFolder? Folder(string? id) => id is null ? null : Folders.Find(f => f.Id == id);

    public BookmarkFolder CreateFolder(string name)
    {
        var trimmed = name.Trim();
        var folder = new BookmarkFolder
        {
            Id = NewId(),
            Name = trimmed.Length == 0 ? "Untitled" : trimmed,
            CreatedAt = _now(),
            SortIndex = Folders.Count == 0 ? 0 : Folders.Max(f => f.SortIndex) + 1,
        };
        Exec("INSERT INTO folders (id, name, createdAt, sortIndex) VALUES ($id, $n, $t, $s)",
            ("$id", folder.Id), ("$n", folder.Name), ("$t", ToUnix(folder.CreatedAt)), ("$s", folder.SortIndex));
        LoadFolders();
        BumpRevision();
        Log.Info("store.folder", "bookmark folder created", ("id", folder.Id), ("folders", Folders.Count));
        return Folders.Find(f => f.Id == folder.Id) ?? folder;
    }

    public void RenameFolder(BookmarkFolder folder, string name)
    {
        var trimmed = name.Trim();
        folder.Name = trimmed.Length == 0 ? "Untitled" : trimmed;
        Exec("UPDATE folders SET name = $n WHERE id = $id", ("$n", folder.Name), ("$id", folder.Id));
        LoadFolders();
        LoadBookmarks();
        BumpRevision();
        Log.Info("store.folder", "bookmark folder renamed", ("id", folder.Id));
    }

    /// <summary>Deletes the folder; its bookmarks become Unfiled (ON DELETE SET NULL).</summary>
    public void DeleteFolder(BookmarkFolder folder)
    {
        Exec("UPDATE bookmarks SET folderId = NULL WHERE folderId = $id", ("$id", folder.Id));
        Exec("DELETE FROM folders WHERE id = $id", ("$id", folder.Id));
        LoadFolders();
        LoadBookmarks();
        BumpRevision();
        Log.Info("store.folder", "bookmark folder deleted", ("id", folder.Id), ("folders", Folders.Count));
    }

    public void MoveBookmark(BookmarkItem item, BookmarkFolder? folder)
    {
        item.FolderId = folder?.Id;
        Exec("UPDATE bookmarks SET folderId = $f WHERE id = $id", ("$f", folder?.Id), ("$id", item.Id));
        LoadBookmarks();
        LoadFolders();
        BumpRevision();
        Log.Debug("store.folder", "bookmark moved", ("id", item.Id), ("foldered", folder is not null));
    }

    public void UpdateBookmarkContent(BookmarkItem item, string content)
    {
        var data = LoadBookmarkContentData(item.Id);
        if (Snapshot.Decode(data) is { } snapshot)
        {
            snapshot.PlainText = content;
            data = snapshot.Encode();
        }
        var m = TextAnalytics.For(content);
        Exec("""
            UPDATE bookmarks SET contentData = COALESCE($data, contentData), plainText = $text, title = $title,
              wordCount = $w, lineCount = $l, charCount = $c, readingTimeSeconds = $r WHERE id = $id
            """,
            ("$data", data), ("$text", content), ("$title", TextAnalytics.BoundedTitle(content)),
            ("$w", m.WordCount), ("$l", m.LineCount), ("$c", m.CharCount), ("$r", m.ReadingTimeSeconds), ("$id", item.Id));
        LoadBookmarks();
        BumpRevision();
        Log.Debug("store.action", "bookmark edited", [.. LogMeta.Clip(item), ("newChars", m.CharCount)]);
    }

    /// <summary>Removes a bookmark; the history clip stays (only its bookmark flag clears).</summary>
    public void DeleteBookmark(BookmarkItem item)
    {
        var data = LoadBookmarkContentData(item.Id);
        if (data is not null)
        {
            foreach (var history in Items)
            {
                if (!history.IsBookmarked) continue;
                var stored = LoadContentData(history.Id);
                if (stored is not null && stored.AsSpan().SequenceEqual(data))
                {
                    history.IsBookmarked = false;
                    Exec("UPDATE history SET isBookmarked = 0 WHERE id = $id", ("$id", history.Id));
                    break;
                }
            }
        }
        Exec("DELETE FROM bookmarks WHERE id = $id", ("$id", item.Id));
        LoadBookmarks();
        LoadFolders();
        RefreshWithoutFetch();
        Log.Info("store.action", "bookmark deleted", [.. LogMeta.Clip(item), ("bookmarks", Bookmarks.Count)]);
    }

    public void Delete(HistoryItem item)
    {
        DeleteRows([item.Id]);
        RefreshWithoutFetch([item.Id]);
        Log.Info("store.action", "history item deleted", [.. LogMeta.Clip(item), ("items", Items.Count)]);
    }

    public void Clear(bool unpinnedOnly)
    {
        var ids = Items.Where(i => !unpinnedOnly || !i.IsPinned).Select(i => i.Id).ToList();
        DeleteRows(ids);
        RefreshWithoutFetch(ids);
        Log.Warning("store.action", "history cleared", ("removed", ids.Count), ("unpinnedOnly", unpinnedOnly), ("remaining", Items.Count));
    }

    private void BumpRevision()
    {
        ListRevision++;
        ListChanged?.Invoke();
    }

    // MARK: Bulk import

    private SqliteTransaction? _transaction;

    /// <summary>Runs many writes in one transaction without re-sorting after each, then reloads (seeding test data).</summary>
    public void RunBulk(Action body)
    {
        var started = Stopwatch.GetTimestamp();
        Log.Debug("store.bulk", "bulk store write started");
        _transaction = _db.BeginTransaction();
        try
        {
            body();
            _transaction.Commit();
        }
        finally
        {
            _transaction.Dispose();
            _transaction = null;
        }
        Reload();
        Log.Debug("store.bulk", "bulk store write completed", ("items", Items.Count), ("durationMs", Stopwatch.GetElapsedTime(started).TotalMilliseconds));
    }

    // MARK: Paste stack

    public void AddToPasteStack(HistoryItem item)
    {
        if (_pasteStack.Exists(i => i.Id == item.Id))
        {
            Log.Debug("store.pastestack", "item was already in paste stack", ("id", item.Id), ("count", _pasteStack.Count));
            return;
        }
        _pasteStack.Add(item);
        PasteStackChanged?.Invoke();
        Log.Info("store.pastestack", "item added to paste stack", ("id", item.Id), ("count", _pasteStack.Count));
    }

    public HistoryItem? PopPasteStack()
    {
        if (_pasteStack.Count == 0) return null;
        var item = _pasteStack[0];
        _pasteStack.RemoveAt(0);
        PasteStackChanged?.Invoke();
        Log.Info("store.pastestack", "item popped from paste stack", ("id", item.Id), ("count", _pasteStack.Count));
        return item;
    }
}
